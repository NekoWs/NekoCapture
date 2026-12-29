using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestCaptureHistory()
    {
        var defaults = new AppSettings { ScreenshotHistoryLimit = -10, RecordingHistoryLimit = 500 };
        defaults.Normalize();
        Require(defaults.ScreenshotHistoryEnabled && defaults.RecordingHistoryEnabled
            && defaults.ScreenshotHistoryLimit == 1 && defaults.RecordingHistoryLimit == 100,
            "Capture history must default on and clamp both limits independently.");

        string directory = Path.Combine(_output, "history");
        var history = new CaptureHistory(directory, 2, 1);
        var first = HistoryFrame(32, time: 0);
        var last = HistoryFrame(96, time: 40);
        using (var spool = new FrameSpool(Path.Combine(_output, "history-source.fcf")))
        {
            spool.Add(first);
            spool.Add(last);
            var source = spool.OpenReader();
            var added = history.AddVideo(HistorySequence(source));
            source.Dispose();
            added.GetAwaiter().GetResult();
            Require(!File.Exists(spool.Path), "Archive capture must have independent file ownership.");
        }
        history.AddStill(first, alpha: true).GetAwaiter().GetResult();
        history.AddStill(last, alpha: true).GetAwaiter().GetResult();
        history.AddStill(HistoryFrame(160, time: 0), alpha: true).GetAwaiter().GetResult();
        Require(history.Entries.Count == 3 && history.Entries.Count(x => x.Video != null) == 1,
            "Screenshot retention must leave the recording intact.");
        Require(history.Entries.Where(x => x.Video == null).Select(x => history.ReadStill(x).Bgra[3]).Order().SequenceEqual(new byte[] { 96, 160 }),
            "The two newest screenshots must retain their transparency.");

        var restored = new CaptureHistory(directory, 1, 1);
        restored.ApplyLimits(1, 1).GetAwaiter().GetResult();
        Require(restored.Ready && restored.Entries.Count == 2, "Archive metadata must restore and apply current retention.");
        var still = restored.Entries.Single(x => x.Video == null);
        var video = restored.Entries.Single(x => x.Video != null);
        var preview = restored.ReadPreview(video);
        Require(preview.PixelWidth == first.W && preview.PixelHeight == first.H, "Recording preview must read its first frame after restart.");
        string png = Path.Combine(_output, "history-save.png");
        File.WriteAllText(png, "already here");
        try
        {
            restored.SaveStillAsAsync(still, new(png, 1), default).GetAwaiter().GetResult();
            throw new InvalidOperationException("History export overwrote an unconfirmed destination.");
        }
        catch (IOException) { }
        Require(File.ReadAllText(png) == "already here" && Directory.GetFiles(_output, ".nc-*.tmp").Length == 0,
            "A file created after the dialog must survive history export without leftover temporary files.");
        restored.SaveStillAsAsync(still, SaveService.InspectTarget(png), CancellationToken.None).GetAwaiter().GetResult();
        Require(File.ReadAllBytes(png).SequenceEqual(File.ReadAllBytes(Path.Combine(directory, still.Id.ToString("N") + ".png"))),
            "History screenshot export must copy the original PNG.");

        var sequence = restored.ReadVideo(video, CancellationToken.None);
        using var lease = sequence.Frames as IDisposable;
        restored.AddVideo(HistorySequence(new[] { first })).GetAwaiter().GetResult();
        Require(sequence.Frames.Count == 2 && sequence.Frames[1].Bgra.SequenceEqual(last.Bgra),
            "An in-flight export must retain its frames after archive pruning.");
        video = restored.Entries.Single(x => x.Video != null);
        Require(restored.ReadPreview(video).PixelWidth == first.W, "Fallback single-frame recordings must have a readable preview.");
        Require(Directory.GetFiles(directory).Length == 5, "Pruned items must release their own media and metadata files.");

        var settings = new SettingsService();
        InBothLanguages(() => CheckHistoryLayout(restored, settings));
        InBothLanguages(() => CheckHistoryRemoval(settings));
    }

    static void CheckHistoryLayout(CaptureHistory restored, SettingsService settings)
    {
        string lang = Loc.IsEnglish ? "en" : "zh";
        var firstRun = new AppSettings();
        Border Welcome(bool first) => WelcomeToast.BuildCard(GestureConfig.DefaultCaptureKey, GestureConfig.DefaultRecordKey,
            firstRun, first, () => { });
        var welcome = Welcome(true);
        welcome.Measure(new Size(372, double.PositiveInfinity));
        var initial = RenderIcons(welcome, (int)Math.Ceiling(welcome.DesiredSize.Width), (int)Math.Ceiling(welcome.DesiredSize.Height));
        BgraImage.SavePng(BgraImage.FromSource(initial)!, Path.Combine(_output, $"ux-welcome-{lang}.png"));
        Require(VisualChildren(welcome).OfType<TextBlock>().Any(t => t.Text.Contains(Loc.F(K.History.BothLimits, 20, 10)))
            && !VisualChildren(Welcome(false)).OfType<TextBlock>().Any(t => t.Text.Contains(Loc.T(K.History.Manage))),
            "The first welcome must explain local retention without repeating on every launch.");
        firstRun.ScreenshotHistoryEnabled = false;
        firstRun.RecordingHistoryLimit = 4;
        Require(CaptureHistoryWindow.RetentionHint(firstRun) == Loc.F(K.History.VideoLimit, 4),
            "When only recording history is on the notice must use its current limit.");
        var window = new CaptureHistoryWindow(restored, settings, _ => Task.FromResult(true));
        try
        {
            var root = (FrameworkElement)window.Content;
            root.Measure(new Size(810, 560));
            root.Arrange(new Rect(0, 0, 810, 560));
            var list = HistoryVisual<ListBox>(root)!;
            var filter = HistoryVisual<ComboBox>(root)!;
            Require(list.Items.Count == 2 && list.SelectedIndex == 0, "The window must populate and select without awaiting media.");
            filter.SelectedIndex = 2;
            Require(list.Items.Count == 1 && list.SelectedIndex == 0, "Filtering to recordings must preserve a usable selection.");
            ((DockPanel)root).Background = Theme.WindowBgSolidBrush;
            var recording = RenderIcons(root, 590, 360);
            BgraImage.SavePng(BgraImage.FromSource(recording)!, Path.Combine(_output, $"ux-history-recording-{lang}.png"));
            string shortcuts = Loc.T(K.History.Shortcuts);
            Require(Equals(list.ToolTip, shortcuts) && System.Windows.Automation.AutomationProperties.GetHelpText(list) == shortcuts &&
                !VisualChildren(root).OfType<TextBlock>().Any(t => t.Text == shortcuts),
                "Keep history commands available on hover and to screen readers without a repeated footer.");
            Require(VisualChildren(root).OfType<Button>().Any(button => Equals(button.Content, Loc.T(K.Common.CopyRecording))
                && button.Visibility == Visibility.Visible), "The video copy action must name the GIF format.");
            filter.SelectedIndex = 1;
            Require(VisualChildren(root).OfType<Button>().Any(button => Equals(button.Content, Loc.T(K.Common.Copy))),
                "The still image action must restore the normal copy label.");
        }
        finally { window.CloseImmediately(); }

        var empty = new CaptureHistory(Path.Combine(_output, "empty-history"), 1, 1);
        empty.ApplyLimits(1, 1).GetAwaiter().GetResult();
        bool shots = settings.Current.ScreenshotHistoryEnabled, clips = settings.Current.RecordingHistoryEnabled;
        settings.Mutate(s => s.ScreenshotHistoryEnabled = s.RecordingHistoryEnabled = true);
        var unused = new CaptureHistoryWindow(empty, settings, _ => Task.FromResult(true));
        try
        {
            var root = (FrameworkElement)unused.Content;
            ((DockPanel)root).Background = Theme.WindowBgSolidBrush;
            var image = RenderIcons(root, 590, 360);
            BgraImage.SavePng(BgraImage.FromSource(image)!, Path.Combine(_output, $"ux-history-empty-{lang}.png"));
            var controls = VisualChildren(root).OfType<StackPanel>().Single(p => Equals(p.Tag, "history-empty-controls"));
            Require(controls.Visibility == Visibility.Visible && controls.Children.OfType<Button>().Count() == 2
                && VisualChildren(root).OfType<TextBlock>().Any(t => t.Text.StartsWith(Loc.F(K.History.BothLimits, 20, 10))),
                "A new history must show local limits and direct links to both preferences.");
            settings.Mutate(s => s.ScreenshotHistoryEnabled = s.RecordingHistoryEnabled = false);
            Require(CaptureHistoryWindow.RetentionHint(settings.Current).Length == 0
                && VisualChildren(root).OfType<TextBlock>().Any(t => t.Text == Loc.T(K.History.EnableHint)),
                "With both types off the window must explain how to enable them.");
            settings.Mutate(s => s.ScreenshotHistoryEnabled = true);
            HistoryVisual<ComboBox>(root)!.SelectedIndex = 1;
            Require(VisualChildren(root).OfType<TextBlock>().Any(t => t.Text.Contains(Loc.T(K.History.Awaiting))
                && t.Text.Contains(Loc.F(K.History.StillLimit, 20))),
                "An enabled but empty archive should not ask the user to turn history on.");
            HistoryVisual<ComboBox>(root)!.SelectedIndex = 2;
            Require(VisualChildren(root).OfType<TextBlock>().Any(t => t.Text == Loc.T(K.History.NoClips)),
                "The recording filter must use its own collection state.");
        }
        finally
        {
            unused.CloseImmediately();
            settings.Mutate(s => { s.ScreenshotHistoryEnabled = shots; s.RecordingHistoryEnabled = clips; });
        }
    }

    static CapturedFrame HistoryFrame(byte alpha, double time) => new()
    {
        W = 2, H = 1, Bgra = [17, 63, 127, alpha, 9, 14, 129, 255], TimeMs = time
    };

    static void TestHdrHistory()
    {
        string directory = Path.Combine(_output, "hdr-history");
        short white = BitConverter.HalfToInt16Bits((Half)1);
        short highlight = BitConverter.HalfToInt16Bits((Half)10);
        short[] samples = [white, white, white, white, highlight, highlight, highlight, white];
        var frame = new CapturedFrame { W = 2, H = 1, Bgra = HistoryFrame(255, 0).Bgra, Hdr = new HdrImage(samples) };
        var history = new CaptureHistory(directory, 2, 1);
        history.AddStill(frame, alpha: false).GetAwaiter().GetResult();
        var entry = history.Entries.Single();
        string cache = Path.Combine(directory, entry.Id.ToString("N") + ".hdr");
        var restored = new CaptureHistory(directory, 2, 1);
        restored.ApplyLimits(2, 1).GetAwaiter().GetResult();
        entry = restored.Entries.Single();
        Require(entry.HasHdr && restored.ReadStill(entry).Hdr?.Rgba.SequenceEqual(samples) == true,
            "History must restore the original signed FP16 pixel data.");
        Require(restored.ReadStill(entry, includeHdr: false).Hdr == null, "An SDR read must skip the HDR file.");
        string export = Path.Combine(_output, "history-hdr.png");
        restored.SaveStillAsAsync(entry, SaveService.InspectTarget(export), default, hdr: true).GetAwaiter().GetResult();
        var png = File.ReadAllBytes(export);
        Require(png.AsSpan().IndexOf("cICP"u8) >= 0, "History HDR export must include HDR color signaling.");

        try
        {
            restored.SaveStillAsAsync(entry, SaveService.InspectTarget(export), new CancellationToken(true), hdr: true).GetAwaiter().GetResult();
            throw new InvalidOperationException("Canceled export did not throw.");
        }
        catch (OperationCanceledException) { }
        Require(File.ReadAllBytes(export).SequenceEqual(png), "Cancellation must preserve the previous destination file.");

        File.WriteAllBytes(cache, "NCH1"u8.ToArray());
        var fallback = restored.ReadStill(entry);
        Require(fallback.Hdr == null && fallback.Bgra.SequenceEqual(frame.Bgra), "A corrupted HDR cache must leave SDR intact.");
        File.Delete(cache);
        var missing = new CaptureHistory(directory, 2, 1);
        missing.ApplyLimits(2, 1).GetAwaiter().GetResult();
        Require(!missing.Entries.Single().HasHdr, "A missing HDR cache must be omitted from available formats.");

        missing.ApplyLimits(1, 1).GetAwaiter().GetResult();
        missing.AddStill(frame, alpha: false).GetAwaiter().GetResult();
        cache = Path.Combine(directory, missing.Entries.Single().Id.ToString("N") + ".hdr");
        Require(File.Exists(cache), "HDR cache must exist while its entry is retained.");
        missing.AddStill(HistoryFrame(255, 0), alpha: false).GetAwaiter().GetResult();
        Require(!File.Exists(cache), "History eviction must delete the HDR cache as well.");

        var raw = new CapturedFrame { W = 16, H = 8, TimeMs = 40, Bgra = new byte[16 * 8 * 4],
            Hdr = new HdrImage(Enumerable.Range(0, 16 * 8 * 4).Select(value => (short)value).ToArray()) };
        var crop = Drawing.Bake.CropFrame(raw, 5, 0, 8, 8);
        Require(crop.TimeMs == 40 && crop.Hdr?.Rgba[32] == raw.Hdr.Rgba[84],
            "Editor cropping must retain HDR samples at the exact same coordinates and preserve time.");

        Directory.CreateDirectory(SettingsService.Dir);
        string CacheFile() => Path.Combine(SettingsService.Dir, $"resident-still-{Guid.NewGuid():N}.fcf.hdr");
        string stale = CacheFile(), retained = CacheFile(), recent = CacheFile();
        foreach (var path in new[] { stale, retained, recent }) File.WriteAllBytes(path, []);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-2));
        File.SetLastWriteTimeUtc(retained, DateTime.UtcNow.AddDays(-2));
        CaptureController.SweepUnreferencedStills([retained]);
        Require(!File.Exists(stale) && File.Exists(retained) && File.Exists(recent),
            "Startup cleanup must only remove unreferenced expired HDR files.");
    }

    static CapturedSequence HistorySequence(IReadOnlyList<CapturedFrame> frames) => new()
    {
        Frames = frames, Fps = 25, Region = new RectI(0, 0, 2, 1), MonitorBounds = new RectI(0, 0, 1280, 720)
    };

    static T? HistoryVisual<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (HistoryVisual<T>(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }
}
