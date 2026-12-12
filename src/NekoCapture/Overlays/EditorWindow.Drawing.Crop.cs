using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>裁剪工具的外框、边缘拖动与裁剪预览。</summary>
public sealed partial class EditorWindow
{
    const double CropEdgeHitDistance = 7;
    const int CropMinPixels = 48;

    enum CropEdge { None, Left, Top, Right, Bottom }

    readonly Canvas _cropLayer = new() { IsHitTestVisible = false };
    readonly Path _cropOutline = new() { StrokeThickness = 1, Visibility = Visibility.Collapsed };
    readonly Path _cropGrips = new()
    {
        StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round, Visibility = Visibility.Collapsed,
    };
    Path? _cropMask, _cropGrid, _cropPreview;
    Border? _cropHint;
    Point? _cropPress;

    /// <summary>当前裁剪区在画布中的矩形，单位为 DIP。</summary>
    internal Rect CropBounds
    {
        get
        {
            var c = _crop.Current;
            return new Rect(_imgRect.X + c.X * _imgRect.Width, _imgRect.Y + c.Y * _imgRect.Height,
                c.W * _imgRect.Width, c.H * _imgRect.Height);
        }
    }

    void InitCropLayer()
    {
        _cropLayer.Children.Add(_cropOutline);
        _cropLayer.Children.Add(_cropGrips);
    }

    void RefreshCropOutline()
    {
        bool show = _tool == Tool.Crop && _cropPress == null;
        _cropOutline.Visibility = _cropGrips.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var bounds = CropBounds;
        var viewport = new Rect(0, 0, _viewGrid.ActualWidth, _viewGrid.ActualHeight);
        _cropOutline.Stroke = _cropGrips.Stroke = Theme.AccentBrush;
        _cropOutline.Data = new RectangleGeometry(bounds);
        var grips = new StreamGeometry();
        using (var g = grips.Open())
        {
            var visible = Rect.Intersect(bounds, viewport);
            if (!visible.IsEmpty && visible.Width > 0 && visible.Height > 0)
            {
                double x = visible.Left + visible.Width / 2, y = visible.Top + visible.Height / 2;
                double halfW = Math.Min(9, visible.Width / 5), halfH = Math.Min(9, visible.Height / 5);
                AddLine(g, new Point(bounds.Left, y - halfH), new Point(bounds.Left, y + halfH));
                AddLine(g, new Point(bounds.Right, y - halfH), new Point(bounds.Right, y + halfH));
                AddLine(g, new Point(x - halfW, bounds.Top), new Point(x + halfW, bounds.Top));
                AddLine(g, new Point(x - halfW, bounds.Bottom), new Point(x + halfW, bounds.Bottom));
            }
        }
        _cropGrips.Data = grips;
    }

    static void AddLine(StreamGeometryContext g, Point start, Point end)
    {
        g.BeginFigure(start, false, false);
        g.LineTo(end, true, true);
    }

    static CropEdge CropEdgeAt(Rect bounds, Point pointer)
    {
        double hitX = Math.Min(CropEdgeHitDistance, bounds.Width / 3);
        double hitY = Math.Min(CropEdgeHitDistance, bounds.Height / 3);
        if (pointer.X < bounds.Left - hitX || pointer.X > bounds.Right + hitX ||
            pointer.Y < bounds.Top - hitY || pointer.Y > bounds.Bottom + hitY) return CropEdge.None;
        double left = Math.Abs(pointer.X - bounds.Left), right = Math.Abs(pointer.X - bounds.Right);
        double top = Math.Abs(pointer.Y - bounds.Top), bottom = Math.Abs(pointer.Y - bounds.Bottom);
        double x = Math.Min(left, right), y = Math.Min(top, bottom);
        if (x <= hitX && (y > hitY || x <= y)) return left <= right ? CropEdge.Left : CropEdge.Right;
        if (y <= hitY) return top <= bottom ? CropEdge.Top : CropEdge.Bottom;
        return CropEdge.None;
    }

    void QueryCropCursor(object sender, QueryCursorEventArgs e)
    {
        if (_tool != Tool.Crop || _panning || _encoding || _ocrBar != null) return;
        e.Cursor = CropEdgeAt(CropBounds, _cropPress ?? e.GetPosition(_canvas)) switch
        {
            CropEdge.Left or CropEdge.Right => Cursors.SizeWE,
            CropEdge.Top or CropEdge.Bottom => Cursors.SizeNS,
            _ => Cursors.Cross,
        };
        e.Handled = true;
    }

    /// <summary>根据按下点和当前指针位置计算预览裁剪区，坐标以画布 DIP 表示。</summary>
    /// <param name="start">按下点。</param>
    /// <param name="pointer">当前指针位置。</param>
    /// <returns>当前可见范围内的裁剪框。</returns>
    internal Rect CropDragBounds(Point start, Point pointer)
    {
        var bounds = CropBounds;
        var edge = CropEdgeAt(bounds, start);
        if (edge == CropEdge.None) return Rect.Intersect(bounds, new Rect(start, pointer));
        bool horizontal = edge is CropEdge.Left or CropEdge.Right;
        bool startsAtMin = edge is CropEdge.Left or CropEdge.Top;
        var frame = Cur();
        int pixels = horizontal ? frame.W : frame.H;
        double dipPerPixel = horizontal ? _imgRect.Width / pixels : _imgRect.Height / pixels;
        double extent = horizontal ? bounds.Width : bounds.Height;
        double minExtent = CropMinPixels * dipPerPixel;
        double travel = horizontal ? pointer.X - start.X : pointer.Y - start.Y;
        double inset = Math.Clamp(startsAtMin ? travel : -travel, 0, Math.Max(0, extent - minExtent));
        if (inset < dipPerPixel) return bounds;
        return edge switch
        {
            CropEdge.Left => new Rect(bounds.Left + inset, bounds.Top, bounds.Width - inset, bounds.Height),
            CropEdge.Top => new Rect(bounds.Left, bounds.Top + inset, bounds.Width, bounds.Height - inset),
            CropEdge.Right => new Rect(bounds.Left, bounds.Top, bounds.Width - inset, bounds.Height),
            _ => new Rect(bounds.Left, bounds.Top, bounds.Width, bounds.Height - inset),
        };
    }

