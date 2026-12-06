using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>分页内容即时切换，按各页记忆恢复滚动位置。</summary>
public sealed partial class SettingsWindow
{
    private int _pageMotionGeneration;
    private StackPanel? _displayedSettingsBody;
    private bool _settingsScrollPending;
    private static readonly TimeSpan SettingsEnterTime = TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs);

    private static DoubleAnimation SettingsMotion(double from, double to, TimeSpan duration) =>
        new(from, to, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };

    private void SwitchSettingsPage(SettingsPage target, bool animate, Func<StackPanel> prepareBody,
        Action<StackPanel>? afterLayout = null)
    {
        int generation = ++_pageMotionGeneration;
        var outgoing = _displayedSettingsBody;
        bool changed = !Equals(outgoing?.Tag, target.Id);
        var incoming = changed ? prepareBody() : outgoing!;
        bool transition = changed && animate && _settingsHost.IsLoaded && SystemParameters.ClientAreaAnimation;
        if (changed && outgoing != null)
        {
            if (SettingsInputContains(outgoing, Keyboard.FocusedElement as DependencyObject)) Keyboard.ClearFocus();
            outgoing.Visibility = Visibility.Collapsed;
            outgoing.BeginAnimation(OpacityProperty, null);
        }
        _displayedSettingsBody = incoming;
        UpdateSettingsHeading(target, transition);
        RenderSettingsBreadcrumbs(transition);
        UpdateSettingsTabs(transition);
        incoming.Visibility = Visibility.Visible;
        if (changed)
        {
            Fluent.FadeTabContent(_settingsHeading, transition);
            Fluent.FadeTabContent(incoming, transition);
        }
        RestoreSettingsScroll(target.Id, incoming, generation, afterLayout);
    }

    private void RestoreSettingsScroll(string id, StackPanel body, int generation, Action<StackPanel>? afterLayout)
    {
        _settingsScrollPending = true;
        _settingsScroller.ScrollToVerticalOffset(_settingsScroll.GetValueOrDefault(id));
        Dispatcher.BeginInvoke(() =>
        {
            if (generation != _pageMotionGeneration || !IsLoaded) return;
            _settingsScrollPending = false;
            afterLayout?.Invoke(body);
        }, DispatcherPriority.Loaded);
    }
}
