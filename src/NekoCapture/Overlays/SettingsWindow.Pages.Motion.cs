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
        if (changed)
        {
            Fluent.FadeTabContent(_settingsSummary, transition, delayMs: Fluent.Motion.PageStaggerMs / 3.0, initialOpacity: 0.24);
            Fluent.FadeTabContent(_settingsAddBehavior, transition, delayMs: Fluent.Motion.PageStaggerMs / 3.0, initialOpacity: 0.24);
            if (transition) AnimatePageEntrance(incoming);
        }
        RestoreSettingsScroll(target.Id, incoming, generation, afterLayout);
    }

    private void AnimatePageEntrance(Panel page)
    {
        var clocks = _pageEntranceClocks.GetValue(page, panel =>
        {
            panel.Unloaded += (_, _) => ClearPageEntrance(panel);
            return new();
        });
        var modules = new List<FrameworkElement>();
        foreach (var child in page.Children.OfType<FrameworkElement>()) Add(child);
        if (modules.Count == 0) return;

        var offset = page.RenderTransform as TranslateTransform;
        if (offset == null && Fluent.HasNoTransform(page))
        {
            page.RenderTransform = offset = new TranslateTransform();
        }
        if (offset != null && offset.X == 0 && (double)offset.GetAnimationBaseValue(TranslateTransform.YProperty) == 0)
        {
            var lift = Fluent.NavigationMotion(6, 0, Fluent.Motion.PageEntranceMs).CreateClock();
            offset.ApplyAnimationClock(TranslateTransform.YProperty, lift);
            Start(lift);
        }

        double step = Math.Min(Fluent.Motion.PageStaggerMs * 0.45, Fluent.Motion.PageStaggerMs / (double)Math.Max(1, modules.Count - 1));
        for (int i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            double delay = step * i;
            Fade(module, Fluent.Motion.PageEntranceMs, delay);
            if (module is not Border { Child: StackPanel content }) continue;
            var rows = content.Children.OfType<FrameworkElement>().Where(EntersWithPage).ToArray();
            double rowStep = Math.Min(Fluent.Motion.PageStaggerMs * 0.28, Fluent.Motion.PageStaggerMs * 0.83 / Math.Max(1, rows.Length - 1));
            for (int row = 0; row < rows.Length; row++)
                Fade(rows[row], Fluent.Motion.PageRowEntranceMs, delay + Fluent.Motion.PageStaggerMs / 2.0 + rowStep * row);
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

        void Add(FrameworkElement element)
        {
            if (!EntersWithPage(element)) return;
            if (element is StackPanel or UniformGrid || element is Grid { Tag: "settings-preset-grid" })
            {
                foreach (var child in ((Panel)element).Children.OfType<FrameworkElement>()) Add(child);
            }
            else modules.Add(element);
        }
    }

    private static bool EntersWithPage(FrameworkElement element) =>
        element.Visibility == Visibility.Visible && !Fluent.HasRevealMotion(element);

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
