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
        controls.Children.Add(SettingsListAction("\uE74D", K.Settings.DeleteThisHotkey, () => DetachHotkeyAnimated(binding)));
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(controls, Dock.Right);
        header.Children.Add(controls);
        var title = SectionHeader(Loc.T(K.SettingsNavigation.KeysAndTrigger));
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        rows.Children.Add(header);
        var nameHost = new ContentControl { HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 240 };
        void ShowName()
        {
            var name = new TextBlock { Text = HotkeyDisplayName(binding), Foreground = Theme.TextBrush, FontSize = 13,
                MaxWidth = 200, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(name);
            line.Children.Add(SettingsListAction("\uE70F", K.Hotkeys.RenameThisHotkey, () =>
            {
                nameHost.Content = RenameBox(HotkeyDisplayName(binding), value =>
                { binding.Name = value.Trim(); CommitHotkeys(); ShowName(); }, ShowName);
            }));
            nameHost.Content = line;
        }
        ShowName();
        rows.Children.Add(LabeledRow(Loc.T(K.SettingsNavigation.BindingName), nameHost, Loc.T(K.Hotkeys.RenameThisHotkey)));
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
            binding.Source = id; CommitHotkeys(); TransitionContent(input, RenderInput);
        };
        AutomationProperties.SetName(source, Loc.T(K.Triggers.Source));
        rows.Children.Add(LabeledRow(Loc.T(K.Triggers.Source), source, Loc.T(K.Triggers.Source)));
        rows.Children.Add(input); RenderInput(); PaintEnabled();
        var card = AboutCard(rows); card.Tag = "settings-binding-input"; card.Padding = new Thickness(20);
        var stroke = new SolidColorBrush(Theme.Stroke); card.BorderBrush = stroke;
        void PaintConflict()
        {
            bool conflict = _settings.Current.Gestures.ConflictIds().Contains(binding.Id);
            card.ToolTip = conflict ? Loc.T(K.Hotkeys.AnotherHotkeyAlreadyUsesThis) : null;
            stroke.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(conflict ? Theme.Danger : Theme.Stroke,
                TimeSpan.FromMilliseconds(Fluent.Motion.StateMs)));
        }
        _hotClashSync.Add(PaintConflict); PaintConflict();
        return card;
    }

    private Border BuildBindingBehaviorCard(GestureBindingDto binding)
    {
        var rows = new StackPanel();
        rows.Children.Add(SectionHeader(Loc.T(K.SettingsNavigation.Execute)));
        var details = new StackPanel();
        void RenderDetails()
        {
            bool connected = _settings.Current.Gestures.Graph.Flow(binding.EntryId) != null;
            var open = SettingsEntry(Loc.T(connected ? K.Hotkeys.EditSharedBehavior : K.Hotkeys.BrowseBehaviors), "", "\uE7A8", () =>
            {
                if (connected) OpenSettingsFlow(binding.EntryId);
                else NavigateSettings("behaviors", true);
            });
            open.Background = Brushes.Transparent;
            open.BorderThickness = new Thickness(0);
            open.Effect = null;
            open.Padding = new Thickness(2, 8, 2, 8);
            open.Margin = new Thickness(0, 4, 0, 0);
            details.Children.Clear();
            details.Children.Add(open);
            details.Children.Add(BindingParameterOverrides(binding));
        }
        var entry = BehaviorEntryRow(binding.EntryId, id =>
        {
            binding.EntryId = id; binding.Overrides.Clear();
            if (id.Length == 0) { binding.Actions = binding.OnFail = Array.Empty<string>(); binding.OnComplete = null; }
            CommitHotkeys(); TransitionContent(details, RenderDetails);
        });
        if (entry is Grid entryRow) AlignBindingValue(entryRow);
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
}
