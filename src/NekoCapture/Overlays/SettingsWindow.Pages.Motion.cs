using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>分页退场、错峰入场与中断时的滚动和布局协调。</summary>
public sealed partial class SettingsWindow
{
    private int _pageMotionGeneration;
    private StackPanel? _displayedSettingsBody;
    private bool _settingsScrollPending;
    private DoubleAnimation? _settingsExit;
    private Action? _pendingSettingsReveal;
    private readonly List<(FrameworkElement Element, Transform? Prior, TranslateTransform Shift, double Opacity)> _pageMotionModules = new();
    private const string SettingsEntranceManualTag = "settings-entrance-manual";
    private const double SettingsPageTravel = 6;

    private static readonly TimeSpan SettingsEnterTime = TimeSpan.FromMilliseconds(Fluent.Motion.EnterMs);
    private static readonly TimeSpan SettingsExitTime = TimeSpan.FromMilliseconds(Fluent.Motion.PressMs);

    private static DoubleAnimation SettingsMotion(double from, double to, TimeSpan duration, EasingMode mode = EasingMode.EaseOut)
        => new(from, to, duration) { EasingFunction = new CubicEase { EasingMode = mode }, FillBehavior = FillBehavior.Stop };

    private void ResetPageModules()
    {
        foreach (var (element, prior, _, opacity) in _pageMotionModules)
        {
            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = opacity;
            element.RenderTransform = prior;
        }
        _pageMotionModules.Clear();
    }

    private void HoldPageModules()
    {
        foreach (var (element, _, shift, _) in _pageMotionModules)
        {
            double opacity = element.Opacity, y = shift.Y;
            element.BeginAnimation(OpacityProperty, null); element.Opacity = opacity;
            shift.BeginAnimation(TranslateTransform.YProperty, null); shift.Y = y;
        }
    }

    private void ResumePageModules()
    {
        foreach (var (element, _, shift, opacity) in _pageMotionModules)
        {
            double from = element.Opacity, y = shift.Y;
            element.Opacity = opacity; shift.Y = 0;
            element.BeginAnimation(OpacityProperty, SettingsMotion(from, opacity, SettingsExitTime));
            shift.BeginAnimation(TranslateTransform.YProperty, SettingsMotion(y, 0, SettingsExitTime));
        }
    }

    private void AnimatePageModules(StackPanel page, int direction)
    {
        var modules = new List<FrameworkElement>();
        void Add(FrameworkElement element)
        {
            if (element.Visibility != Visibility.Visible || Equals(element.Tag, SettingsEntranceManualTag)) return;
            if (element is StackPanel or UniformGrid || element is Grid { Tag: "settings-preset-grid" })
            {
                foreach (var child in ((Panel)element).Children.OfType<FrameworkElement>()) Add(child);
            }
            else modules.Add(element);
        }
        var children = page.Children.OfType<FrameworkElement>().Where(child => child.Visibility == Visibility.Visible).ToArray();
        if (children is [Border { Child: StackPanel rows }]) Add(rows);
        else foreach (var child in children) Add(child);

        double step = Fluent.CascadeStepMs(modules.Count, Fluent.Motion.EnterMs, Fluent.Motion.EnterMs + Fluent.Motion.QuickMs);
        for (int i = 0; i < modules.Count; i++)
        {
            var element = modules[i];
            var prior = element.RenderTransform;
            var shift = new TranslateTransform();
            double opacity = element.Opacity;
            _pageMotionModules.Add((element, prior, shift, opacity));
            element.RenderTransform = prior == null || prior == Transform.Identity
                ? shift : new TransformGroup { Children = { prior, shift } };
            var delay = TimeSpan.FromMilliseconds(step * i);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fadeFrames = DelayedMotion(0, opacity, delay, ease);
            element.BeginAnimation(OpacityProperty, fadeFrames);
            if (direction != 0)
                shift.BeginAnimation(TranslateTransform.YProperty, DelayedMotion(direction * SettingsPageTravel, 0, delay, ease));
        }
    }

