using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using NekoCapture.Drawing;
using Loc = NekoCapture.Core.Loc;
using K = NekoCapture.Core.K;

namespace NekoCapture.Overlays;

/// <summary>
/// EditorWindow partial：马赛克与标注渲染及撤销重做。
/// </summary>
public sealed partial class EditorWindow
{
    #region 马赛克与标注提交

    // 拖动时复用前序标注的合成结果，不能越过上一层遮挡重新读取原图。
    Capture.CapturedFrame? _mosaicComposite;
    int _mosaicPrefix;

    Capture.CapturedFrame MosaicInput(Annotation mark)
    {
        var frame = Cur();
        if (mark.HideMosaicSource || _anns.Items.Count == 0) return frame;
        int count = 0;
        foreach (var item in _anns.Items)
        {
            if (ReferenceEquals(DisplayedAnnotation(item), mark)) break;
            count++;
        }
        if (count == 0) return frame;
        if (_mosaicComposite == null || _mosaicPrefix != count)
        {
            _mosaicComposite = Bake.ApplyFrame(frame, _anns.Items.Take(count).Select(DisplayedAnnotation).ToList());
            _mosaicPrefix = count;
        }
        return _mosaicComposite;
    }

    void RefreshMosaics()
    {
        _mosaicComposite = null;
        foreach (var (element, mark) in _annEls)
            if (mark.Kind == AnnKind.Mosaic && !mark.HideMosaicSource && element is Grid grid)
                PlaceMosaic(grid, mark, MosaicInput(mark), _imgRect);
    }

