using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NekoCapture.Core;

/// <summary>折叠区域的高度、位移与透明度过渡。</summary>
public static partial class Fluent
{
    /// <summary>折叠内容的默认横向位移，单位为 DIP。</summary>
    public const double RevealShift = 14;

    private static readonly TimeSpan RevealOverlap = TimeSpan.FromMilliseconds(Motion.EnterMs / 2);
    private static readonly TimeSpan ConcealOverlap = TimeSpan.FromMilliseconds(Motion.QuickMs / 2);
    private static readonly ConditionalWeakTable<FrameworkElement, RevealState> RevealStates = new();

    private sealed class RevealState
    {
        /// <summary>折叠区域的过渡代数，仅当前过渡可以提交终态。</summary>
        public int Generation;
    }

    /// <summary>创建可按自然高度展开的折叠容器，子内容的外边距计入动画高度。</summary>
    /// <param name="content">展开时显示的内容。</param>
    /// <param name="slidePx">折叠态的横向位移，单位为 DIP。</param>
    /// <returns>初始收起的折叠容器。</returns>
    public static Border Revealable(UIElement content, double slidePx = RevealShift)
    {
        var container = new Border
        {
            Child = content,
            ClipToBounds = true,
            Visibility = Visibility.Collapsed,
            Opacity = 0,
            RenderTransform = new TranslateTransform(slidePx, 0),
        };
        RevealStates.Add(container, new RevealState());
        return container;
    }

    /// <summary>判断控件是否已有独立的展开和收起动效。</summary>
    /// <param name="element">需要核对其动效归属的控件。</param>
    /// <returns>由折叠组件管理透明度和高度时为 true。</returns>
    internal static bool HasRevealMotion(FrameworkElement element) => RevealStates.TryGetValue(element, out _);

    /// <summary>从当前高度展开容器，内容在高度过渡期间淡入。</summary>
    /// <param name="el">目标元素，父容器的宽度用于测量子内容。</param>
    /// <param name="slidePx">收起时的横向位移，单位为 DIP。</param>
    public static void Reveal(FrameworkElement el, double? slidePx = null)
    {
        var state = RevealStates.GetValue(el, _ => new RevealState());
        int generation = ++state.Generation;
        bool collapsed = el.Visibility == Visibility.Collapsed;
        var shift = ShiftOf(el);
        double fromHeight = CurrentHeight(el);
        double fromOpacity = el.Opacity;
        double fromX = collapsed ? slidePx ?? RevealShift : shift.X;
        double height = NaturalHeight(el);
        TimeSpan delay = collapsed ? RevealOverlap : TimeSpan.Zero;
        ReleaseReveal(el, shift);
        el.MaxHeight = Math.Min(fromHeight, height);
        el.Opacity = fromOpacity;
        shift.X = fromX;
        el.ClipToBounds = true;
        el.Visibility = Visibility.Visible;

        var grow = RevealAnimation(el.MaxHeight, height, Motion.EnterMs, EasingMode.EaseInOut);
        grow.Completed += (_, _) =>
        {
            if (generation != state.Generation) return;
            el.BeginAnimation(FrameworkElement.MaxHeightProperty, null);
            el.MaxHeight = double.PositiveInfinity;
        };
        var fade = RevealAnimation(fromOpacity, 1, Motion.QuickMs, EasingMode.EaseOut, delay);
        fade.Completed += (_, _) =>
        {
            if (generation != state.Generation) return;
            el.BeginAnimation(UIElement.OpacityProperty, null);
            el.Opacity = 1;
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            shift.X = 0;
        };
        el.BeginAnimation(FrameworkElement.MaxHeightProperty, grow);
        el.BeginAnimation(UIElement.OpacityProperty, fade);
        shift.BeginAnimation(TranslateTransform.XProperty, RevealAnimation(fromX, 0, Motion.QuickMs, EasingMode.EaseOut, delay));
    }

