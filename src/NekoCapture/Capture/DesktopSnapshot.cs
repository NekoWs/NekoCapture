using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace NekoCapture.Capture;

/// <summary>抓取静图及供选区预览、取色和裁剪共用的整屏定格画面。</summary>
internal static class DesktopSnapshot
{
    private static readonly byte[] Srgb = MakeSrgbTable();

    /// <summary>在后台取定格帧。HDR 显示器先保留亮度范围，再将其映射到 SDR。</summary>
    /// <param name="monitor">选区所在显示器。</param>
    /// <returns>整屏 BGRA 帧，取帧失败时为 null。</returns>
    internal static CapturedFrame? Grab(MonitorInfo monitor) => GrabRegion(monitor.Bounds, monitor, freeze: true);

    /// <summary>抓取单屏区域的 HDR 像素和 SDR 映射。跨屏或 WGC 失败时使用 GDI。</summary>
    /// <param name="region">需要采集的物理像素范围。</param>
    /// <param name="deviceName">区域对应的显示器设备名。</param>
    /// <returns>与请求范围同尺寸的静图，取帧失败时为空。</returns>
    internal static CapturedFrame? GrabRegion(RectI region, string deviceName)
        => GrabRegion(region, Monitors.ByDevice(deviceName), freeze: false);

    private static CapturedFrame? GrabRegion(RectI region, MonitorInfo? monitor, bool freeze)
    {
        bool hdrDetected = false;
        try
        {
            if (monitor != null && WindowCapture.Intersect(region, monitor.Bounds).Equals(region)
                && DisplayHdr.GetSdrWhiteScale(monitor.DeviceName) is { } white)
            {
                hdrDetected = true;
                var handle = monitor.ResolveHMonitor();
                var item = WgcNative.CreateItemForMonitor(handle);
                if (item.Size.Width != monitor.Bounds.W || item.Size.Height != monitor.Bounds.H)
                    throw new InvalidOperationException("WGC monitor size changed");
                var local = new RectI(region.X - monitor.Bounds.X, region.Y - monitor.Bounds.Y, region.W, region.H);
                var frame = GrabScRgb(item, handle, white, preserveAlpha: false, crop: local);
                Core.Trace.Log($"HDR snapshot WGC {frame.W}x{frame.H} white={white:F3}");
                return frame;
            }
        }
        catch (Exception ex)
        {
            Core.Trace.Log($"HDR snapshot: {ex.Message}");
            if (freeze && hdrDetected) return null;
        }

        return LiveCapture.Grab(region);
    }