    private static DoubleAnimationUsingKeyFrames DelayedMotion(double from, double to, TimeSpan delay, IEasingFunction easing,
        TimeSpan? duration = null)
    {
        var motion = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > TimeSpan.Zero) motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(delay)));
        motion.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(delay + (duration ?? SettingsEnterTime)), easing));
        return motion;
    }

    private static void SlideSettingsExit(TranslateTransform shift, int direction)
    {
        double target = -direction * SettingsPageTravel;
        if ((double)shift.GetAnimationBaseValue(TranslateTransform.YProperty) == target) return;
        double from = shift.Y;
        shift.Y = target;
        shift.BeginAnimation(TranslateTransform.YProperty, SettingsMotion(from, target, SettingsExitTime, EasingMode.EaseIn));
    }

    private void SwitchSettingsPage(SettingsPage target, bool animate, Func<StackPanel> prepareBody,
        Action<StackPanel>? afterLayout = null)
    {
        int generation = ++_pageMotionGeneration;
        var outgoing = _displayedSettingsBody;
        bool returning = Equals(outgoing?.Tag, target.Id);
        int direction = SettingsPageDirection(outgoing?.Tag as string, target);
        var outgoingShift = outgoing?.RenderTransform as TranslateTransform;

        void Reveal()
        {
            if (generation != _pageMotionGeneration) return;
            _settingsExit = null;
            _pendingSettingsReveal = null;
            var incoming = returning ? outgoing! : prepareBody();
            if (outgoing != null && !returning)
            {
                outgoing.Visibility = Visibility.Collapsed;
                outgoing.BeginAnimation(OpacityProperty, null);
                outgoing.RenderTransform = null;
                ResetPageModules();
            }
            _displayedSettingsBody = incoming;
            UpdateSettingsHeading(target, animate, direction);
            RenderSettingsBreadcrumbs(animate);
            UpdateSettingsTabs(animate);

            double opacity = returning ? incoming.Opacity : 0;
            double y = returning ? outgoingShift?.Y ?? 0 : 0;
            incoming.BeginAnimation(OpacityProperty, null);
            incoming.RenderTransform = null;
            if (animate && returning)
            {
                ResumePageModules();
                var shift = new TranslateTransform();
                incoming.RenderTransform = shift;
                shift.BeginAnimation(TranslateTransform.YProperty, SettingsMotion(y, 0, SettingsExitTime));
            }
            else if (animate) AnimatePageModules(incoming, direction);
            if (animate)
            {
                var duration = TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs);
                incoming.BeginAnimation(OpacityProperty, SettingsMotion(opacity, 1, duration));
            }
            FadeSettingsHeadingDetails(animate, entering: true, returning);
            if (!returning && target.Id == "tray") PlayTrayMenuEntrance(animate);
            incoming.IsHitTestVisible = true;
            incoming.Visibility = Visibility.Visible;
            _settingsScroller.IsHitTestVisible = true;
            RestoreSettingsScroll(target.Id, incoming, generation, afterLayout);
        }

        if (!animate || outgoing == null || returning || !outgoing.IsVisible) { Reveal(); return; }

        // 连续请求共用正在播放的退场，只让最后一个目标装配和定位。
        _pendingSettingsReveal = Reveal;
        if (_settingsExit != null)
        {
            if (outgoingShift != null) SlideSettingsExit(outgoingShift, direction);
            return;
        }
        if (SettingsInputContains(outgoing, Keyboard.FocusedElement as DependencyObject)) Keyboard.ClearFocus();
        outgoing.IsHitTestVisible = false;
        _settingsScroller.IsHitTestVisible = false;
        HoldPageModules();
        var exitShift = new TranslateTransform(0, outgoingShift?.Y ?? 0);
        outgoing.RenderTransform = exitShift;
        SlideSettingsExit(exitShift, direction);
        var exit = SettingsMotion(outgoing.Opacity, 0, SettingsExitTime, EasingMode.EaseIn);
        exit.FillBehavior = FillBehavior.HoldEnd;
        _settingsExit = exit;
        exit.Completed += (_, _) =>
        {
            if (ReferenceEquals(_settingsExit, exit)) _pendingSettingsReveal?.Invoke();
        };
        outgoing.BeginAnimation(OpacityProperty, exit);
        FadeSettingsHeadingDetails(animate: true, entering: false);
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
