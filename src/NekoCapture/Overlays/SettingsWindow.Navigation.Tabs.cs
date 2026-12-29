using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>同组页签复用按钮，换组时在同一轨道区域交接内容。</summary>
public sealed partial class SettingsWindow
{
    private const double TabGroupShift = 6;
    private readonly List<TabGroup> _settingsTabGroups = new();
    private TabGroup? _settingsTabGroup;
    private double _tabStripTarget;
    private int _tabStripGeneration;
    private Border _settingsTabHost = null!;
    private Grid _settingsTabLayers = null!;

    private sealed record TabButton(string Id, Button Button, SolidColorBrush Ink);

    private sealed record TabGroup(IReadOnlyList<string> Ids, WrapPanel Tabs, Grid Canvas, SelectionHighlight Indicator, Border Rail)
    {
        /// <summary>当前分组中可以选中的分页按钮。</summary>
        public readonly List<TabButton> Chips = new();
        /// <summary>只允许最近一次过渡移除轨道。</summary>
        public int Generation;
    }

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
        var previous = _settingsTabGroup;
        if (ReferenceEquals(ids, previous?.Ids) || ids.Count == 0 && previous == null) return;
        bool transition = animate && _settingsTabHost.IsLoaded && SystemParameters.ClientAreaAnimation;
        var next = _settingsTabGroups.FirstOrDefault(group => ReferenceEquals(group.Ids, ids));
        if (ids.Count > 0 && next == null)
        {
            next = BuildSettingsTabs(ids);
            if (transition) PrepareTabEntrance(next);
            _settingsTabGroups.Add(next);
            _settingsTabLayers.Children.Add(next.Rail);
        }
        _settingsTabGroup = next;
        foreach (var group in _settingsTabGroups.ToArray())
        {
            if (group == next) continue;
            group.Rail.IsHitTestVisible = false;
            Panel.SetZIndex(group.Rail, 0);
            if (!transition || group.Rail.Opacity <= 0 || group.Rail.ActualWidth <= 0)
            {
                RemoveTabGroup(group);
                continue;
            }
            if (group != previous) continue;
            foreach (var chip in group.Chips) chip.Button.Focusable = false;
            group.Rail.Width = group.Rail.ActualWidth;
            AnimateTabGroup(group, enter: false);
        }
        if (next != null)
        {
            next.Rail.IsHitTestVisible = true;
            Panel.SetZIndex(next.Rail, 1);
            next.Rail.Width = double.NaN;
            foreach (var chip in next.Chips) chip.Button.Focusable = true;
            if (_settingsTabGroups.Count == 1) AnimateTabGroup(next, enter: true, animate: transition);
        }
        PaintSettingsTabs(false);
        AnimateSettingsTabStrip(transition);
    }

    private TabGroup BuildSettingsTabs(IReadOnlyList<string> ids)
    {
        var tabs = new WrapPanel { VerticalAlignment = VerticalAlignment.Top };
        var indicator = new SelectionHighlight(10);
        var canvas = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Children = { indicator, tabs } };
        var rail = Fluent.TabRailFrame(canvas);
        rail.RenderTransform = new TranslateTransform();
        var group = new TabGroup(ids, tabs, canvas, indicator, rail);
        foreach (string id in ids)
        {
            var ink = new SolidColorBrush(Theme.TextDim);
            string title = _settingsPages[id].Label;
            string caption = !Loc.IsEnglish ? title : id switch
            {
                "selection" => Loc.T(K.Actions.ScopeSelectLabel),
                "editing" => Loc.T(K.Common.Editor),
                "files" => Loc.T(K.SettingsNavigation.ShortFiles),
                "screenshot-history" or "recording-history" => Loc.T(K.SettingsNavigation.ShortHistory),
                _ => title,
            };
            var tab = Fluent.TabRailButton(caption);
            tab.FontSize = 14;
            tab.Height = 34;
            if (title != caption) tab.ToolTip = title;
            tab.Foreground = ink;
            tab.Tag = "settings-tab";
            tab.Click += (_, _) => { if (ReferenceEquals(group, _settingsTabGroup)) NavigateSettings(id, true); };
            tab.MouseEnter += (_, _) => PaintSettingsTabs(true);
            tab.MouseLeave += (_, _) => PaintSettingsTabs(true);
            AutomationProperties.SetName(tab, _settingsPages[id].Label);
            group.Chips.Add(new TabButton(id, tab, ink));
            tabs.Children.Add(tab);
        }
        return group;
    }

    private static void PrepareTabEntrance(TabGroup group)
    {
        group.Rail.Opacity = 0;
        ((TranslateTransform)group.Rail.RenderTransform).Y = TabGroupShift;
    }

    private void AnimateTabGroup(TabGroup group, bool enter, bool animate = true, double delayMs = 0)
    {
        var rail = group.Rail;
        var shift = (TranslateTransform)rail.RenderTransform;
        double fromOpacity = rail.Opacity, fromY = shift.Y;
        double opacity = enter ? 1 : 0, y = enter ? 0 : -TabGroupShift;
        int generation = ++group.Generation;
        rail.Opacity = opacity;
        shift.Y = y;
        if (!animate)
        {
            rail.BeginAnimation(OpacityProperty, null);
            shift.BeginAnimation(TranslateTransform.YProperty, null);
            return;
        }
        var fade = CreateMotion(fromOpacity, opacity);
        if (!enter) fade.Completed += (_, _) =>
        {
            if (group.Generation != generation) return;
            RemoveTabGroup(group);
            // 旧轨道完全退场后，再让最新一组进入。换页期间只有一组文字可见。
            if (_settingsTabGroups.Count == 1 && _settingsTabGroup is { } next)
                AnimateTabGroup(next, enter: true);
        };
        rail.ApplyAnimationClock(OpacityProperty, fade);
        Fluent.StartMotionClock(fade);
        var slide = CreateMotion(fromY, y);
        shift.ApplyAnimationClock(TranslateTransform.YProperty, slide);
        Fluent.StartMotionClock(slide);

        AnimationClock CreateMotion(double from, double to) => enter
            ? Fluent.NavigationMotion(from, to, Fluent.Motion.TabSelectionMs, delayMs).CreateClock()
            : new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(Fluent.Motion.TabGroupExitMs))
            {
                EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn),
                FillBehavior = FillBehavior.Stop,
            }.CreateClock();
    }

    private void RemoveTabGroup(TabGroup group)
    {
        group.Generation++;
        _settingsTabLayers.Children.Remove(group.Rail);
        _settingsTabGroups.Remove(group);
        group.Rail.BeginAnimation(OpacityProperty, null);
        ((TranslateTransform)group.Rail.RenderTransform).BeginAnimation(TranslateTransform.YProperty, null);
    }

    private void PaintSettingsTabs(bool animate)
    {
        if (_settingsTabGroup is not { } group) return;
        int ms = animate ? Fluent.Motion.QuickMs : 0;
        Color selected = Fluent.TabSelectionColor;
        foreach (var chip in group.Chips)
        {
            var ink = chip.Id == _currentSettingsPage ? Fluent.AccentTextOn(selected)
                : chip.Button.IsMouseOver ? Theme.Text : Theme.TextDim;
            TintColor(chip.Ink, ink, ms);
        }
        if (group.Indicator.Fill is not SolidColorBrush fill || fill.Color != selected)
            group.Indicator.Fill = new SolidColorBrush(selected);
    }

    private static void TintColor(SolidColorBrush brush, Color to, int ms)
    {
        Color from = brush.Color;
        if (ms > 0 && (Color)brush.GetAnimationBaseValue(SolidColorBrush.ColorProperty) == to) return;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
        brush.Color = to;
        if (ms > 0 && from != to)
            brush.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { FillBehavior = FillBehavior.Stop, EasingFunction = Fluent.Motion.ElegantEase() });
    }

    private void PlaceTabIndicator(bool animate)
    {
        if (_settingsTabGroup is not { } group || !ReferenceEquals(SettingsTabIds(), group.Ids)) return;
        var chip = group.Chips.FirstOrDefault(item => item.Id == _currentSettingsPage);
        if (chip == null || chip.Button.ActualWidth <= 0) return;
        var at = chip.Button.TranslatePoint(new Point(), group.Canvas);
        group.Indicator.MoveTo(new Rect(at, chip.Button.RenderSize), animate);
    }

    private void AnimateSettingsTabStrip(bool animate)
    {
        var host = _settingsTabHost;
        double target = 0;
        if (_settingsTabGroup is { } group)
        {
            double viewport = (host.Parent as FrameworkElement)?.ActualWidth ?? 0;
            double chrome = 2 * Fluent.TabRailInset;
            double available = viewport - host.Margin.Left - host.Margin.Right - chrome;
            group.Tabs.Measure(new Size(available > 0 ? available : double.PositiveInfinity, double.PositiveInfinity));
            target = group.Tabs.DesiredSize.Height + chrome;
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
        var grow = Fluent.NavigationMotion(from, target, Fluent.Motion.TabSelectionMs);
        grow.FillBehavior = FillBehavior.HoldEnd;
        grow.Completed += (_, _) =>
        {
            if (generation != _tabStripGeneration) return;
            host.Height = target;
            host.BeginAnimation(HeightProperty, null);
            if (target == 0) host.Visibility = Visibility.Collapsed;
        };
        var height = grow.CreateClock();
        host.ApplyAnimationClock(HeightProperty, height);
        Fluent.StartMotionClock(height);
    }
}
