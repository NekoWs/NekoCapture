using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Drawing;
using NekoCapture.Encoding;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestMosaicPrivacy()
    {
        const int w = 48, h = 32;
        var mark = new Annotation { Kind = AnnKind.Mosaic, HideMosaicSource = true, Points = { (.91f, .83f), (.13f, .15f) } };
        var bounds = MosaicMask.From(mark, w, h).Bounds;
        Require(bounds == System.Drawing.Rectangle.FromLTRB(6, 4, 44, 27), "Reverse drag must cover the outer edges.");
        var original = new CapturedFrame
        {
            W = w, H = h, Bgra = new byte[w * h * 4], Hdr = new HdrImage(new short[w * h * 4]), TimeMs = 20,
        };
        var other = new CapturedFrame { W = w, H = h, Bgra = new byte[w * h * 4], TimeMs = 80 };
        Array.Fill(other.Bgra, (byte)255);
        var a = Bake.ApplyFrame(original, [mark]);
        var b = Bake.ApplyFrame(other, [mark]);
        Require(a.Hdr == null && a.TimeMs == 20 && b.TimeMs == 80 && original.Bgra.All(value => value == 0),
            "A redacted frame must omit unedited HDR and keep the original for undo.");
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = (y * w + x) * 4;
            if (bounds.Contains(x, y))
                Require(a.Bgra[i + 3] == 255 && a.Bgra.AsSpan(i, 4).SequenceEqual(b.Bgra.AsSpan(i, 4)),
                    $"Source color or alpha leaked at {x},{y}.");
            else
                Require(a.Bgra.AsSpan(i, 4).SequenceEqual(original.Bgra.AsSpan(i, 4)) &&
                    b.Bgra.AsSpan(i, 4).SequenceEqual(other.Bgra.AsSpan(i, 4)), "Pixels outside the mask changed.");
        }

        var next = new Annotation { Kind = AnnKind.Mosaic, HideMosaicSource = true };
        next.Points.AddRange(mark.Points);
        Require(mark.MosaicSalt != next.MosaicSalt && !Bake.ApplyFrame(original, [next]).Bgra.SequenceEqual(a.Bgra),
            "Independent strokes should have independent patterns.");
        var resized = EditorWindow.ResizeAnnotation(mark, 2, new Vector(.005, .01));
        Require(mark.WithStyle(null, 10).MosaicSalt == mark.MosaicSalt && resized?.MosaicSalt == mark.MosaicSalt,
            "A style change or resize must preserve the salt.");
        var edits = new UndoRedo<Annotation>();
        edits.Add(mark);
        Require(edits.Undo(out _) && edits.Redo(out _) && Bake.ApplyFrame(original, edits.Items).Bgra.SequenceEqual(a.Bgra),
            "Redo must restore the exact pattern.");

        var tiny = new Annotation { Kind = AnnKind.Mosaic, Points = { (-.1f, -.1f), (.001f, .001f) } };
        var edge = Bake.ApplyFrame(original, [tiny]);
        Require(edge.Bgra[3] == 255 && edge.Bgra[4..].All(value => value == 0), "A partial edge pixel was skipped.");
        var raw = new byte[24];
        BgraImage.MosaicInPlace(raw, 3, 2, -1, 1, 3, 2, 1);
        Require(raw[15] == 255 && raw[19] == 255 && raw[23] == 0 && raw[..12].All(value => value == 0),
            "One-pixel blocks must overwrite alpha and clip to the canvas.");
        CheckMosaicPreview(mark, original, a);
        CheckMosaicPreview(tiny, original, edge);
        CheckLocalMosaic();
        CheckMosaicTool();
        CheckZoomedMosaic(mark, w, h);
        CheckMosaicLayers(mark, original, a);
        CheckMosaicOutputs(mark, original, other, a);
    }

    static void CheckMosaicTool()
    {
        var region = new RectI(0, 0, 320, 200);
        var sequence = new CapturedSequence
        {
            Frames = [Frame(region.W, region.H, 0)], Region = region, MonitorBounds = region, Fps = 25,
        };
        var window = new EditorWindow(SettingsService.Shared ?? new SettingsService(), sequence);
        try
        {
            var root = (FrameworkElement)window.Content;
            var size = new Size(window.Width, window.Height);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            var buttons = VisualChildren(root).OfType<Button>().ToArray();
            void Click(string icon) => buttons.Single(button => button.Content is SvgIcon svg && svg.Icon == icon)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var check = VisualChildren(root).OfType<CheckBox>().Single(item => Equals(item.Content, Loc.T(K.Tools.MosaicPrivacy)));
            Click("pan");
            Click("mosaic");
            root.UpdateLayout();
            Require(check.Visibility == Visibility.Visible && check.IsChecked == false && check.ActualWidth > 0,
                "The mosaic tool must start in local color mode.");
            check.IsChecked = true;
            check.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Click("pan");
            Require(check.Visibility == Visibility.Collapsed, "Mask mode belongs to the mosaic tool.");
            Click("mosaic");
            Require(check.IsChecked == true, "Changing tools must not silently disable full masking in this editor.");
        }
        finally { window.Close(); }
    }

    static void CheckLocalMosaic()
    {
        const int w = 64, h = 32;
        var image = new CapturedFrame { W = w, H = h, Bgra = new byte[w * h * 4] };
        for (int i = 0; i < w * h; i++)
        {
            bool left = i % w < w / 2;
            image.Bgra[4 * i] = left ? (byte)30 : (byte)220;
            image.Bgra[4 * i + 1] = 100;
            image.Bgra[4 * i + 2] = left ? (byte)220 : (byte)30;
            image.Bgra[4 * i + 3] = 255;
        }
        var first = new Annotation { Kind = AnnKind.Mosaic, Points = { (0, 0), (1, 1) } };
        var second = new Annotation { Kind = AnnKind.Mosaic, Points = { (0, 0), (1, 1) } };
        var baked = Bake.ApplyFrame(image, [first]);
        Require(!first.HideMosaicSource && first.MosaicSalt != second.MosaicSalt, "New strokes need a fresh salt.");
        var alternate = Bake.ApplyFrame(image, [second]);
        Require(!baked.Bgra.SequenceEqual(alternate.Bgra),
            $"New strokes must vary. {MosaicMask.From(first,w,h).Bounds} {BitConverter.ToString(baked.Bgra,0,4)} {BitConverter.ToString(alternate.Bgra,0,4)}");
        Require(baked.Bgra.SequenceEqual(Bake.ApplyFrame(image, [first.WithStyle(null, null)]).Bgra),
            "One stroke must keep its pattern during export.");
        for (int i = 0; i < w * h; i++)
        {
            int x = i % w, y = i / w;
            int anchor = ((y / 4 * 4) * w + x / 4 * 4) * 4;
            Require(baked.Bgra.AsSpan(4 * i, 4).SequenceEqual(baked.Bgra.AsSpan(anchor, 4)) && baked.Bgra[4 * i + 3] == 255,
                "A block must be flat and opaque.");
            for (int c = 0; c < 3; c++)
                Require(Math.Abs(baked.Bgra[4 * i + c] - image.Bgra[4 * i + c]) <= 24,
                    "A warm or cool region lost its local color.");
        }
        CheckMosaicPreview(first, image, baked);
        var leftHalf = new Annotation { Kind = AnnKind.Mosaic, Points = { (0, 0), (.5f, 1) } };
        var moved = EditorWindow.MoveAnnotation(leftHalf, new Vector(w / 2, 0), new Rect(0, 0, w, h));
        var movedFrame = Bake.ApplyFrame(image, [moved]);
        Require(moved.MosaicSalt == leftHalf.MosaicSalt && movedFrame.Bgra[2 * w] > 190 &&
            movedFrame.Bgra[2 * w + 2] < 55 && leftHalf.Points[0] == (0, 0),
            "Dragging a warm mask onto a cool area must sample the new location and keep the salt.");
        var dark = new CapturedFrame { W = w, H = h, Bgra = new byte[w * h * 4] };
        for (int i = 3; i < dark.Bgra.Length; i += 4) dark.Bgra[i] = 255;
        var hidden = first.WithMosaicMode(true);
        using var frames = BakedFrameList.Create([image, dark, image], 0, 3, [first], null);
        Require(frames[0].Bgra.SequenceEqual(frames[2].Bgra) && !frames[0].Bgra.SequenceEqual(frames[1].Bgra),
            "The pattern stays stable while the image colors follow each frame.");
        Require(Bake.ApplyFrame(image, [hidden, second]).Bgra.SequenceEqual(Bake.ApplyFrame(dark, [hidden, second]).Bgra),
            "A later mosaic may not sample through an earlier full mask.");
        var transparent = new CapturedFrame { W = w, H = h, Bgra = new byte[w * h * 4] };
        var transparentColor = new CapturedFrame { W = w, H = h, Bgra = image.Bgra.ToArray() };
        for (int i = 3; i < transparentColor.Bgra.Length; i += 4) transparentColor.Bgra[i] = 0;
        Require(Bake.ApplyFrame(transparent, [first]).Bgra.SequenceEqual(Bake.ApplyFrame(transparentColor, [first]).Bgra),
            "Hidden color channels of transparent pixels must not influence the result.");
    }

    static void CheckMosaicLayers(Annotation mark, CapturedFrame original, CapturedFrame expected)
    {
        var line = new Annotation { Kind = AnnKind.Line, Points = { (.3f, .5f), (.7f, .5f) } };
        Require(Bake.ApplyFrame(original, [line, mark]).Bgra.SequenceEqual(expected.Bgra) &&
            !Bake.ApplyFrame(original, [mark, line]).Bgra.SequenceEqual(expected.Bgra),
            "A mask must hide earlier marks and preserve later marks.");
        using var bitmap = new System.Drawing.Bitmap(original.W, original.H);
        using (var g = System.Drawing.Graphics.FromImage(bitmap)) mark.Render(g, original.W, original.H);
        for (int y = 0; y < original.H; y++)
        for (int x = 0; x < original.W; x++)
            Require(bitmap.GetPixel(x, y).ToArgb() == BitConverter.ToInt32(expected.Bgra, (y * original.W + x) * 4),
                "Standalone rendering and export must use identical pixels.");
    }

    static void CheckZoomedMosaic(Annotation mark, int w, int h)
    {
        const double dpi = 1.5;
        var view = new Rect(1.3, 2.2, w * 1.37, h * 1.37);
        var area = MosaicMask.From(mark, w, h).Bounds;
        var canvas = new Canvas { Width = 70, Height = 50 };
        var element = new Grid();
        canvas.Children.Add(element);
        foreach (bool dragging in new[] { false, true })
        {
            if (dragging)
            {
                element.ClipToBounds = true;
                element.Children.Add(new System.Windows.Shapes.Rectangle { Stroke = Brushes.Blue,
                    StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 } });
            }
            EditorWindow.PlaceMosaic(element, mark, new CapturedFrame { W = w, H = h, Bgra = new byte[w * h * 4] }, view);
            canvas.Measure(new Size(70, 50));
            canvas.Arrange(new Rect(0, 0, 70, 50));
            canvas.UpdateLayout();
            var image = new RenderTargetBitmap(105, 75, 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
            image.Render(canvas);
            var actual = new byte[105 * 75 * 4];
            image.CopyPixels(actual, 105 * 4, 0);
            for (int y = 0; y < 75; y++)
            for (int x = 0; x < 105; x++)
            {
                double px = ((x + .5) / dpi - view.X) * w / view.Width;
                double py = ((y + .5) / dpi - view.Y) * h / view.Height;
                if (px >= area.Left && px < area.Right && py >= area.Top && py < area.Bottom)
                    Require(actual[(y * 105 + x) * 4 + 3] == 255, $"Gap in scaled mask at {x},{y}, dragging={dragging}.");
            }
        }
    }

    static void CheckMosaicPreview(Annotation mark, CapturedFrame source, CapturedFrame expected)
    {
        int w = expected.W, h = expected.H;
        var canvas = new Canvas { Width = w, Height = h };
        var element = new Grid();
        Require(EditorWindow.PlaceMosaic(element, mark, source, new Rect(0, 0, w, h)), "Missing mask preview.");
        canvas.Children.Add(element);
        canvas.Measure(new Size(w, h));
        canvas.Arrange(new Rect(0, 0, w, h));
        canvas.UpdateLayout();
        var image = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        image.Render(canvas);
        var actual = new byte[w * h * 4];
        image.CopyPixels(actual, w * 4, 0);
        for (int i = 0; i < actual.Length; i++)
            Require(actual[i] == expected.Bgra[i], $"Preview differs at {i / 4 % w},{i / 4 / w}, channel {i % 4}: {actual[i]} vs {expected.Bgra[i]}.");
    }

    static void CheckMosaicOutputs(Annotation mark, CapturedFrame original, CapturedFrame other, CapturedFrame expected)
    {
        var (dib, png) = ClipboardImage.Encode(expected, includePng: true);
        using var input = new MemoryStream(png!);
        var decoded = new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Require(BgraImage.FromSource(decoded.Frames[0])!.Bgra.SequenceEqual(expected.Bgra),
            "The clipboard PNG must contain only the baked pixels.");
        int offset = 40 + ((expected.H - 5) * expected.W + 6) * 4;
        Require(dib.AsSpan(offset, 4).SequenceEqual(expected.Bgra.AsSpan((4 * expected.W + 6) * 4, 4)),
            "The DIB and PNG must carry the same opaque edge.");

        var remapped = CropRemap.Remap([mark], .25, .25, .5, .5);
        Require(remapped.Count == 1 && remapped[0].MosaicSalt == mark.MosaicSalt, "Crop must preserve crossing masks.");
        using var frames = BakedFrameList.Create([original, other], 0, 2, [mark], new RectI(12, 8, 24, 16));
        mark.Points.Clear();
        var crop = Bake.CropFrame(expected, 12, 8, 24, 16);
        Require(!frames.IsPlain && frames[0].Bgra.SequenceEqual(crop.Bgra) && frames[1].Bgra.SequenceEqual(crop.Bgra),
            "Export must snapshot the mask, bake before cropping and stay still across frames.");

        using var rawVideo = new MemoryStream();
        VideoEncoder.Feed(frames, rawVideo, null, crop.Bgra.Length, null, default);
        Require(rawVideo.ToArray().SequenceEqual(crop.Bgra.Concat(crop.Bgra)),
            "The video encoder must receive only baked, cropped pixels.");
        foreach (bool preview in new[] { true, false })
        {
            var strip = AgentStrip.RenderMapped(i => BakedFrameList.Read(frames, i, default), [0, 1], 48, preview);
            var reference = AgentStrip.RenderMapped(i => new CapturedFrame
            {
                W = crop.W, H = crop.H, Bgra = crop.Bgra, TimeMs = i == 0 ? original.TimeMs : other.TimeMs,
            }, [0, 1], 48, preview);
            Require(BgraImage.FromSource(strip)!.Bgra.SequenceEqual(BgraImage.FromSource(reference)!.Bgra),
                "Strip preview or output exposed unedited pixels.");
        }
        using var gif = new MemoryStream(GifEncoder.Encode(frames, [60, 60]));
        var animation = new GifBitmapDecoder(gif, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Require(animation.Frames.Count == 2, "Both masked frames must be exported.");
        foreach (var bitmap in animation.Frames)
        {
            var frame = BgraImage.FromSource(bitmap)!;
            Require(Enumerable.Range(0, frame.W * frame.H).All(i => frame.Bgra[i * 4 + 3] == 255),
                "GIF quantization made the mask transparent.");
        }
    }
}
