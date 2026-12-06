using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NekoCapture.Core;

/// <summary>设置分组和行为页签共用的表面、选中色与内容过渡。</summary>
public static partial class Fluent
{
    /// <summary>页签轨道边缘与内边距合计占用的单边空间，单位为 DIP。</summary>
    internal const int TabRailInset = 4;

    /// <summary>创建容纳一行或多行页签的主题化轨道。</summary>
    /// <param name="content">页签及其选中层。</param>
    /// <returns>按内容宽度排列的轨道容器。</returns>
    internal static Border TabRailFrame(FrameworkElement content) => new()
    {
        Child = content,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Background = Theme.NavBgBrush,
        BorderBrush = Theme.StrokeSoftBrush,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(TabRailInset - 1),
    };

    /// <summary>页签选中底色，在轨道底色上混合主题强调色。</summary>
    internal static Color TabSelectionColor => AccentOn(Theme.NavBg, Theme.IsDark ? 0.30 : 0.20);

    /// <summary>页签悬停时叠在轨道或选中底色上的浅色层。</summary>
    internal static Color TabHoverColor => Color.FromArgb(0x18, Theme.Text.R, Theme.Text.G, Theme.Text.B);

    /// <summary>创建页签轨道中的圆角按钮。</summary>
    /// <param name="content">按钮文字或图标。</param>
    /// <param name="tip">可选提示。</param>
    /// <returns>使用统一尺寸、焦点和悬停反馈的按钮。</returns>
    internal static Button TabRailButton(object content, string? tip = null)
    {
        var hover = new SolidColorBrush(Colors.Transparent);
        var button = Ui(new Button
        {
            Content = content, ToolTip = tip, Height = 30, FontSize = 12.5, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(1), Padding = new Thickness(10, 0, 10, 0),
            Background = hover, BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1),
            Foreground = Theme.TextDimBrush,
        }, animateHover: false);
        button.MouseEnter += (_, _) => SetHover(TabHoverColor);
        button.MouseLeave += (_, _) => SetHover(Colors.Transparent);
        return button;

        void SetHover(Color to)
        {
            Color from = hover.Color;
            hover.BeginAnimation(SolidColorBrush.ColorProperty, null);
            hover.Color = to;
            if (SystemParameters.ClientAreaAnimation && from != to)
                hover.BeginAnimation(SolidColorBrush.ColorProperty,
                    new ColorAnimation(from, to, TimeSpan.FromMilliseconds(Motion.HoverMs)) { FillBehavior = FillBehavior.Stop });
        }
    }

    /// <summary>建立前段响应及时、尾段平滑减速的导航曲线。</summary>
    /// <returns>每条动画独立使用的曲线。</returns>
    internal static KeySpline NavigationSpline() => new(0.22, 0.60, 0.32, 1.0);

    /// <summary>建立可错峰开始、首帧已有可见值的导航动画。</summary>
    /// <param name="from">初始值。</param>
    /// <param name="to">目标值。</param>
    /// <param name="durationMs">数值变化时长，单位为毫秒。</param>
    /// <param name="delayMs">开始变化前保留初值的时长，单位为毫秒。</param>
    /// <returns>带非线性缓动的数值动画。</returns>
    internal static DoubleAnimationUsingKeyFrames NavigationMotion(double from, double to, int durationMs, double delayMs = 0)
    {
        var motion = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delayMs > 0)
            motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs))));
        motion.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs + durationMs)),
            NavigationSpline()));
        return motion;
    }

    /// <summary>内容从可读的首帧淡入，保持布局与输入位置。</summary>
    /// <param name="content">已装配好的页签内容。</param>
    /// <param name="animate">是否播放切换反馈。</param>
    /// <param name="delayMs">在入场序列中错开的时间，单位为毫秒。</param>
    /// <param name="initialOpacity">入场首帧相对常态的透明度。</param>
    /// <returns>本次淡入的时钟；未播放时返回 null。</returns>
    internal static AnimationClock? FadeTabContent(FrameworkElement content, bool animate, double delayMs = 0, double initialOpacity = 0.78)
    {
        double current = content.Opacity;
        content.BeginAnimation(UIElement.OpacityProperty, null);
        if (!animate || !SystemParameters.ClientAreaAnimation) return null;
        double opacity = content.Opacity;
        double from = current < opacity ? current : opacity * initialOpacity;
        var clock = NavigationMotion(from, opacity, Motion.PageEntranceMs, delayMs).CreateClock();
        content.ApplyAnimationClock(UIElement.OpacityProperty, clock);
        clock.Controller?.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
        return clock;
    }
}
