using System.Runtime.InteropServices;
using NekoCapture.Capture;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestPickerHdrSnapshot()
    {
        CheckPickerBuffers();
        short[] rgba =
        [
            HalfBits(1), HalfBits(0.5f), HalfBits(0), HalfBits(1),
            HalfBits(2), HalfBits(2), HalfBits(2), HalfBits(1),
            HalfBits(4), HalfBits(4), HalfBits(4), HalfBits(1),
            HalfBits(16), HalfBits(16), HalfBits(16), HalfBits(1),
            HalfBits(float.NaN), HalfBits(-0.5f), HalfBits(float.PositiveInfinity), HalfBits(0),
        ];
        var bgra = new byte[rgba.Length];
        DesktopSnapshot.ConvertRow(rgba, bgra, 0.5f);

        Require(bgra.AsSpan(0, 4).SequenceEqual(new byte[] { 0, 137, 188, 255 }),
            "参考白归一化后的中间调应按 sRGB 编码，并按 BGRA 输出。");
        Require(bgra[4] < bgra[8] && bgra[8] < bgra[12] && bgra[12] < 255,
            "HDR 高光应逐级更亮，并保留高于 SDR 白的层次。");
        Require(bgra.AsSpan(16, 4).SequenceEqual(new byte[] { 0, 0, 0, 255 }),
            "无效采样与负光值应得到不透明黑色。");

        DesktopSnapshot.ConvertRow([HalfBits(0.5f), HalfBits(0), HalfBits(0), HalfBits(0.5f)], bgra.AsSpan(0, 4),
            0.5f, preserveAlpha: true);
        Require(bgra.AsSpan(0, 4).SequenceEqual(new byte[] { 0, 0, 188, 128 }),
            "定格窗口应保留半透明像素的颜色与 alpha。");

        short[] window =
        [
            HalfBits(2), HalfBits(-0.125f), HalfBits(0.25f), HalfBits(0.5f),
            HalfBits(1), HalfBits(2), HalfBits(3), HalfBits(0),
        ];
        DesktopSnapshot.NormalizeHdr(window, preserveAlpha: true);
        Require(window.AsSpan(0, 4).SequenceEqual(new short[] { HalfBits(4), HalfBits(-0.25f), HalfBits(0.5f), HalfBits(0.5f) })
            && window.AsSpan(4, 4).SequenceEqual(new short[4]),
            "HDR 窗口应保留直通道高光、负色值及透明度，并清除完全透明的颜色。");

        var source = new CapturedFrame { Bgra = bgra, W = 5, H = 1, Hdr = new HdrImage(rgba) };
        var crop = BgraImage.Crop(source, 3, 0, 4, 1) ?? throw new InvalidOperationException("HDR crop is empty.");
        Require(crop.W == 2 && crop.H == 1 && crop.Bgra.AsSpan().SequenceEqual(bgra.AsSpan(12))
            && crop.Hdr is { } hdr && hdr.Rgba.AsSpan().SequenceEqual(rgba.AsSpan(12))
            && crop.PixelBytes == 24,
            "HDR 与 SDR 裁切应有相同的像素起点与交集尺寸，缓存预算应计入两份数据。");

        CheckOpaqueScRgbReadback(321, 205, [1.125f, 2.375f, 1.125f]);
        CheckOpaqueScRgbReadback(1921, 1093, [2.375f]);
    }

    static void CheckPickerBuffers()
    {
        Require(PickerWarmth.CanRefresh(1500UL << 20, 83, false)
            && !PickerWarmth.CanRefresh(1500UL << 20, 83, true)
            && !PickerWarmth.CanRefresh(900UL << 20, 40, false)
            && !PickerWarmth.CanRefresh(5000UL << 20, 94, false)
            && PickerWarmth.CanRefresh(3000UL << 20, 70, true),
            "内存紧张时应暂停预热，恢复时需要额外余量。");
        var buffers = new PickerBuffers();
        buffers.Prepare(320, 200, hdr: false);
        Require(buffers.Take(200, 320, hdr: false) == null, "旋转屏幕后不能沿用预热尺寸。");
        buffers.Prepare(320, 200, hdr: false);
        Require(buffers.Take(320, 200, hdr: true) == null, "切换 HDR 后不能领取 SDR 缓冲。");
        buffers.Prepare(320, 200, hdr: false);
        var sdr = buffers.Take(320, 200, hdr: false);
        Require(sdr is { Hdr: null, Bgra.Length: 256000 } && sdr.Bgra.All(b => b == 0), "预热应只创建空白像素。");
        buffers.Prepare(320, 200, hdr: true);
        buffers.RefreshPages();
        var frames = new CapturedFrame?[8];
        Parallel.For(0, frames.Length, i => frames[i] = buffers.Take(320, 200, hdr: true));
        var frame = frames.Single(f => f != null)!;
        Require(frame.Hdr?.Rgba.Length == frame.Bgra.Length, "仅一个请求能领取同尺寸的 HDR 与 BGRA 缓冲。");
        frame.Bgra[0] = 42;
        frame.Bgra[3] = 255;
        frame.Hdr!.Rgba[0] = 77;
        var source = BgraImage.ToPickerSource(frame);
        var pixel = new byte[4];
        source.CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), pixel, 4, 0);
        Require(source.IsFrozen && source.Format == System.Windows.Media.PixelFormats.Pbgra32
            && pixel.SequenceEqual(new byte[] { 42, 0, 0, 255 })
            && BgraImage.ToPickerSource(sdr!).Format == System.Windows.Media.PixelFormats.Bgra32,
            "只有不透明 HDR 桌面走预乘格式，原色与 GDI 像素格式保持不变。");
        buffers.Prepare(320, 200, hdr: true);
        buffers.RefreshPages();
        var next = buffers.Take(320, 200, hdr: true)!;
        Require(frame.Bgra[0] == 42 && frame.Hdr.Rgba[0] == 77 && next.Bgra[0] == 0 && next.Hdr?.Rgba[0] == 0,
            "准备下一次选区不得改写已交付的像素。");
        buffers.Prepare(7680, 4320, hdr: true);
        Require(buffers.Take(7680, 4320, hdr: true) == null, "超大桌面必须按需分配。");
    }

    static void CheckOpaqueScRgbReadback(int width, int height, float[] whiteScales)
    {
        int rowLength = width * 4;
        int sourceRowLength = rowLength + 12;
        var source = new short[sourceRowLength * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int pixel = y * width + x;
                int index = y * sourceRowLength + x * 4;
                source[index] = unchecked((short)pixel);
                source[index + 1] = unchecked((short)(pixel * 521 + 97));
                source[index + 2] = unchecked((short)(pixel * 1213 + 57));
                source[index + 3] = unchecked((short)(pixel * 29));
            }
        }

        var handle = GCHandle.Alloc(source, GCHandleType.Pinned);
        try
        {
            var expectedHdr = new short[rowLength];
            var expectedBgra = new byte[rowLength];
            var buffers = new PickerBuffers();
            buffers.Prepare(width, height, hdr: true);
            foreach (float white in whiteScales)
            {
                var frame = DesktopSnapshot.ReadScRgb(handle.AddrOfPinnedObject(), sourceRowLength * sizeof(short),
                    width, height, white, preserveAlpha: false, buffers);
                Require(buffers.Take(width, height, hdr: true) == null, "取帧后不能再次领取同一缓冲。");
                var hdr = frame.Hdr ?? throw new InvalidOperationException("Missing scRGB readback.");
                for (int y = 0; y < height; y++)
                {
                    source.AsSpan(y * sourceRowLength, rowLength).CopyTo(expectedHdr);
                    DesktopSnapshot.ConvertRow(expectedHdr, expectedBgra, 1f / white);
                    DesktopSnapshot.NormalizeHdr(expectedHdr, preserveAlpha: false);
                    Require(frame.Bgra.AsSpan(y * rowLength, rowLength).SequenceEqual(expectedBgra),
                        $"不透明读回的 BGRA 应保持相同的高光映射和通道顺序。white={white} row={y}");
                    Require(hdr.Rgba.AsSpan(y * rowLength, rowLength).SequenceEqual(expectedHdr),
                        $"不透明读回的 HDR 应保留原颜色位模式并统一 alpha。white={white} row={y}");
                }
            }
        }
        finally { handle.Free(); }
    }

    static short HalfBits(float value) => BitConverter.HalfToInt16Bits((Half)value);
}
