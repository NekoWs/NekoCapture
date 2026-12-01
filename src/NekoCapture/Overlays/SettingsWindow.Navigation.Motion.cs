using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>详情路径栏按当前高度连续展开和收起。</summary>
public sealed partial class SettingsWindow
{
    private int _settingsCrumbGeneration;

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
