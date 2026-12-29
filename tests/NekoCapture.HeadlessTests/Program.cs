using System.IO;
using NekoCapture.Core;

namespace NekoCapture.HeadlessTests;

/// <summary>在控制台执行合成输入、捕获数据和导出检查。</summary>
static partial class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args is not [.., "--test-desktop", var desktop])
                return BackgroundDesktop.Launch(clipboard: args is ["--clipboard-station"]);
            BackgroundDesktop.Verify(desktop);
            args = args[..^2];
            if (args is ["--clipboard-station"]) BackgroundDesktop.PrepareClipboard(desktop);
            if (args is not ["--list"]) Console.WriteLine($"Verified isolated desktop {desktop}");
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Cannot isolate the test process. {error.Message}");
            return 3;
        }
        return RunChecks(args);
    }

    static int RunChecks(string[] args)
    {
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var checks = new (string Name, Action Run)[]
        {
            ("trigger-hold", TestHold),
            ("hotkey-boost", TestHotkeyBoost),
            ("trace-writes", TestTraceWrites),
            ("picker-timing", TestPickerTiming),
            ("resident-idle", TestResidentIdle),
            ("recording-route", TestRecordingRoute),
            ("behavior-presets", TestPresets),
            ("tray-clicks", TestTrayClicks),
            ("behavior-events", TestBehaviorEvents),
            ("behavior-editing", TestBehaviorEditing),
            ("settings-storage", TestSettingsStorage),
            ("settings-disclosure", TestSettingsDisclosure),
            ("settings-search", TestSettingsSearch),
            ("settings-workflows", TestSettingsWorkflows),
            ("behavior-navigation", TestBehaviorNavigation),
            ("settings-input", TestSettingsInput),
            ("shortcut-input", TestShortcutInput),
            ("settings-custom-colors", TestSettingsCustomColors),
            ("settings-page-motion", TestSettingsPageMotion),
            ("color-format-motion", TestColorFormatMotion),
            ("chain-drag-layout", TestChainDragLayout),
            ("svg-icons", TestSvgIcons),
            ("editor-workspace-motion", TestEditorWorkspaceMotion),
            ("editor-output-feedback", TestEditorOutputFeedback),
            ("editor-timeline", TestEditorTimeline),
            ("editor-crop", TestEditorCrop),
            ("editor-ocr", TestEditorOcr),
            ("editor-gestures", TestEditorGestures),
            ("editor-input", TestEditorInput),
            ("mosaic-privacy", TestMosaicPrivacy),
            ("capture-feedback", TestCaptureFeedback),
            ("pin-interactions", TestPinInteractions),
            ("recording-fps", TestFps),
            ("record-export", TestRecordExport),
            ("frame-store", TestFrameStore),
            ("capture-history", TestCaptureHistory),
            ("scroll-stitch", TestScrollStitch),
            ("image-output", TestImageOutput),
            ("safe-save", TestSafeSave),
            ("control-border-crop", TestControlBorderCrop),
            ("control-matte", CheckControlMatte),
            ("control-contours", CheckControlContours),
            ("clipboard-wire", TestClipboardWire),
            ("clipboard-formats", TestClipboardFormats),
            ("ocr-result", TestOcrResult),
            ("ocr-shortcut", TestOcrShortcut),
            ("ocr-selection", TestOcrSelection),
            ("ocr-overlay-layout", TestOcrOverlayLayout),
            ("ocr-settings", TestOcrSettings),
            ("update-card-layout", TestUpdateCardLayout),
            ("update-delta", TestUpdateDelta),
            ("guide-layout", TestGuideLayout),
            ("picker-startup", TestPickerStartup),
            ("picker-hdr-snapshot", TestPickerHdrSnapshot),
            ("hdr-png", TestHdrPng),
            ("hdr-history", TestHdrHistory),
            ("picker-border-drag", TestPickerBorderDrag),
            ("picker-drag-release", TestPickerDragRelease),
        };
        if (args is ["--list"])
        {
            foreach (var (name, _) in checks) Console.WriteLine(name);
            return 0;
        }
        if (args is ["--clipboard-station"]) checks = [("--clipboard-station", TestClipboardStation)];
        if (args is ["--video-export"]) checks = [("--video-export", () => CheckEditorOutputFeedback(video: true))];
        var selected = args.Length == 0 ? checks : checks.Where(check => args.Contains(check.Name, StringComparer.Ordinal)).ToArray();
        if (args.Any(name => !checks.Any(check => check.Name == name)))
        {
            Console.Error.WriteLine("Unknown check. Use --list to see available checks.");
            return 2;
        }

        _output = CreateOutputDirectory();
        Environment.SetEnvironmentVariable("TEMP", _output);
        Environment.SetEnvironmentVariable("TMP", _output);
        Environment.SetEnvironmentVariable("NC_SETTINGS_DIR", Path.Combine(_output, "profile"));
        Environment.SetEnvironmentVariable("NC_TRACE_FILE", Path.Combine(_output, "trace.log"));
        Environment.SetEnvironmentVariable("NC_TRACE_KEYS", null);
        int failed = 0;
        foreach (var (name, run) in selected)
        {
            try
            {
                try { run(); }
                finally { BackgroundDesktop.AssertIdle(); }
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex) { failed++; Console.Error.WriteLine($"FAIL {name}{Environment.NewLine}{ex}"); }
        }
        Console.WriteLine($"{selected.Length - failed}/{selected.Length} passed. Output: {_output}");
        return failed == 0 ? 0 : 1;
    }

    static string _output = null!;

    static string CreateOutputDirectory()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "NekoCapture.slnx"))) root = root.Parent;
        if (root == null) throw new InvalidOperationException("Run from the repository build output.");
        return Directory.CreateDirectory(Path.Combine(root.FullName, "test-out", "headless", Guid.NewGuid().ToString("N"))).FullName;
    }

    static void InBothLanguages(Action check)
    {
        string previous = Loc.IsEnglish ? Loc.PrefEn : Loc.PrefZh;
        try
        {
            foreach (string language in new[] { Loc.PrefZh, Loc.PrefEn })
            {
                Loc.Apply(language);
                check();
            }
        }
        finally { Loc.Apply(previous); }
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
