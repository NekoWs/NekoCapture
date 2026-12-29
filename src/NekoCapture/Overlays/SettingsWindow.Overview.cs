using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>概览页提供常用设置和使用指南入口。</summary>
public sealed partial class SettingsWindow
{
    private void BuildSettingsOverview(StackPanel panel)
    {
        AddOverviewShortcuts(panel);
        panel.Children.Add(SectionHeader(Loc.T(K.SettingsNavigation.QuickSettings)));
        var quick = new UniformGrid { Columns = 2 };
        string[] pages = ["hotkeys", "behaviors", "selection", "record-export", "files", "theme", "presets", "record-quality"];
        for (int i = 0; i < pages.Length; i++)
        {
            var link = SettingsPageEntry(pages[i], compact: true);
            link.MinHeight = 70;
            link.Margin = new Thickness(i % 2 == 0 ? 0 : SettingsCardGap / 2, 0,
                i % 2 == 0 ? SettingsCardGap / 2 : 0, SettingsCardGap);
            quick.Children.Add(link);
        }
        panel.Children.Add(quick);
        panel.Children.Add(SettingsEntry(Loc.T(K.Help.UsageGuide), Loc.T(K.SettingsNavigation.GuideHint), "guide",
            () => HelpWindow.ShowOrFocus()));
    }

    private void AddOverviewShortcuts(StackPanel panel)
    {
        var config = _settings.Current.Gestures;
        var conflicts = config.ConflictIds();
        var shortcuts = config.Bindings.Where(binding => binding.Source == TriggerSources.Keyboard && binding.Enabled
            && binding.ToBinding() != null
            && !conflicts.Contains(binding.Id) && config.RunnableFlow(binding)).Take(4).ToArray();
        var rows = new StackPanel();
        if (!config.Enabled || shortcuts.Length == 0)
            rows.Children.Add(SettingsEntry(Loc.T(K.Behaviors.ConfigureKeys),
                Loc.T(config.Enabled ? K.Behaviors.NoRunnable : K.Behaviors.Paused), "keyboard",
                () => NavigateSettings("hotkeys", true), compact: true));
        else
        {
            panel.Children.Add(SectionHeader(Loc.T(K.Behaviors.ReadySteps)));
            var card = AboutCard(rows);
            card.Padding = new Thickness(8, 5, 8, 5);
            foreach (var binding in shortcuts)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                string title = $"{HotkeyDisplayName(binding)} {Loc.T(GestureConfig.TriggerLabel(binding.Trigger))}".TrimEnd();
                var label = new TextBlock { Text = title, ToolTip = title, Foreground = Theme.TextBrush,
                    FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis };
                row.Children.Add(label);
                var keys = Keycaps.WrappedRow(binding.Chord, new KeycapTheme { Face = Theme.RowBg, Text = Theme.Text,
                    Stroke = Theme.StrokeSoft, Dim = Theme.Text, Size = 11 }, Loc.T(K.Common.NoKey));
                keys.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(keys, 1); row.Children.Add(keys);
                var arrow = Fluent.Vector("chevron-right", 11, Theme.TextDimBrush);
                arrow.Margin = new Thickness(12, 0, 0, 0);
                arrow.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(arrow, 2); row.Children.Add(arrow);
                var link = SettingsSurfaceButton(row);
                link.Tag = "overview-shortcut:" + binding.Id;
                link.Padding = new Thickness(10, 5, 10, 5);
                link.BorderThickness = new Thickness(0);
                link.ToolTip = SequenceSummary(config, config.Graph.Flow(binding.EntryId)!, binding);
                AutomationProperties.SetName(link, Loc.F(K.Common.LabelWithContext, title, binding.Chord));
                link.Click += (_, _) => OpenSettingsBinding(binding);
                rows.Children.Add(link);
            }
            panel.Children.Add(card);
            return;
        }
        panel.Children.Add(rows);
    }
}
