using System.IO;
using System.Windows.Media.Imaging;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

/// <summary>用合成像素验证帧仓、滚动拼接与编码。</summary>
static partial class Program
{
    static void TestFps()
    {
        double due = 0;
        double interval = FpsThrottle.IntervalMs(30);
        int frames = Enumerable.Range(0, 360).Count(i =>
            FpsThrottle.ShouldKeep((long)Math.Round(i * 1000.0 / 36), interval, false, ref due));
        Require(frames == 300, $"Expected 300 frames over ten seconds, got {frames}.");
    }

    static void TestFrameStore()
    {
        var first = Frame(64, 64, 0, 128);
        var last = Frame(64, 64, 40);
        new Random(217).NextBytes(last.Bgra);
        string path = Path.Combine(_output, "synthetic.fcf");
        using var spool = new FrameSpool(path);
        spool.Add(first);
        spool.Add(last);
        using var root = spool.OpenReader();
        var bounds = new RectI(0, 0, 64, 64);
        var sequence = new CapturedSequence { Frames = root, Region = bounds, MonitorBounds = bounds, Fps = 25 };
        var retained = BakedFrameList.Retain(sequence);
        using var retainedReader = (FrameSpoolList)retained.Frames;
        root.Dispose();
        Require(File.Exists(path), "Disposing the original view must preserve the recording while a consumer holds it.");
        using var export = retainedReader.Slice(1, 1);
        Require(retainedReader[0].Bgra.SequenceEqual(first.Bgra), "Compressed frame pixels differ after reading.");
        retainedReader.Dispose();
        Require(export.Count == 1 && export.Meta(0).TimeMs == 40 && export[0].Bgra.SequenceEqual(last.Bgra),
            "A nested export must retain frame metadata and pixels after other views are disposed.");
        export.Dispose();
        Require(!File.Exists(path), "The frame store survived the last lease.");
    }

    static void TestScrollStitch()
    {
        const int width = 64, height = 48, step = 16;
        int stride = width * 4;
        var document = new byte[stride * (height + step)];
        new Random(51).NextBytes(document);
        var top = document[..(height * stride)];
        var next = document[(step * stride)..];
        int overlap = ScrollStitch.FindOverlapExact(top, width, height, next, height);
        var image = new ScrollImageBuffer(top, width, height, height);
        Require(overlap == height - step && image.Append(next, height, overlap), $"Unexpected overlap {overlap}.");
        var preview = image.Preview(width / 2, 10, image.Height);
        Require(preview.W == width / 2 && preview.H == 10 && preview.Bgra[^4..].SequenceEqual(document[^4..]),
            "The bounded preview must include the last pixel.");
        Require(image.ToArray().SequenceEqual(document), "Stitched pixels differ from the source document.");
    }

    static void TestImageOutput()
    {
        var first = Frame(12, 8, 0, 128);
        var second = Frame(12, 8, 40);
        second.Bgra[0] = 230;
        var cropped = BgraImage.Crop(first, 2, 1, 6, 4) ?? throw new InvalidOperationException("Crop is empty.");
        string png = Path.Combine(_output, "cropped.png");
        BgraImage.SavePng(cropped, png);
        using (var input = File.OpenRead(png))
        {
            var decoded = new PngBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var decodedFrame = BgraImage.FromSource(decoded.Frames[0]);
            Require(decodedFrame is { W: 6, H: 4 } && decodedFrame.Bgra.SequenceEqual(cropped.Bgra),
                "PNG must preserve cropped pixels, including alpha.");
        }

        byte[] gif = GifEncoder.Encode(new[] { first, second }, new[] { 40, 80 });
        File.WriteAllBytes(Path.Combine(_output, "recording.gif"), gif);
        using var bytes = new MemoryStream(gif);
        var animation = new GifBitmapDecoder(bytes, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        Require(animation.Frames.Count == 2 && animation.Frames.All(frame => frame.PixelWidth == 12 && frame.PixelHeight == 8),
            "GIF must contain both frames at the recorded dimensions.");
    }

    static void TestClipboardWire()
    {
        var original = Frame(12, 8, 40, 128);
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        ClipboardWire.WriteFrame(writer, original);
        bytes.Position = 0;
        using var reader = new BinaryReader(bytes);
        var decoded = ClipboardWire.ReadFrame(reader);
        Require(decoded.W == original.W && decoded.H == original.H && decoded.TimeMs == original.TimeMs
            && decoded.Bgra.SequenceEqual(original.Bgra), "Clipboard transport changed frame data.");
    }

    static void TestOcrResult()
    {
        Require(OcrService.Normalize("示例  \r\n\r\n\r\n  text\r\n") == "示例\n\n  text",
            "OCR normalization must preserve meaningful indentation and remove excess blank lines.");
        Require(OcrService.Route(OcrStatus.Success, true) == OcrRoute.ResultWindow
            && OcrService.Route(OcrStatus.Success, false) == OcrRoute.CopyThenConfirm
            && OcrService.Route(OcrStatus.Empty, true) == OcrRoute.EmptyHint,
            "OCR outcomes must use the correct feedback and copy paths.");
    }

    static CapturedFrame Frame(int width, int height, double time, byte alpha = 255)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 32;
            pixels[i + 1] = 160;
            pixels[i + 2] = 96;
            pixels[i + 3] = alpha;
        }
        return new CapturedFrame { W = width, H = height, TimeMs = time, Bgra = pixels };
    }
}
