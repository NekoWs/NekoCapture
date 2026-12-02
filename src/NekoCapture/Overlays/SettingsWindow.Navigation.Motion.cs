using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>设置页的切换方向及标题、详情路径栏的过渡。</summary>
public sealed partial class SettingsWindow
{
    private int _settingsCrumbGeneration;
    private int _settingsHeadingGeneration;

    private int SettingsPageDirection(string? visiblePage, SettingsPage target)
    {
        if (visiblePage == null || visiblePage == target.Id || !_settingsPages.TryGetValue(visiblePage, out var previous))
            return 0;
        int from = Array.FindIndex(SettingsNavRoots, item => item.Id == previous.Root);
        int to = Array.FindIndex(SettingsNavRoots, item => item.Id == target.Root);
        if (from < 0 || to < 0) return 0;
        if (from != to) return to.CompareTo(from);
        if (_settingsTabsOf.TryGetValue(target.Root, out var tabs))
        {
            int fromTab = tabs.IndexOf(visiblePage), toTab = tabs.IndexOf(target.Id);
            if (fromTab >= 0 && toTab >= 0) return toTab.CompareTo(fromTab);
        }
        if (CanonicalSettingsPath(target.Id).Contains(visiblePage)) return 1;
        if (CanonicalSettingsPath(visiblePage).Contains(target.Id)) return -1;
        return 0;
    }

    private void UpdateSettingsHeading(SettingsPage target, bool animate, int direction)
    {
        int generation = ++_settingsHeadingGeneration;
        var host = _settingsHeadingHost;
        double from = double.IsFinite(host.Height) ? host.Height : host.ActualHeight;
        RefreshSettingsPageTitle(animate, direction);
        _settingsSummary.Text = IsDetailPage(target.Id) || target.Id is "hotkeys" or "behaviors"
            ? "" : Loc.T(target.Summary);
        _settingsSummary.Visibility = _settingsSummary.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _settingsAddBehavior.Visibility = target.Id == "behaviors" && !SettingsSearchActive
            ? Visibility.Visible : Visibility.Collapsed;
        if (!animate || from <= 0 || host.ActualWidth <= 0)
        {
            host.BeginAnimation(HeightProperty, null);
            host.Height = double.NaN;
            return;
        }
        _settingsHeading.Measure(new Size(host.ActualWidth, double.PositiveInfinity));
        double to = _settingsHeading.DesiredSize.Height;
        host.Height = to;
        var height = SettingsMotion(from, to, SettingsEnterTime);
        height.Completed += (_, _) =>
        {
            if (generation != _settingsHeadingGeneration) return;
            host.BeginAnimation(HeightProperty, null);
            host.Height = double.NaN;
        };
        host.BeginAnimation(HeightProperty, height);
    }

    private void FadeSettingsHeadingDetails(bool animate, bool entering, bool returning = false)
    {
        Fade(_settingsSummary);
        Fade(_settingsAddBehavior);

        void Fade(FrameworkElement detail)
        {
            double from = entering && !returning ? 0 : detail.Opacity;
            detail.BeginAnimation(OpacityProperty, null);
            if (!animate || detail.Visibility != Visibility.Visible) return;
            var fade = SettingsMotion(from, entering ? 1 : 0,
                entering ? TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs) : SettingsExitTime);
            if (!entering) fade.FillBehavior = FillBehavior.HoldEnd;
            detail.BeginAnimation(OpacityProperty, fade);
        }
    }

    private void AnimateSettingsBreadcrumbs(bool visible, double fromHeight, bool animate)
    {
        int generation = ++_settingsCrumbGeneration;
        _settingsCrumbHost.BeginAnimation(HeightProperty, null);
        _settingsCrumbs.BeginAnimation(OpacityProperty, null);
        _settingsCrumbs.RenderTransform = null;
        _settingsCrumbs.Opacity = 1;
        _settingsCrumbs.MinHeight = 0;
        _settingsCrumbHost.IsHitTestVisible = visible;
        if (!animate || (!visible && fromHeight < 0.5))
        {
            _settingsCrumbHost.Height = double.NaN;
            _settingsCrumbHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        _settingsCrumbHost.Visibility = Visibility.Visible;
        double width = Math.Max(1, _settingsScroller.ActualWidth - 48);
        _settingsCrumbs.Measure(new Size(width, double.PositiveInfinity));
        double targetHeight = visible ? _settingsCrumbs.DesiredSize.Height : 0;
        _settingsCrumbs.MinHeight = Math.Max(0, targetHeight - _settingsCrumbs.Margin.Top - _settingsCrumbs.Margin.Bottom);
        _settingsCrumbHost.Height = fromHeight;
        var height = new DoubleAnimation(fromHeight, targetHeight, SettingsEnterTime)
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        height.Completed += (_, _) =>
        {
            if (generation != _settingsCrumbGeneration) return;
            _settingsCrumbHost.BeginAnimation(HeightProperty, null);
            _settingsCrumbHost.Height = double.NaN;
            _settingsCrumbs.MinHeight = 0;
            _settingsCrumbHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        };
        _settingsCrumbHost.BeginAnimation(HeightProperty, height);
        if (!visible) { _settingsCrumbs.Opacity = 0; return; }
        var shift = new TranslateTransform(0, -4); _settingsCrumbs.RenderTransform = shift;
        _settingsCrumbs.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1,
            TimeSpan.FromMilliseconds(Fluent.Motion.StateMs)));
        shift.BeginAnimation(TranslateTransform.YProperty, SettingsMotion(-4, 0, SettingsEnterTime));
    }
}
