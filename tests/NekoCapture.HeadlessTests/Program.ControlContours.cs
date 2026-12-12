using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

/// <summary>将离屏绘制的控件叠在背景上，核对裁后范围、外侧残留、边缘和内部像素。</summary>
static partial class Program
{
    private static void CheckControlContours()
    {
        Require(ElementSnap.PixelBounds(new Rect(-120.75, 50.5, 50.25, 20.25))?.Equals(new RectI(-121, 50, 51, 21)) == true
            && ElementSnap.PixelBounds(new Rect(16.75, -48.25, 10.5, 12.25))?.Equals(new RectI(16, -49, 12, 13)) == true
            && ElementSnap.PixelBounds(new Rect(4, 0, 40, 24))?.Equals(new RectI(4, 0, 40, 24)) == true
            && ElementSnap.PixelBounds(Rect.Empty) == null && ElementSnap.PixelBounds(new Rect(double.NaN, 5, 20, 20)) == null,
            "Live and cached UIA bounds must enclose both fractional edges on either side of the desktop origin.");
        var failures = new List<string>();
        var button = new RectI(0, 0, 100, 34);
        var inset = new RectI(4, 3, 100, 34);
        var blue = new SolidColorBrush(Color.FromRgb(48, 102, 208));
        var dim = new SolidColorBrush(Color.FromRgb(60, 115, 222));
        Check("small", button, 4, blue);
        Check("single-pixel", inset, 1, blue);
        Check("micro", inset, 2, blue);
        Check("rounded3", button, 3, blue);
        Check("rounded5", button, 5, blue);
        Check("rounded10", button, 10, blue);
        Check("rounded12", button, 12, blue);
        Check("rounded16", button, 16, blue);
        Check("odd", new RectI(0, 0, 105, 31), 15, blue);
        Check("textured", button, 11, blue, texture: true);
        Check("striped", new RectI(0, 0, 104, 36), 16, blue, split: true);
        Check("tiny", new RectI(0, 0, 16, 16), 4, blue);
        Check("compact", new RectI(0, 0, 28, 18), 6, blue);
        Check("thin", button, 6, blue, Brushes.MidnightBlue);
        Check("wide", inset, 12, blue, Brushes.MidnightBlue, thickness: 2);
        Check("dimmed", button, 7, new SolidColorBrush(Color.FromRgb(220, 220, 220)));
        Check("subtle", button, 9, blue, dim);
        Check("inset", inset, 9, blue);
        Check("soft-shadow", inset, 9, blue, shadow: true);
        Check("gradient-background", inset, 12, blue, gradient: true);
        Check("gradient-fill", button, 8, new LinearGradientBrush(Colors.MidnightBlue, Colors.DodgerBlue, 90));
        Check("soft-outline", inset, 6, Brushes.WhiteSmoke, Brushes.SlateGray, shadow: true);
        Check("pill", new RectI(5, 3, 100, 28), 14, blue);
        Check("large", new RectI(0, 0, 320, 168), 80, blue);
        Check("square", inset, 0, blue, gradient: true);
        Check("fractional", button, 8, blue, fractional: true);
        Check("fractional-inset", inset, 10, blue, fractional: true);
        CheckControlFallbacks();
        CheckButtonCutouts();
        Require(failures.Count == 0, string.Join(Environment.NewLine, failures));

        void Check(string name, RectI bounds, int radius, Brush fill, Brush? stroke = null,
            bool shadow = false, bool gradient = false, bool texture = false, bool split = false, bool fractional = false,
            int thickness = 1)
        {
            int width = bounds.Right + (bounds.X > 0 ? 7 : 0), height = bounds.Bottom + (bounds.Y > 0 ? 4 : 0);
            var visual = new DrawingVisual();
            using (var draw = visual.RenderOpen())
            {
                double half = stroke == null ? 0 : thickness / 2.0;
                var rect = fractional ? new Rect(bounds.X + 0.25, bounds.Y + 0.5, bounds.W - 0.875, bounds.H - 0.75)
                    : new Rect(bounds.X + half, bounds.Y + half, bounds.W - 2 * half, bounds.H - 2 * half);
                draw.DrawRoundedRectangle(fill, stroke == null ? null : new Pen(stroke, thickness), rect, radius - half, radius - half);
                draw.DrawRectangle(Brushes.Gold, null, new Rect(bounds.X + bounds.W / 2 - 3, bounds.Y + bounds.H / 2 - 1, 6, 2));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var truth = BgraImage.FromSource(bitmap)!;
            var source = Frame(width, height, 0);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    int a = truth.Bgra[i + 3];
                    int bg = gradient ? 48 + x + y : 236;
                    if (texture) bg = (x / 4 + y / 4) % 2 == 0 ? 40 : 220;
                    if (split && y is >= 4 and < 30) bg = 32;
                    if (shadow)
                    {
                        double dx = x + 0.5 - Math.Clamp(x + 0.5, bounds.X + radius, bounds.Right - radius);
                        double dy = y + 0.5 - Math.Clamp(y + 0.5, bounds.Y + radius, bounds.Bottom - radius);
                        bg -= (int)Math.Round(25 * Math.Exp(-Math.Max(0, Math.Sqrt(dx * dx + dy * dy) - radius) / 3));
                    }
                    for (int c = 0; c < 3; c++)
                        source.Bgra[i + c] = (byte)((truth.Bgra[i + c] * a + bg * (255 - a) + 127) / 255);
                }

            BgraImage.SavePng(truth, Path.Combine(_output, $"control-{name}-truth.png"));
            BgraImage.SavePng(source, Path.Combine(_output, $"control-{name}-source.png"));
            var result = ControlBorderCrop.TryCrop(source);
            if (result == null || result.Value.Transparent != (radius > 0) || !result.Value.Bounds.Equals(bounds))
            {
                failures.Add($"{name} expected {bounds}, got {result?.Bounds}, alpha={result?.Transparent}.");
                return;
            }
            var frame = result.Value.Frame;
            if (radius is 1 or 2)
            {
                var tight = BgraImage.Crop(source, bounds.X, bounds.Y, bounds.W, bounds.H)!;
                var sampled = ControlBorderCrop.TryCrop(tight, source, bounds.X, bounds.Y);
                Require(sampled is { Transparent: true } cut && cut.Frame.Bgra.AsSpan().SequenceEqual(frame.Bgra),
                    "Reading one adjacent pixel from the frozen frame must match the same visible margin within the selection.");
                var standalone = ControlBorderCrop.TryCrop(tight);
                var atEdge = ControlBorderCrop.TryCrop(tight, tight, 0, 0);
                Require(standalone == null ? atEdge == null : atEdge is { } clipped
                    && clipped.Frame.Bgra.AsSpan().SequenceEqual(standalone.Value.Frame.Bgra),
                    "A control touching the monitor edge must use only the pixels within the selection.");
            }
            BgraImage.SavePng(frame, Path.Combine(_output, $"control-{name}-cut.png"));
            int leaks = 0, interior = 0, darkError = 0, lightError = 0, count = 0, peak = 0;
            for (int y = 0; y < bounds.H; y++)
                for (int x = 0; x < bounds.W; x++)
                {
                    var expected = Pixel(truth, bounds.X + x, bounds.Y + y);
                    var actual = Pixel(frame, x, y);
                    if (expected[3] == 0)
                    {
                        if ((actual[0] | actual[1] | actual[2] | actual[3]) != 0) leaks++;
                    }
                    else if (expected[3] == 255)
                    {
                        if (!actual.SequenceEqual(expected)) interior++;
                    }
                    else for (int c = 0; c < 3; c++)
                    {
                        int dark = DifferenceOver(16, expected[c], expected[3], actual[c], actual[3]);
                        int light = DifferenceOver(248, expected[c], expected[3], actual[c], actual[3]);
                        peak = Math.Max(peak, Math.Max(dark, light));
                        darkError += dark;
                        lightError += light;
                        count++;
                    }
                }
            double mean = (darkError + lightError) / (2.0 * Math.Max(1, count));
            double worst = Math.Max(darkError, lightError) / (double)Math.Max(1, count);
            var report = $"{name} exterior={leaks} opaque={interior} mean={mean:F2} worst mean={worst:F2} peak={peak}";
            Console.WriteLine("Control " + report);
            if (leaks > 0 || interior > 0 || mean > 4 || worst > 6 || peak > 16) failures.Add(report);
        }

        static int DifferenceOver(int background, int expected, int expectedAlpha, int actual, int actualAlpha) =>
            (Math.Abs((expected - background) * expectedAlpha - (actual - background) * actualAlpha) + 127) / 255;
    }

