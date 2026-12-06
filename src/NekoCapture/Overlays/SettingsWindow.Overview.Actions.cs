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
        Text = title, Foreground = Theme.TextBrush, FontSize = 15,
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
            var text = new TextBlock { Text = name, ToolTip = name, FontSize = 14,
                FontWeight = FontWeights.SemiBold, Foreground = Theme.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(text);
            string suffix = trigger is { } label ? Loc.T(label) : "";
            var hint = new TextBlock { Text = suffix, FontSize = 13, Foreground = Theme.TextBrush,
                Margin = new Thickness(suffix.Length > 0 ? 8 : 0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(hint, 1); row.Children.Add(hint);
            var rename = SettingsListAction("edit", renameLabel ?? K.Hotkeys.RenameThisHotkey, () =>
                host.Content = RenameBox(read(), value => { save(value.Trim()); ShowName(); }, ShowName));
            rename.Margin = new Thickness(4, 0, 0, 0);
            Grid.SetColumn(rename, 2); row.Children.Add(rename); host.Content = row;
        }
        ShowName(); return host;
    }

    private static TextBlock OverviewEditCue() => new()
    {
        Text = Loc.T(K.SettingsNavigation.EditEntry), Foreground = Theme.TextBrush, FontSize = 13,
        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
    };

    private static Button SettingsListAction(string iconId, Str title, Action invoke)
    {
        var button = Fluent.Ui(new Button
        {
            Content = Fluent.Vector(iconId, 12, Theme.TextDimBrush), ToolTip = Loc.T(title),
            Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1),
            FocusVisualStyle = null, Width = 28, Height = 28, Padding = new Thickness(0),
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
        string summary = flow == null ? Loc.T(K.Behaviors.Empty) : Loc.F(K.Hotkeys.ConnectedBehavior, cfg.FlowName(flow));
        var entry = SettingsEntry(HotkeyDisplayName(binding), "", "keyboard", () => OpenSettingsBinding(binding));
        entry.Tag = "settings-overview";
        var label = (StackPanel)((Grid)entry.Content).Children[1]; label.Children.RemoveAt(0);
        var name = SettingsOverviewName(() => HotkeyDisplayName(binding), value =>
        {
            binding.Name = value; CommitHotkeys();
            AutomationProperties.SetName(entry, HotkeyDisplayName(binding));
        }, GestureConfig.TriggerLabel(binding.Trigger));
        label.Children.Insert(0, name);
        var caps = new Border { Margin = new Thickness(0, 5, 0, 0) };
        label.Children.Add(caps);
        var target = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
        var workflow = Fluent.Vector("workflow", 14, Theme.TextBrush);
        workflow.Margin = new Thickness(0, 0, 7, 0);
        target.Children.Add(workflow);
        target.Children.Add(new TextBlock { Text = summary, Foreground = Theme.TextBrush, FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = summary, VerticalAlignment = VerticalAlignment.Center });
        label.Children.Add(target);
        var actions = SettingsOverviewActions(entry);
        void PaintEnabled() => label.Opacity = binding.Enabled ? 1 : 0.60;
        var delete = SettingsListAction("trash", K.Settings.DeleteThisHotkey, () => DetachHotkeyAnimated(binding));
        delete.Tag = "settings-hotkey-delete:" + binding.Id;
        var enabled = EnableSwitch(binding, PaintEnabled); enabled.Tag = "settings-hotkey-enabled:" + binding.Id;
        actions.Children.Add(enabled); actions.Children.Add(delete);
        actions.Children.Add(OverviewEditCue());
        void RepaintCaps()
        {
            caps.Child = Keycaps.WrappedRow(binding.Chord, new KeycapTheme { Face = Theme.RowBg, Text = Theme.Text,
                Stroke = Theme.StrokeSoft, Dim = Theme.Text, Size = 11 }, Loc.T(K.Common.NoKey));
        }
        RepaintCaps();
        PaintEnabled();
        entry.Loaded += (_, _) => { Theme.Changed -= RepaintCaps; Theme.Changed += RepaintCaps; RepaintCaps(); };
        entry.Unloaded += (_, _) => Theme.Changed -= RepaintCaps;
        var stroke = new SolidColorBrush(Theme.StrokeSoft); entry.BorderBrush = stroke;
        void PaintConflict()
        {
            bool conflict = _settings.Current.Gestures.ConflictIds().Contains(binding.Id);
            entry.ToolTip = conflict ? Loc.T(K.Hotkeys.AnotherHotkeyAlreadyUsesThis) : null;
            stroke.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(conflict ? Theme.Danger : Theme.StrokeSoft,
                TimeSpan.FromMilliseconds(Fluent.Motion.StateMs)) { EasingFunction = Fluent.Motion.ElegantEase() });
        }
        _hotClashSync.Add(PaintConflict); PaintConflict(); _hotRows[binding.Id] = entry;
        return entry;
    }

    private Button BuildBehaviorOverviewEntry(BehaviorFlow flow)
    {
        var cfg = _settings.Current.Gestures;
        string[] steps = flow.Steps.Select(id => cfg.Graph.Node(id)).OfType<BehaviorNode>()
            .Select(node => GestureActions.LabelOf(node.Action)).ToArray();
        var entry = SettingsEntry(cfg.FlowName(flow), "", "workflow", () => OpenSettingsFlow(flow.Id));
        entry.Tag = "settings-overview";
        var label = (StackPanel)((Grid)entry.Content).Children[1]; label.Children.RemoveAt(0);
        label.Children.Insert(0, SettingsOverviewName(() => cfg.FlowName(flow), value =>
        {
            flow.Name = value; CommitBehaviorGraph(); RebuildHotkeys();
            AutomationProperties.SetName(entry, cfg.FlowName(flow));
        }, renameLabel: K.Behaviors.Rename));
        var sequence = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        for (int i = 0; i < steps.Length; i++)
        {
            var step = OverviewStep(steps[i]);
            if (i == 0)
            {
                sequence.Children.Add(step);
                continue;
            }
            var arrow = Fluent.Vector("chevron-right", 11, Theme.TextBrush);
            arrow.Margin = new Thickness(6, 0, 6, 0);
            sequence.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { arrow, step } });
        }
        if (steps.Length == 0) sequence.Children.Add(OverviewStep(Loc.T(K.Behaviors.NoActions)));
        label.Children.Add(sequence);
        var actions = SettingsOverviewActions(entry);
        var delete = SettingsListAction("trash", K.Behaviors.Delete, () =>
        {
            cfg.Graph.Flows.Remove(flow); _behaviorPath.Clear(); _behaviorFlow = "";
            CommitBehaviorGraph(); RebuildHotkeys(); RenderBehaviors();
            RemoveSettingsListRow(entry);
        });
        delete.Tag = "settings-behavior-delete:" + flow.Id; actions.Children.Add(delete);
        actions.Children.Add(OverviewEditCue());
        return entry;
    }

    private static TextBlock OverviewStep(string text) => new()
    {
        Text = text, Foreground = Theme.TextBrush, FontSize = 13,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 180,
    };
}
