using System.Windows.Controls;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>设置页目录与兼容入口，设置内容按需创建。</summary>
public sealed partial class SettingsWindow
{
    private sealed record SettingsPage(string Id, string? Parent, string Root, Str Title, Str Summary,
        string Icon, int Category, Action<StackPanel> Build, Func<string>? Name = null)
    {
        /// <summary>当前语言或用户自定义的页名。</summary>
        public string Label => Name?.Invoke() ?? Loc.T(Title);
    }

    private readonly Dictionary<string, SettingsPage> _settingsPages = new();
    private readonly Dictionary<string, StackPanel> _settingsBodies = new();
    private readonly Dictionary<string, double> _settingsScroll = new();
    private readonly Dictionary<string, string> _settingsLastTab = new();
    private readonly List<string> _settingsTrail = new();
    private string _currentSettingsPage = "";
    private string _flowReturnPage = "behaviors";

    /// <summary>根 → 点进来落在哪一页；子页不单独出现在导航里。</summary>
    private static readonly Dictionary<string, string> SettingsLanding = new()
    {
        ["overview"] = "overview", ["hotkeys"] = "hotkeys", ["tray"] = "tray", ["capture"] = "selection", ["record"] = "record-start",
        ["appearance"] = "theme", ["system"] = "startup", ["about"] = "about",
    };

    /// <summary>根 → 页内分页条上的页，按声明顺序排列。</summary>
    private readonly Dictionary<string, List<string>> _settingsTabsOf = new();

    /// <summary>页标识的别名：搜索、外部跳转与脚本参数都还能落在对的地方。</summary>
    private static readonly Dictionary<string, string> SettingsAliases = new()
    {
        ["system"] = "startup", ["codecs"] = "record-export", ["output"] = "files", ["editor"] = "editing",
    };

    /// <summary>分类序号 → 这一类的落地页：改主题重建、外部下标与页名兜底都按它停页。
    /// 表就是页目录本身，新增一类页不必再维护第二份映射。</summary>
    /// <param name="category">分页的分类序号。</param>
    /// <returns>页标识；这一类还没登记页时回第一页。</returns>
    private string LandingForCategory(int category)
        => category < 0 ? "overview" : _settingsPages.Values.FirstOrDefault(page => page.Category == category)?.Id ?? "overview";

    /// <summary>把外部给的页名或下标换成本窗当前的页标识：先认页名，再认别名与左侧根，最后按类别兜底。</summary>
    /// <param name="page">页标识、别名、左侧根名、脚本沿用的页名或分页序号。</param>
    /// <returns>现用的页标识。</returns>
    private string ResolveSettingsPage(string? page)
    {
        if (page != null && _settingsPages.ContainsKey(page)) return page;
        if (page != null && SettingsAliases.TryGetValue(page, out var alias)) return alias;
        if (page != null && SettingsLanding.TryGetValue(page, out var landing)) return landing;
        return LandingForCategory(ParsePage(page));
    }

