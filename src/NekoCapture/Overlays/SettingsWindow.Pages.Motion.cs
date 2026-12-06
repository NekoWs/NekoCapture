using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>分页内容即时切换，按模块入场并按页恢复滚动位置。</summary>
public sealed partial class SettingsWindow
{
    private int _pageMotionGeneration;
    private StackPanel? _displayedSettingsBody;
    private bool _settingsScrollPending;
    private readonly List<AnimationClock> _pageEntranceClocks = new();
    private const string SettingsManagedEntranceTag = "settings-managed-entrance";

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
            ClearPageEntrance();
        }
        _displayedSettingsBody = incoming;
        UpdateSettingsHeading(target, transition);
        RenderSettingsBreadcrumbs(transition);
        UpdateSettingsTabs(transition);
        incoming.Visibility = Visibility.Visible;
        if (changed)
        {
            Fluent.FadeTabContent(_settingsSummary, transition, delayMs: 12);
            Fluent.FadeTabContent(_settingsAddBehavior, transition, delayMs: 12);
            if (transition) AnimatePageEntrance(incoming);
        }
        RestoreSettingsScroll(target.Id, incoming, generation, afterLayout);
    }

    private void AnimatePageEntrance(StackPanel page)
    {
        var modules = new List<FrameworkElement>();
        var children = page.Children.OfType<FrameworkElement>().Where(child => child.Visibility == Visibility.Visible).ToArray();
        if (children is [Border { Child: StackPanel rows }]) Add(rows);
        else foreach (var child in children) Add(child);

        double step = Math.Min(12, Fluent.Motion.PageStaggerMs / (double)Math.Max(1, modules.Count - 1));
        for (int i = 0; i < modules.Count; i++)
            if (Fluent.FadeTabContent(modules[i], animate: true, delayMs: step * i, initialOpacity: 0.70) is { } clock)
                _pageEntranceClocks.Add(clock);

        void Add(FrameworkElement element)
        {
            if (element.Visibility != Visibility.Visible || Equals(element.Tag, SettingsManagedEntranceTag)) return;
            if (element is StackPanel or UniformGrid || element is Grid { Tag: "settings-preset-grid" })
            {
                foreach (var child in ((Panel)element).Children.OfType<FrameworkElement>()) Add(child);
            }
            else if (!DependencyPropertyHelper.GetValueSource(element, OpacityProperty).IsAnimated)
                modules.Add(element);
        }
    }

    private void ClearPageEntrance()
    {
        foreach (var clock in _pageEntranceClocks) clock.Controller?.Remove();
        _pageEntranceClocks.Clear();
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
