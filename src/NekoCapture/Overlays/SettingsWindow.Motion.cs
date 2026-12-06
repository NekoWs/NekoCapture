using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>设置条目共用的缩放、位移与悬停动效。</summary>
public sealed partial class SettingsWindow : Window
{
    /// <summary>取元素自己的位移与缩放子变换，没有就现装一组。缩放必须排在位移前面：
    /// 变换组按子项顺序逐个作用在点上，位移排在前面会被后面的缩放一起放大，
    /// 元素离原点越远偏得越多，拖起来就追不上光标。</summary>
    /// <param name="el">目标元素；没有成对的变换时按自身中心缩放。</param>
    /// <returns>位移与缩放两个子变换。</returns>
    static (TranslateTransform Shift, ScaleTransform Scale) RowTransforms(UIElement el)
    {
        if (el.RenderTransform is TransformGroup group
            && group.Children.OfType<TranslateTransform>().FirstOrDefault() is { } shift
            && group.Children.OfType<ScaleTransform>().FirstOrDefault() is { } scale)
            return (shift, scale);
        shift = new TranslateTransform();
        scale = new ScaleTransform(1, 1);
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        el.RenderTransform = new TransformGroup { Children = { scale, shift } };
        return (shift, scale);
    }

    /// <summary>列表小卡片的入场：从 <paramref name="from"/> 倍缩放到原大，同时淡入。
    /// 动作芯片、托盘行与菜单项共用这一条曲线，改一处就是改全部。</summary>
    /// <param name="el">要入场的元素。</param>
    /// <param name="begin">起跳时间，同批元素据此逐项错开。</param>
    /// <param name="from">起始缩放倍率。</param>
    static void PopIn(FrameworkElement el, TimeSpan begin, double from = 0.86)
    {
        var (_, scale) = RowTransforms(el);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = from;
        scale.ScaleY = from;
        el.BeginAnimation(UIElement.OpacityProperty, null);
        el.Opacity = 0;
        var grow = new DoubleAnimation(from, 1, new Duration(TimeSpan.FromMilliseconds(Fluent.Motion.SpringMs)))
        {
            BeginTime = begin,
            EasingFunction = Fluent.Motion.ElegantEase(),
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        el.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1,
            new Duration(TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs))) { BeginTime = begin, EasingFunction = Fluent.Motion.ElegantEase() });
    }

    /// <summary>缩放动画：抬起与放回共用时长和缓动。</summary>
    /// <param name="to">目标倍率。</param>
    /// <returns>已配好时长的缩放动画。</returns>
    static DoubleAnimation ScaleTo(double to) => new(to, new Duration(TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs)))
    { EasingFunction = Fluent.Motion.ElegantEase() };

    /// <summary>把入场留下的透明度与缩放清零：不走动画的重建路径用，否则元素会停在缩放过程中的状态。</summary>
    /// <param name="el">要复位的元素。</param>
    static void PopReset(FrameworkElement el)
    {
        el.BeginAnimation(UIElement.OpacityProperty, null);
        el.Opacity = 1;
        if (el.RenderTransform is not TransformGroup group) return;
        foreach (var scale in group.Children.OfType<ScaleTransform>())
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1;
            scale.ScaleY = 1;
        }
    }

    /// <summary>悬停时浮出底色的填充：<paramref name="rest"/> 是静止底色，<paramref name="hover"/> 是
    /// 指针进来时的底色，指针离开回到静止底色。默认静止全透明——给没有底色的元素用；
    /// 已经在层次台阶上的行传进 <c>() => Theme.RowBg</c> 与 <c>() => Theme.RowHover</c>，
    /// 悬停就在台阶上再走一档，而不是把底色抹掉再混一层白。
    /// 底色交的是取色函数而不是构造期抄下的那一份：配色随时在改，抄死的值在改色后就停在切换前的档位上。</summary>
    /// <param name="bd">目标框；<c>Background</c> 被换成本方法持有的可动画画刷。</param>
    /// <param name="rest">静止底色的取色函数，省略即全透明。</param>
    /// <param name="hover">悬停底色的取色函数，省略即 <see cref="Theme.Hover"/>。</param>
    static void HoverFill(Border bd, Func<Color>? rest = null, Func<Color>? hover = null)
    {
        Color Rest() => rest != null ? rest() : Colors.Transparent;
        Color Hover() => hover != null ? hover() : Theme.Hover;
        var bg = new SolidColorBrush(Rest());
        bd.Background = bg;
        bool inside = false;
        void RefreshTheme()
        {
            bg.BeginAnimation(SolidColorBrush.ColorProperty, null);
            bg.Color = inside ? Hover() : Rest();
        }
        bd.Loaded += (_, _) => { Theme.Changed -= RefreshTheme; Theme.Changed += RefreshTheme; RefreshTheme(); };
        bd.Unloaded += (_, _) => Theme.Changed -= RefreshTheme;
        void TintBg(Color to, int ms) => bg.BeginAnimation(SolidColorBrush.ColorProperty,
            new ColorAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms)))
            { EasingFunction = Fluent.Motion.ElegantEase() });
        bd.MouseEnter += (_, _) => { inside = true; TintBg(Hover(), Fluent.Motion.HoverMs); };
        bd.MouseLeave += (_, _) => { inside = false; TintBg(Rest(), Fluent.Motion.ExitMs); };
        bd.PreviewMouseLeftButtonDown += (_, _) =>
        {
            // 按压色 = 底上再压一层：暗色更亮一档、亮色更暗一档，方向跟着主题走。
            // 静止全透明的幽灵按钮没有底色可压，就拿悬停色当底，否则按下去什么变化都没有。
            var under = Rest();
            TintBg(Fluent.Mix(under.A > 0 ? under : Hover(), Theme.Press), Fluent.Motion.PressMs);
        };
        // 抬起回到指针所在的这一档：还在框里就停悬停色，已经滑出去才回静止色。
        bd.MouseLeftButtonUp += (_, _) => TintBg(inside ? Hover() : Rest(), Fluent.Motion.QuickMs);
    }

    /// <summary>逐行错位的间隔：取分层错位间隔的三分之一，四五行走完仍落在一次入场时长里。</summary>
    /// <value>约 37 毫秒。</value>
    static TimeSpan RowStep => TimeSpan.FromMilliseconds(Fluent.Motion.StaggerMs / 3);
}