    private void InitializeSettingsCatalog()
    {
        void Page(string id, string? parent, string root, Str title, Str summary, string iconId, int category,
            Action<StackPanel> build, Func<string>? name = null)
        {
            _settingsPages[id] = new(id, parent, root, title, summary, iconId, category, build, name);
            if (!_settingsTabsOf.TryGetValue(root, out var list)) _settingsTabsOf[root] = list = new();
            if (!IsDetailPage(id) && !list.Contains(id)) list.Add(id);   // 行为详情不是分页条上的兄弟页
        }
        Page("overview", null, "overview", K.SettingsNavigation.Overview, Str.Empty, "home", -1, BuildSettingsOverview);
        Page("hotkeys", null, "hotkeys", K.Settings.Hotkeys, K.SettingsNavigation.HotkeysHint, "keyboard", 0, BuildHotkeys);
        Page("behaviors", "hotkeys", "hotkeys", K.Behaviors.Title, K.SettingsNavigation.SharedHint, "workflow", 1, BuildSharedBehaviorList);
        Page("presets", "hotkeys", "hotkeys", K.SettingsNavigation.Presets, K.SettingsNavigation.PresetsHint, "presets", 0,
            p => p.Children.Add(BuildBehaviorPresets()));
        Page("ui-keys", "hotkeys", "hotkeys", K.SettingsNavigation.UiKeys, K.SettingsNavigation.UiKeysHint, "keyboard", 0, BuildInterfaceKeys);
        Page("new-behavior", "behaviors", "hotkeys", K.Behaviors.Add, Str.Empty, "workflow", 1, BuildBehaviorChooser);
        Page("flow", "behaviors", "hotkeys", K.SettingsNavigation.Execute, K.SettingsNavigation.ExecuteHint, "workflow", 1,
            BuildBehaviors, () => _settings.Current.Gestures.Graph.Flow(_behaviorFlow) is { } flow
            ? _settings.Current.Gestures.FlowName(flow) : Loc.T(K.Behaviors.Title));
        Page("tray", null, "tray", K.Tray.Title, K.SettingsNavigation.TrayHint, "tray", 11, BuildTrayPage);
        Page("selection", null, "capture", K.SettingsNavigation.Selection, K.SettingsNavigation.SelectionHint, "crop", 2, BuildSelectionSettings);
        Page("feedback", "selection", "capture", K.SettingsNavigation.Feedback, K.SettingsNavigation.FeedbackHint, "feedback", 2, BuildCaptureFeedback);
        Page("editing", "selection", "capture", K.SettingsNavigation.Editing, K.SettingsNavigation.EditingHint, "edit", 5, p =>
        {
            p.Children.Add(ToggleRow("palette", Loc.T(K.Settings.RememberTheLastToolColor), Loc.T(K.Settings.ClosingTheEditorRemembers),
                _settings.Current.RememberEditorTools, v => _settings.Mutate(s => s.RememberEditorTools = v)));
            Cardify(p);
        });
        Page("ocr", "selection", "capture", K.SettingsNavigation.Recognition, K.SettingsNavigation.OcrHint, "recognize-text", 5, p =>
        {
            BuildOcrSettings(p);
            p.Children.Add(ToggleRow("recognize-text", Loc.T(K.Settings.ShowTheResultWindowAfter), Loc.T(K.Settings.AfterASuccessfulRecognition),
                _settings.Current.OcrShowResult, v => _settings.Mutate(s => s.OcrShowResult = v)));
            Cardify(p);
        });
        Page("pin", "selection", "capture", K.Common.Pin, K.SettingsNavigation.PinHint, "pin", 6, p =>
        {
            p.Children.Add(ToggleRow("pin", Loc.T(K.Settings.PinSnapping), Loc.T(K.Settings.DraggingAPinSnapsIt),
                _settings.Current.PinSnapEdges, v => _settings.Mutate(s => s.PinSnapEdges = v)));
            Cardify(p);
        });
        Page("files", "selection", "capture", K.SettingsNavigation.Files, K.SettingsNavigation.FilesHint, "folder", 4, p =>
        {
            p.Children.Add(ToggleRow("save", Loc.T(K.Settings.PreferHdrPng), Loc.T(K.Settings.PreferHdrPngTip),
                _settings.Current.PreferHdrPng, v => _settings.Mutate(s => s.PreferHdrPng = v)));
            var copies = Fluent.Revealable(UiNote(Loc.T(K.SettingsNavigation.CopiesHelp)), slidePx: 0);
            if (_settings.Current.AutoSaveCopy) Fluent.RevealOpen(copies);
            p.Children.Add(ToggleRow("save", Loc.T(K.Settings.AutoSaveACopy), Loc.T(K.Settings.AfterACaptureOnTop),
                _settings.Current.AutoSaveCopy, v =>
                {
                    _settings.Mutate(s => s.AutoSaveCopy = v);
                    SetDependentSettings(copies, v);
                }));
            p.Children.Add(copies);
            Cardify(p);
            var folder = SectionHeader(Loc.T(K.Settings.SaveFolderAutoSavedCopies));
            folder.ToolTip = Loc.T(K.SettingsNavigation.SharedFiles);
            p.Children.Add(folder);
            p.Children.Add(SettingsCard(PathRow()));
        });
        Page("screenshot-history", "selection", "capture", K.Common.ScreenshotHistory, K.SettingsNavigation.ScreenshotHistoryHint,
            "capture", 2, BuildScreenshotHistorySettings);
        Page("record-start", null, "record", K.Common.RecordStartLabel, K.SettingsNavigation.RecordStartHint, "start-recording", 3, p =>
        {
            p.Children.Add(ToggleRow("start-recording", Loc.T(K.Settings.StartRecordingAfterSelecting), Loc.T(K.Settings.StartRecordingAfterSelectingTip),
                _settings.Current.RecordNeedsStartClick, v => _settings.Mutate(s => s.RecordNeedsStartClick = v)));
            Cardify(p);
        });
        Page("record-quality", "record-start", "record", K.SettingsNavigation.Quality, K.SettingsNavigation.QualityHint, "speed", 3, BuildRecordingQuality);
        Page("record-export", "record-start", "record", K.SettingsNavigation.Export, K.SettingsNavigation.ExportHint, "export", 3, p =>
        {
            p.Children.Add(RecordFormatRow());
            Cardify(p);
            p.Children.Add(VideoComponentsCard());
            p.Children.Add(SettingsPageEntry("files"));
        });
        Page("record-feedback", "record-start", "record", K.SettingsNavigation.RecordFeedback, K.SettingsNavigation.RecordFeedbackHint, "video", 3, BuildRecordingFeedback);
        Page("recording-history", "record-start", "record", K.Common.RecordingHistory, K.SettingsNavigation.RecordingHistoryHint,
            "video", 3, BuildRecordingHistorySettings);
        Page("theme", null, "appearance", K.SettingsNavigation.Theme, K.SettingsNavigation.ThemeHint, "sun", 7, p =>
        { p.Children.Add(ThemeRow()); p.Children.Add(LanguageRow()); Cardify(p); });
        Page("palette", "theme", "appearance", K.Common.Palette, K.SettingsNavigation.PaletteHint, "palette", 8, BuildPalette);
        Page("colors", "theme", "appearance", K.SettingsNavigation.Colors, K.SettingsNavigation.ColorsHint, "ink-drop", 8, BuildCustomColors);
        Page("startup", null, "system", K.SettingsNavigation.Startup, K.SettingsNavigation.StartupHint, "settings", 9, p =>
        {
            p.Children.Add(StartupOptions());
            Cardify(p);
        });
        Page("welcome", "startup", "system", K.Settings.StartupNotification, K.SettingsNavigation.WelcomeHint, "bell", 9, p =>
        {
            p.Children.Add(ToggleRow("bell", Loc.T(K.Settings.StartupNotification), Loc.T(K.Settings.AfterStartupANoticeAppears),
                _settings.Current.StartupToast, v => _settings.Mutate(s => s.StartupToast = v)));
            p.Children.Add(ToggleRow("keyboard", Loc.T(K.Settings.ShowTheKeysInTheReady), Loc.T(K.Settings.TheReadyCardLists),
                _settings.Current.WelcomeShowsHotkeys, v => _settings.Mutate(s => s.WelcomeShowsHotkeys = v)));
            p.Children.Add(WelcomeDurationRow());
            Cardify(p);
        });
        Page("about", null, "about", K.About.Title, Str.Empty, "info", 10, BuildAbout);
        Page("updates", "about", "about", K.Updates.Software, K.SettingsNavigation.UpdatesHint, "update", 10, p =>
        {
            p.Children.Add(AboutCard(AboutUpdateOptions()));
            p.Children.Add(AboutCard(AutoUpdateOption()));
        });
        Page("project", "about", "about", K.SettingsNavigation.Project, K.SettingsNavigation.ProjectHint, "license", 10, BuildAboutProject);
        InitializeSettingsSearch();
    }
}
