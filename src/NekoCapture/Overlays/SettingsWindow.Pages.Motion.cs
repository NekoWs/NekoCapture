using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
    private readonly ConditionalWeakTable<Panel, List<AnimationClock>> _pageEntranceClocks = new();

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
            ClearPageEntrance(outgoing);
        }
        _displayedSettingsBody = incoming;
        UpdateSettingsHeading(target, transition);
        RenderSettingsBreadcrumbs(transition);
        UpdateSettingsTabs(transition);
        incoming.Visibility = Visibility.Visible;
        if (transition)
        {
            AnimateSettingsHeadingEntrance();
            AnimatePageEntrance(incoming, Fluent.Motion.PageEntranceDelayMs);
        }
        RestoreSettingsScroll(target.Id, incoming, generation, afterLayout);
    }

    private void AnimateSettingsHeadingEntrance() => Fluent.CascadeIn([_settingsSummary, _settingsAddBehavior],
        risePx: 0, itemMs: Fluent.Motion.PageRowEntranceMs, leadMs: Fluent.Motion.TitleEntranceDelayMs + Fluent.Motion.CascadeIntervalMs / 2);

    private void AnimatePageEntrance(Panel page, double leadMs = 0)
    {
        ClearPageEntrance(page);
        var modules = PageEntranceItems(page).ToArray();
        if (modules.Length == 0) return;
        var clocks = _pageEntranceClocks.GetValue(page, panel =>
        {
            panel.Unloaded += (_, _) => ClearPageEntrance(panel);
            return new();
        });

        var offset = page.RenderTransform as TranslateTransform;
        if (offset == null && Fluent.HasNoTransform(page))
        {
            page.RenderTransform = offset = new TranslateTransform();
        }
        if (offset != null && offset.X == 0 && (double)offset.GetAnimationBaseValue(TranslateTransform.YProperty) == 0)
        {
            var lift = Fluent.NavigationMotion(6, 0, Fluent.Motion.PageEntranceMs, leadMs).CreateClock();
            offset.ApplyAnimationClock(TranslateTransform.YProperty, lift);
            Start(lift);
        }

        for (int i = 0; i < modules.Length; i++)
        {
            var module = modules[i];
            double delay = leadMs + Math.Min(Fluent.Motion.CascadeIntervalMs * i, Fluent.Motion.CascadeSpreadMs);
            Fade(module, Fluent.Motion.PageEntranceMs, delay);
            if (module is not Border { Child: StackPanel content }) continue;
            int row = 0;
            foreach (var item in PageEntranceItems(content))
            {
                double rowDelay = Math.Min(Fluent.Motion.CascadeIntervalMs * ++row, Fluent.Motion.CascadeSpreadMs);
                Fade(item, Fluent.Motion.PageRowEntranceMs, delay + rowDelay);
            }
        }

        void Fade(FrameworkElement element, int duration, double delay)
        {
            double opacity = (double)element.GetAnimationBaseValue(OpacityProperty);
            var clock = Fluent.NavigationMotion(0, opacity, duration, delay).CreateClock();
            element.ApplyAnimationClock(OpacityProperty, clock);
            Start(clock);
        }

        void Start(AnimationClock clock)
        {
            clocks.Add(clock);
            clock.Controller?.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
        }
    }

    private static IEnumerable<FrameworkElement> PageEntranceItems(Panel container)
    {
        foreach (var child in container.Children.OfType<FrameworkElement>())
        {
            if (child.Visibility != Visibility.Visible) continue;
            // 折叠容器管理自己的透明度，页面时钟只作用于内部已展开的内容。
            FrameworkElement element = child;
            if (Fluent.HasRevealMotion(child))
            {
                if (child is not Border { Child: FrameworkElement content }) continue;
                element = content;
            }
            if (element is StackPanel or UniformGrid || element is Grid { Tag: "settings-preset-grid" })
            {
                foreach (var nested in PageEntranceItems((Panel)element)) yield return nested;
            }
            else yield return element;
        }
    }

    private void ClearPageEntrance(Panel? page)
    {
        if (page == null || !_pageEntranceClocks.TryGetValue(page, out var clocks)) return;
        foreach (var clock in clocks) clock.Controller?.Remove();
        clocks.Clear();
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
