using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoCapture.Capture;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

/// <summary>对照透明画布上的原始覆盖率，检查 SDR 换底与 HDR 边缘。</summary>
static partial class Program
{
    private static void CheckControlMatte()
    {
        Check("rounded-dark", 46, 30, 7, Color.FromRgb(186, 223, 246), (_, _) => Color.FromRgb(32, 40, 48));
        Check("capsule-light", 54, 24, 12, Color.FromRgb(27, 68, 97), (_, _) => Color.FromRgb(241, 228, 213));
        Check("circle-gradient", 32, 32, 16, Color.FromRgb(220, 186, 135),
            (x, y) => Color.FromRgb((byte)(35 + x + y), (byte)(44 + y * 2), (byte)(66 + x * 2)));

        static void Check(string name, int width, int height, int radius, Color fill, Func<int, int, Color> backdrop)
        {
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
                drawing.DrawRoundedRectangle(new SolidColorBrush(fill), null, new Rect(0, 0, width, height), radius, radius);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var truth = BgraImage.FromSource(bitmap)!;
            short[] hdr = new short[truth.Bgra.Length];
            var source = new CapturedFrame { W = width, H = height, Bgra = new byte[truth.Bgra.Length], Hdr = new HdrImage(hdr) };
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int offset = (y * width + x) * 4;
                    int alpha = truth.Bgra[offset + 3];
                    var background = backdrop(x, y);
                    source.Bgra[offset] = Blend(fill.B, background.B, alpha);
                    source.Bgra[offset + 1] = Blend(fill.G, background.G, alpha);
                    source.Bgra[offset + 2] = Blend(fill.R, background.R, alpha);
                    source.Bgra[offset + 3] = 255;
                    hdr[offset] = HalfBits(4 * alpha / 255f);
                    hdr[offset + 3] = HalfBits(1);
                }

            Save("ground-truth", truth);
            Save("captured", source);
            var result = ControlBorderCrop.TryCrop(source)
                ?? throw new InvalidOperationException($"{name}: the flush control was not detected.");
            Save("restored", result.Frame);
            Require(result.Transparent && result.Bounds is { X: 0, Y: 0 }
                && result.Frame.W == width && result.Frame.H == height
                && result.Bounds.W == width && result.Bounds.H == height,
                $"{name}: the flush control should retain its dimensions and acquire transparency. Got {result.Bounds}.");

            byte[] newBackdrop = [168, 106, 196];
            byte[] foreground = [fill.B, fill.G, fill.R];
            var maskedHdr = result.Frame.Hdr?.Rgba ?? throw new InvalidOperationException("HDR surface lost.");
            int edgePixels = 0, clearPixels = 0, solidPixels = 0, maximumError = 0, totalError = 0;
            for (int offset = 0; offset < truth.Bgra.Length; offset += 4)
            {
                int alpha = truth.Bgra[offset + 3];
                var actual = result.Frame.Bgra.AsSpan(offset, 4);
                int x = offset / 4 % width, y = offset / 4 / width;
                Require(maskedHdr[offset + 3] == HalfBits(actual[3] / 255f)
                    && maskedHdr[offset] == (actual[3] == 0 ? HalfBits(0) : HalfBits(4))
                    && hdr[offset] == HalfBits(4 * alpha / 255f),
                    $"{name}: HDR coverage or original highlight was lost at ({x}, {y}).");
                if (alpha == 0)
                {
                    clearPixels++;
                    Require((actual[0] | actual[1] | actual[2] | actual[3]) == 0,
                        $"{name}: exterior pixel ({x}, {y}) still contains background.");
                }
                else if (alpha == 255)
                {
                    solidPixels++;
                    Require(actual.SequenceEqual(truth.Bgra.AsSpan(offset, 4)),
                        $"{name}: opaque control pixel ({x}, {y}) was changed.");
                }
                else
                {
                    edgePixels++;
                    for (int channel = 0; channel < 3; channel++)
                    {
                        int expected = Blend(foreground[channel], newBackdrop[channel], alpha);
                        int composite = Blend(actual[channel], newBackdrop[channel], actual[3]);
                        int error = Math.Abs(composite - expected);
                        maximumError = Math.Max(maximumError, error);
                        totalError += error;
                    }
                }
            }

            Require(edgePixels >= 12 && clearPixels > 0 && solidPixels > 0,
                $"{name}: the fixture must cover clear, antialiased, and opaque pixels.");
            double meanError = totalError / (3.0 * edgePixels);
            Require(maximumError <= 16 && meanError <= 3,
                $"{name}: the antialiased edge retained background color on recomposition. Peak {maximumError}, mean {meanError:F2}.");

            void Save(string stage, CapturedFrame frame) =>
                BgraImage.SavePng(frame, Path.Combine(_output, $"control-matte-{name}-{stage}.png"));
        }

        static byte Blend(int foreground, int background, int alpha) =>
            (byte)((foreground * alpha + background * (255 - alpha) + 127) / 255);
    }
}
