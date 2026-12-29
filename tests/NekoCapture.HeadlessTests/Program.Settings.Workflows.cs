using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NekoCapture.Core;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestSettingsWorkflows()
    {
        var settings = SettingsService.Shared ?? new SettingsService();
        var saved = settings.Current.Gestures;
        bool boost = settings.Current.HotkeyBoost;
        string original = Loc.IsEnglish ? Loc.PrefEn : Loc.PrefZh;
        try
        {
            foreach (var (language, width, height, theme) in new[] { (Loc.PrefZh, 840, 680, "light"), (Loc.PrefEn, 700, 460, "dark") })
            {
                Loc.Apply(language);
                settings.Mutate(s => { s.Gestures = GestureConfig.CreateCurrentDefaults(); s.HotkeyBoost = true; });
                CaptureWorkflowLayout(settings, language);
                Theme.Apply(theme, "");
                var window = new SettingsWindow(settings, animateEntrance: false);
                try
                {
                    window.Build("overview");
                    var root = (FrameworkElement)window.Content;
                    void Snapshot(string page)
                    {
                        var image = RenderIcons(root, width, height);
                        BgraImage.SavePng(BgraImage.FromSource(image)!, Path.Combine(_output, $"ux-{page}-{language}.png"));
                    }
                    IEnumerable<Button> Buttons() => VisualChildren(root).OfType<Button>();
                    void Nav(string id)
                    {
                        Click(Buttons().Single(button => Equals(button.Tag, id)));
                        RenderIcons(root, width, height);
                    }
                    void Tab(Str text) => Click(Buttons().Single(b => Equals(b.Tag, "settings-tab") && AutomationProperties.GetName(b) == Loc.T(text)));
                    Snapshot("overview");
                    var navTrigger = Buttons().Single(b => Equals(b.Tag, "hotkeys"));
                    var groupTitle = VisualChildren(navTrigger).OfType<TextBlock>().Single(label => Equals(label.Tag, "settings-page"));
                    Require(groupTitle.Text == Loc.T(K.SettingsNavigation.TriggersAndBehaviors)
                        && groupTitle.TranslatePoint(new Point(groupTitle.ActualWidth, 0), navTrigger).X <= navTrigger.ActualWidth - 11,
                        $"The behavior group must be fully visible in the sidebar at {language} ({groupTitle.ActualWidth}/{navTrigger.ActualWidth}).");
                    Nav("hotkeys");
                    Snapshot("hotkeys");
                    Tab(K.Behaviors.Title);
                    Snapshot("behaviors");
                    var card = Buttons().Single(b => AutomationProperties.GetAutomationId(b) == "behavior:preset.dual.capture");
                    Require(VisualChildren(card).OfType<TextBlock>().Count(t => t.Text.Length > 0) == 2 &&
                        AutomationProperties.GetHelpText(card).Contains(Loc.T(K.Behaviors.RecordRegion)),
                        "Behavior rows must show just the name and triggers, with the sequence available on demand.");
                    var tip = new ToolTip { Style = Fluent.ToolTipStyle(), Content = card.ToolTip };
                    tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    tip.Arrange(new Rect(tip.DesiredSize));
                    var tipText = VisualChildren(tip).OfType<TextBlock>().Single();
                    Require(tipText.Text == (string)card.ToolTip && tipText.FontSize >= 14 && tipText.TextWrapping == TextWrapping.Wrap,
                        "The full preview must use a readable font and wrap within the tooltip.");
                    Click(card);
                    Snapshot("flow");
                    var config = settings.Current.Gestures;
                    var originalFlow = config.Graph.Flow("preset.dual.capture")!;
                    var select = config.Graph.Node(originalFlow.Steps[0])!;
                    var record = config.Graph.Node(select.Branches[BehaviorPorts.Record].Single())!;
                    var edit = config.Graph.Node(record.Branches[BehaviorPorts.Done].Single())!;
                    var copyId = edit.Branches[BehaviorPorts.Saved].Single();
                    StackPanel Body(string id) => VisualChildren(root).OfType<StackPanel>().Single(p => Equals(p.Tag, id));
                    Button ButtonIn(string page, string tag) => VisualChildren(Body(page)).OfType<Button>().Single(b => Equals(b.Tag, tag));
                    TabControl Ports() => VisualChildren(Body("flow")).OfType<TabControl>().Single(t => Equals(t.Tag, "behavior-ports"));
                    void Press(string page, string tag)
                    {
                        var button = ButtonIn(page, tag);
                        Require(Body(page).Visibility == Visibility.Visible && button.Visibility == Visibility.Visible && button.IsEnabled, $"Expected enabled action {tag} on {page}.");
                        Click(button);
                        RenderIcons(root, width, height);
                    }
                    void AssertSteps(int count)
                    {
                        Require(config.Graph.Node(edit.Id)!.Branches[BehaviorPorts.Saved].Count == count && config.Graph.IsValid(),
                            "Undo and redo must preserve the selected event and restore collected nodes.");
                    }
                    Press("flow", "behavior-quick:" + GestureActions.CopyLast);
                    Snapshot("quick-copy");
                    Require(config.Graph.Node(select.Id)!.Branches[BehaviorPorts.Still].Count == 3 && config.Graph.IsValid()
                        && !VisualChildren(Body("flow")).OfType<Button>().Any(b => Equals(b.Tag, "behavior-quick:" + GestureActions.CopyLast)),
                        "Quick add must append to the selected branch and avoid recommending a duplicate.");
                    Press("flow", "behavior-undo");
                    Require(config.ActivePreset == BehaviorPresets.Dual && config.Graph.Node(select.Id)!.Branches[BehaviorPorts.Still].Count == 2,
                        "Undo after quick add must restore the original preset.");
                    TextBlock Modes() => VisualChildren(Body("flow")).OfType<TextBlock>()
                        .Single(note => Equals(note.Tag, "behavior-mode-overrides"));
                    Require(Modes().Text.Contains(GestureConfig.DefaultRecordKey) && Modes().Text.Contains(Loc.T(K.Common.Recording)),
                        "A shared selection must identify the triggers using their own modes.");
                    var options = VisualChildren(Body("flow")).OfType<Border>().Single(b => Equals(b.Tag, "behavior-selection-options"));
                    Require(options.Visibility == Visibility.Collapsed, "Selection settings should start folded.");
                    Press("flow", "behavior-toggle-options");
                    Require(options.Visibility == Visibility.Visible && Ports().FontSize >= 14,
                        "Selection settings must expand without hiding the event tabs.");
                    Snapshot("selection-options");
                    Press("flow", "settings-action-exposure");
                    CheckBox Option(string name) => VisualChildren(Body("flow")).OfType<CheckBox>()
                        .Single(option => Equals(option.Tag, "settings-action-expose:" + name));
                    Option(nameof(BehaviorNode.RecordMode)).IsChecked = false;
                    Require(!Modes().Text.Contains(Loc.T(K.Common.Recording)),
                        "Removing an override must update the effective modes without waiting for navigation.");
                    Option(nameof(BehaviorNode.ShowModeSwitch)).IsChecked = false;
                    Require(Modes().Visibility == Visibility.Collapsed, "The override note should disappear with the last override.");
                    Press("flow", "behavior-undo");
                    Press("flow", "behavior-undo");
                    Require(config.ActivePreset == BehaviorPresets.Dual && Modes().Visibility == Visibility.Visible
                        && Modes().Text.Contains(Loc.T(K.Common.Recording)),
                        "Undo must restore the identifiers, selection mode and preset after removing trigger options.");
                    Press("flow", "behavior-delete");
                    Require(config.Graph.Flow(originalFlow.Id) != null && VisualChildren(Body("flow")).OfType<TextBlock>()
                        .Any(t => t.Text == Loc.T(K.Behaviors.InUse)), "A referenced behavior must explain why it cannot be deleted.");
                    var search = VisualChildren(root).OfType<TextBox>().First(field =>
                        AutomationProperties.GetName(field) == Loc.T(K.SettingsNavigation.Search));
                    void Search(string query, string tag)
                    {
                        search.Text = query;
                        RenderIcons(root, width, height);
                        Press("search", "search:" + tag);
                    }
                    search.Text = language == Loc.PrefZh ? "截图后自动复制" : "auto copy screenshot";
                    Snapshot("search-copy");
                    Require(window.SearchTarget(0) is Button { Tag: "search:flow:preset.dual.still" }
                        && ButtonIn("search", "search:template:" + K.Behaviors.ShotCopy.Id).IsEnabled,
                        "Editing the active shortcut and creating a new template must be separate search results.");
                    Press("search", "search:flow:preset.dual.still");
                    Require(((TabItem)Ports().SelectedItem).Tag as string == BehaviorPorts.Still &&
                        ButtonIn("flow", "behavior-quick:" + GestureActions.CopyLast).IsEnabled,
                        "The current capture search result must open its still actions.");
                    Search(language == Loc.PrefZh ? "录制后自动保存" : "save after recording", "flow:preset.dual.record");
                    Require(((TabItem)Ports().SelectedItem).Tag as string == BehaviorPorts.Done
                        && Body("behavior-steps:" + record.Id).IsEnabled && config.ActivePreset == BehaviorPresets.Dual,
                        "Searching for post-record actions must open the stop event without editing the active preset.");
                    Snapshot("search-stop");
                    Search(GestureConfig.DefaultRecordKey, "hotkeys:preset.dual.record");
                    Snapshot("trigger");
                    var modeRow = VisualChildren(Body("binding:preset.dual.record")).OfType<Grid>().Single(row =>
                        Equals(row.Tag, "settings-binding-parameter:" + select.Id + ":" + nameof(BehaviorNode.RecordMode)));
                    ComboBox Mode() => VisualChildren(modeRow).OfType<ComboBox>().Single();
                    TextBlock Preview() => VisualChildren(Body("binding:preset.dual.record")).OfType<TextBlock>()
                        .Single(text => Equals(text.Tag, "binding-preview"));
                    var mode = Mode();
                    mode.SelectedIndex = 0;
                    RenderIcons(root, width, height);
                    Require(Preview().Text.Contains(Loc.T(K.Behaviors.ShotRegion)) && Mode() == mode,
                        "The active preview must follow the mode override without replacing its input.");
                    mode.SelectedIndex = 1;
                    Require(Preview().Text.Contains(Loc.T(K.Behaviors.RecordRegion)), "Recording preview did not return.");
                    var target = VisualChildren(Body("binding:preset.dual.record")).OfType<ComboBox>().Single(c => Equals(c.Tag, "binding-target"));
                    var originalTargetItem = target.SelectedItem;
                    target.SelectedIndex = 0;
                    RenderIcons(root, width, height);
                    Require(config.Bindings.Single(b => b.Id == "preset.dual.record").Overrides.Count == 0,
                        "The previous behavior's settings must not be applied to a different target.");
                    target.SelectedItem = originalTargetItem;
                    RenderIcons(root, width, height);
                    Require(Preview().Text.Contains(Loc.T(K.Behaviors.RecordRegion)) && VisualChildren(root).Contains(target),
                        "Changing back on the same page should restore the recording override without replacing the selector.");
                    Press("binding:preset.dual.record", "binding-edit-shared");
                    Require(((TabItem)Ports().SelectedItem).Tag as string == BehaviorPorts.Record,
                        "A recording trigger must open its effective recording branch.");
                    Require(VisualChildren(Body("flow")).OfType<TextBlock>().Any(t => Equals(t.Tag, "behavior-nested-sequence")
                        && t.Text.Contains(GestureActions.LabelOf(GestureActions.CopyLast))),
                        "A recording branch must expose nested editor outputs rather than offer duplicate editing.");
                    Snapshot("record");
                    Press("flow", "behavior-follow:" + record.Id);
                    Require(((TabItem)Ports().SelectedItem).Tag as string == BehaviorPorts.Done,
                        "The stop shortcut should open the record step's stop actions.");
                    Press("flow", "behavior-follow:" + edit.Id);
                    Require(((TabItem)Ports().SelectedItem).Tag as string == BehaviorPorts.Saved,
                        "The editor output shortcut should preserve the full branch path.");
                    Search(GestureConfig.DefaultRecordKey, "hotkeys:preset.dual.record");
                    Press("binding:preset.dual.record", "binding-edit-shared");
                    Press("flow", "behavior-follow:" + edit.Id);
                    Require(((TabItem)Ports().SelectedItem).Tag as string == BehaviorPorts.Saved,
                        "The record branch must also open the nested editor directly.");
                    Press("flow", "behavior-map");
                    Snapshot("map");
                    Press("flow", "behavior-jump:" + edit.Id);
                    Snapshot("saved");
                    Require(((TabItem)Ports().SelectedItem).Tag as string == BehaviorPorts.Saved,
                        "A map jump must select the configured event on an editor step.");
                    var nested = Body("behavior-steps:" + edit.Id);
                    Click(VisualChildren(nested).OfType<Button>().Single(button =>
                        AutomationProperties.GetName(button) == Loc.T(K.Settings.DeleteAction)));
                    RenderIcons(root, width, height);
                    AssertSteps(0);
                    Require(config.Graph.Node(copyId) == null, "Removing the only reference must collect the node.");
                    Press("flow", "behavior-undo"); AssertSteps(1);
                    Require(config.ActivePreset == BehaviorPresets.Custom, "Undo must keep earlier trigger edits.");
                    Press("flow", "behavior-redo"); AssertSteps(0);
                    Press("flow", "behavior-undo"); AssertSteps(1);
                    Search(GestureConfig.DefaultRecordKey, "hotkeys:preset.dual.record");
                    Press("binding:preset.dual.record", "binding-use-copy");
                    var separate = config.Bindings.Single(b => b.Id == "preset.dual.record");
                    var copied = config.Graph.Flow(separate.EntryId)!;
                    Require(copied.Id != originalFlow.Id && config.BindingGraph(separate).Node(copied.Steps[0])!.RecordMode
                        && separate.Overrides.ContainsKey(copied.Steps[0]) && !separate.Overrides.ContainsKey(select.Id)
                        && config.Bindings.Single(b => b.Id == "preset.dual.still").EntryId == originalFlow.Id,
                        "A per-trigger copy must preserve mode overrides and leave other shortcuts intact.");
                    Search(Loc.T(K.Behaviors.Title), "behaviors:" + copied.Id);
                    int before = config.Graph.Flows.Count;
                    TabFromSearch();
                    Click(Buttons().Single(b => Equals(b.Tag, "settings-new-behavior")));
                    void TabFromSearch()
                    {
                        search.Text = Loc.T(K.Behaviors.Title);
                        RenderIcons(root, width, height);
                        Click((Button)window.SearchTarget(0)!);
                        RenderIcons(root, width, height);
                    }
                    Snapshot("templates");
                    Require(before == config.Graph.Flows.Count, "Opening the chooser should not write to the active scheme.");
                    Press("new-behavior", "behavior-template:" + K.Behaviors.ShotCopy.Id);
                    var added = config.Graph.Flows.Last();
                    Require(config.Graph.IsValid(added.Id) && config.FlowActions(added.Id).SequenceEqual(
                        new[] { GestureActions.Select, GestureActions.GrabStill, GestureActions.CopyLast }),
                        "Creating a template must produce a runnable independent behavior.");
                    Snapshot("created");
                    Press("flow", "behavior-undo");
                    Require(config.Graph.Flow(added.Id)!.Steps.Count == 0, "Undoing a template should return to an empty workflow.");
                    Press("flow", "behavior-redo");
                    Press("flow", "behavior-link-key");
                    var binding = config.Bindings.Last();
                    Require(binding.EntryId == added.Id && binding.Chord == "" && Body("binding:" + binding.Id).Visibility == Visibility.Visible,
                        "Linking from a behavior must start in the dedicated trigger details.");
                    Snapshot("linked");
                    int count = config.Bindings.Count;
                    Search(config.FlowName(config.Graph.Flow(added.Id)!), "behaviors:" + added.Id);
                    Press("flow", "behavior-link-key");
                    Require(config.Bindings.Count == count && Body("binding:" + binding.Id).Visibility == Visibility.Visible,
                        "Linking a second time should resume an existing unassigned shortcut.");
                    var source = VisualChildren(Body("binding:" + binding.Id)).OfType<ComboBox>().Single(b => Equals(b.Tag, "settings-trigger-source"));
                    void Source(string id)
                    {
                        source.SelectedItem = source.Items.OfType<ComboBoxItem>().Single(entry => Equals(entry.Tag, id));
                        RenderIcons(root, width, height);
                        Require(binding.Source == id && VisualChildren(Body("binding:" + binding.Id)).Contains(source),
                            "Switching trigger source must retain the selector.");
                    }
                    Source(TriggerSources.TrayDoubleClick);
                    Source(TriggerSources.Keyboard);
                    Nav("hotkeys");
                    Tab(K.Settings.Hotkeys);
                    RenderIcons(root, width, height);
                    Press("hotkeys", "settings-hotkey-delete:" + binding.Id);
                    Require(!config.Bindings.Contains(binding) && config.Graph.Flow(added.Id) != null,
                        "Removing a keyboard trigger must leave the behavior available.");
                    Press("hotkeys", "trigger-restore");
                    Require(config.Bindings.Last() == binding, "Undo removal must restore the same binding at its previous position.");
                    Nav("tray");
                    Snapshot("tray");
                    var click = config.Bindings.Single(item => item.Source == TriggerSources.TrayClick);
                    var originalTarget = click.EntryId;
                    ComboBox TrayCombo() => VisualChildren(Body("tray")).OfType<ComboBox>().Single(b => Equals(b.Tag, "tray-action:" + click.Source));
                    var combo = TrayCombo();
                    click.Enabled = false;
                    combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, added.Id));
                    Require(!click.Enabled && click.EntryId == added.Id && combo == TrayCombo(), "Changing a disabled tray action must not activate it.");
                    combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, originalTarget));
                    Press("tray", "tray-details:" + click.Id);
                    Require(Body("binding:" + click.Id).Visibility == Visibility.Visible, "Tray details must open the chosen trigger.");
                    Nav("hotkeys");
                    Tab(K.SettingsNavigation.Presets);
                    RenderIcons(root, width, height);
                    Press("presets", BehaviorPresets.Single);
                    Require(config.ActivePreset == BehaviorPresets.Custom && config.Graph.Flow(added.Id) != null,
                        "Switching from custom must wait for explicit confirmation.");
                    Snapshot("confirm");
                    Press("presets", "preset-confirm");
                    Require(config.ActivePreset == BehaviorPresets.Single, "Preset confirmation must apply the selected plan.");
                    Press("presets", BehaviorPresets.Custom);
                    Require(config.Graph.Flow(added.Id) != null, "Returning to Custom must restore the user's plan.");
                    Tab(K.Behaviors.Title);
                    RenderIcons(root, width, height);
                    Click(Buttons().Single(b => Equals(b.Tag, "settings-new-behavior")));
                    RenderIcons(root, width, height);
                    Press("new-behavior", "behavior-blank");
                    var blank = config.Graph.Flows.Last();
                    Require(blank.Steps.Count == 0, "An explicit blank behavior must remain empty.");
                    Snapshot("blank");
                    Press("flow", "behavior-delete");
                    Press("flow", "behavior-confirm-delete");
                    Require(config.Graph.Flow(blank.Id) == null && Body("behaviors").Visibility == Visibility.Visible,
                        "Unreferenced behaviors must be removable after confirmation.");
                    Nav("capture");
                    Tab(K.SettingsNavigation.Files);
                    Snapshot("files");
                    Tab(K.Common.ScreenshotHistory);
                    Snapshot("screenshot-history");
                    Require(Body("screenshot-history").Visibility == Visibility.Visible &&
                        VisualChildren(Body("screenshot-history")).OfType<ComboBox>().Any(c => c.Text == "20"),
                        "Screenshot history must show the current retention limit.");
                    Nav("record");
                    Tab(K.SettingsNavigation.Export);
                    Snapshot("export");
                    Tab(K.Common.RecordingHistory);
                    Snapshot("recording-history");
                    Require(Body("recording-history").Visibility == Visibility.Visible &&
                        VisualChildren(Body("recording-history")).OfType<ComboBox>().Any(c => c.Text == "10"),
                        "Recording history must have its own limit.");
                    int previousCount = config.Graph.Flows.Count;
                    Search("截图后自动复制", "template:" + K.Behaviors.ShotCopy.Id);
                    Require(Body("new-behavior").Visibility == Visibility.Visible && config.Graph.Flows.Count == previousCount,
                        "Searching for a task selects a template without modifying the active scheme.");
                    search.Text = "OCR";
                    RenderIcons(root, width, height);
                    Snapshot("search");
                    Require(ButtonIn("search", "search:template:" + K.Hotkeys.OcrCopyShortcut.Id).IsEnabled,
                        "OCR must find the copy-text template even if the displayed name does not contain OCR.");
                    search.Clear();
                    RenderIcons(root, width, height);
                    var picker = new SettingsWindow.ChainEditor(() => [], _ => GestureActions.All, _ => { },
                        nodeLabel: name => name, suggest: () => [GestureActions.CopyLast, GestureActions.SaveResult]);
                    var list = new StackPanel { Background = Theme.CardBgBrush };
                    var choices = picker.ShowChoices(list, "", _ => { });
                    Require(choices.First().Name == GestureActions.CopyLast && choices.Distinct().Count() == GestureActions.All.Length,
                        "Recommendations should come first, without duplicating or losing any action.");
                    var image = RenderIcons(list, 320, 500);
                    var firstChoice = list.Children.OfType<Button>().First();
                    Require(firstChoice.FontSize >= 14 && Equals(firstChoice.ToolTip, choices.First().Description)
                        && AutomationProperties.GetHelpText(firstChoice) == choices.First().Description
                        && !VisualChildren(firstChoice).OfType<TextBlock>().Any(t => t.Text == choices.First().Description),
                        "Action names must be readable with their descriptions available on demand.");
                    BgraImage.SavePng(BgraImage.FromSource(image)!, Path.Combine(_output, $"ux-picker-{language}.png"));
                    Require(picker.ShowChoices(list, "ＯＣＲ 全文", _ => { }).First().Name == GestureActions.OcrCopyAll
                        && picker.ShowChoices(list, "录屏", _ => { }).Any(a => a.Name == GestureActions.RecordStart),
                        "Action search must work across languages and accept full-width terms.");
                }
                finally { window.Close(); }
            }
        }
        finally
        {
            settings.Mutate(s => { s.Gestures = saved; s.HotkeyBoost = boost; });
            Loc.Apply(original);
            settings.Current.ApplyPalette();
        }
    }
    private static void CaptureWorkflowLayout(SettingsService settings, string language)
    {
        Theme.Apply("dark", "");
        var window = new SettingsWindow(settings, animateEntrance: false);
        try
        {
            window.Build("hotkeys");
            var root = (FrameworkElement)window.Content;
            root.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = Fluent.ScrollBarStyle();
            void Save(string name)
            {
                var image = RenderIcons(root, 950, 660);
                BgraImage.SavePng(BgraImage.FromSource(image)!, Path.Combine(_output, $"ux-{name}-wide-{language}.png"));
            }
            Save("hotkeys");
            var tab = VisualChildren(root).OfType<Button>().Single(b =>
                Equals(b.Tag, "settings-tab") && AutomationProperties.GetName(b) == Loc.T(K.Behaviors.Title));
            Click(tab);
            Save("behaviors");
            Click(VisualChildren(root).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "behavior:preset.dual.capture"));
            Save("flow");
            var quick = VisualChildren(root).OfType<Button>().Single(button => Equals(button.Tag, "behavior-quick:" + GestureActions.CopyLast));
            Require(quick.TranslatePoint(new Point(0, quick.ActualHeight), root).Y < root.ActualHeight,
                "The default workflow must expose the common copy action without scrolling in a wide window.");
        }
        finally { window.Close(); }
    }
}
