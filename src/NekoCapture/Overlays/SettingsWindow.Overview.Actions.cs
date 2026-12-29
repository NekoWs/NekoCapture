using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>概要列表保留改名、删除、启用与触发提示。</summary>
public sealed partial class SettingsWindow
{
    private static TextBlock WorkflowHeading(string title) => new()
    {
        Text = title, Foreground = Theme.TextBrush, FontSize = 17,
        FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
    };

    private ContentControl SettingsOverviewName(Func<string> read, Action<string> save, Str? trigger = null, Str? renameLabel = null)
    {
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Left, ClipToBounds = true };
        void ShowName()
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            string name = read();
            var text = new TextBlock { Text = name, ToolTip = name, FontSize = 16,
                FontWeight = FontWeights.SemiBold, Foreground = Theme.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(text);
            string suffix = trigger is { } label ? Loc.T(label) : "";
            var hint = new TextBlock { Text = suffix, FontSize = 14, Foreground = Theme.TextBrush,
                Margin = new Thickness(suffix.Length > 0 ? 8 : 0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(hint, 1); row.Children.Add(hint);
            var rename = SettingsListAction("edit", renameLabel ?? K.Hotkeys.RenameThisHotkey, () =>
                host.Content = RenameBox(read(), value => { save(value.Trim()); ShowName(); }, ShowName, renameLabel));
            rename.Margin = new Thickness(4, 0, 0, 0);
            Grid.SetColumn(rename, 2); row.Children.Add(rename); host.Content = row;
        }
        ShowName(); return host;
    }

    private static Button SettingsListAction(string iconId, Str title, Action invoke)
    {
        var button = Fluent.Ui(new Button
        {
            Content = Fluent.Vector(iconId, 16, Theme.TextDimBrush), ToolTip = Loc.T(title),
            Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1),
            FocusVisualStyle = null, Width = 32, Height = 32, Padding = new Thickness(0),
        });
        AutomationProperties.SetName(button, Loc.T(title));
        button.IsKeyboardFocusedChanged += (_, _) =>
            button.BorderBrush = button.IsKeyboardFocused ? Theme.AccentBrush : Brushes.Transparent;
        button.Click += (_, e) =>
        {
            e.Handled = true;
            invoke();
        };
        return button;
    }