    /// <summary>将松手时的裁剪框作为一次可撤销编辑提交。</summary>
    /// <param name="start">按下点，单位为画布 DIP。</param>
    /// <param name="pointer">松手点，单位为画布 DIP。</param>
    internal void ApplyCropDrag(Point start, Point pointer)
    {
        if (_tool != Tool.Crop || _encoding) return;
        UpdateImgRect();
        var bounds = CropBounds;
        var selection = CropDragBounds(start, pointer);
        if (selection.IsEmpty || selection == bounds || _imgRect.Width < 4 || _imgRect.Height < 4) return;

        var frame = Cur();
        var edge = CropEdgeAt(bounds, start);
        bool drawBox = edge == CropEdge.None;
        double minW = drawBox ? (double)CropMinPixels / frame.W : 0;
        double minH = drawBox ? (double)CropMinPixels / frame.H : 0;
        var crop = _crop.Current;
        // 未移动的边沿用已保存的归一化坐标，避免重复换算使边缘偏移。
        double left = drawBox || edge == CropEdge.Left ? (selection.Left - _imgRect.X) / _imgRect.Width : crop.X;
        double top = drawBox || edge == CropEdge.Top ? (selection.Top - _imgRect.Y) / _imgRect.Height : crop.Y;
        double right = drawBox || edge == CropEdge.Right ? (selection.Right - _imgRect.X) / _imgRect.Width : crop.Right;
        double bottom = drawBox || edge == CropEdge.Bottom ? (selection.Bottom - _imgRect.Y) / _imgRect.Height : crop.Bottom;
        if (!_crop.Push(left, top, right, bottom, minW, minH)) return;
        _order.CropPushed();
        _zoom = ZoomMath.MinZoom;
        _panX = _panY = 0;
        UpdateImgRect(); RedrawAnns(); Show(_index); RefreshUndo();
        var (x, y, w, h) = _crop.ToPixel(frame.W, frame.H);
        Trace.Log($"editor crop depth={_crop.Depth} px={x},{y} {w}x{h}");
    }

    void BeginCropDrag(Point pointer)
    {
        if (_encoding || !_canvas.CaptureMouse()) return;
        _cropPress = pointer;
        _cropMask = new Path { Fill = new SolidColorBrush(Color.FromArgb(0x73, 0, 0, 0)) };
        _cropGrid = new Path { Stroke = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)), StrokeThickness = 1 };
        _cropPreview = new Path
        {
            Stroke = Theme.AccentBrush, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 },
            Fill = new SolidColorBrush(Fluent.WithAlpha(Acc, 0x33)),
        };
        _cropHint = new Border
        {
            Background = Theme.AccentBrush, CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 2, 7, 3),
            Child = new TextBlock
            {
                Text = Loc.T(K.Editor.ReleaseToApplyTheCrop), FontSize = 11, FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Fluent.OnAccentColor(Acc)),
            },
        };
        _cropLayer.Children.Add(_cropMask);
        _cropLayer.Children.Add(_cropGrid);
        _cropLayer.Children.Add(_cropPreview);
        _cropLayer.Children.Add(_cropHint);
        RefreshCropOutline();
        UpdateCropGuide(CropDragBounds(pointer, pointer));
    }

    void UpdateCropGuide(Rect box)
    {
        if (_cropMask == null || _cropGrid == null || _cropPreview == null || _cropHint == null) return;
        bool valid = !box.IsEmpty && box.Width > 0 && box.Height > 0;
        _cropHint.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;
        if (!valid)
        {
            _cropMask.Data = _cropGrid.Data = _cropPreview.Data = null;
            return;
        }
        var preview = new RectangleGeometry(box);
        _cropPreview.Data = preview;
        _cropMask.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(CropBounds), preview);
        var grid = new StreamGeometry();
        using (var g = grid.Open())
        {
            for (int i = 1; i <= 2; i++)
            {
                double x = box.Left + box.Width * i / 3, y = box.Top + box.Height * i / 3;
                AddLine(g, new Point(x, box.Top), new Point(x, box.Bottom));
                AddLine(g, new Point(box.Left, y), new Point(box.Right, y));
            }
        }
        _cropGrid.Data = grid;
        double hw = _cropHint.ActualWidth > 4 ? _cropHint.ActualWidth : 92;
        double hh = _cropHint.ActualHeight > 4 ? _cropHint.ActualHeight : 22;
        var (hx, hy) = CropGuide.HintPos(box.Left, box.Top, box.Width, box.Height, hw, hh, _cropLayer.ActualWidth, _cropLayer.ActualHeight);
        Canvas.SetLeft(_cropHint, hx);
        Canvas.SetTop(_cropHint, hy);
    }

    void EndCropDrag()
    {
        if (_cropPress == null) return;
        _cropPress = null;
        if (_canvas.IsMouseCaptured) _canvas.ReleaseMouseCapture();
        _cropLayer.Children.Remove(_cropMask);
        _cropLayer.Children.Remove(_cropGrid);
        _cropLayer.Children.Remove(_cropPreview);
        _cropLayer.Children.Remove(_cropHint);
        _cropMask = _cropGrid = _cropPreview = null;
        _cropHint = null;
        RefreshCropOutline();
    }
}