    /// <summary>从当前高度收起容器，内容先开始淡出。</summary>
    /// <param name="el">目标元素。</param>
    /// <param name="slidePx">收起时的横向位移，单位为 DIP。</param>
    public static void Conceal(FrameworkElement el, double? slidePx = null)
    {
        if (el.Visibility == Visibility.Collapsed) return;
        var state = RevealStates.GetValue(el, _ => new RevealState());
        int generation = ++state.Generation;
        var shift = ShiftOf(el);
        double fromHeight = CurrentHeight(el);
        double fromOpacity = el.Opacity;
        double fromX = shift.X, toX = slidePx ?? RevealShift;
        TimeSpan delay = double.IsPositiveInfinity(el.MaxHeight) ? ConcealOverlap : TimeSpan.Zero;
        ReleaseReveal(el, shift);

        void Complete()
        {
            if (generation != state.Generation) return;
            ReleaseReveal(el, shift);
            el.MaxHeight = double.PositiveInfinity;
            el.Opacity = 0;
            shift.X = toX;
            el.Visibility = Visibility.Collapsed;
        }
        if (fromHeight <= 0) { Complete(); return; }

        el.MaxHeight = fromHeight;
        el.Opacity = fromOpacity;
        shift.X = fromX;
        el.ClipToBounds = true;

        var shrink = RevealAnimation(fromHeight, 0, Motion.ExitMs, EasingMode.EaseInOut, delay);
        shrink.Completed += (_, _) => Complete();
        el.BeginAnimation(FrameworkElement.MaxHeightProperty, shrink);
        el.BeginAnimation(UIElement.OpacityProperty, RevealAnimation(fromOpacity, 0, Motion.QuickMs, EasingMode.EaseIn));
        shift.BeginAnimation(TranslateTransform.XProperty, RevealAnimation(fromX, toX, Motion.QuickMs, EasingMode.EaseIn));
    }

    /// <summary>立即展开容器并清理正在执行的折叠过渡。</summary>
    /// <param name="el">目标元素。</param>
    public static void RevealOpen(FrameworkElement el)
    {
        if (RevealStates.TryGetValue(el, out var state)) state.Generation++;
        var shift = ShiftOf(el);
        ReleaseReveal(el, shift);
        el.Visibility = Visibility.Visible;
        el.Opacity = 1;
        el.MaxHeight = double.PositiveInfinity;
        shift.X = 0;
    }

    private static void ReleaseReveal(FrameworkElement el, TranslateTransform shift)
    {
        el.BeginAnimation(FrameworkElement.MaxHeightProperty, null);
        el.BeginAnimation(UIElement.OpacityProperty, null);
        shift.BeginAnimation(TranslateTransform.XProperty, null);
    }

    private static TranslateTransform ShiftOf(FrameworkElement el)
    {
        if (el.RenderTransform is TranslateTransform shift) return shift;
        shift = new TranslateTransform();
        el.RenderTransform = shift;
        return shift;
    }

    private static DoubleAnimation RevealAnimation(double from, double to, int ms, EasingMode easing, TimeSpan? delay = null)
    {
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            { EasingFunction = new CubicEase { EasingMode = easing } };
        if (delay is { } begin) animation.BeginTime = begin;
        return animation;
    }

    private static double CurrentHeight(FrameworkElement el) => el.Visibility == Visibility.Collapsed
        ? 0
        : Math.Min(el.ActualHeight, el.MaxHeight);

    private static double NaturalHeight(FrameworkElement el)
    {
        el.BeginAnimation(FrameworkElement.MaxHeightProperty, null);
        el.MaxHeight = double.PositiveInfinity;
        var visibility = el.Visibility;
        el.Visibility = Visibility.Visible;
        double width = (el.Parent as FrameworkElement)?.ActualWidth ?? 0;
        el.Measure(new Size(width > 1 ? width : 480, double.PositiveInfinity));
        double height = el.DesiredSize.Height - el.Margin.Top - el.Margin.Bottom;
        el.Visibility = visibility;
        return Math.Max(0, height);
    }
}