    /// <summary>从 WGC 获取 FP16 静图并转换成 SDR。</summary>
    /// <param name="item">显示器或窗口捕获项。</param>
    /// <param name="monitor">捕获目标所在显示器的句柄。</param>
    /// <param name="white">显示器的 SDR 参考白，以 80 nits 为单位。</param>
    /// <param name="preserveAlpha">是否保留窗口的透明像素。</param>
    /// <param name="crop">捕获项内的像素范围，空值表示整个捕获项。</param>
    /// <returns>同帧的 BGRA 和 HDR 像素。</returns>
    internal static CapturedFrame GrabScRgb(GraphicsCaptureItem item, IntPtr monitor, float white, bool preserveAlpha, RectI? crop = null)
    {
        var size = item.Size;
        int width = size.Width, height = size.Height;
        if (width < 2 || height < 2) throw new InvalidOperationException("WGC snapshot size");
        var full = new RectI(0, 0, width, height);
        var region = crop ?? full;
        if (region.W < 1 || region.H < 1 || !WindowCapture.Intersect(full, region).Equals(region))
            throw new InvalidOperationException("WGC snapshot crop");

        IntPtr deviceAbi = WgcNative.CreateDirect3DDeviceForDisplay(monitor, out _);
        try
        {
            var inspectable = new WinRT.IInspectable(WinRT.ComWrappersSupport.GetObjectReferenceForInterface(deviceAbi));
            var device = WinRT.CastExtensions.As<IDirect3DDevice>(inspectable);
            using var readback = new WgcNative.Readback(deviceAbi);
            using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                device, DirectXPixelFormat.R16G16B16A16Float, 2, size);
            using var session = pool.CreateCaptureSession(item);
            try { session.IsCursorCaptureEnabled = false; } catch { }
            try { WgcNative.SetBorderRequired(session, false); } catch { }

            IntPtr texture = readback.CreateStaging(region.W, region.H, (uint)DirectXPixelFormat.R16G16B16A16Float);
            try
            {
                session.StartCapture();
                using var frame = WaitForFrame(pool);
                if (frame.ContentSize.Width != width || frame.ContentSize.Height != height)
                    throw new InvalidOperationException("WGC snapshot size changed");

                readback.CopyAndMap(frame.Surface, texture, region, out IntPtr data, out int stride);
                try { return ReadScRgb(data, stride, region.W, region.H, white, preserveAlpha); }
                finally { readback.UnmapRead(texture); }
            }
            finally { Marshal.Release(texture); }
        }
        finally { Marshal.Release(deviceAbi); }
    }

    private static Direct3D11CaptureFrame WaitForFrame(Direct3D11CaptureFramePool pool)
    {
        long deadline = Environment.TickCount64 + 600;
        do
        {
            if (pool.TryGetNextFrame() is { } frame) return frame;
            Thread.Sleep(5);
        } while (Environment.TickCount64 < deadline);
        throw new TimeoutException("WGC HDR snapshot frame");
    }

    private static CapturedFrame ReadScRgb(IntPtr data, int stride, int width, int height, float white, bool preserveAlpha)
    {
        byte[] bgra = new byte[checked(width * height * 4)];
        short[] rgba = new short[bgra.Length];
        int rowLength = width * 4;
        float exposure = 1f / white;
        for (int y = 0; y < height; y++)
        {
            int offset = y * rowLength;
            Marshal.Copy(IntPtr.Add(data, y * stride), rgba, offset, rowLength);
            ConvertRow(rgba.AsSpan(offset, rowLength), bgra.AsSpan(offset, rowLength), exposure, preserveAlpha);
        }
        NormalizeHdr(rgba, preserveAlpha);
        return new CapturedFrame { Bgra = bgra, Hdr = new HdrImage(rgba), W = width, H = height, TimeMs = 0 };
    }

    /// <summary>把 FP16 采样转成直通道 HDR。桌面合成画面统一视为不透明。</summary>
    /// <param name="rgba">要就地处理的 RGBA 位模式。</param>
    /// <param name="preserveAlpha">窗口本体保留 alpha，并将预乘的颜色还原到直通道。</param>
    internal static void NormalizeHdr(Span<short> rgba, bool preserveAlpha)
    {
        short opaque = BitConverter.HalfToInt16Bits((Half)1);
        for (int i = 0; i < rgba.Length; i += 4)
        {
            float alpha = preserveAlpha ? Math.Clamp(GetLinear(rgba[i + 3]), 0, 1) : 1;
            if (alpha == 0)
            {
                rgba.Slice(i, 4).Clear();
                continue;
            }
            if (alpha < 1)
                for (int channel = 0; channel < 3; channel++)
                    rgba[i + channel] = BitConverter.HalfToInt16Bits((Half)Math.Clamp(
                        GetLinear(rgba[i + channel]) / alpha, -(float)Half.MaxValue, (float)Half.MaxValue));
            rgba[i + 3] = alpha == 1 ? opaque : BitConverter.HalfToInt16Bits((Half)alpha);
        }
    }

    /// <summary>将线性 scRGB 行映射到 sRGB BGRA 行。</summary>
    /// <param name="rgba">R、G、B、A 顺序的 FP16 像素位模式。</param>
    /// <param name="bgra">目标 BGRA 行，长度与源行的通道数相同。</param>
    /// <param name="exposure">参考白的倒数，用于把 scRGB 还原到 SDR 白范围。</param>
    /// <param name="preserveAlpha">窗口本体保留 alpha，并将预乘的颜色还原到直通道。</param>
    internal static void ConvertRow(ReadOnlySpan<short> rgba, Span<byte> bgra, float exposure, bool preserveAlpha = false)
    {
        for (int i = 0; i < bgra.Length; i += 4)
        {
            float alpha = preserveAlpha ? Math.Clamp(GetLinear(rgba[i + 3]), 0, 1) : 1;
            if (alpha < 0.5f / 255)
            {
                bgra.Slice(i, 4).Clear();
                continue;
            }
            float gain = alpha == 1 ? exposure : exposure / alpha;
            float r = GetLinear(rgba[i]) * gain;
            float g = GetLinear(rgba[i + 1]) * gain;
            float b = GetLinear(rgba[i + 2]) * gain;
            float peak = MathF.Max(r, MathF.Max(g, b));
            // 保留中间调，参考白附近开始压缩高光。同一个倍率用于三个通道。
            const float knee = 0.8f;
            if (peak > knee)
            {
                float shoulder = 1 - knee;
                float scale = (1 - shoulder * shoulder / (peak - knee + shoulder)) / peak;
                r *= scale;
                g *= scale;
                b *= scale;
            }
            bgra[i] = EncodeSrgb(b);
            bgra[i + 1] = EncodeSrgb(g);
            bgra[i + 2] = EncodeSrgb(r);
            bgra[i + 3] = (byte)(alpha * 255 + 0.5f);
        }
    }

    private static float GetLinear(short bits)
    {
        float value = (float)BitConverter.Int16BitsToHalf(bits);
        return float.IsFinite(value) ? value : 0;
    }

    private static byte EncodeSrgb(float value)
        => Srgb[(int)(Math.Clamp(value, 0f, 1f) * (Srgb.Length - 1) + 0.5f)];

    private static byte[] MakeSrgbTable()
    {
        var table = new byte[4097];
        for (int i = 0; i < table.Length; i++)
        {
            float x = (float)i / (table.Length - 1);
            float y = x <= 0.0031308f ? 12.92f * x : 1.055f * MathF.Pow(x, 1f / 2.4f) - 0.055f;
            table[i] = (byte)MathF.Round(255 * y);
        }
        return table;
    }
}
