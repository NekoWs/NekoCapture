using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

/// <summary>验证提交前的格式、消息循环与独立窗口站内的真实剪贴板交接。</summary>
static partial class Program
{
    static ClipboardPayload PrepareClipboardData(byte operation, Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        write(writer);
        stream.Position = 0;
        using var reader = new BinaryReader(stream);
        return ClipboardPayload.Prepare(operation, reader, System.Windows.Threading.Dispatcher.CurrentDispatcher);
    }

    static byte[] CopyPrepared(ClipboardNative.ClipboardMemory memory, int count)
    {
        var address = LockClipboardBlock(memory);
        Require(address != IntPtr.Zero, "Prepared handle must be readable.");
        try
        {
            byte[] data = new byte[count];
            Marshal.Copy(address, data, 0, count);
            return data;
        }
        finally { UnlockClipboardBlock(memory); }
    }

    static void TestClipboardFormats()
    {
        CheckOverlayCopyKeys();
        const string original = "漢字\n한글\r\nかな 🐈\re\u0301";
        byte[] expected = System.Text.Encoding.Unicode.GetBytes(original.ReplaceLineEndings("\r\n") + '\0');
        using (var text = PrepareClipboardData(ClipboardWire.Text, writer => writer.Write(original)))
        {
            var item = text.Formats.Single();
            Require(item.Format == 13 && CopyPrepared(item.Memory, expected.Length).SequenceEqual(expected),
                "Unicode clipboard text must preserve combining marks, normalize newlines and terminate once.");
        }
        try
        {
            using var rejected = PrepareClipboardData(ClipboardWire.Text, writer => writer.Write("a\0b"));
            throw new InvalidOperationException("Embedded NUL must not silently truncate clipboard text.");
        }
        catch (InvalidDataException) { }

        var frame = new CapturedFrame { W = 1, H = 2, Bgra = [12, 24, 36, 128, 0, 0, 0, 0] };
        var (dib, png) = ClipboardImage.Encode(frame, true);
        using (var image = PrepareClipboardData(ClipboardWire.Image, writer =>
            { writer.Write(true); ClipboardWire.WriteFrame(writer, frame); }))
        {
            Require(image.Formats.Count == 2 && image.Formats[0].Format == ClipboardNative.Format("PNG")
                && image.Formats[1].Format == 8 && CopyPrepared(image.Formats[1].Memory, dib.Length).SequenceEqual(dib)
                && ClipboardImage.DecodePng(CopyPrepared(image.Formats[0].Memory, png!.Length))?.Bgra.SequenceEqual(frame.Bgra) == true,
                "Transparent PNG and white fallback DIB must both be prepared before authorization.");
        }
        Require(ClipboardImage.DecodePng([1, 2]) == null && ClipboardImage.DecodePng(png![..33]) == null,
            "Invalid or incomplete PNG must allow a bitmap fallback.");
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16), uint.MaxValue);
        Require(ClipboardImage.DecodePng(png!) == null, "Unreasonable dimensions must be rejected before decoding.");

        string path = Path.Combine(_output, "小猫 🐈.gif");
        byte[] gif = GifEncoder.Encode([frame, frame], [100, 100]);
        using var recording = PrepareClipboardData(ClipboardWire.Capture, writer =>
        {
            writer.Write(path);
            ClipboardWire.WriteFrame(writer, frame);
            writer.Write(gif.Length);
            writer.Write(gif);
        });
        var formats = recording.Formats;
        var drop = CopyPrepared(formats[0].Memory, 20 + (path.Length + 2) * 2);
        Require(formats.Count == 3 && formats[0].Format == 15 && BinaryPrimitives.ReadInt32LittleEndian(drop) == 20
            && BinaryPrimitives.ReadInt32LittleEndian(drop.AsSpan(16)) == 1
            && System.Text.Encoding.Unicode.GetString(drop, 20, drop.Length - 20) == path + "\0\0"
            && formats[1].Format == 8 && CopyPrepared(formats[1].Memory, dib.Length).SequenceEqual(dib)
            && formats[2].Format == ClipboardNative.Format(ClipboardService.GifFormat)
            && CopyPrepared(formats[2].Memory, gif.Length).SequenceEqual(gif) && File.ReadAllBytes(path).SequenceEqual(gif),
            "GIF must have a Unicode file drop, a bitmap preview and exact GIF bytes.");
        var handles = formats.Select(item => item.Memory).ToArray();
        recording.Dispose();
        Require(handles.All(item => item.IsClosed), "An abandoned request must release all its handles.");
        Directory.CreateDirectory(TempFiles.Dir);
        string pending = TempFiles.PathOf($"capture-{Guid.NewGuid():N}.webm");
        File.WriteAllBytes(pending, gif);
        Require(!ClipboardService.SetTemporaryRecordingFileAsync(pending, new CancellationToken(true)).GetAwaiter().GetResult()
            && !File.Exists(pending), "A pre-canceled temporary recording must be removed without publication.");
        foreach (var external in new[] { path, Path.Combine(_output, Path.GetFileName(pending)), TempFiles.PathOf("capture-kept.webm") })
        {
            File.WriteAllBytes(external, gif);
            Require(!ClipboardService.SetTemporaryRecordingFileAsync(external, new CancellationToken(true)).GetAwaiter().GetResult()
                && File.ReadAllBytes(external).SequenceEqual(gif), "Cancellation must never remove a user file.");
        }
        CheckTemporaryRecordingCleanup();
    }

    static void CheckTemporaryRecordingCleanup()
    {
        Require(string.Equals(TempFiles.Dir, Path.Combine(_output, "NekoCapture"), StringComparison.OrdinalIgnoreCase),
            "The cleanup check must be confined to the current test output.");
        var stale = new[] { $"capture-{Guid.NewGuid():N}.gif", $"capture-{Guid.NewGuid():N}.mp4",
            $"capture-{Guid.NewGuid():N}.webm", $"scroll-{Guid.NewGuid():N}.png", $"spool-20261130-161728-123-{Guid.NewGuid():N}.fcf" };
        var keep = new[] { $"capture-{Guid.NewGuid():N}.gif", $"capture-{Guid.NewGuid():N}.png", "capture-20261223-151617.png",
            "capture-kept.webm", "scroll-my-image.png", "spool-user.fcf", "afterimage-1.png", "fc_autosave_myfile.txt" };
        foreach (var name in stale.Concat(keep))
        {
            string file = TempFiles.PathOf(name);
            File.WriteAllText(file, "synthetic");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow - TempFiles.Keep - TimeSpan.FromHours(1));
        }
        var retained = new[] { TempFiles.PathOf(keep[0]) };
        TempFiles.SweepStale(retained);
        FrameSpool.CleanupStale(retained);
        Require(stale.All(name => !File.Exists(TempFiles.PathOf(name))) && keep.All(name => File.Exists(TempFiles.PathOf(name))),
            "Only expired program files may be removed. Retained recordings and similarly named output must survive.");
    }

    static void CheckOverlayCopyKeys()
    {
        const uint c = 0x43;
        const GestureCore.ModifierKeys ctrl = GestureCore.ModifierKeys.Control;
        using var keys = new HotkeyManager();
        int copies = 0;
        string chord = HotkeyManager.ToastCopyChord;
        try
        {
            HotkeyManager.ToastCopyChord = "Ctrl+C";
            HotkeyManager.ToastCopy = () => { copies++; HotkeyManager.ToastActive = false; };
            HotkeyManager.ToastActive = true;
            HotkeyManager.ToastEnter = () => copies++;
            HotkeyManager.ToastEsc = () => copies++;
            HotkeyManager.TextInputFocused = true;
            Require(!keys.RouteOverlayKey(c, true, ctrl) && !keys.RouteOverlayKey(0x0D, true, 0)
                && !keys.RouteOverlayKey(0x1B, true, 0) && copies == 0,
                "IME confirmation, composition cancellation and text copy must reach the focused text control.");
            HotkeyManager.TextInputFocused = false;
            Require(!keys.RouteOverlayKey(c, true, ctrl | GestureCore.ModifierKeys.Shift)
                && !keys.RouteOverlayKey(0x0D, true, ctrl) && !keys.RouteOverlayKey(0xE5, true, 0),
                "The overlay must leave unrelated shortcuts and IME process keys alone.");
            Require(keys.RouteOverlayKey(c, true, ctrl) && copies == 1, "Toast copy was not dispatched.");
            Require(keys.RouteOverlayKey(c, true, ctrl) && keys.RouteOverlayKey(c, false, 0)
                && !keys.RouteOverlayKey(c, true, ctrl) && copies == 1,
                "Repeats must not leak to the foreground after the toast closes, and a new Ctrl+C must pass.");
            HotkeyManager.PickerKey = key => { if (key != c) return false; copies++; return true; };
            HotkeyManager.PickerActive = true;
            Require(keys.RouteOverlayKey(c, true, 0) && keys.RouteOverlayKey(c, true, 0)
                && keys.RouteOverlayKey(c, false, 0) && copies == 2,
                "Holding the color copy key must not repeatedly write the clipboard or the settings.");
        }
        finally
        {
            HotkeyManager.ToastCopyChord = chord;
            HotkeyManager.TextInputFocused = false;
            HotkeyManager.ToastCopy = HotkeyManager.ToastEnter = HotkeyManager.ToastEsc = null;
            HotkeyManager.ToastActive = HotkeyManager.PickerActive = false;
            HotkeyManager.PickerKey = null;
        }
    }

    static void TestClipboardStation()
    {
        Require(Environment.GetEnvironmentVariable("NC_TEST_CLIPBOARD_STATION") is { Length: > 0 },
            "Missing clipboard station.");
        Require(ClipboardBroker.WriteAsync(ClipboardWire.Probe, _ => { }, default).GetAwaiter().GetResult(),
            "A worker on the same isolated station must acknowledge the probe before any test attempts publication.");
        var failures = new List<Exception>();
        void Check(string description, Action test)
        {
            try { test(); Console.WriteLine($"PASS {description}"); }
            catch (Exception ex) { failures.Add(new InvalidOperationException(description, ex)); }
        }
        try
        {
            const string text = "剪贴板 🐈\r\nかな 한글 e\u0301";
            var frame = new CapturedFrame { W = 2, H = 1, Bgra = [0, 0, 0, 0, 40, 80, 100, 128] };
            Check("Unicode text and no-image result", () =>
            {
                Require(ClipboardService.SetTextAsync(text).GetAwaiter().GetResult() && Clipboard.GetText() == text,
                    "Unicode text did not round-trip.");
                Require(ClipboardBroker.ReadImageResultAsync().GetAwaiter().GetResult() is (true, null),
                    "A text-only clipboard is accessible but has no image.");
            });
            Check("transparent PNG, bitmap fallback and multi-block CF_DIB", () =>
            {
                Require(ClipboardService.SetFrameAsync(frame, true).GetAwaiter().GetResult()
                    && ClipboardService.ReadImageAsync().GetAwaiter().GetResult()?.Bgra.SequenceEqual(frame.Bgra) == true
                    && Clipboard.GetImage() is { PixelWidth: 2, PixelHeight: 1 },
                    "PNG alpha and the compatible bitmap must both survive the copy.");
                var plain = Frame(457, 349, 0, 255);
                Require(ClipboardService.SetFrameAsync(plain).GetAwaiter().GetResult()
                    && Clipboard.GetImage() is { PixelWidth: 457, PixelHeight: 349 },
                    "Ordinary captures must be pasteable as bitmaps.");
            });
            Check("4K capture and bitmap readback", () =>
            {
                var large = Frame(3840, 2160, 0);
                large.Bgra[0] = 235;
                large.Bgra[^2] = 121;
                Require(ClipboardService.SetFrameAsync(large).GetAwaiter().GetResult(), "4K DIB publication failed.");
                var read = ClipboardService.ReadImageAsync().GetAwaiter().GetResult();
                Require(read is { W: 3840, H: 2160 } && read.Bgra[0] == 235 && read.Bgra[^2] == 121,
                    "The first and last pixels must remain in the original orientation.");
            });
            Check("Unicode recording file drop", () =>
            {
                string video = Path.Combine(_output, "录制 🌏.webm");
                File.WriteAllBytes(video, [1, 2]);
                Require(ClipboardService.SetTemporaryRecordingFileAsync(video, default).GetAwaiter().GetResult()
                    && Clipboard.GetFileDropList().Cast<string>().SequenceEqual([video]), "Video path did not round-trip.");
            });
            Check("file, raw GIF and preview after worker exit", () => CheckPublishedGif(frame));
            foreach (bool image in new[] { false, true })
                Check($"1.3 s contention, image={image}, responsive windows", () =>
                    CheckClipboardContention(() => image
                        ? ClipboardService.SetFrameAsync(frame, true) : ClipboardService.SetTextAsync(text)));
            // 对照两个空句柄时系统的实际行为。既不读取数据，也不以此代替工作进程的竞争断言。
            CheckNullClipboardHandles();
            foreach (bool window in new[] { false, true })
                Check($"1.3 s read contention, reader window={window}", () =>
                {
                    Require(ClipboardService.SetFrameAsync(frame, true).GetAwaiter().GetResult(), "Could not prepare read test.");
                    CheckClipboardContention(async () =>
                        (await ClipboardService.ReadImageAsync().ConfigureAwait(false))?.Bgra.SequenceEqual(frame.Bgra) == true, window);
                });
            Check("cancel, timeout and no late writes", CheckClipboardTimeout);
            Check("ordered recovery after timeout", () =>
            {
                Require(ClipboardBroker.WriteAsync(ClipboardWire.Probe, _ => { }, default).GetAwaiter().GetResult(),
                    "The worker must restart before measuring queue order.");
                var batch = Enumerable.Range(0, 20).Select(index => ClipboardService.SetTextAsync($"queue {index}")).ToArray();
                Require(Task.WhenAll(batch).GetAwaiter().GetResult().All(ok => ok)
                    && Clipboard.GetText() == "queue 19", "The queue failed to recover in order.");
            });
            if (failures.Count != 0) throw new AggregateException(failures);
        }
        finally { ClipboardBroker.Stop(); }
    }

    static void CheckPublishedGif(CapturedFrame frame)
    {
        var region = new RectI(0, 0, frame.W, frame.H);
        var sequence = new CapturedSequence { Frames = [frame, frame], Region = region, MonitorBounds = region };
        byte[] gif = GifEncoder.Encode(sequence.Frames, [100, 100]);
        Require(ClipboardService.SetCaptureAsync(sequence, gif, 1).GetAwaiter().GetResult(), "GIF publication failed.");
        using (var worker = Process.GetProcessById(ClipboardBroker.WorkerId!.Value))
        {
            worker.Kill();
            Require(worker.WaitForExit(3000), "The test worker did not exit.");
        }
        string gifPath = Clipboard.GetFileDropList().Cast<string>().Single();
        Require(File.ReadAllBytes(gifPath).SequenceEqual(gif) && Clipboard.GetImage() is { PixelWidth: 2 },
            "File and preview must survive owner exit.");
        Require(OpenTestClipboard(IntPtr.Zero), "Could not inspect GIF bytes.");
        try
        {
            var memory = GetClipboardData(ClipboardNative.Format(ClipboardService.GifFormat));
            Require(memory != IntPtr.Zero && GlobalSize(memory) >= (nuint)gif.Length, "GIF data missing or truncated.");
            var address = GlobalLock(memory);
            Require(address != IntPtr.Zero, "Cannot lock GIF data.");
            try
            {
                byte[] actual = new byte[gif.Length];
                Marshal.Copy(address, actual, 0, actual.Length);
                Require(actual.SequenceEqual(gif), "The registered format must start with the original GIF bytes.");
            }
            finally { GlobalUnlock(memory); }
        }
        finally { CloseTestClipboard(); }
    }

    static void CheckNullClipboardHandles()
    {
        try
        {
            ClipboardNative.TryOpen(IntPtr.Zero);
            throw new InvalidOperationException("Missing reader window must be rejected before opening the clipboard.");
        }
        catch (ArgumentException) { }
        Require(OpenTestClipboard(IntPtr.Zero), "Could not open the test clipboard for the null-handle control.");
        try
        {
            bool shared = Task.Run(() =>
            {
                if (!OpenTestClipboard(IntPtr.Zero)) return false;
                CloseTestClipboard();
                return true;
            }).GetAwaiter().GetResult();
            Console.WriteLine($"OBSERVED two readers with null HWND: second open succeeded={shared}");
        }
        finally { CloseTestClipboard(); }
    }

    static void CheckClipboardContention(Func<Task<bool>> operation, bool window = false)
    {
        Require(ClipboardBroker.WriteAsync(ClipboardWire.Probe, _ => { }, default).GetAwaiter().GetResult(),
            "Worker recovery failed.");
        using var owner = window ? new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("NC competing reader")
            { ParentWindow = new IntPtr(-3), WindowStyle = 0 }) : null;
        Require(OpenTestClipboard(owner?.Handle ?? IntPtr.Zero), "Could not simulate a competing clipboard reader.");
        Task<bool>? pending = null;
        bool succeeded = false;
        try
        {
            pending = operation();
            Thread.Sleep(1300);
            if (pending.IsCompleted)
                throw new InvalidOperationException($"Request completed while the lock was held, success={pending.GetAwaiter().GetResult()}.");
            AssertClipboardWindowsResponsive(ClipboardBroker.WorkerId!.Value);
        }
        finally
        {
            CloseTestClipboard();
            if (pending != null) succeeded = pending.GetAwaiter().GetResult();
        }
        Require(succeeded, "Request failed after the reader released the clipboard.");
    }

    static void CheckClipboardTimeout()
    {
        using var owner = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("NC test reader")
            { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        foreach (bool cancel in new[] { true, false })
        {
            Require(ClipboardBroker.WriteAsync(ClipboardWire.Probe, _ => { }, default).GetAwaiter().GetResult(),
                "Timeout checks require a responsive worker.");
            int worker = ClipboardBroker.WorkerId!.Value;
            uint before = GetClipboardSequenceNumber();
            using var cancellation = new CancellationTokenSource();
            string path = TempFiles.PathOf($"capture-{Guid.NewGuid():N}.webm");
            Directory.CreateDirectory(TempFiles.Dir);
            File.WriteAllBytes(path, [5, 6, 7]);
            Require(OpenTestClipboard(owner.Handle), "Could not hold the test clipboard.");
            Task<bool>? pending = null;
            try
            {
                var clock = Stopwatch.StartNew();
                pending = ClipboardService.SetTemporaryRecordingFileAsync(path, cancellation.Token);
                Require(SpinWait.SpinUntil(() => HasClipboardOwner(worker), 2000),
                    "Cancellation and timeout must exercise a prepared write waiting for OpenClipboard.");
                if (cancel) cancellation.Cancel();
                Require(!pending.GetAwaiter().GetResult() && ClipboardBroker.WorkerId == null,
                    "A canceled or timed-out write must fail and discard the blocked worker.");
                if (cancel)
                    Require(File.Exists(path), "Cancellation after authorization must not remove a potentially published file.");
                else
                    Require(clock.ElapsedMilliseconds >= 2900 && !File.Exists(path),
                        "A definite open failure must exhaust the contention budget and clean up the temporary file.");
            }
            finally
            {
                cancellation.Cancel();
                pending?.GetAwaiter().GetResult();
                CloseTestClipboard();
            }
            Thread.Sleep(150);
            Require(GetClipboardSequenceNumber() == before, "A canceled or failed request overwrote the clipboard.");
        }
        string log = Path.Combine(_output, "profile", "clipboard.log");
        Require(SpinWait.SpinUntil(() =>
        {
            try
            {
                string data = File.ReadAllText(log);
                return data.Contains("open clipboard") && data.Contains("0x800401D0")
                    && data.Contains("attempts=") && data.Contains($"holderPid={Environment.ProcessId}")
                    && !data.Contains("capture-", StringComparison.OrdinalIgnoreCase);
            }
            catch (IOException) { return false; }
        }, 3000), "The failure log must identify contention without a filename.");
    }

    static bool HasClipboardOwner(int worker)
    {
        IntPtr window = IntPtr.Zero;
        while ((window = FindStaticWindow(new IntPtr(-3), window, "STATIC", null)) != IntPtr.Zero)
        {
            Native.Win32.GetWindowThreadProcessId(window, out uint owner);
            if (owner == worker) return true;
        }
        return false;
    }

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    static extern IntPtr FindStaticWindow(IntPtr parent, IntPtr after, string className, string? title);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("kernel32.dll")] static extern nuint GlobalSize(IntPtr memory);
    [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("user32.dll", EntryPoint = "OpenClipboard")] static extern bool OpenTestClipboard(IntPtr owner);
    [DllImport("user32.dll", EntryPoint = "CloseClipboard")] static extern bool CloseTestClipboard();
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
}