    /// <summary>只用每块一个像素的色表渲染预览，末行末列按实际覆盖范围截断。</summary>
    /// <param name="target">拖动中或已提交的遮罩元素。</param>
    /// <param name="annotation">本次手势创建的标注。</param>
    /// <param name="frame">已经合成前序标注的当前帧。</param>
    /// <param name="image">画布上整帧的显示范围。</param>
    /// <returns>标注与帧有可见交集时为真。</returns>
    internal static bool PlaceMosaic(Grid target, Annotation annotation, Capture.CapturedFrame frame, Rect image)
    {
        int width = frame.W, height = frame.H;
        var mask = MosaicMask.From(annotation, width, height);
        var area = mask.Bounds;
        if (area.IsEmpty)
        {
            target.Width = target.Height = 0;
            return false;
        }

        int columns = (area.Width - 1) / mask.Block + 1;
        int rows = (area.Height - 1) / mask.Block + 1;
        var pixels = mask.Palette(frame.Bgra, width);

        var source = BitmapSource.Create(columns, rows, 96, 96, PixelFormats.Bgra32, null, pixels, columns * 4);
        source.Freeze();
        var brush = new ImageBrush(source)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, (double)area.Width / mask.Block, (double)area.Height / mask.Block),
            Stretch = Stretch.Fill,
        };
        brush.Freeze();
        // 拖动虚线作为子元素叠在完整背景上，避免描边挤压填充后在非整数缩放下漏出边缘。
        target.Background = brush;
        RenderOptions.SetBitmapScalingMode(target, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(target, EdgeMode.Aliased);
        target.Width = area.Width * image.Width / width;
        target.Height = area.Height * image.Height / height;
        Canvas.SetLeft(target, image.X + area.X * image.Width / width);
        Canvas.SetTop(target, image.Y + area.Y * image.Height / height);
        return true;
    }

    Annotation MakeAnn(AnnKind k, Color c, float w, IEnumerable<Point> normPts)
    {
        var a = new Annotation
        {
            Kind = k, Color = System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B), Thickness = w,
            HideMosaicSource = k == AnnKind.Mosaic && _hideMosaicSource,
        };
        foreach (var pt in normPts) a.Points.Add(((float)pt.X, (float)pt.Y));
        return a;
    }

    void CommitAnn(Annotation a)
    {
        _anns.Add(a);
        _order.AnnAdded(); // 新动作使裁剪 redo 失效（双流统一撤销语义）
        RefreshUndo();
        RedrawAnns();
    }

    void RedoAnn()
    {
        if (_order.RedoPopsCrop(_anns.CanRedo))
        {
            EndCropDrag();
            _crop.RedoCrop(); _order.CropRedone();
            UpdateImgRect(); RedrawAnns(); Show(_index); RefreshUndo();
            Core.Trace.Log($"editor crop redo depth={_crop.Depth}");
            return;
        }
        if (_anns.Redo(out _)) { _order.AnnStepped(); DropSelIfGone(); RedrawAnns(); RefreshUndo(); }
    }

    void UndoAnn()
    {
        if (_order.UndoPopsCrop(_anns.CanUndo))
        {
            EndCropDrag();
            _crop.Pop(); _order.CropUndone();
            UpdateImgRect(); RedrawAnns(); Show(_index); RefreshUndo();
            Core.Trace.Log($"editor crop undo depth={_crop.Depth}");
            return;
        }
        if (!_anns.CanUndo) return;
        _anns.Undo(out _);
        _order.AnnStepped();
        DropSelIfGone();
        RefreshUndo();
        RedrawAnns();
    }

    void DropSelIfGone() { if (_sel != null && !_anns.Items.Contains(_sel)) _sel = null; }

    double DispStroke(float thickness)
    {
        // 与烘焙严格同式：thickness × min(帧W,帧H)/1080（帧像素）× 当前显示倍率 → 任何缩放下所见即所烘焙
        var f = Cur();
        double eff = _imgRect.Width / Math.Max(1, f.W);
        return Math.Max(1.2, thickness * Math.Min(f.W, f.H) / 1080.0 * eff);
    }

    static SolidColorBrush ToWpf(Color c) => new(Color.FromArgb(c.A, c.R, c.G, c.B));

    void DrawArrowPath(Path path, Point a, Point b, double stroke)
    {
        double len = Math.Max(8, stroke * 6);
        double ang = Math.Atan2(b.Y - a.Y, b.X - a.X);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            double bx = b.X - len * 0.75 * Math.Cos(ang), by = b.Y - len * 0.75 * Math.Sin(ang);
            ctx.BeginFigure(a, false, false);
            ctx.LineTo(new Point(bx, by), true, false);
        }
        path.Data = geo;
    }

    void RedrawAnns()
    {
        _canvas.Children.Clear();
        _mosaicComposite = null;
        _annEls.Clear();
        _selectionChrome.Clear();
        foreach (var source in _anns.Items)
        {
            var a = DisplayedAnnotation(source);
            if (ReferenceEquals(a, _textEditing)) continue;
            double s = Math.Max(1, Math.Min(_imgRect.Width, _imgRect.Height));
            double stroke = Math.Max(1.2, a.Thickness * s / 1080.0);
            var wpfCol = new SolidColorBrush(Color.FromArgb(a.Color.A, a.Color.R, a.Color.G, a.Color.B));
            Point P(double nx, double ny) => new(_imgRect.X + nx * _imgRect.Width, _imgRect.Y + ny * _imgRect.Height);
            var pts = a.Points.Select(p => P(p.X, p.Y)).ToList();
            switch (a.Kind)
            {
                case AnnKind.Dot when pts.Count > 0:
                {
                    double r = stroke * 2.2;
                    var el = new Ellipse { Width = r * 2, Height = r * 2, Fill = wpfCol };
                    Canvas.SetLeft(el, pts[0].X - r); Canvas.SetTop(el, pts[0].Y - r);
                    _canvas.Children.Add(el);
                    _annEls.Add((el, a));
                    break;
                }
                case AnnKind.Line when pts.Count >= 2:
                {
                    var el = new Line { X1 = pts[0].X, Y1 = pts[0].Y, X2 = pts[1].X, Y2 = pts[1].Y, Stroke = wpfCol, StrokeThickness = stroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                    _canvas.Children.Add(el);
                    _annEls.Add((el, a));
                    break;
                }
                case AnnKind.Rect when pts.Count >= 2:
                {
                    var el = new Rectangle { Stroke = wpfCol, StrokeThickness = stroke };
                    double w = Math.Abs(pts[1].X - pts[0].X), h2 = Math.Abs(pts[1].Y - pts[0].Y);
                    el.Width = Math.Max(2, w); el.Height = Math.Max(2, h2);
                    Canvas.SetLeft(el, Math.Min(pts[0].X, pts[1].X)); Canvas.SetTop(el, Math.Min(pts[0].Y, pts[1].Y));
                    _canvas.Children.Add(el);
                    _annEls.Add((el, a));
                    break;
                }
                case AnnKind.Ellipse when pts.Count >= 2:
                {
                    var el = new Ellipse { Stroke = wpfCol, StrokeThickness = stroke };
                    double w = Math.Abs(pts[1].X - pts[0].X), h2 = Math.Abs(pts[1].Y - pts[0].Y);
                    el.Width = Math.Max(2, w); el.Height = Math.Max(2, h2);
                    Canvas.SetLeft(el, Math.Min(pts[0].X, pts[1].X)); Canvas.SetTop(el, Math.Min(pts[0].Y, pts[1].Y));
                    _canvas.Children.Add(el);
                    _annEls.Add((el, a));
                    break;
                }
                case AnnKind.Arrow when pts.Count >= 2:
                {
                    var path = new Path { Stroke = wpfCol, StrokeThickness = stroke, StrokeStartLineCap = PenLineCap.Round };
                    DrawArrowPath(path, pts[0], pts[1], stroke);
                    _canvas.Children.Add(path);
                    _annEls.Add((path, a));
                    var head = new Polygon { Fill = wpfCol };
                    double len = Math.Max(8, stroke * 6), ang = Math.Atan2(pts[1].Y - pts[0].Y, pts[1].X - pts[0].X), sp = Math.PI / 7;
                    head.Points = new PointCollection
                    {
                        pts[1],
                        new Point(pts[1].X - len * Math.Cos(ang - sp), pts[1].Y - len * Math.Sin(ang - sp)),
                        new Point(pts[1].X - len * Math.Cos(ang + sp), pts[1].Y - len * Math.Sin(ang + sp)),
                    };
                    _canvas.Children.Add(head);
                    _annEls.Add((head, a));
                    break;
                }
                case AnnKind.Freehand or AnnKind.Highlight when pts.Count == 1:
                {
                    var fill = a.Kind == AnnKind.Highlight
                        ? new SolidColorBrush(Color.FromArgb(Annotation.HighlightAlpha, a.Color.R, a.Color.G, a.Color.B))
                        : wpfCol;
                    var el = new Ellipse { Width = stroke * 2, Height = stroke * 2, Fill = fill };
                    Canvas.SetLeft(el, pts[0].X - stroke);
                    Canvas.SetTop(el, pts[0].Y - stroke);
                    _canvas.Children.Add(el);
                    _annEls.Add((el, a));
                    break;
                }
                case AnnKind.Freehand or AnnKind.Highlight when pts.Count >= 2:
                {
                    var brush = a.Kind == AnnKind.Highlight
                        ? new SolidColorBrush(Color.FromArgb(Annotation.HighlightAlpha, a.Color.R, a.Color.G, a.Color.B))
                        : wpfCol;
                    var el = new Polyline { Points = new PointCollection(pts), Stroke = brush, StrokeThickness = stroke, StrokeLineJoin = PenLineJoin.Round };
                    _canvas.Children.Add(el);
                    _annEls.Add((el, a));
                    break;
                }
                case AnnKind.Mosaic when pts.Count >= 2:
                {
                    var el = new Grid();
                    if (!PlaceMosaic(el, a, MosaicInput(a), _imgRect)) break;
                    _canvas.Children.Add(el);
                    _annEls.Add((el, a));
                    break;
                }
                case AnnKind.Text when pts.Count > 0 && !string.IsNullOrEmpty(a.Text):
                {
                    double fs = AnnotationTextSize(a.Thickness);
                    var tb = new TextBlock
                    {
                        Text = a.Text,
                        FontSize = fs,
                        FontWeight = FontWeights.Bold,
                        Foreground = wpfCol,
                    };
                    Canvas.SetLeft(tb, pts[0].X); Canvas.SetTop(tb, pts[0].Y);
                    _canvas.Children.Add(tb);
                    _annEls.Add((tb, a));
                    break;
                }
                case AnnKind.Number when pts.Count > 0 && !string.IsNullOrEmpty(a.Text):
                {
                    var f = Cur();
                    double fs = Math.Clamp(Core.AnnFont.BakePx(a.Thickness, f.W, f.H) * Math.Max(0.05, _imgRect.Width / Math.Max(1, f.W)), 8, 400);
                    double d = Core.NumberBadge.Diameter(fs);
                    var grid = new Grid { Width = d, Height = d };
                    grid.Children.Add(new Ellipse { Fill = wpfCol });
                    grid.Children.Add(new TextBlock
                    {
                        Text = a.Text, FontSize = fs, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Core.NumberBadge.NumberOnLightCircle(a.Color.R, a.Color.G, a.Color.B) ? Colors.Black : Colors.White),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    });
                    Canvas.SetLeft(grid, pts[0].X - d / 2); Canvas.SetTop(grid, pts[0].Y - d / 2);
                    _canvas.Children.Add(grid);
                    _annEls.Add((grid, a));
                    break;
                }
            }
        }
        // 选中框：虚线强调色，纯装饰不吃命中
        if (_ocrBar == null && _sel != null && _anns.Items.Contains(_sel))
        {
            var selected = DisplayedAnnotation(_sel);
            var b = AnnBDisp(selected);
            if (!b.IsEmpty)
            {
                var box = new Rectangle
                {
                    Stroke = new SolidColorBrush(Acc), StrokeThickness = 1.5,
                    StrokeDashArray = new DoubleCollection { 3, 2 }, IsHitTestVisible = false,
                    Width = Math.Max(10, b.Width), Height = Math.Max(10, b.Height),
                };
                Canvas.SetLeft(box, b.X); Canvas.SetTop(box, b.Y);
                _canvas.Children.Add(box);
                _selectionChrome.Add(box);
                // 四角缩放手柄：实心小方块标出可拖角，命中按位置测（TryBeginResize），故元素本身不吃命中
                foreach (var c in SelCornersDisp(selected))
                {
                    var h = new Rectangle
                    {
                        Width = 9, Height = 9, Fill = new SolidColorBrush(Acc),
                        Stroke = Brushes.White, StrokeThickness = 1.2, IsHitTestVisible = false,
                        RadiusX = 1.5, RadiusY = 1.5,
                    };
                    Canvas.SetLeft(h, c.X - 4.5); Canvas.SetTop(h, c.Y - 4.5);
                    _canvas.Children.Add(h);
                    _selectionChrome.Add(h);
                }
            }
        }
        // 画布常显，无需兜底恢复 Visibility；命中态由 SetTool 统一管。
    }
    #endregion

}
