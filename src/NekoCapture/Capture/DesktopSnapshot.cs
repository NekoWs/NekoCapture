using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace NekoCapture.Capture;

/// <summary>抓取供选区预览、取色和裁剪共用的整屏 SDR 定格画面。</summary>
internal static class DesktopSnapshot
{
    private static readonly byte[] Srgb = MakeSrgbTable();

    /// <summary>在后台取定格帧。HDR 显示器先保留亮度范围，再将其映射到 SDR。</summary>
    /// <param name="monitor">选区所在显示器。</param>
    /// <returns>整屏 BGRA 帧，取帧失败时为 null。</returns>
    internal static CapturedFrame? Grab(MonitorInfo monitor)
    {
        try
        {
            if (DisplayHdr.GetSdrWhiteScale(monitor.DeviceName) is { } white)
            {
                try
                {
                    var handle = monitor.ResolveHMonitor();
                    var frame = GrabScRgb(WgcNative.CreateItemForMonitor(handle), handle, white, preserveAlpha: false);
                    if (frame.W != monitor.Bounds.W || frame.H != monitor.Bounds.H)
                        throw new InvalidOperationException("WGC monitor size changed");
                    Core.Trace.Log($"picker HDR snapshot WGC {frame.W}x{frame.H} white={white:F3}");
                    return frame;
                }
                catch (Exception ex)
                {
                    Core.Trace.Log($"picker HDR snapshot: {ex.Message}");
                    return null;
                }
            }
        }
        catch (Exception ex) { Core.Trace.Log($"picker HDR detection: {ex.Message}"); }

        return LiveCapture.Grab(monitor.Bounds);
    }

    /// <summary>从 WGC 获取 FP16 静图并转换成 SDR。</summary>
    /// <param name="item">显示器或窗口捕获项。</param>
    /// <param name="monitor">捕获目标所在显示器的句柄。</param>
    /// <param name="white">显示器的 SDR 参考白，以 80 nits 为单位。</param>
    /// <param name="preserveAlpha">是否保留窗口的透明像素。</param>
    /// <returns>转换后的 BGRA 帧。</returns>
    internal static CapturedFrame GrabScRgb(GraphicsCaptureItem item, IntPtr monitor, float white, bool preserveAlpha)
    {
        var size = item.Size;
        int width = size.Width, height = size.Height;
        if (width < 2 || height < 2) throw new InvalidOperationException("WGC snapshot size");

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

            IntPtr texture = readback.CreateStaging(width, height, (uint)DirectXPixelFormat.R16G16B16A16Float);
            try
            {
                session.StartCapture();
                using var frame = WaitForFrame(pool);
                if (frame.ContentSize.Width != width || frame.ContentSize.Height != height)
                    throw new InvalidOperationException("WGC snapshot size changed");

                readback.CopyAndMap(frame.Surface, texture, new RectI(0, 0, width, height), out IntPtr data, out int stride);
                try { return ReadScRgb(data, stride, width, height, white, preserveAlpha); }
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
        short[] row = new short[width * 4];
        float exposure = 1f / white;
        for (int y = 0; y < height; y++)
        {
            Marshal.Copy(IntPtr.Add(data, y * stride), row, 0, row.Length);
            ConvertRow(row, bgra.AsSpan(y * row.Length, row.Length), exposure, preserveAlpha);
        }
        return new CapturedFrame { Bgra = bgra, W = width, H = height, TimeMs = 0 };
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
