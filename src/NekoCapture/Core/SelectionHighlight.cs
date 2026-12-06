using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NekoCapture.Core;

/// <summary>在控件背后绘制单个选中层；位移与伸缩只触发渲染。</summary>
internal sealed class SelectionHighlight : FrameworkElement
{
    private static readonly DependencyProperty BoundsProperty = DependencyProperty.Register(nameof(Bounds), typeof(Rect),
        typeof(SelectionHighlight), new FrameworkPropertyMetadata(Rect.Empty, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush),
        typeof(SelectionHighlight), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly Orientation _orientation;
    private readonly double _radius;
    private RectAnimationBase? _motion;
    private Rect _destination = Rect.Empty;

    /// <summary>创建无命中的选中层。</summary>
    /// <param name="orientation">与列表排布一致的方向。</param>
    /// <param name="radius">圆角半径，单位为 DIP。</param>
    internal SelectionHighlight(Orientation orientation, double radius)
    {
        _orientation = orientation;
        _radius = radius;
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    /// <summary>实际绘制边界，包含当前动画进度。</summary>
    internal Rect Bounds => (Rect)GetValue(BoundsProperty);
    /// <summary>选中层着色。</summary>
    internal Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    /// <summary>是否正在向目标移动。</summary>
    internal bool IsMoving => _motion != null;

    /// <summary>移动到新选中项；连续切换时从屏幕上的当前边界接续。</summary>
    /// <param name="destination">相对宿主的目标边界；空矩形收起选中层。</param>
    /// <param name="animate">布局就位后是否播放动效。</param>
    internal void MoveTo(Rect destination, bool animate)
    {
        if (Near(destination, _destination) && (animate || !IsMoving)) return;
        Rect from = Bounds;
        _destination = destination;
        _motion = null;
        BeginAnimation(BoundsProperty, null);
        if (!animate || !IsLoaded || from.IsEmpty || destination.IsEmpty || from == destination)
        {
            SetValue(BoundsProperty, destination);
            return;
        }

        SetValue(BoundsProperty, from);
        var slide = new SelectionMotion(from, destination, _orientation)
        {
            Duration = TimeSpan.FromMilliseconds(Fluent.Motion.EnterMs),
            FillBehavior = FillBehavior.HoldEnd
        };
        _motion = slide;
        slide.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_motion, slide)) return;
            _motion = null;
            SetValue(BoundsProperty, destination);
            BeginAnimation(BoundsProperty, null);
        };
        BeginAnimation(BoundsProperty, slide);
    }

    /// <inheritdoc/>
    protected override void OnRender(DrawingContext drawingContext)
    {
        Rect bounds = Bounds;
        if (bounds.IsEmpty || Fill == null) return;
        drawingContext.DrawRoundedRectangle(Fill, null, bounds,
            Math.Min(_radius, bounds.Width / 2), Math.Min(_radius, bounds.Height / 2));
    }

    private static bool Near(Rect a, Rect b) => a == b || !a.IsEmpty && !b.IsEmpty
        && Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Width - b.Width) + Math.Abs(a.Height - b.Height) < 0.25;

    private sealed class SelectionMotion(Rect from, Rect to, Orientation orientation) : RectAnimationBase
    {
        /// <inheritdoc/>
        protected override Freezable CreateInstanceCore() => new SelectionMotion(from, to, orientation);

        /// <inheritdoc/>
        protected override Rect GetCurrentValueCore(Rect defaultOriginValue, Rect defaultDestinationValue, AnimationClock animationClock)
        {
            double t = animationClock.CurrentProgress.GetValueOrDefault();
            double u = t * t * (3 - 2 * t);
            var bounds = new Rect(Mix(from.X, to.X, u), Mix(from.Y, to.Y, u),
                Mix(from.Width, to.Width, u), Mix(from.Height, to.Height, u));
            bool horizontal = orientation == Orientation.Horizontal;
            double length = horizontal ? bounds.Width : bounds.Height;
            double along = horizontal ? to.X - from.X : to.Y - from.Y;
            double across = horizontal ? to.Y - from.Y : to.X - from.X;
            double extent = Math.Abs(across) < 1 ? Math.Min(Math.Abs(along) * 0.24, length * 0.34) : -length * 0.42;
            // 行内沿移动方向伸展，跨行收窄，让指示线经过文字时减少遮盖。
            double stretch = extent * 8 * t * t * (1 - t) * (1 - t);
            bounds.Inflate(horizontal ? stretch : 0, horizontal ? 0 : stretch);
            return bounds;
        }

        private static double Mix(double from, double to, double amount) => from + (to - from) * amount;
    }
}
