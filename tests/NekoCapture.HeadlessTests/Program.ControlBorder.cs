using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoCapture.Capture;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

/// <summary>用合成组件像素验证边框裁切与透明输出。</summary>
static partial class Program
{
    static void TestControlBorderCrop()
    {
        var rect = new RectI(5, 7, 100, 61);
        var bordered = DrawControl(116, 80, rect, 0);
        var cut = ControlBorderCrop.TryCrop(bordered) ?? throw new InvalidOperationException("Rectangular border was not detected.");
        Require(cut.Bounds.Equals(rect) && cut.Frame.W == rect.W && cut.Frame.H == rect.H && !cut.Transparent,
            $"Expected exact rectangular bounds, got {cut.Bounds}.");
        Require(cut.Frame.Bgra.AsSpan(0, 4).SequenceEqual(Pixel(bordered, rect.X, rect.Y)),
            "The border itself must be preserved.");
        Require(cut.Frame.Bgra.AsSpan((cut.Frame.W + 1) * 4, 4).SequenceEqual(Pixel(bordered, rect.X + 1, rect.Y + 1)),
            "Keep the complete stroke thickness.");

        var flush = new RectI(0, 0, 116, 80);
        var rounded = DrawControl(flush.W, flush.H, flush, 12);
        rounded.Bgra[3] = 255;
        var masked = ControlBorderCrop.TryCrop(rounded) ?? throw new InvalidOperationException("Rounded border was not detected.");
        Require(masked.Bounds.Equals(flush) && masked.Transparent, "A flush rounded border should retain its overall dimensions.");
        foreach (int y in new[] { 0, flush.H - 1 })
            foreach (int x in new[] { 0, flush.W - 1 })
                Require(Pixel(masked.Frame, x, y).SequenceEqual(new byte[4]), "All outside corners must be transparent.");
        Require(Pixel(masked.Frame, flush.W / 2, 0)[3] == 255 && Pixel(masked.Frame, flush.W / 2, flush.H / 2)[3] == 255,
            "The visible border and interior must be opaque.");
        Require(Pixel(rounded, 0, 0)[3] == 255, "Clipping a snapshot must not alter its source pixels.");

        using var png = new MemoryStream(BgraImage.PngBytes(masked.Frame));
        var decoder = new PngBitmapDecoder(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var restored = BgraImage.FromSource(decoder.Frames[0]);
        Require(restored != null && Pixel(restored, 0, 0)[3] == 0, "PNG output must preserve the transparent corners.");

        var outline = new DrawingVisual();
        using (var drawing = outline.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.SlateGray, null, new Rect(0, 0, 118, 82));
            drawing.DrawRoundedRectangle(Brushes.WhiteSmoke, new Pen(Brushes.MidnightBlue, 2.5),
                new Rect(7.5, 9.5, 100, 62), 11, 11);
        }
        var rendered = new RenderTargetBitmap(118, 82, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(outline);
        var antialiased = ControlBorderCrop.TryCrop(BgraImage.FromSource(rendered)!)
            ?? throw new InvalidOperationException("Antialiased WPF border was not detected.");
        Require(antialiased.Transparent && antialiased.Bounds is { X: >= 6 and <= 8, Y: >= 8 and <= 10,
                W: >= 100 and <= 104, H: >= 62 and <= 66 },
            $"Antialiased WPF border was not cropped to the expected shape: {antialiased.Bounds}.");
        Require(Pixel(antialiased.Frame, 0, 0)[3] == 0 && Pixel(antialiased.Frame, antialiased.Frame.W - 1, 0)[3] == 0
            && Pixel(antialiased.Frame, 0, antialiased.Frame.H - 1)[3] == 0
            && Pixel(antialiased.Frame, antialiased.Frame.W - 1, antialiased.Frame.H - 1)[3] == 0,
            "All antialiased corners must remove the outside background.");

        Require(ControlBorderCrop.TryCrop(DrawControl(116, 80, rect, 0, omitBottom: true)) == null,
            "An open stroke must keep the original selection.");
        Require(ControlBorderCrop.TryCrop(Frame(116, 80, 0)) == null,
            "A flat control without a detectable frame must remain unchanged.");
    }

    static ReadOnlySpan<byte> Pixel(CapturedFrame frame, int x, int y) => frame.Bgra.AsSpan((y * frame.W + x) * 4, 4);

    static CapturedFrame DrawControl(int width, int height, RectI bounds, int radius, bool omitBottom = false)
    {
        var frame = Frame(width, height, 0);
        var inside = new RectI(bounds.X + 2, bounds.Y + 2, bounds.W - 4, bounds.H - 4);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                bool body = InRoundedBox(bounds, radius, x, y);
                bool edge = body && !InRoundedBox(inside, Math.Max(0, radius - 2), x, y)
                    && !(omitBottom && y >= bounds.Bottom - 2);
                int at = (y * width + x) * 4;
                frame.Bgra[at] = edge ? (byte)224 : body ? (byte)22 : (byte)(80 + x % 7);
                frame.Bgra[at + 1] = edge ? (byte)132 : body ? (byte)25 : (byte)(50 + y % 7);
                frame.Bgra[at + 2] = edge ? (byte)42 : body ? (byte)31 : (byte)68;
                frame.Bgra[at + 3] = radius > 0 ? (byte)0 : (byte)255;
            }
        return frame;
    }

    static bool InRoundedBox(RectI bounds, int radius, int x, int y)
    {
        if (!bounds.Contains(x, y)) return false;
        var dx = x + 0.5 - Math.Clamp(x + 0.5, bounds.X + radius, bounds.Right - radius);
        var dy = y + 0.5 - Math.Clamp(y + 0.5, bounds.Y + radius, bounds.Bottom - radius);
        return dx * dx + dy * dy <= radius * radius;
    }
}
