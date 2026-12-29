using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>触发详情呈现名称、来源、键位或菜单图标及共享行为。</summary>
public sealed partial class SettingsWindow
{
    private Border BuildBindingInputCard(GestureBindingDto binding)
    {
        var rows = new StackPanel();
        var input = new StackPanel();
        void PaintEnabled() => input.Opacity = binding.Enabled ? 1 : 0.60;
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        controls.Children.Add(EnableSwitch(binding, PaintEnabled));
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(controls, Dock.Right);
        header.Children.Add(controls);
        var title = WorkflowHeading(Loc.T(K.SettingsNavigation.KeysAndTrigger));
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        rows.Children.Add(header);
        var nameHost = new ContentControl { HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 240 };
        var nameRow = LabeledRow(Loc.T(K.SettingsNavigation.BindingName), nameHost, Loc.T(K.Hotkeys.RenameThisHotkey));
        nameRow.Visibility = Visibility.Collapsed;
        void CloseName()
        {
            nameRow.Visibility = Visibility.Collapsed;
            nameHost.Content = null;
        }
        controls.Children.Add(SettingsListAction("edit", K.Hotkeys.RenameThisHotkey, () =>
        {
            nameRow.Visibility = Visibility.Visible;
            nameHost.Content = RenameBox(HotkeyDisplayName(binding), value =>
            { binding.Name = value.Trim(); CommitHotkeys(); CloseName(); }, CloseName);
        }));
        controls.Children.Add(SettingsListAction("trash", K.Settings.DeleteThisHotkey, () => DetachHotkeyAnimated(binding)));
        rows.Children.Add(nameRow);
        void RenderInput()
        {
            input.Children.Clear(); _hotBoxes.Remove(binding.Id);
            if (binding.Source == TriggerSources.TrayMenu) { input.Children.Add(BindingMenuIcon(binding)); return; }
            if (binding.Source != TriggerSources.Keyboard) return;
            var box = NewChordBox(binding); _hotBoxes[binding.Id] = box;
            AutomationProperties.SetName(box, Loc.T(K.Hotkeys.Shortcut));
            input.Children.Add(LabeledRow(Loc.T(K.Hotkeys.Shortcut), box, Loc.T(K.Hotkeys.ClickThenPressAKey)));
            input.Children.Add(KeyboardTriggerOptions(binding));
        }
        var source = Fluent.Ui(new ComboBox { Tag = "settings-trigger-source", HorizontalAlignment = HorizontalAlignment.Right });
        foreach (string id in TriggerSources.All) source.Items.Add(new ComboBoxItem { Content = Loc.T(TriggerSources.Label(id)), Tag = id });
        source.SelectedItem = source.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == binding.Source) ?? source.Items[0];
        source.SelectionChanged += (_, _) =>
        {
            if (source.SelectedItem is not ComboBoxItem { Tag: string id } || id == binding.Source) return;
            binding.Source = id;
            RefreshBindingSource(binding);
            CommitHotkeys();
            TransitionContent(input, RenderInput);
        };
        AutomationProperties.SetName(source, Loc.T(K.Triggers.Source));
        rows.Children.Add(LabeledRow(Loc.T(K.Triggers.Source), source, Loc.T(K.Triggers.Source)));
        rows.Children.Add(input); RenderInput(); PaintEnabled();
        var status = WorkflowNote("", true);
        status.Tag = "binding-status";
        rows.Children.Add(status);
        var card = AboutCard(rows); card.Tag = "settings-binding-input"; card.Padding = new Thickness(20);
        var stroke = new SolidColorBrush(Theme.Stroke); card.BorderBrush = stroke;
        void PaintConflict()
        {
            string message = BindingStatus(binding);
            bool awaitingKey = message == Loc.T(K.Behaviors.MissingKey);
            status.Text = awaitingKey ? Loc.T(K.Behaviors.AddKeyTip) : message;
            status.Foreground = awaitingKey || message == Loc.T(K.Behaviors.Paused) || message == Loc.T(K.Behaviors.NoConnection)
                ? Theme.TextDimBrush : new SolidColorBrush(Theme.Danger);
            status.Visibility = status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            bool conflict = _triggerConflicts.ContainsKey(binding.Id);
            card.ToolTip = conflict ? Loc.T(K.Hotkeys.AnotherHotkeyAlreadyUsesThis) : null;
            stroke.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(conflict ? Theme.Danger : Theme.Stroke,
                TimeSpan.FromMilliseconds(Fluent.Motion.StateMs)) { EasingFunction = Fluent.Motion.ElegantEase() });
        }
        _hotClashSync.Add(PaintConflict); PaintConflict();
        return card;
    }

    private Border BuildBindingBehaviorCard(GestureBindingDto binding)
    {
        var rows = new StackPanel();
        var title = WorkflowHeading(Loc.T(K.SettingsNavigation.Execute));
        title.Margin = new Thickness(0, 0, 0, 10);
        rows.Children.Add(title);
        var action = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0) };
        var open = AboutButton(K.Hotkeys.EditSharedBehavior);
        open.Tag = "binding-edit-shared";
        open.Click += (_, _) => OpenSettingsFlow(binding.EntryId);
        var create = TriggerAddButton(K.Hotkeys.CreateAndLinkBehavior, "settings-create-linked-behavior",
            () => CreateSettingsBehavior(binding), primary: true);
        create.Margin = new Thickness(0);
        action.Children.Add(open);
        action.Children.Add(create);
        var details = new StackPanel();
        var preview = WorkflowNote("");
        preview.Tag = "binding-preview";
        preview.Foreground = Theme.TextBrush;
        preview.Margin = new Thickness(0, 10, 0, 4);
        void RefreshPreview()
        {
            var config = _settings.Current.Gestures;
            preview.Text = config.Graph.Flow(binding.EntryId) is { } target ? SequenceSummary(config, target, binding) : "";
            preview.Visibility = preview.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        _hotClashSync.Add(RefreshPreview);
        var original = binding.EntryId;
        bool hadOverrides = binding.Overrides.Count > 0;
        void RenderDetails()
        {
            var cfg = _settings.Current.Gestures;
            var flow = cfg.Graph.Flow(binding.EntryId);
            open.Visibility = flow != null ? Visibility.Visible : Visibility.Collapsed;
            create.Visibility = flow == null ? Visibility.Visible : Visibility.Collapsed;
            create.IsEnabled = cfg.Graph.Flows.Count < BehaviorGraph.MaxFlows;
            details.Children.Clear();
            RefreshPreview();
            if (hadOverrides && binding.EntryId != original)
                details.Children.Add(WorkflowNote(Loc.T(K.Behaviors.SwapHint)));
            if (flow == null) return;
            details.Children.Add(preview);
            var index = new BehaviorEditing(cfg);
            int others = index.Users(flow.Id).Count(b => b != binding) + index.Callers(flow.Id).Count();
            string editText = Loc.T(others == 0 ? K.Behaviors.EditOwn : K.Hotkeys.EditSharedBehavior);
            open.Content = editText;
            AutomationProperties.SetName(open, editText);
            if (others != 0)
            {
                details.Children.Add(WorkflowNote(Loc.F(K.Behaviors.SharedCount, others)));
                var copy = AboutButton(K.Behaviors.UseCopy);
                copy.Tag = "binding-use-copy";
                copy.ToolTip = Loc.T(K.Behaviors.CopyHint);
                copy.Margin = new Thickness(0, 4, 0, 0);
                copy.HorizontalAlignment = HorizontalAlignment.Left;
                copy.Click += (_, _) => DuplicateBehavior(flow, binding);
                details.Children.Add(copy);
            }
            var parameters = BindingParameterOverrides(binding);
            if (parameters.Children.Count == 0) return;
            var heading = WorkflowHeading(Loc.T(K.Triggers.Parameters));
            heading.Margin = new Thickness(0, 14, 0, 0);
            details.Children.Add(heading);
            details.Children.Add(WorkflowNote(Loc.T(K.Behaviors.PerTrigger)));
            details.Children.Add(parameters);
        }
        var select = BindingTargetSelector();
        var picker = BehaviorEntryPicker(binding.EntryId, id =>
        {
            select(binding, id);
            CommitHotkeys(); TransitionContent(details, RenderDetails);
        });
        picker.Tag = "binding-target";
        picker.HorizontalAlignment = HorizontalAlignment.Stretch;
        picker.MaxWidth = double.PositiveInfinity;
        AutomationProperties.SetName(picker, Loc.T(K.Hotkeys.ChooseBehavior));
        var entry = new DockPanel();
        DockPanel.SetDock(action, Dock.Right);
        entry.Children.Add(action);
        entry.Children.Add(picker);
        rows.Children.Add(entry);
        RenderDetails(); rows.Children.Add(details);
        var card = AboutCard(rows); card.Tag = "settings-binding-behavior"; card.Padding = new Thickness(20);
        return card;
    }

    private static void AlignBindingValue(Grid row)
    {
        foreach (var element in row.Children.OfType<FrameworkElement>().Where(element => Grid.GetColumn(element) == 1))
            element.HorizontalAlignment = HorizontalAlignment.Right;
    }

    // 每个下拉框独立保留本页内切换前的参数，运行配置只含当前目标的设置。
    private static Action<GestureBindingDto, string> BindingTargetSelector()
    {
        var previous = new Dictionary<string, Dictionary<string, Dictionary<string, JsonElement>>>();
        return (binding, id) =>
        {
            if (binding.EntryId == id) return;
            if (binding.EntryId.Length > 0 && binding.Overrides.Count > 0) previous[binding.EntryId] = binding.Overrides;
            SetBindingBehavior(binding, id);
            if (previous.Remove(id, out var values)) binding.Overrides = values;
        };
    }

    private static void SetBindingBehavior(GestureBindingDto binding, string id)
    {
        binding.EntryId = id;
        binding.Overrides = new();
        if (id.Length != 0) return;
        binding.Actions = binding.OnFail = Array.Empty<string>();
        binding.OnComplete = null;
    }
}
