using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>同组分页复用按钮，选中底色随页签移动。</summary>
public sealed partial class SettingsWindow
{
    private readonly List<TabButton> _settingsTabChips = new();
    private IReadOnlyList<string> _settingsTabIds = Array.Empty<string>();
    private double _tabStripTarget;
    private int _tabStripGeneration;
    private WrapPanel _settingsTabs = null!;
    private Grid _settingsTabCanvas = null!;
    private SelectionHighlight _settingsTabIndicator = null!;
    private Border _settingsTabHost = null!;
    private Border _settingsTabRail = null!;

    private sealed record TabButton(string Id, Button Button, SolidColorBrush Ink);

    private IReadOnlyList<string> SettingsTabIds()
    {
        if (SettingsSearchActive || IsDetailPage(_currentSettingsPage)) return Array.Empty<string>();
        if (_settingsPages.TryGetValue(_currentSettingsPage, out var page)
            && _settingsTabsOf.TryGetValue(page.Root, out var ids) && ids.Count > 1) return ids;
        return Array.Empty<string>();
    }

    private void UpdateSettingsTabs(bool animate)
    {
        var ids = SettingsTabIds();
        if (ReferenceEquals(ids, _settingsTabIds)) return;
        _settingsTabIndicator.MoveTo(Rect.Empty, animate: false);
        BuildSettingsTabs(ids);
        PaintSettingsTabs(false);
        _settingsTabRail.Visibility = ids.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AnimateSettingsTabStrip(animate);
        Fluent.FadeTabContent(_settingsTabRail, animate && ids.Count > 0);
    }

    private void BuildSettingsTabs(IReadOnlyList<string> ids)
    {
        _settingsTabs.Children.Clear();
        _settingsTabChips.Clear();
        _settingsTabIds = ids;
        foreach (string id in ids)
        {
            var ink = new SolidColorBrush(Theme.TextDim);
            var tab = Fluent.TabRailButton(_settingsPages[id].Label);
            tab.Foreground = ink;
            tab.Tag = "settings-tab";
            tab.Click += (_, _) => NavigateSettings(id, true);
            tab.MouseEnter += (_, _) => PaintSettingsTabs(true);
            tab.MouseLeave += (_, _) => PaintSettingsTabs(true);
            AutomationProperties.SetName(tab, _settingsPages[id].Label);
            _settingsTabChips.Add(new TabButton(id, tab, ink));
            _settingsTabs.Children.Add(tab);
        }
    }

    private void PaintSettingsTabs(bool animate)
    {
        int ms = animate ? Fluent.Motion.QuickMs : 0;
        Color selected = Fluent.TabSelectionColor;
        foreach (var chip in _settingsTabChips)
        {
            var ink = chip.Id == _currentSettingsPage ? Fluent.AccentTextOn(selected)
                : chip.Button.IsMouseOver ? Theme.Text : Theme.TextDim;
            TintColor(chip.Ink, ink, ms);
        }
        if (_settingsTabIndicator.Fill is not SolidColorBrush fill || fill.Color != selected)
            _settingsTabIndicator.Fill = new SolidColorBrush(selected);
    }

    private static void TintColor(SolidColorBrush brush, Color to, int ms)
    {
        Color from = brush.Color;
        if (ms > 0 && (Color)brush.GetAnimationBaseValue(SolidColorBrush.ColorProperty) == to) return;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
        brush.Color = to;
        if (ms > 0 && from != to)
            brush.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { FillBehavior = FillBehavior.Stop });
    }

    private void PlaceTabIndicator(bool animate)
    {
        if (!ReferenceEquals(SettingsTabIds(), _settingsTabIds)) return;
        var chip = _settingsTabChips.FirstOrDefault(item => item.Id == _currentSettingsPage);
        if (chip == null || chip.Button.ActualWidth <= 0) return;
        var at = chip.Button.TranslatePoint(new Point(), _settingsTabCanvas);
        _settingsTabIndicator.MoveTo(new Rect(at, chip.Button.RenderSize), animate);
    }

    private void SyncTabStripHeight()
    {
        if (!ReferenceEquals(SettingsTabIds(), _settingsTabIds)) return;
        AnimateSettingsTabStrip(_settingsTabHost.HasAnimatedProperties);
    }

    private void AnimateSettingsTabStrip(bool animate)
    {
        var host = _settingsTabHost;
        double target = 0;
        if (_settingsTabChips.Count > 0)
        {
            double viewport = (host.Parent as FrameworkElement)?.ActualWidth ?? 0;
            double chrome = 2 * Fluent.TabRailInset;
            double available = viewport - host.Margin.Left - host.Margin.Right - chrome;
            _settingsTabs.Measure(new Size(available > 0 ? available : double.PositiveInfinity, double.PositiveInfinity));
            target = _settingsTabs.DesiredSize.Height + chrome;
        }
        if (Math.Abs(target - _tabStripTarget) < 0.5) return;
        int generation = ++_tabStripGeneration;
        _tabStripTarget = target;
        double from = host.Height;
        host.BeginAnimation(HeightProperty, null);
        if (!animate || !host.IsLoaded || !SystemParameters.ClientAreaAnimation || Math.Abs(from - target) < 0.5)
        {
            host.Height = target;
            host.Visibility = target > 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        host.Visibility = Visibility.Visible;
        host.Height = from;
        var grow = SettingsMotion(from, target, SettingsEnterTime);
        grow.FillBehavior = FillBehavior.HoldEnd;
        grow.Completed += (_, _) =>
        {
            if (generation != _tabStripGeneration) return;
            host.Height = target;
            host.BeginAnimation(HeightProperty, null);
            if (target == 0) host.Visibility = Visibility.Collapsed;
        };
        host.BeginAnimation(HeightProperty, grow);
    }
}
