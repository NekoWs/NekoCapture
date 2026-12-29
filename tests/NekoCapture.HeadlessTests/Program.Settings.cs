using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Native;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

/// <summary>验证隔离配置落盘和使用指南的离屏排版。</summary>
static partial class Program
{
    static void TestSettingsStorage()
    {
        var defaults = JsonSerializer.Deserialize<AppSettings>("{}")!;
        Require(defaults.RecordFormat == RecordFormat.WebM && defaults.FollowMonitorRefresh && defaults.TargetVideoBitrateMbps == null,
            "Missing recording settings must use WebM, follow the display refresh rate, and adjust bitrate automatically.");
        var implicitDefault = JsonSerializer.Deserialize<AppSettings>("""{"VideoBitrateMbps":40}""")!;
        var custom = JsonSerializer.Deserialize<AppSettings>("""{"VideoBitrateMbps":12}""")!;
        Require(implicitDefault.TargetVideoBitrateMbps == null && custom.TargetVideoBitrateMbps == 12,
            "Profiles without a mode must keep custom targets while adopting automatic bitrate for the default.");
        implicitDefault.TargetVideoBitrateMbps = 40;
        Require(implicitDefault.Clone().TargetVideoBitrateMbps == 40, "An explicit 40 Mbps selection must survive serialization.");
        custom.TargetVideoBitrateMbps = null;
        Require(custom.Clone().TargetVideoBitrateMbps == null, "Selecting automatic must override the stored manual value.");
        Require(!defaults.RecordWindowClean,
            "A profile without a window-only choice must record the selected screen region.");
        var previousProfile = JsonSerializer.Deserialize<AppSettings>(
            """{"ShowRecordingIndicator":false,"ShowRecordingBorder":false,"Fps":60}""")!;
        Require(!previousProfile.ShowRecordingBorder && previousProfile.Fps == 60 && previousProfile.TargetVideoBitrateMbps == null
            && !JsonSerializer.Serialize(previousProfile).Contains("ShowRecordingIndicator", StringComparison.Ordinal),
            "The retired REC setting must be ignored while the outline and frame rate still load.");
        var settings = new SettingsService();
        Require(new[] { defaults, previousProfile, settings.Current }.All(s => s.ScreenshotHistoryEnabled && s.RecordingHistoryEnabled
            && s.ScreenshotHistoryLimit == 20 && s.RecordingHistoryLimit == 10),
            "New settings and missing history fields must retain 20 screenshots and 10 recordings by default.");
        var shotsOff = JsonSerializer.Deserialize<AppSettings>("""{"ScreenshotHistoryEnabled":false}""")!;
        var recordingsOff = JsonSerializer.Deserialize<AppSettings>("""{"RecordingHistoryEnabled":false}""")!;
        Require(!shotsOff.ScreenshotHistoryEnabled && shotsOff.RecordingHistoryEnabled &&
            recordingsOff.ScreenshotHistoryEnabled && !recordingsOff.RecordingHistoryEnabled,
            "A missing history field must not undo an explicit choice for the other type.");
        settings.Mutate(value => value.ScreenshotHistoryEnabled = value.RecordingHistoryEnabled = false);
        Require(new SettingsService().Current is { ScreenshotHistoryEnabled: false, RecordingHistoryEnabled: false },
            "Both history choices must stay off when loaded from disk.");
        settings.Mutate(value => value.ScreenshotHistoryEnabled = value.RecordingHistoryEnabled = true);
        Require(defaults.HotkeyBoost && previousProfile.HotkeyBoost && settings.Current.HotkeyBoost,
            "快捷键呼出加速应在新配置和未指定该选项的已有配置中默认开启。");
        Require(Path.GetFullPath(SettingsService.FilePath) == Path.Combine(_output, "profile", "settings.json"),
            "Settings must be written to the isolated test profile.");
        string? instance = Environment.GetEnvironmentVariable("NC_RESIDENT_INSTANCE");
        try
        {
            Environment.SetEnvironmentVariable("NC_RESIDENT_INSTANCE", null);
            Require(ResidentBridge.UiMutexName == @"Local\NekoCapture.SingleInstance" && ResidentBridge.UiSinkName == "NekoCapture.MessageSink",
                "The standard standalone instance names must remain compatible.");
            Environment.SetEnvironmentVariable("NC_RESIDENT_INSTANCE", "UiCheck");
            Require(ResidentBridge.UiMutexName.EndsWith(".Standalone.UiCheck", StringComparison.Ordinal)
                && ResidentBridge.UiSinkName.EndsWith(".Standalone.UiCheck", StringComparison.Ordinal),
                "Isolated settings windows must not forward startup requests to another instance.");
        }
        finally { Environment.SetEnvironmentVariable("NC_RESIDENT_INSTANCE", instance); }
        Require(!settings.Current.TrimControlBorder && !previousProfile.TrimControlBorder,
            "Border cropping must be opt-in for new and existing profiles.");
        Require(!settings.Current.DragPreviewBorder && !previousProfile.DragPreviewBorder,
            "Dragging preview borders must be opt-in for new and existing profiles.");
        settings.Mutate(value =>
        {
            value.UiLanguage = Loc.PrefEn;
            value.HotkeyBoost = false;
            value.SnapDwellMs = 135;
            value.TrimControlBorder = true;
            value.DragPreviewBorder = true;
            value.Fps = 60;
            value.FollowMonitorRefresh = false;
            value.RecordFormat = RecordFormat.Gif;
            value.TargetVideoBitrateMbps = 72;
            value.ShowRecordingBorder = false;
            value.RecordWindowClean = true;
        });
        var restored = new SettingsService().Current;
        Require(!restored.HotkeyBoost, "关闭快捷键呼出加速后重新读取配置应保持关闭。");
        Require(restored.UiLanguage == Loc.PrefEn && restored.SnapDwellMs == 135 && restored.TrimControlBorder && restored.Fps == 60,
            "Settings changed after writing and reloading the profile.");
        Require(restored.DragPreviewBorder, "The preview border setting must be persisted.");
        Require(restored.RecordFormat == RecordFormat.Gif && !restored.FollowMonitorRefresh && restored.TargetVideoBitrateMbps == 72,
            "Explicit recording format, frame rate and bitrate must survive reloading.");
        foreach (var invalidBitrate in new[] { (Input: 0, Expected: 1), (Input: 999, Expected: 200) })
        {
            var bounded = new AppSettings { VideoBitrateMbps = invalidBitrate.Input };
            bounded.Normalize();
            Require(bounded.VideoBitrateMbps == invalidBitrate.Expected, "Stored recording bitrate must stay within range.");
        }
        foreach (var (format, alpha, mediaFoundation) in new[]
                 {
                     (VideoFormat.Mp4, false, false), (VideoFormat.Mp4, false, true),
                     (VideoFormat.WebM, false, false), (VideoFormat.WebM, true, false),
                 })
        {
            string arguments = VideoEncoder.BuildArgs(1920, 1080, 60, format, "test-video",
                alpha, mediaFoundation, restored.TargetVideoBitrateMbps);
            Require(arguments.Contains(" -b:v 72000000 ", StringComparison.Ordinal) &&
                    arguments.Split(" -b:v ").Length == 2 && !arguments.Contains(" -crf "),
                "Each FFmpeg encoder must receive the chosen bitrate exactly once, without automatic quality control.");
        }
        Require(!restored.ShowRecordingBorder, "The outline setting must be persisted.");
        Require(restored.RecordWindowClean, "An explicit window-only choice must be preserved.");

        restored.Gestures.TriggerRevision = 1;
        RemoveHistory(restored.Gestures.Bindings, restored.Gestures.Graph);
        RemoveHistory(restored.Gestures.CustomScheme!.Bindings, restored.Gestures.CustomScheme.Graph);
        var foreign = restored.Gestures.Graph.Add(GestureActions.HelpOpen);
        foreign.Id = BehaviorPresets.History + ".2.node";
        restored.Gestures.Graph.Flows.Add(new BehaviorFlow { Id = BehaviorPresets.History, Steps = [foreign.Id] });
        restored.Gestures.Bindings.Add(new GestureBindingDto
        {
            Id = BehaviorPresets.History, EntryId = BehaviorPresets.History, Chord = "Ctrl+F7",
        });
        string danglingEntry = BehaviorPresets.History + ".1";
        restored.Gestures.Bindings.Add(new GestureBindingDto
        {
            Id = "user.missingTarget", EntryId = danglingEntry, Chord = "Ctrl+F8",
        });
        File.WriteAllText(SettingsService.FilePath, JsonSerializer.Serialize(restored));
        var upgraded = new SettingsService();
        var current = upgraded.Current.Gestures;
        var history = current.Bindings.Single(binding => binding.Chord == BehaviorPresets.HistoryChord);
        Require(history.Id == BehaviorPresets.History + ".3" && history.EntryId == history.Id
            && current.FlowActions(history.EntryId).SequenceEqual(new[] { GestureActions.OpenHistory }),
            "Loading old settings with a history ID collision must add a distinct trigger that opens history.");
        var original = current.Bindings.Single(binding => binding.Id == BehaviorPresets.History);
        Require(original.Chord == "Ctrl+F7" && current.FlowActions(original.EntryId).SequenceEqual(new[] { GestureActions.HelpOpen })
            && current.Graph.Flow(danglingEntry) == null,
            "Migration must preserve the old binding and avoid reconnecting the dangling binding.");
        var persisted = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsService.FilePath))!;
        Require(persisted.Gestures.TriggerRevision == GestureConfig.CurrentTriggerRevision
            && persisted.Gestures.Bindings.Any(binding => binding.Id == history.Id),
            "The settings file must record the completed history shortcut migration.");
        current.Bindings.Remove(history);
        upgraded.Save(upgraded.Current);
        Require(new SettingsService().Current.Gestures.Bindings.All(binding => binding.Id != history.Id),
            "A history shortcut deleted in settings must stay deleted after reloading.");
    }

    static void TestSettingsSearch()
    {
        var settings = new SettingsWindow(SettingsService.Shared ?? new SettingsService(), animateEntrance: false);
        try
        {
            settings.Build("overview");
            var root = (FrameworkElement)settings.Content;
            RenderIcons(root, 820, 660);
            var search = VisualChildren(root).OfType<TextBox>().Single(field =>
                AutomationProperties.GetName(field) == Loc.T(K.SettingsNavigation.Search));
            Require(settings.SearchTarget(0) == null, "An empty query must leave the page alone.");
            foreach (string query in new[] { "抢占", "快捷键呼出加速", "priority" })
            {
                search.Text = query;
                Require(settings.SearchTarget(0) is Button, $"应能搜索快捷键呼出加速选项 {query}。");
            }
            search.Text = "OCR";
            Require(settings.SearchTarget(-1) == search && settings.SearchTarget(0) is Button first
                && settings.SearchTarget(1) is Button second && first != second && settings.SearchTarget(1000) == null,
                "Result navigation must provide adjacent matches and a route back to the search field.");
            search.Text = "NoSuchSetting123456789";
            Require(settings.SearchTarget(0) == null, "The empty result hint must not be a keyboard destination.");
            search.Clear();
            Require(settings.SearchTarget(-1) == null && new WindowInteropHelper(settings).Handle == IntPtr.Zero,
                "Clearing a search must restore the page without activating a window.");
        }
        finally { settings.Close(); }
    }

    static void TestSettingsCustomColors()
    {
        var settings = SettingsService.Shared ?? new SettingsService();
        string language = Loc.IsEnglish ? Loc.PrefEn : Loc.PrefZh;
        try
        {
            foreach (bool dark in new[] { false, true })
            {
                Loc.Apply(dark ? Loc.PrefEn : Loc.PrefZh);
                Theme.Apply(dark ? "dark" : "light", settings.Current.Accent);
                var window = new SettingsWindow(settings, animateEntrance: false);
                try
                {
                    window.Build(dark ? "palette" : "theme");
                    var root = (FrameworkElement)window.Content;
                    RenderIcons(root, 820, 660);
                    Button Tab(Str name) => VisualChildren(root).OfType<Button>().Single(button =>
                        Equals(button.Tag, "settings-tab") && AutomationProperties.GetName(button) == Loc.T(name));
                    var entry = dark ? VisualChildren(root).OfType<Button>().Single(button =>
                        !Equals(button.Tag, "settings-tab") && AutomationProperties.GetName(button) == Loc.T(K.SettingsNavigation.Colors))
                        : Tab(K.SettingsNavigation.Colors);
                    Click(entry);
                    var image = RenderIcons(root, 820, 660);
                    BgraImage.SavePng(BgraImage.FromSource(image)!, Path.Combine(_output, $"settings-colors-{(dark ? "dark" : "light")}.png"));
                    var page = VisualChildren(root).OfType<StackPanel>().Single(panel => Equals(panel.Tag, "colors"));
                    var title = VisualChildren(page).OfType<TextBlock>().Single(text => text.Text == Loc.T(K.Palette.SampleWindow));
                    var icon = VisualChildren(page).OfType<SvgIcon>().Single(item => Equals(item.Tag, "palette-part:Accent"));
                    Require(page.Visibility == Visibility.Visible && title.ActualWidth > 0 && Equals(title.Tag, "palette-part:Text"),
                        "Custom colors must open with an editable sample title.");
                    Require(icon.IsHitTestVisible && (icon.Foreground as SolidColorBrush)?.Color == Theme.Accent,
                        "The sample title icon must expose the accent color for editing.");
                    var preview = Color.FromRgb(23, 116, 193);
                    Theme.SetCustom("Text", dark, preview);
                    Require((title.Foreground as SolidColorBrush)?.Color == preview,
                        "The sample title must repaint when the text color changes.");
                    Click(Tab(K.Common.Palette));
                    Click(Tab(K.SettingsNavigation.Colors));
                    Require(page.Visibility == Visibility.Visible && (title.Foreground as SolidColorBrush)?.Color == preview,
                        "Returning to custom colors must keep the preview available.");
                }
                finally { window.Close(); }
            }
        }
        finally
        {
            Loc.Apply(language);
            settings.Current.ApplyPalette();
        }
    }

    static void TestSettingsDisclosure()
    {
        var disclosure = Fluent.Revealable(new Border { Height = 40 });
        var panel = new StackPanel();
        panel.Children.Add(disclosure);
        var size = new Size(320, 160);
        panel.Measure(size);
        panel.Arrange(new Rect(size));

        Fluent.Reveal(disclosure);
        Fluent.Conceal(disclosure);
        Require(disclosure.Visibility == Visibility.Collapsed && disclosure.Opacity == 0,
            "Closing a disclosure before its first arrange must keep it collapsed.");

        Fluent.RevealOpen(disclosure);
        panel.Measure(size);
        panel.Arrange(new Rect(size));
        Fluent.Conceal(disclosure);
        Fluent.Reveal(disclosure);
        Require(disclosure.Visibility == Visibility.Visible && disclosure.ActualHeight == 40 && disclosure.Opacity == 1,
            "Reopening a disclosure must start at its currently displayed height and opacity.");
    }

    static void TestGuideLayout()
    {
        _ = SettingsService.Shared ?? new SettingsService();
        foreach (var (language, theme) in new[] { (Loc.PrefZh, "dark"), (Loc.PrefEn, "light") })
        {
            Loc.Apply(language);
            Theme.Apply(theme, "");
            var guide = HelpWindow.CreateForCapture();
            try
            {
                var root = (FrameworkElement)guide.Content;
                var size = new Size(guide.Width, guide.Height);
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();
                var buttons = VisualChildren(root).OfType<Button>().Where(button =>
                    Equals(button.Content, Loc.T(K.Help.PrevArrow)) || Equals(button.Content, Loc.T(K.Help.NextArrow))).ToArray();
                Require(buttons.Length == 2 && buttons.All(button => button.ActualWidth > 0 && button.ActualHeight > 0)
                    && buttons.Count(button => button.IsEnabled) == 1, "Guide navigation buttons must fit and expose their enabled state.");
                var chords = VisualChildren(root).OfType<WrapPanel>().First(panel => panel.Children.Count > 1);
                Require(chords.Children.Cast<FrameworkElement>().All(child =>
                    VisualTreeHelper.GetOffset(child).X + child.ActualWidth <= chords.ActualWidth + 0.5),
                    "Shortcut groups must stay within the key column.");
                var image = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                image.Render(root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(_output, $"guide-{language}.png"));
                encoder.Save(file);
                var title = VisualChildren(root).OfType<TextBlock>().Single(text => text.FontSize == 21);
                var initialTitle = title.TranslatePoint(new Point(), root);
                var previous = buttons.Single(button => Equals(button.Content, Loc.T(K.Help.PrevArrow)));
                var next = buttons.Single(button => Equals(button.Content, Loc.T(K.Help.NextArrow)));
                bool hasBehaviorGuide = false;
                for (int step = 0; step < 20 && Equals(next.Content, Loc.T(K.Help.NextArrow)); step++)
                {
                    Click(next);
                    root.Measure(size);
                    root.Arrange(new Rect(size));
                    root.UpdateLayout();
                    if (VisualChildren(root).OfType<Button>().FirstOrDefault(b => Equals(b.Tag, "guide-behaviors")) is { } link)
                    {
                        hasBehaviorGuide = true;
                        Require(!guide.Topmost && link.ActualWidth > 0 && link.IsEnabled,
                            "Opening behavior settings should not leave the guide above the target window.");
                        var page = RenderIcons(root, (int)size.Width, (int)size.Height);
                        BgraImage.SavePng(BgraImage.FromSource(page)!, Path.Combine(_output, $"ux-guide-{language}.png"));
                    }
                    var currentTitle = title.TranslatePoint(new Point(), root);
                    Require(Math.Abs(currentTitle.Y - initialTitle.Y) < 0.5 && currentTitle.X == initialTitle.X,
                        $"Changing guide pages must keep the introduction anchored ({language}): {initialTitle} to {currentTitle}.");
                }
                Require(hasBehaviorGuide, "The behavior example must include a link to its settings page.");
                Require(Equals(next.Content, Loc.T(K.Common.Done)), "The guide must reach the final step.");
                for (int step = 0; step < 20 && previous.IsEnabled; step++) Click(previous);
                Require(!previous.IsEnabled, "The guide must return to the opening step.");
                Require(new WindowInteropHelper(guide).Handle == IntPtr.Zero && !guide.IsVisible,
                    "The offscreen guide must not create a native window.");
            }
            finally { guide.Close(); }
        }
    }

    static void TestPickerStartup()
    {
        var monitor = new MonitorInfo("Synthetic", new RectI(0, 0, 320, 200), true);
        var picker = new RegionPickerWindow(monitor, existing: null, magnifier: true, freeze: true, warmup: true);
        try
        {
            picker.PrepareHidden();
            var hwnd = new WindowInteropHelper(picker).Handle;
            Require(hwnd != IntPtr.Zero && !Win32.IsWindowVisible(hwnd) && !picker.IsVisible,
                "Prewarming must keep the native and WPF picker hidden.");
            Require(!HotkeyManager.PickerActive && !picker.IsMouseCaptured && picker.FrozenFrame == null,
                "Prewarming must not start a capture session or take input.");
            picker.PrepareReopen(new RectI(1, 2, 100, 80), true, true);
            Require(!picker.IsVisible && !Win32.IsWindowVisible(hwnd) && !HotkeyManager.PickerActive
                && !picker.IsMouseCaptured && picker.FrozenFrame == null && picker.RecordMode,
                "并行重置隐藏选区时不能抢先接管输入、显示窗口或抓屏。");
            var frame = Frame(320, 200, 0);
            var source = BgraImage.ToSource(frame);
            var capture = new RunContext { Frozen = frame, FrozenOrigin = new RectI(-320, 0, 320, 200),
                Region = new RectI(-200, 10, 200, 190) };
            Require(CaptureController.CanCropImmediately(capture, true) && !CaptureController.CanCropImmediately(capture, false),
                "只有直接裁切定格帧的下一步可以省去遮罩退出等待。");
            capture.Window = new IntPtr(1);
            Require(!CaptureController.CanCropImmediately(capture, true), "窗口捕获仍需等遮罩隐藏。");
            capture.Window = IntPtr.Zero;
            capture.RecordMode = true;
            Require(!CaptureController.CanCropImmediately(capture, true), "录制分支必须等待遮罩隐藏。");
            capture.RecordMode = false;
            capture.Region = new RectI(-200, 10, 201, 190);
            Require(!CaptureController.CanCropImmediately(capture, true), "越界回退不能跳过等待。");
            Require(!picker.CanReuse(null) && picker.CanReuse(source),
                "An opaque picker needs a valid frozen frame before it can be shown.");
            picker.SetFrame(frame, source);
            var images = VisualChildren((DependencyObject)picker.Content).OfType<Image>().ToArray();
            var background = images.Single(image => ReferenceEquals(image.Source, source));
            var loupe = images.Single(image => RenderOptions.GetBitmapScalingMode(image) == BitmapScalingMode.NearestNeighbor);
            loupe.Source = new CroppedBitmap(source, new Int32Rect(10, 10, 15, 15));
            picker.ReleaseFrame();
            Require(picker.FrozenFrame == null && background.Source == null && loupe.Source == null,
                "空闲选区必须同时释放背景、放大镜裁片和定格帧。");
            picker.PrepareHidden();
            Require(new WindowInteropHelper(picker).Handle == hwnd && !Win32.IsWindowVisible(hwnd)
                && !HotkeyManager.PickerActive && !picker.IsMouseCaptured,
                "释放大图后应复用隐藏窗口，且不能接管输入。");
        }
        finally { picker.Close(); }
    }

    static IEnumerable<DependencyObject> VisualChildren(DependencyObject element)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            yield return child;
            foreach (var descendant in VisualChildren(child)) yield return descendant;
        }
    }
}
