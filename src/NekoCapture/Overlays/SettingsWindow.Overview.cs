using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>概览页提供常用设置和使用指南入口。</summary>
public sealed partial class SettingsWindow
{
    private void BuildSettingsOverview(StackPanel panel)
    {
        panel.Children.Add(SectionHeader(Loc.T(K.SettingsNavigation.QuickSettings)));
        var quick = new UniformGrid { Columns = 2 };
        string[] pages = ["hotkeys", "presets", "selection", "record-quality", "files", "theme"];
        for (int i = 0; i < pages.Length; i++)
        {
            var link = SettingsPageEntry(pages[i], compact: true);
            link.MinHeight = 78;
            link.Margin = new Thickness(i % 2 == 0 ? 0 : SettingsCardGap / 2, 0,
                i % 2 == 0 ? SettingsCardGap / 2 : 0, SettingsCardGap);
            quick.Children.Add(link);
        }
        panel.Children.Add(quick);
        panel.Children.Add(SettingsEntry(Loc.T(K.Help.UsageGuide), Loc.T(K.SettingsNavigation.GuideHint), "\uE946",
            () => HelpWindow.ShowOrFocus()));
    }
}