    private static void CheckControlFallbacks()
    {
        var frame = Frame(110, 44, 0);
        for (int y = 0; y < frame.H; y++)
            for (int x = 0; x < frame.W; x++)
            {
                int distance = Math.Min(x, frame.W - 1 - x) + Math.Min(y, frame.H - 1 - y);
                frame.Bgra.AsSpan((y * frame.W + x) * 4, 3).Fill(distance < 10 ? (byte)235 : (byte)32);
            }
        Require(ControlBorderCrop.TryCrop(frame) == null, "A high-contrast diagonal cut must not become a rounded corner.");
        for (int y = 0; y < frame.H; y++)
            for (int x = 0; x < frame.W; x++)
            {
                bool panel = x >= 4 && x < 104 && y >= 5 && y < 39;
                if (x == 4 && y == 11) panel = false;
                frame.Bgra.AsSpan((y * frame.W + x) * 4, 3).Fill(panel ? (byte)235 : (byte)32);
            }
        Require(ControlBorderCrop.TryCrop(frame) == null, "An interrupted outer edge must keep the selection intact.");
    }

    private static void CheckButtonCutouts()
    {
        const int width = 148, height = 52, scale = 2;
        var preview = new DrawingVisual();
        using (var draw = preview.RenderOpen())
        {
            for (int row = 0; row < 2; row++)
            {
                var panel = new Grid { Background = row == 0 ? Brushes.MistyRose : Brushes.MidnightBlue };
                var button = Fluent.Ui(new Button
                {
                    Content = Loc.T(row == 0 ? K.Common.Copy : K.Common.SaveAs),
                    Margin = new Thickness(8, 6, 8, 6),
                    Foreground = row == 0 ? Brushes.White : Brushes.Black,
                    Background = row == 0 ? Brushes.RoyalBlue : Brushes.WhiteSmoke,
                    BorderThickness = new Thickness(row),
                    BorderBrush = Brushes.SlateGray,
                    FontSize = 16,
                }, animateHover: false);
                panel.Children.Add(button);
                panel.Measure(new Size(width, height));
                panel.Arrange(new Rect(0, 0, width, height));
                panel.UpdateLayout();
                var image = new RenderTargetBitmap(width * scale, height * scale, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                image.Render(panel);
                var source = BgraImage.FromSource(image)!;
                // WPF 字形抗锯齿可能使合成像素的 alpha 为 254，桌面输入按不透明帧对照。
                for (int i = 3; i < source.Bgra.Length; i += 4) source.Bgra[i] = 255;
                BgraImage.SavePng(source, Path.Combine(_output, $"control-button-{row}-input.png"));
                var result = ControlBorderCrop.TryCrop(source) ?? throw new InvalidOperationException($"Button {row} was not detected.");
                BgraImage.SavePng(result.Frame, Path.Combine(_output, $"control-button-{row}-output.png"));
                var bounds = new RectI(8 * scale, 6 * scale, (width - 16) * scale, (height - 12) * scale);
                Require(result.Bounds.Equals(bounds) && result.Transparent && Pixel(result.Frame, 0, 0)[3] == 0,
                    $"Button {row} must retain its complete shape and transparent corners. Got {result.Bounds}.");
                for (int y = 0; y < bounds.H; y++)
                    Require(PixelSpan(source, bounds.X + 12 * scale, bounds.Y + y).SequenceEqual(PixelSpan(result.Frame, 12 * scale, y)),
                        $"Button {row} text or straight border changed on row {y}.");

                int top = row * height;
                draw.DrawImage(image, new Rect(0, top, width, height));
                for (int y = 0; y < height; y += 4)
                    for (int x = 0; x < width; x += 4)
                        draw.DrawRectangle((x + y) % 8 == 0 ? Brushes.White : Brushes.Gainsboro, null, new Rect(width + x, top + y, 4, 4));
                draw.DrawRectangle(row == 0 ? Brushes.Black : Brushes.White, null, new Rect(width * 2, top, width, height));
                var cut = BgraImage.ToSource(result.Frame);
                for (int column = 1; column <= 2; column++)
                    draw.DrawImage(cut, new Rect(column * width + 8, top + 6, width - 16, height - 12));
            }
        }
        var sheet = new RenderTargetBitmap(width * scale * 3, height * scale * 2, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        sheet.Render(preview);
        BgraImage.SavePng(BgraImage.FromSource(sheet)!, Path.Combine(_output, "control-buttons.png"));

        static ReadOnlySpan<byte> PixelSpan(CapturedFrame frame, int x, int y) =>
            frame.Bgra.AsSpan((y * frame.W + x) * 4, (width - 40) * scale * 4);
    }
}
