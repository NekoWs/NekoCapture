using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoCapture.Capture;
using NekoCapture.Encoding;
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
        var rgba = new short[rounded.Bgra.Length];
        for (int i = 0; i < rgba.Length; i += 4) rgba[i] = HalfBits(4);
        rounded = new CapturedFrame { Bgra = rounded.Bgra, W = rounded.W, H = rounded.H, Hdr = new HdrImage(rgba) };
        rounded.Bgra[3] = 255;
        var masked = ControlBorderCrop.TryCrop(rounded) ?? throw new InvalidOperationException("Rounded border was not detected.");
        Require(masked.Bounds.Equals(flush) && masked.Transparent, "A flush rounded border should retain its overall dimensions.");
        foreach (int y in new[] { 0, flush.H - 1 })
            foreach (int x in new[] { 0, flush.W - 1 })
                Require(Pixel(masked.Frame, x, y).SequenceEqual(new byte[4]), "All outside corners must be transparent.");
        Require(Pixel(masked.Frame, flush.W / 2, 0)[3] == 255 && Pixel(masked.Frame, flush.W / 2, flush.H / 2)[3] == 255,
            "The visible border and interior must be opaque.");
        var maskedHdr = masked.Frame.Hdr?.Rgba ?? throw new InvalidOperationException("HDR corner mask is missing.");
        int center = (flush.H / 2 * flush.W + flush.W / 2) * 4;
        Require(maskedHdr.AsSpan(0, 4).SequenceEqual(new short[4])
            && maskedHdr[center] == HalfBits(4) && maskedHdr[center + 3] == HalfBits(1)
            && rgba[0] == HalfBits(4), "The HDR mask must keep transparent corners and opaque highlights without modifying its source.");
        Require(Enumerable.Range(0, 12).Any(y => Enumerable.Range(0, 12)
            .Any(x => Pixel(masked.Frame, x, y)[3] is > 0 and < 255)), "A detected high-contrast corner should have an antialiased edge.");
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

        CheckLowContrastRadius();
        CheckInsetLowContrastRadius();
        CheckChamferIsNotRounded();
    }

    static void CheckInsetLowContrastRadius()
    {
        const int width = 1105, height = 147;
        var source = Render(32);
        var result = ControlBorderCrop.TryCrop(source)
            ?? throw new InvalidOperationException("A low-contrast rounded frame with an exterior side strip was not detected.");
        Require(result.Transparent && result.Bounds.Equals(new RectI(1, 0, width - 1, height)),
            $"Only the extra left background column should be removed. Got {result.Bounds}.");
        foreach (int y in new[] { 0, height - 1 })
            foreach (int x in new[] { 0, result.Frame.W - 1 })
                Require(Pixel(result.Frame, x, y).SequenceEqual(new byte[4]), "All four exterior corners must be transparent.");
        Require(Enumerable.Range(16, 20).Any(x => Pixel(result.Frame, x, 0)[3] is > 0 and < 255),
            "The thin stroke should retain its antialiased transition.");
        Require(Pixel(result.Frame, 0, height / 2).SequenceEqual(Pixel(source, 1, height / 2))
            && Pixel(result.Frame, 95, 45).SequenceEqual(Pixel(source, 96, 45)),
            "Keep the visible straight stroke and preserve interior pixels after translating the crop.");

        Require(ControlBorderCrop.TryCrop(Render(0)) == null, "An exterior strip without matching round corners is insufficient to crop.");

        static CapturedFrame Render(int radius)
        {
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.DrawRectangle(Gray(24), null, new Rect(0, 0, width, height));
                drawing.DrawRoundedRectangle(Gray(52), new Pen(Gray(61), 1),
                    new Rect(1.5, 0.5, width - 2, height - 1), radius, radius);
                drawing.DrawRectangle(Brushes.Goldenrod, null, new Rect(84, 40, 40, 12));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            return BgraImage.FromSource(bitmap)!;
        }

        static SolidColorBrush Gray(byte tone) => new(Color.FromRgb(tone, tone, tone));
    }

    static void CheckLowContrastRadius()
    {
        const int width = 382, height = 145;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Gray(24), null, new Rect(0, 0, width, height));
            drawing.DrawRectangle(Gray(50), null, new Rect(0, 62, width, height - 62));
            var border = new LinearGradientBrush(Color.FromRgb(49, 49, 49), Color.FromRgb(75, 75, 75), 90);
            var body = new LinearGradientBrush(Color.FromRgb(42, 42, 42), Color.FromRgb(45, 45, 45), 90);
            drawing.DrawRoundedRectangle(body, new Pen(border, 1), new Rect(0.5, 0.5, width, height + 0.5), 26, 26);
            drawing.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(36, 95, 200, 24));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var source = BgraImage.FromSource(bitmap)!;
        var result = ControlBorderCrop.TryCrop(source)
            ?? throw new InvalidOperationException("A dim gradient border on a split background was not detected.");
        Require(result.Transparent && result.Bounds.Equals(new RectI(0, 0, width, height)),
            "A flush, low-contrast rounded popup should keep its full dimensions.");
        for (int x = 0; x < 12; x++)
        {
            Require(Pixel(result.Frame, x, height - 1).SequenceEqual(new byte[4])
                && Pixel(result.Frame, width - 1 - x, height - 1).SequenceEqual(new byte[4]),
                "The input panel background must be fully cleared below both bottom corners.");
        }
        Require(Pixel(result.Frame, 0, 0)[3] == 0 && Pixel(result.Frame, width - 1, 0)[3] == 0
            && Pixel(result.Frame, width / 2, height - 1).SequenceEqual(Pixel(source, width / 2, height - 1))
            && Pixel(result.Frame, 80, 100).SequenceEqual(Pixel(source, 80, 100)),
            "Mask only the exterior and keep even the faint bottom border and interior content.");
        using var png = new MemoryStream(ClipboardImage.Encode(result.Frame, includePng: true).Png!);
        var decoder = new PngBitmapDecoder(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var restored = BgraImage.FromSource(decoder.Frames[0])!;
        Require(restored.Bgra.AsSpan().SequenceEqual(result.Frame.Bgra)
            && Enumerable.Range(0, width).Any(x => Pixel(restored, x, height - 1)[3] is > 0 and < 255),
            "The clipboard PNG should preserve both fully transparent pixels and the antialiased edge.");
        CheckSmoothAlpha(restored);
        CheckGradientBorderTone(restored);
        CheckJunctionComposite(source, restored);

        static SolidColorBrush Gray(byte tone) => new(Color.FromRgb(tone, tone, tone));
    }

    static void CheckJunctionComposite(CapturedFrame source, CapturedFrame result)
    {
        foreach (bool bottom in new[] { false, true })
            foreach (bool vertical in new[] { false, true })
            {
                int backdrop = bottom ? 50 : 24;
                double error = 0;
                int count = 0;
                foreach (bool right in new[] { false, true })
                    for (int along = 14; along < 32; along++)
                    {
                        int x = vertical ? 0 : along, y = vertical ? along : 0;
                        if (right) x = result.W - 1 - x;
                        if (bottom) y = result.H - 1 - y;
                        var pixel = Pixel(result, x, y);
                        if (pixel[3] is 0 or 255) continue;
                        double composite = backdrop + (pixel[0] - backdrop) * pixel[3] / 255.0;
                        error += Math.Abs(composite - Pixel(source, x, y)[0]);
                        count++;
                    }
                Require(count >= 3 && error / count <= 2,
                    $"The {(bottom ? "bottom" : "top")} {(vertical ? "side" : "horizontal")} junction should recompose like the source. Samples {count}, mean error {error / count:F2}.");
            }
    }

    static void CheckGradientBorderTone(CapturedFrame frame)
    {
        int topStroke = Pixel(frame, 0, 31)[0], bottomStroke = Pixel(frame, 0, frame.H - 32)[0];
        Require(bottomStroke - topStroke >= 10, "The fixture must retain the darker top and lighter bottom stroke.");
        foreach (bool bottom in new[] { false, true })
        {
            int expected = bottom ? bottomStroke : topStroke;
            var tones = new List<int>();
            for (int row = 0; row < 19; row++)
                for (int column = 0; column < 27; column++)
                {
                    var pixel = Pixel(frame, column, bottom ? frame.H - 1 - row : row);
                    if (pixel[3] is > 36 and < 188) tones.Add(pixel[0]);
                }
            Require(tones.Count >= 6, "The fixture must exercise the colored, partially transparent stroke.");
            double error = tones.Average(tone => Math.Abs(tone - expected));
            Require(error <= 4, $"Corner stroke should follow the adjacent straight-edge color. Expected {expected}, got average error {error:F2}.");
        }
    }

    static void CheckSmoothAlpha(CapturedFrame frame)
    {
        var levels = new HashSet<byte>();
        foreach (var (ox, oy, dx, dy) in new[] { (0, 0, 1, 1), (frame.W - 1, 0, -1, 1),
            (0, frame.H - 1, 1, -1), (frame.W - 1, frame.H - 1, -1, -1) })
            for (int row = 0; row < 28; row++)
                for (int column = 0; column < 28; column++)
                {
                    int x = ox + column * dx, y = oy + row * dy;
                    var edge = Pixel(frame, x, y);
                    Require(edge[3] <= Pixel(frame, x + dx, y)[3] && edge[3] <= Pixel(frame, x, y + dy)[3],
                        "Alpha should increase towards the interior without isolated spikes.");
                    if (edge[3] is 0 or 255) continue;
                    levels.Add(edge[3]);
                    Require(edge[0] <= 76 && edge[1] <= 76 && edge[2] <= 76,
                        "Backdrop removal must not produce a rim brighter than the original foreground.");
                }
        Require(levels.Count > 16, "Corner coverage should use more than sixteen partial alpha levels.");
    }

    static void CheckChamferIsNotRounded()
    {
        var frame = Frame(180, 100, 0);
        for (int y = 0; y < frame.H; y++)
            for (int x = 0; x < frame.W; x++)
            {
                int fromCorner = Math.Min(x, frame.W - 1 - x) + Math.Min(y, frame.H - 1 - y);
                byte tone = fromCorner < 22 ? (byte)50 : fromCorner == 22 ? (byte)61 : (byte)43;
                frame.Bgra.AsSpan((y * frame.W + x) * 4, 3).Fill(tone);
            }
        Require(ControlBorderCrop.TryCrop(frame) == null, "Straight chamfers must not be mistaken for rounded corners.");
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
