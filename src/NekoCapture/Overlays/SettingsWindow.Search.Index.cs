using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>设置名与中英文近义词共用本地索引。</summary>
public sealed partial class SettingsWindow
{
    private void InitializeSettingsSearch()
    {
        static string Both(Str value) => value.Zh + " " + value.En;
        void Index(string id, Str title, params Str[] aliases)
        {
            var page = _settingsPages[id];
            var root = SettingsNavRoots.First(item => item.Id == page.Root).Title;
            string location = root.Id == page.Title.Id ? Loc.T(root) : $"{Loc.T(root)} › {page.Label}";
            string keywords = NormalizeSettingsQuery($"{Both(root)} {Both(page.Title)} {Both(page.Summary)}");
            string[] terms = aliases.SelectMany(alias => Both(alias).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Select(NormalizeSettingsQuery).Where(term => term.Length > 0).Distinct().ToArray();
            _settingsSearchIndex.Add(new(id, title, NormalizeSettingsQuery(Both(title)), terms, location, keywords));
        }
        foreach (var page in _settingsPages.Values.Where(page => page.Id != "overview" && !IsDetailPage(page.Id)))
        {
            if (page.Id == "screenshot-history") Index(page.Id, page.Title, K.History.Search, K.History.SearchShots);
            else if (page.Id == "recording-history") Index(page.Id, page.Title, K.History.Search, K.History.SearchRecordings);
            else Index(page.Id, page.Title);
        }
        Index("hotkeys", K.Settings.Hotkeys, K.SettingsNavigation.SearchKeys, K.Triggers.Keyboard);
        Index("hotkeys", K.Hotkeys.EnableHotkeys, K.SettingsNavigation.SearchKeys);
        Index("hotkeys", K.Hotkeys.Boost, K.Hotkeys.SearchBoost);
        Index("tray", K.Triggers.TrayMenu, K.Triggers.SearchTray, K.Tray.Title);
        Index("tray", K.Tray.ClickSection, K.Triggers.SearchTray);
        Index("tray", K.Tray.MenuSection, K.Triggers.SearchTray);
        Index("ui-keys", K.Hotkeys.UiKeys, K.SettingsNavigation.SearchKeys);
        Index("ui-keys", K.Hotkeys.PickerNudge, K.SettingsNavigation.SearchPointer);
        Index("files", K.Settings.Output, K.SettingsNavigation.SearchFiles);
        Index("behaviors", K.Behaviors.Title, K.SettingsNavigation.SearchBehavior, K.SettingsNavigation.Execute, K.Behaviors.ShortcutSearch);
        Index("behaviors", K.Behaviors.Templates, K.Behaviors.Add);
        Index("new-behavior", K.Behaviors.ShotCopy, K.Behaviors.FindCopy);
        Index("new-behavior", K.Behaviors.ShotSave, K.Behaviors.FindSave);
        Index("new-behavior", K.Behaviors.ShotEdit, K.Behaviors.FindEdit);
        Index("new-behavior", K.Behaviors.ShotPin, K.Behaviors.MatchPin);
        Index("new-behavior", K.Hotkeys.OcrCopyShortcut, K.Behaviors.MatchOcr);
        Index("new-behavior", K.Behaviors.VideoEdit, K.Behaviors.FindRecording, K.Behaviors.MatchVideo);
        Index("new-behavior", K.Behaviors.ScrollCopy);
        Index("new-behavior", K.Behaviors.ScreenCopy);
        Index("hotkeys", K.Hotkeys.Trigger, K.SettingsNavigation.SearchKeys);
        Index("selection", K.Settings.SnapToControls, K.SettingsNavigation.SearchSnap);
        Index("selection", K.Settings.SnapDwell, K.SettingsNavigation.SearchSnap, K.SettingsNavigation.SearchDelay);
        Index("selection", K.Settings.TrimControlBorder, K.Settings.TrimControlBorderHint, K.SettingsNavigation.SearchSnap);
        Index("selection", K.Settings.DragPreviewBorder, K.Settings.DragPreviewBorderHint);
        Index("selection", K.Settings.FreezeTheScreenWhileSelecting);
        Index("selection", K.Settings.WindowsPreCapturedOnFreeze);
        Index("selection", K.Settings.RightClickCancelsPicker);
        Index("selection", K.Settings.ClickAWindowToCapture);
        Index("selection", K.Settings.IncludeTheShadowInWindow);
        Index("selection", K.Settings.ShowTheLastSelection);
        Index("selection", K.Settings.SnapLastRegion, K.SettingsNavigation.SearchSnap);
        Index("selection", K.Settings.SelectionMagnifier);
        Index("selection", K.Common.DelayedCapture, K.SettingsNavigation.SearchDelay);
        Index("feedback", K.Settings.AlwaysShowTheCaptureOutline);
        Index("feedback", K.Settings.ToastLifetime);
        Index("feedback", K.Settings.CaptureSound, K.SettingsNavigation.SearchSound);
        Index("editing", K.Settings.RememberTheLastToolColor);
        Index("ocr", K.Ocr.Engine, K.SettingsNavigation.SearchOcr, K.SettingsNavigation.SearchModels);
        Index("ocr", K.Ocr.Uninstall, K.SettingsNavigation.SearchModels);
        Index("ocr", K.Settings.ShowTheResultWindowAfter, K.SettingsNavigation.SearchOcr);
        Index("pin", K.Settings.PinSnapping, K.SettingsNavigation.SearchPin, K.SettingsNavigation.SearchSnap);
        Index("files", K.Settings.AutoSaveACopy, K.SettingsNavigation.SearchFiles);
        Index("files", K.Settings.SaveFolderAutoSavedCopies, K.SettingsNavigation.OpenOutput, K.SettingsNavigation.BrowseFolder, K.SettingsNavigation.RestoreLocation);
        Index("files", K.Settings.PreferHdrPng, K.Settings.PreferHdrPngTip);
        Index("files", K.SettingsNavigation.Files, K.SettingsNavigation.SearchFiles);
        Index("screenshot-history", K.Settings.CaptureHistoryLimit);
        Index("recording-history", K.Settings.CaptureHistoryLimit);
        Index("record-start", K.Settings.StartRecordingAfterSelecting);
        Index("record-quality", K.Settings.RecordingFrameRate, K.SettingsNavigation.SearchQuality);
        Index("record-quality", K.Settings.RecordAtFullMonitorRefresh, K.SettingsNavigation.SearchQuality);
        Index("record-quality", K.Settings.RecordWindowOnly);
        Index("record-export", K.Settings.RecordingFormat);
        Index("record-export", K.Settings.VideoBitrate);
        Index("record-export", K.Common.VideoComponent, K.SettingsNavigation.SearchCodec);
        Index("record-feedback", K.Settings.ShowTheRegionBorderWhile);
        Index("record-feedback", K.Settings.IncludeTheMousePointer);
        Index("theme", K.Settings.AppearanceTheme, K.SettingsNavigation.SearchTheme);
        Index("theme", K.Settings.Language);
        Index("palette", K.Settings.Accent);
        foreach (var token in Theme.Tokens) Index("colors", TokenLabel(token.Key));
        Index("startup", K.Common.StartWithWindows, K.SettingsNavigation.SearchStartup);
        Index("startup", K.Common.RunAsAdministrator, K.SettingsNavigation.SearchAdmin);
        Index("welcome", K.Settings.StartupNotification);
        Index("welcome", K.Settings.ShowTheKeysInTheReady, K.SettingsNavigation.SearchKeys);
        Index("record-quality", K.Settings.CaptureTheAppItself, K.Settings.WhenOnTheEditorTheRecord);
        Index("updates", K.Updates.AutoCheck);
        Index("updates", K.Updates.Check);
    }

    private readonly List<SettingsSearchItem> _workflowSearch = new();

    private void BuildWorkflowSearch()
    {
        _workflowSearch.Clear();
        var cfg = _settings.Current.Gestures;
        var actions = GestureActions.All.ToDictionary(action => action.Name);
        foreach (var flow in cfg.Graph.Flows)
        {
            string name = cfg.FlowName(flow);
            string[] aliases = cfg.FlowActions(flow.Id).Distinct().Where(actions.ContainsKey).Select(key =>
            {
                var synonyms = ActionSynonyms(key);
                return NormalizeSettingsQuery($"{actions[key].SearchTerms} {synonyms.Zh} {synonyms.En}");
            }).ToArray();
            _workflowSearch.Add(new("behaviors", K.Behaviors.Title, NormalizeSettingsQuery(name), aliases,
                Loc.F(K.Common.LabelWithContext, Loc.T(K.Behaviors.Title), SequenceSummary(cfg, flow)),
                NormalizeSettingsQuery(Loc.T(K.Behaviors.Title)), flow.Id, name));
        }
        var indexed = new HashSet<(string, string)>();
        var conflicts = cfg.ConflictIds();
        foreach (var binding in cfg.Bindings)
        {
            bool key = binding.Source == TriggerSources.Keyboard;
            string name = HotkeyDisplayName(binding);
            string source = TriggerSummary(binding);
            var flow = cfg.Graph.Flow(binding.EntryId);
            string target = flow != null ? cfg.FlowName(flow) : Loc.T(K.Behaviors.Empty);
            var title = key ? K.Settings.Hotkeys : K.Tray.Title;
            _workflowSearch.Add(new(key ? "hotkeys" : "tray", title, NormalizeSettingsQuery($"{name} {source}"),
                [NormalizeSettingsQuery(target)], Loc.F(K.Common.LabelWithContext, source, target),
                NormalizeSettingsQuery(Loc.T(title)), binding.Id, name));
            if (key && flow != null && binding.Enabled && binding.ToBinding() != null
                && !conflicts.Contains(binding.Id) && cfg.RunnableFlow(binding)) IndexCaptureBranch(binding, flow, indexed);
        }
    }
}
