using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Native;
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

        var source = new[] { Frame(2, 2, 100, 11), Frame(2, 2, 133, 77), Frame(2, 2, 234, 131) };
        var timeline = VideoFrameTimeline.Create(source, 30);
        Require(timeline != null && timeline.SequenceEqual(new VideoFrameTimeline.Run[] { new(0, 1), new(1, 3), new(2, 1) }),
            "Export must align capture timestamps and hold the previous frame during each gap.");
        using var feed = new MemoryStream();
        VideoEncoder.Feed(source, feed, null, 16, null, default, timeline: timeline);
        var expected = source[0].Bgra.Concat(Enumerable.Repeat(source[1].Bgra, 3).SelectMany(frame => frame))
            .Concat(source[2].Bgra);
        Require(feed.ToArray().SequenceEqual(expected), "Rawvideo fallback must repeat the correct pixels.");
        using (var variable = new MemoryStream())
        {
            var input = new TimestampedVideoInput(variable, 30);
            input.WriteHeader(2, 2);
            long header = variable.Length;
            VideoEncoder.Feed(source, variable, null, 16, null, default, timestamped: input);
            var bytes = variable.ToArray();
            const int blockSize = 35 + 16;
            Require(bytes.Length == header + source.Length * blockSize &&
                BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan((int)header + blockSize + 14)) == 330 &&
                BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan((int)header + 2 * blockSize + 14)) == 1340,
                "Timestamped input must keep one frame per capture and retain its original time.");
        }
        Require(VideoFrameTimeline.Create(source, 30, out var memory) != null && memory == null,
            "Identical placeholder offsets on in-memory frames must never cause a frame to be skipped.");
        Require(VideoFrameTimeline.Create(new[] { source[0], source[1] }, 30) == null, "Regular cadence needs no mapping.");
        Require(VideoFrameTimeline.Create(new[] { source[0], Frame(2, 2, 101), source[1] }, 30)?.Select(run => run.SourceIndex)
            .SequenceEqual(new[] { 1, 2 }) == true, "A frame that arrives in an occupied slot must replace that slot.");

        using var spool = new FrameSpool(Path.Combine(_output, "pause.fcf"), 30);
        spool.Add(source[0]);
        double end = source[0].TimeMs + 1000d / 30;
        using var held = spool.OpenReader(end);
        Require(held.Count == 2 && held.Meta(1).TimeMs == end && held.Meta(1).Offset == held.Meta(0).Offset &&
            held[1].Bgra.SequenceEqual(source[0].Bgra), "Stopping on a static image must extend the last frame without writing pixels again.");
        TestStaticVideoFrames();
    }

    static void TestStaticVideoFrames()
    {
        using var spool = new FrameSpool(Path.Combine(_output, "static.fcf"), 50);
        foreach (int i in Enumerable.Range(0, 6))
            spool.Add(Frame(64, 64, 100 + i * 20, i == 2 ? (byte)80 : (byte)255));
        using var frames = spool.OpenReader();
        const int side = 8, frameBytes = side * side * 4;
        using var crop = BakedFrameList.Create(frames, 0, frames.Count, [], new RectI(4, 5, side, side));
        var raw = VideoFrameTimeline.Create(crop, 50, out var distinct);
        Require(raw == null && distinct?.Select(run => run.SourceIndex).SequenceEqual(new[] { 0, 2, 3, 5 }) == true,
            "Skip only consecutive shared pixels, retaining changes, returns to the first image and the last timestamp.");
        using var output = new MemoryStream();
        var writer = new TimestampedVideoInput(output, 50);
        writer.WriteHeader(side, side);
        int header = (int)output.Length;
        var progress = new FrameProgress();
        VideoEncoder.Feed(crop, output, null, frameBytes, progress, default, timeline: distinct, timestamped: writer);
        byte[] data = output.ToArray();
        const int packet = 35 + frameBytes;
        Require(progress.Values.SequenceEqual(new[] { 1, 3, 4, 6 }) && data.Length == header + 4 * packet
            && BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(header + packet + 14)) == 400
            && BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(header + 3 * packet + 14)) == 1000
            && data[header + packet + 35 + 3] == 80,
            "Timestamped export must report source positions and retain exact pixels, timing and total duration.");
        using var fallback = new MemoryStream();
        VideoEncoder.Feed(crop, fallback, null, frameBytes, null, default, timeline: raw);
        Require(fallback.ToArray().SequenceEqual(crop.SelectMany(frame => frame.Bgra)),
            "Fixed-rate fallback must keep every frame slot even when the timestamped input can skip duplicates.");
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
        Array.Fill(first.Bgra, (byte)13);
        using var root = spool.OpenReader();
        first = Frame(64, 64, 0, 128);
        var bounds = new RectI(0, 0, 64, 64);
        var sequence = new CapturedSequence { Frames = root, Region = bounds, MonitorBounds = bounds, Fps = 25 };
        var retained = BakedFrameList.Retain(sequence);
        using var retainedReader = (FrameSpoolList)retained.Frames;
        root.Dispose();
        Require(File.Exists(path), "Disposing the original view must preserve the recording while a consumer holds it.");
        using (var rawVideo = new MemoryStream())
        {
            VideoEncoder.Feed(retainedReader, rawVideo, null, first.Bgra.Length, null, default);
            Require(rawVideo.ToArray().SequenceEqual(first.Bgra.Concat(last.Bgra)),
                "Recording without a progress listener must send every original frame in order.");
        }
        using (var baked = BakedFrameList.Create(retainedReader, 0, 2, [], null))
        using (var rawVideo = new MemoryStream())
        {
            var matte = System.Windows.Media.Color.FromRgb(12, 34, 56);
            var progress = new FrameProgress();
            VideoEncoder.Feed(baked, rawVideo, matte, first.Bgra.Length, progress, default);
            var expected = BgraImage.FlattenOver(first, matte.R, matte.G, matte.B).Bgra
                .Concat(BgraImage.FlattenOver(last, matte.R, matte.G, matte.B).Bgra);
            Require(rawVideo.ToArray().SequenceEqual(expected) && progress.Values.SequenceEqual(new[] { 1, 2 }),
                "Plain editor exports must preserve order and flatten transparent pixels without mutating the source.");
        }
        using var export = retainedReader.Slice(1, 1);
        Require(retainedReader[0].Bgra.SequenceEqual(first.Bgra), "Compressed frame pixels differ after reading.");
        retainedReader.Dispose();
        Require(export.Count == 1 && export.Meta(0).TimeMs == 40 && export[0].Bgra.SequenceEqual(last.Bgra),
            "A nested export must retain frame metadata and pixels after other views are disposed.");
        export.Dispose();
        Require(!File.Exists(path), "The frame store survived the last lease.");

        const int width = 257, height = 65, count = 24, length = width * height * 4;
        using var recording = new FrameSpool(Path.Combine(_output, "recording-owned.fcf"));
        var unused = recording.RentBuffer(length + 4);
        recording.ReturnBuffer(unused);
        var buffers = new HashSet<byte[]>();
        for (int i = 0; i < count; ++i)
        {
            var pixels = recording.RentBuffer(length);
            Require(pixels.Length == length, "The recording pool must return an exact-sized pixel buffer.");
            buffers.Add(pixels);
            Array.Fill(pixels, (byte)i);
            recording.AddOwned(new CapturedFrame { W = width, H = height, TimeMs = i * 8, Bgra = pixels });
        }
        using var completed = recording.OpenReader();
        Require(buffers.Count < count, "The writer must release stored pixel buffers for subsequent capture frames.");
        Require(completed.Count == count, "Stopping must drain every queued recording frame.");
        for (int i = 0; i < completed.Count; ++i)
        {
            var frame = completed[i];
            Require(frame is { W: width, H: height } && frame.TimeMs == i * 8 && frame.Bgra.All(pixel => pixel == i),
                $"Frame {i} changed during direct buffer transfer.");
        }

        TestRecordingDifferences();
        TestLegacyFrameStore();
    }

    static void TestRecordingDifferences()
    {
        const int width = 257, height = 65;
        var basePixels = new byte[width * height * 4];
        new Random(42).NextBytes(basePixels);
        byte[] Difference(int pos)
        {
            var pixels = (byte[])basePixels.Clone();
            pixels[pos] ^= 73;
            return pixels;
        }

        var firstChange = Difference(15);
        var secondChange = Difference(197);
        var samples = new[] { basePixels, firstChange, basePixels, secondChange, firstChange };
        double[] timestamps = [0, 20, 40, 280, 305];
        string path = Path.Combine(_output, "recording-deltas.fcf");
        using var spool = new FrameSpool(path, 50, basePixels.Length);
        for (int i = 0; i < samples.Length; i++)
            spool.Add(new CapturedFrame { W = width, H = height, Bgra = samples[i], TimeMs = timestamps[i] });
        using var frames = spool.OpenReader();
        Require(frames.Format == 3 && frames.Meta(0).Offset == frames.Meta(2).Offset &&
            frames.Meta(2).TimeMs == 40 && spool.BytesWritten < 3L * basePixels.Length,
            "The frame store must keep timestamps when sharing pixel data and compress sparse differences.");
        using var early = frames.Slice(1, 1);
        using var late = frames.Slice(4, 1);
        Require(early[0].Bgra.SequenceEqual(firstChange), "差分帧应能从独立切片读取。");
        frames.ReleaseIdleReference();
        frames.Dispose();
        Parallel.For(0, 6, i =>
        {
            var slice = i % 2 == 0 ? late : early;
            var pixels = new byte[basePixels.Length];
            Require(slice.TryReadInto(0, pixels, pixels.Length) && pixels.AsSpan().SequenceEqual(firstChange),
                "Either slice must read exact pixels even when the reference is outside the slice.");
        });
    }

    static void TestLegacyFrameStore()
    {
        var frame = Frame(64, 64, 0, 21);
        byte[] packed = new byte[frame.Bgra.Length];
        Require(System.IO.Compression.BrotliEncoder.TryCompress(frame.Bgra, packed, out int stored),
            "Legacy fixture compression failed.");
        string path = Path.Combine(_output, "legacy-brotli.fcf");
        FrameSpoolList.Entry WriteFrame(BinaryWriter output, double time, int format, byte[] bytes, int length)
        {
            output.Write(frame.W);
            output.Write(frame.H);
            output.Write(time);
            output.Write(frame.Bgra.Length);
            output.Write(length);
            output.Write(format);
            long offset = output.BaseStream.Position;
            output.Write(bytes, 0, length);
            return new FrameSpoolList.Entry(offset, time, frame.W, frame.H, frame.Bgra.Length);
        }

        FrameSpoolList.Entry[] index;
        using (var output = new BinaryWriter(File.Create(path)))
        {
            output.Write("FCF2"u8);
            index = [WriteFrame(output, 0, 0, frame.Bgra, frame.Bgra.Length), WriteFrame(output, 40, 1, packed, stored)];
        }
        using var old = new FrameSpoolList(path, index);
        Require(old.Format == 2 && FrameSpool.CanReadVersion(2) && old.All(f => f.Bgra.AsSpan().SequenceEqual(frame.Bgra)),
            "Existing raw and Brotli recordings must still open after upgrading.");
    }

    sealed class FrameProgress : IProgress<int>
    {
        public List<int> Values { get; } = new();
        public void Report(int value) => Values.Add(value);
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

        string saved = Path.Combine(_output, "explicit-recording.gif");
        File.WriteAllText(saved, "previous contents");
        var bounds = new RectI(0, 0, first.W, first.H);
        var sequence = new CapturedSequence { Frames = new[] { first, second }, Region = bounds, MonitorBounds = bounds, Fps = 25 };
        SaveService.SaveSequenceAsAsync(sequence, SaveService.InspectTarget(saved), RecordFormat.Gif).GetAwaiter().GetResult();
        using (var input = File.OpenRead(saved))
        {
            var decoded = new GifBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Require(decoded.Frames.Count == 2, "Explicit save must publish the complete replacement recording.");
        }
        byte[] complete = File.ReadAllBytes(saved);
        try
        {
            var empty = new CapturedSequence { Frames = [], Region = bounds, MonitorBounds = bounds };
            SaveService.SaveSequenceAsAsync(empty, SaveService.InspectTarget(saved), RecordFormat.Gif).GetAwaiter().GetResult();
            throw new InvalidOperationException("An empty recording must fail to save.");
        }
        catch (ArgumentException) { }
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            SaveService.SaveSequenceAsAsync(sequence, SaveService.InspectTarget(saved), RecordFormat.Gif, cancellation.Token).GetAwaiter().GetResult();
            throw new InvalidOperationException("A canceled recording must fail to save.");
        }
        catch (OperationCanceledException) { }
        Require(File.ReadAllBytes(saved).SequenceEqual(complete)
            && !Directory.EnumerateFiles(_output, ".fc-save-*").Any(),
            "A failed or canceled save must preserve the previous recording and clean temporary files.");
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
        foreach (string extension in new[] { "mp4", "webm" })
        {
            string path = Path.Combine(_output, $"capture.{extension}");
            File.WriteAllBytes(path, new byte[] { 1 });
            var data = ClipboardService.BuildFileDataObject(path);
            Require(data.GetFileDropList().Cast<string>().SequenceEqual(new[] { path }),
                "Recording file clipboard data must refer to the original container.");
            TestClipboardWorkerWithoutCommit(ClipboardWire.RecordingFile, writer => writer.Write(path));
        }
        TestClipboardWorkerWithoutCommit(ClipboardWire.Probe, _ => { }, mismatchedStation: true);
        TestClipboardBusyRetry();
        TestClipboardDibPipe();
        TestClipboardBrokerReuse();
        TestClipboardWorkerWithoutCommit(ClipboardWire.Text, writer => writer.Write("Synthetic clipboard request"));
        TestClipboardWorkerWithoutCommit(ClipboardWire.Capture, writer =>
        {
            writer.Write(Path.Combine(_output, "待提交.gif"));
            ClipboardWire.WriteFrame(writer, original);
            byte[] gif = GifEncoder.Encode([original, original], [100, 100]);
            writer.Write(gif.Length);
            writer.Write(gif);
        });
        TestClipboardWorkerWithoutCommit(ClipboardWire.Image, writer =>
        {
            writer.Write(true);
            ClipboardWire.WriteFrame(writer, original);
        });

        var pixels = new CapturedFrame { W = 1, H = 2, Bgra = [10, 20, 30, 255, 0, 0, 0, 0] };
        var (dib, png) = ClipboardImage.Encode(pixels, includePng: true);
        Require(png is { Length: > 0 }
            && BinaryPrimitives.ReadInt32LittleEndian(dib) == 40
            && BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(4)) == 1
            && BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(8)) == 2
            && BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(12)) == 1
            && BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14)) == 32
            && BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(16)) == 0
            && BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(20)) == 8
            && dib.AsSpan(40).SequenceEqual(new byte[] { 255, 255, 255, 255, 10, 20, 30, 255 }),
            "Clipboard DIB must contain a 32-bit header and bottom-up pixels flattened over white.");
        var (plainDib, plainPng) = ClipboardImage.Encode(pixels, includePng: false);
        Require(plainPng == null && plainDib.AsSpan(40).SequenceEqual(new byte[] { 0, 0, 0, 0, 10, 20, 30, 255 }),
            "Plain clipboard bitmaps must keep the original pixels in bottom-up order.");
        var rows = new CapturedFrame { W = 2, H = 3, Bgra = Enumerable.Range(0, 24).Select(i => (byte)i).ToArray() };
        var (rowDib, rowPng) = ClipboardImage.Encode(rows, includePng: false);
        Require(rowPng == null && rowDib.AsSpan(40).SequenceEqual(rows.Bgra.AsSpan(16, 8).ToArray()
            .Concat(rows.Bgra.AsSpan(8, 8).ToArray()).Concat(rows.Bgra.AsSpan(0, 8).ToArray()).ToArray()),
            "Native DIB memory must preserve each complete row while reversing the row order.");

        bytes.SetLength(0);
        bytes.Position = 0;
        writer.Write(int.MaxValue);
        writer.Write(int.MaxValue);
        writer.Write(0d);
        writer.Write(4);
        bytes.Position = 0;
        try
        {
            ClipboardWire.ReadFrame(reader);
            throw new InvalidOperationException("Malformed clipboard dimensions must be rejected.");
        }
        catch (InvalidDataException) { }
    }

    [DllImport("kernel32.dll", EntryPoint = "GlobalLock")]
    static extern IntPtr LockClipboardBlock(ClipboardNative.ClipboardMemory memory);

    [DllImport("kernel32.dll", EntryPoint = "GlobalUnlock")]
    static extern bool UnlockClipboardBlock(ClipboardNative.ClipboardMemory memory);

    static void TestClipboardDibPipe()
    {
        var frame = Frame(457, 349, 0, 255);
        new Random(931).NextBytes(frame.Bgra);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        ClipboardWire.WriteFrame(writer, frame);
        writer.Write(0x12345678);
        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        using var memory = ClipboardImage.ReadDib(reader);
        var bytes = new byte[40 + frame.Bgra.Length];
        var pointer = LockClipboardBlock(memory);
        Require(pointer != IntPtr.Zero, "无法读取预提交的 DIB。");
        try { Marshal.Copy(pointer, bytes, 0, bytes.Length); }
        finally { UnlockClipboardBlock(memory); }
        Require(bytes.SequenceEqual(ClipboardImage.Encode(frame, false).Dib) && reader.ReadInt32() == 0x12345678,
            "跨块读取的倒序 DIB 应逐字节一致，不能多读后续协议数据。");
        stream.SetLength(stream.Length - 5);
        stream.Position = 0;
        try
        {
            using var incomplete = ClipboardImage.ReadDib(reader);
            throw new InvalidOperationException("缺少像素时不能提交 DIB。");
        }
        catch (EndOfStreamException) { }
    }

    static void TestClipboardBrokerReuse()
    {
        ClipboardBroker.WarmUp();
        var sequence = Task.Run(async () =>
        {
            using var cancellation = new CancellationTokenSource();
            Require(await ClipboardBroker.WriteAsync(ClipboardWire.Probe, _ => { }, cancellation.Token),
                "Preheated worker must acknowledge the first request.");
            int? workerId = ClipboardBroker.WorkerId;
            Require(workerId.HasValue && await ClipboardBroker.WriteAsync(ClipboardWire.Probe, _ => { }, cancellation.Token)
                && ClipboardBroker.WorkerId == workerId,
                "The same worker must continue accepting requests.");
            var batch = Enumerable.Range(0, 12).Select(_ =>
                ClipboardBroker.WriteAsync(ClipboardWire.Probe, _ => { }, CancellationToken.None));
            Require((await Task.WhenAll(batch)).All(success => success) && ClipboardBroker.WorkerId == workerId,
                "并行请求应串行通过同一个已就绪的进程，不能串用确认消息。");
            using (var worker = Process.GetProcessById(workerId!.Value))
            {
                AssertClipboardWindowsResponsive(worker.Id);
                worker.Kill();
                await worker.WaitForExitAsync();
            }
            Require(await ClipboardBroker.WriteAsync(ClipboardWire.Probe, _ => { }, cancellation.Token)
                    && ClipboardBroker.WorkerId != workerId,
                "空闲进程退出后，下次请求应自动重新启动。");
            Require(!await ClipboardBroker.WriteAsync(ClipboardWire.Text, _ => cancellation.Cancel(), cancellation.Token),
                "A cancelled write must fail without authorization.");
            Require(ClipboardBroker.WorkerId == null, "Cancellation must discard the prepared worker.");
            Require(!await ClipboardBroker.WriteAsync(byte.MaxValue, _ => { }, CancellationToken.None),
                "An invalid operation must fail before authorization.");
            Require(await ClipboardBroker.WriteAsync(ClipboardWire.Probe, _ => { }, CancellationToken.None),
                "A new worker must recover after cancellation and protocol failure.");
        });
        sequence.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    }

    static void TestClipboardBusyRetry()
    {
        int calls = 0;
        ClipboardNative.RetryBusy(() => ++calls == 4);
        Require(calls == 4, "Only a transient attempt before publication may repeat.");

        try
        {
            ClipboardNative.RetryBusy(() => false, budgetMs: 0);
            throw new InvalidOperationException("Persistent contention must stop.");
        }
        catch (COMException error) when (error.HResult == unchecked((int)0x800401D0)) { }

        calls = 0;
        var accessDenied = new COMException("Access denied.", unchecked((int)0x80070005));
        try
        {
            ClipboardNative.RetryBusy(() => { calls++; throw accessDenied; });
            throw new InvalidOperationException("A permanent clipboard error must propagate.");
        }
        catch (COMException error)
        {
            Require(ReferenceEquals(error, accessDenied) && calls == 1, "A permanent clipboard error must not be retried.");
        }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    static extern IntPtr SendClipboardWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll", EntryPoint = "FindWindowExW")]
    static extern IntPtr NextClipboardMessageWindow(IntPtr parent, IntPtr after, IntPtr className, IntPtr title);

    static void AssertClipboardWindowsResponsive(int workerId)
    {
        const uint wmNull = 0, abortIfHung = 2;
        var windows = new List<IntPtr>();
        Win32.EnumWindows((hwnd, _) =>
        {
            Win32.GetWindowThreadProcessId(hwnd, out uint owner);
            if (owner == workerId) windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        IntPtr handle = IntPtr.Zero;
        while ((handle = NextClipboardMessageWindow(new IntPtr(-3), handle, IntPtr.Zero, IntPtr.Zero)) != IntPtr.Zero)
        {
            Win32.GetWindowThreadProcessId(handle, out uint owner);
            if (owner == workerId) windows.Add(handle);
        }
        Require(windows.Count > 0, "未找到剪贴板进程的辅助窗口，无法验证消息循环。");
        foreach (var hwnd in windows)
            Require(SendClipboardWindowMessage(hwnd, wmNull, IntPtr.Zero, IntPtr.Zero, abortIfHung, 1500, out _) != IntPtr.Zero,
                "剪贴板进程等待管道数据时，辅助窗口仍须响应系统消息。");
    }

    static void TestClipboardWorkerWithoutCommit(byte operation, Action<BinaryWriter> write, bool mismatchedStation = false)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "NekoCapture.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        if (mismatchedStation)
            start.Environment["NC_TEST_CLIPBOARD_STATION"] = $"NekoCaptureClip_{Guid.NewGuid():N}";
        start.ArgumentList.Add(ClipboardWire.Argument);
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var worker = Process.Start(start) ?? throw new InvalidOperationException("Clipboard worker failed to start.");
        var exchange = Task.Run(() =>
        {
            using var reader = new BinaryReader(worker.StandardOutput.BaseStream);
            using (var writer = new BinaryWriter(worker.StandardInput.BaseStream))
            {
                if (mismatchedStation)
                {
                    Require(reader.ReadByte() == ClipboardWire.Error && reader.ReadString() == "startup"
                        && reader.ReadInt32() == new InvalidOperationException().HResult
                        && reader.ReadString() == nameof(InvalidOperationException) && reader.ReadString().Length == 0,
                        "Station mismatch must abort the worker before it can accept a request.");
                    return;
                }
                Require(reader.ReadByte() == ClipboardWire.Ok, "Clipboard worker must acknowledge startup.");
                AssertClipboardWindowsResponsive(worker.Id);
                writer.Write(ClipboardWire.Magic);
                writer.Write(operation);
                writer.Flush();
                AssertClipboardWindowsResponsive(worker.Id);
                write(writer);
                writer.Flush();
                Require(reader.ReadByte() == ClipboardWire.Ok, "Clipboard worker must prepare data before authorization.");
                AssertClipboardWindowsResponsive(worker.Id);
            }
            Require(reader.ReadByte() == ClipboardWire.Error && reader.ReadString() == "await commit",
                "Closing the request without authorization must fail before clipboard access.");
            Require(reader.ReadInt32() == new EndOfStreamException().HResult
                && reader.ReadString() == nameof(EndOfStreamException) && reader.ReadString().Length == 0, "Clipboard worker must report the failure type and HRESULT.");
        });
        try
        {
            Task.WhenAll(exchange, worker.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            Require(worker.ExitCode == 1, "The incomplete clipboard request must exit with failure.");
        }
        finally
        {
            if (!worker.HasExited)
            {
                worker.Kill(entireProcessTree: true);
                worker.WaitForExit(1000);
            }
        }
    }

    static void TestOcrResult()
    {
        var frozen = Frame(128, 64, 0);
        frozen.Bgra[(12 * frozen.W + 7) * 4] = 149;
        var region = new RectI(-121, 52, 80, 14);
        var context = new RunContext { Frozen = frozen, Selected = true, FrozenOrigin = new RectI(-128, 40, 128, 64), Region = region };
        var crop = CaptureController.CropOcrRegion(context);
        Require(crop is { W: 80, H: 14 } && crop.Bgra[0] == 149, "OCR must use the selected frozen pixels on a negative-coordinate monitor.");
        context.Region = new RectI(-121, 52, 122, 14);
        Require(CaptureController.CropOcrRegion(context) == null, "OCR must not silently truncate an out-of-bounds selection.");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var request = OcrService.RecognizeAsync(frozen, false, OcrService.SmallEngine, cancelled.Token);
        try { request.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        Require(request.IsCanceled, "A cancelled request must not load a model or fall back to an empty result.");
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
