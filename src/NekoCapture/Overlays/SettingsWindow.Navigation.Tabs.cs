using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>同组分页复用按钮，选中指示线在当前布局中连续滑动。</summary>
public sealed partial class SettingsWindow
{
    private const double TabRowPitch = 34;
    private const double TabStripPadding = 4;
    private readonly List<TabButton> _settingsTabChips = new();
    private IReadOnlyList<string> _settingsTabIds = Array.Empty<string>();
    private double _tabStripTarget;
    private int _tabStripGeneration;
    private DoubleAnimation? _tabSlide;
    private bool TabIndicatorSliding => _tabSlide != null;
    private WrapPanel _settingsTabs = null!;
    private Grid _settingsTabCanvas = null!;
    private Border _settingsTabIndicator = null!;
    private TranslateTransform _settingsTabIndicatorShift = null!;
    private ScaleTransform _settingsTabIndicatorScale = null!;
    private Border _settingsTabHost = null!;

    private sealed record TabButton(string Id, Button Button, TextBlock Label, SolidColorBrush Ink);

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
        BuildSettingsTabs(ids);
        PaintSettingsTabs(false);
        AnimateSettingsTabStrip(animate);
        ResetTabIndicatorAnimation();
        _settingsTabIndicatorScale.ScaleX = 0;
        _settingsTabs.BeginAnimation(OpacityProperty, animate && ids.Count > 0
            ? SettingsMotion(0, 1, TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs)) : null);
    }

    private void BuildSettingsTabs(IReadOnlyList<string> ids)
    {
        _settingsTabs.Children.Clear();
        _settingsTabChips.Clear();
        _settingsTabIds = ids;
        foreach (string id in ids)
        {
            var ink = new SolidColorBrush(Theme.TextDim);
            var label = new TextBlock { Text = _settingsPages[id].Label, FontSize = 12.5, Foreground = ink,
                VerticalAlignment = VerticalAlignment.Center, Tag = "settings-tab-label" };
            var tab = Fluent.Ui(new Button
            {
                Content = label, Height = TabRowPitch - 4, Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(0, 2, 2, 2), Tag = "settings-tab", Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1),
            });
            tab.Click += (_, _) => NavigateSettings(id, true);
            tab.MouseEnter += (_, _) => PaintSettingsTabs(true);
            tab.MouseLeave += (_, _) => PaintSettingsTabs(true);
            AutomationProperties.SetName(tab, label.Text);
            _settingsTabChips.Add(new TabButton(id, tab, label, ink));
            _settingsTabs.Children.Add(tab);
        }
    }

    private void PaintSettingsTabs(bool animate)
    {
        int ms = animate ? Fluent.Motion.QuickMs : 0;
        foreach (var chip in _settingsTabChips)
        {
            bool lit = chip.Id == _currentSettingsPage || chip.Button.IsMouseOver;
            TintColor(chip.Ink, lit ? Theme.Text : Theme.TextDim, ms);
        }
        _settingsTabIndicator.Background = Theme.AccentBrush;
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
        if (chip == null || chip.Label.ActualWidth <= 0) return;
        var at = chip.Label.TranslatePoint(new Point(0, 0), _settingsTabCanvas);
        var tab = chip.Button.TranslatePoint(new Point(0, 0), _settingsTabCanvas);
        double width = chip.Label.ActualWidth;
        double top = tab.Y + chip.Button.ActualHeight - 3;
        var shift = _settingsTabIndicatorShift;
        var scale = _settingsTabIndicatorScale;
        double fromX = shift.X, fromY = shift.Y, fromWidth = scale.ScaleX;
        if (Math.Abs(fromX - at.X) + Math.Abs(fromY - top) + Math.Abs(fromWidth - width) < 0.25) return;
        shift.X = at.X; shift.Y = top; scale.ScaleX = width;
        if (!animate || !_settingsTabIndicator.IsLoaded)
        {
            ResetTabIndicatorAnimation();
            return;
        }
        var duration = TimeSpan.FromMilliseconds(Fluent.Motion.StateMs);
        var slide = SettingsMotion(fromX, at.X, duration);
        _tabSlide = slide;
        slide.Completed += (_, _) => { if (ReferenceEquals(_tabSlide, slide)) _tabSlide = null; };
        shift.BeginAnimation(TranslateTransform.XProperty, slide);
        shift.BeginAnimation(TranslateTransform.YProperty, SettingsMotion(fromY, top, duration));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, SettingsMotion(fromWidth, width, duration));
    }

    private void ResetTabIndicatorAnimation()
    {
        _tabSlide = null;
        _settingsTabIndicatorShift.BeginAnimation(TranslateTransform.XProperty, null);
        _settingsTabIndicatorShift.BeginAnimation(TranslateTransform.YProperty, null);
        _settingsTabIndicatorScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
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
            double available = viewport - host.Margin.Left - host.Margin.Right;
            _settingsTabs.Measure(new Size(available > 0 ? available : double.PositiveInfinity, double.PositiveInfinity));
            target = _settingsTabs.DesiredSize.Height + TabStripPadding;
        }
        if (Math.Abs(target - _tabStripTarget) < 0.5) return;
        int generation = ++_tabStripGeneration;
        _tabStripTarget = target;
        double from = host.Height;
        host.BeginAnimation(HeightProperty, null);
        host.Height = target;
        if (!animate || !host.IsLoaded || Math.Abs(from - target) < 0.5)
        {
            host.Visibility = target > 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        host.Visibility = Visibility.Visible;
        var grow = SettingsMotion(from, target, SettingsEnterTime);
        grow.Completed += (_, _) =>
        {
            if (generation != _tabStripGeneration) return;
            host.BeginAnimation(HeightProperty, null);
            if (target == 0) host.Visibility = Visibility.Collapsed;
        };
        host.BeginAnimation(HeightProperty, grow);
    }
}
