using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NekoCapture.Core;

/// <summary>在控件背后绘制单个选中层；位置与尺寸变化只触发渲染。</summary>
internal sealed class SelectionHighlight : FrameworkElement
{
    private static readonly DependencyProperty BoundsProperty = DependencyProperty.Register(nameof(Bounds), typeof(Rect),
        typeof(SelectionHighlight), new FrameworkPropertyMetadata(Rect.Empty, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush),
        typeof(SelectionHighlight), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly double _radius;
    private RectAnimationBase? _motion;
    private Rect _destination = Rect.Empty;

    /// <summary>创建无命中的选中层。</summary>
    /// <param name="radius">圆角半径，单位为 DIP。</param>
    internal SelectionHighlight(double radius)
    {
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
        if (!animate || !SystemParameters.ClientAreaAnimation || !IsLoaded || from.IsEmpty || destination.IsEmpty || from == destination)
        {
            SetValue(BoundsProperty, destination);
            return;
        }

        SetValue(BoundsProperty, from);
        var slide = new RectAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        slide.KeyFrames.Add(new DiscreteRectKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        slide.KeyFrames.Add(new SplineRectKeyFrame(destination,
            KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(Fluent.Motion.TabSelectionMs)), Fluent.Motion.ElegantSpline()));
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
}
