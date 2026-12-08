using NekoCapture.Capture;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestPickerHdrSnapshot()
    {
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
    }

    static short HalfBits(float value) => BitConverter.HalfToInt16Bits((Half)value);
}