    private static StackPanel SettingsOverviewActions(Button entry)
    {
        var grid = (Grid)entry.Content;
        grid.ColumnDefinitions.Insert(2, new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(grid.Children[^1], 3);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0) };
        Grid.SetColumn(actions, 2); grid.Children.Add(actions); return actions;
    }

    private FrameworkElement BuildHotkeyOverviewEntry(GestureBindingDto binding)
    {
        var cfg = _settings.Current.Gestures;
        var flow = cfg.Graph.Flow(binding.EntryId);
        string summary = flow == null ? Loc.T(K.Behaviors.Empty) : SequenceSummary(cfg, flow, binding);
        var entry = SettingsEntry(HotkeyDisplayName(binding), "", "keyboard", () => OpenSettingsBinding(binding));
        entry.Tag = "settings-overview";
        AutomationProperties.SetAutomationId(entry, "trigger:" + binding.Id);
        var label = (StackPanel)((Grid)entry.Content).Children[1]; label.Children.RemoveAt(0);
        var name = SettingsOverviewName(() => HotkeyDisplayName(binding), value =>
        {
            binding.Name = value; CommitHotkeys();
            AutomationProperties.SetName(entry, HotkeyDisplayName(binding));
        }, GestureConfig.TriggerLabel(binding.Trigger));
        label.Children.Insert(0, name);
        var caps = new Border { Margin = new Thickness(0, 5, 0, 0) };
        label.Children.Add(caps);
        AutomationProperties.SetHelpText(entry, summary);
        var status = WorkflowNote("", true);
        status.Margin = new Thickness(0, 4, 0, 0);
        label.Children.Add(status);
        var actions = SettingsOverviewActions(entry);
        void PaintEnabled() => label.Opacity = binding.Enabled ? 1 : 0.60;
        var delete = SettingsListAction("trash", K.Settings.DeleteThisHotkey, () => DetachHotkeyAnimated(binding));
        delete.Tag = "settings-hotkey-delete:" + binding.Id;
        var enabled = EnableSwitch(binding, PaintEnabled); enabled.Tag = "settings-hotkey-enabled:" + binding.Id;
        actions.Children.Add(enabled); actions.Children.Add(delete);
        void RepaintCaps()
        {
            caps.Child = Keycaps.WrappedRow(binding.Chord, new KeycapTheme { Face = Theme.RowBg, Text = Theme.Text,
                Stroke = Theme.StrokeSoft, Dim = Theme.Text, Size = 13 }, Loc.T(K.Common.NoKey));
        }
        RepaintCaps();
        PaintEnabled();
        entry.Loaded += (_, _) => { Theme.Changed -= RepaintCaps; Theme.Changed += RepaintCaps; RepaintCaps(); };
        entry.Unloaded += (_, _) => Theme.Changed -= RepaintCaps;
        var stroke = new SolidColorBrush(Theme.StrokeSoft); entry.BorderBrush = stroke;
        void PaintConflict()
        {
            status.Text = BindingStatus(binding);
            status.Visibility = status.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            bool conflict = _triggerConflicts.ContainsKey(binding.Id);
            entry.ToolTip = conflict ? Loc.T(K.Hotkeys.AnotherHotkeyAlreadyUsesThis) : summary;
            stroke.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(conflict ? Theme.Danger : Theme.StrokeSoft,
                TimeSpan.FromMilliseconds(Fluent.Motion.StateMs)) { EasingFunction = Fluent.Motion.ElegantEase() });
        }
        _hotClashSync.Add(PaintConflict); PaintConflict(); _hotRows[binding.Id] = entry;
        return entry;
    }

    private Button BuildBehaviorOverviewEntry(BehaviorFlow flow, BehaviorEditing index)
    {
        var cfg = _settings.Current.Gestures;
        var entry = SettingsEntry(cfg.FlowName(flow), "", "workflow", () => OpenSettingsFlow(flow.Id));
        entry.Tag = "settings-overview";
        AutomationProperties.SetAutomationId(entry, "behavior:" + flow.Id);
        var label = (StackPanel)((Grid)entry.Content).Children[1];
        label.Children.RemoveAt(0);
        var users = WorkflowNote("");
        void RefreshUsage()
        {
            users.Text = BehaviorUseLabel(index, flow);
            string detail = users.Text + Environment.NewLine + SequenceSummary(cfg, flow);
            entry.ToolTip = detail;
            AutomationProperties.SetHelpText(entry, detail);
        }
        label.Children.Add(SettingsOverviewName(() => cfg.FlowName(flow), value =>
        {
            flow.Name = value; CommitBehaviorGraph();
            AutomationProperties.SetName(entry, cfg.FlowName(flow));
            RefreshUsage();
        }, renameLabel: K.Behaviors.Rename));
        RefreshUsage();
        users.TextWrapping = TextWrapping.NoWrap;
        users.TextTrimming = TextTrimming.CharacterEllipsis;
        users.Margin = new Thickness(0, 2, 0, 0);
        label.Children.Add(users);
        if (flow.Steps.Count == 0) label.Children.Add(WorkflowNote(Loc.T(K.Behaviors.NoSteps), true));
        else if (!cfg.Graph.IsValid(flow.Id)) label.Children.Add(WorkflowNote(Loc.T(K.Behaviors.Invalid), true));
        var actions = SettingsOverviewActions(entry);
        var copy = SettingsListAction("copy", K.Behaviors.Duplicate, () => DuplicateBehavior(flow));
        copy.Tag = "settings-behavior-copy:" + flow.Id;
        actions.Children.Add(copy);
        return entry;
    }
}
