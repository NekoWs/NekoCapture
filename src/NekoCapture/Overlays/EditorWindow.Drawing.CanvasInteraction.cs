using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NekoCapture.Core;
using NekoCapture.Drawing;

namespace NekoCapture.Overlays;

/// <summary>
/// EditorWindow partial：画布鼠标交互（绘制一笔/Shift 约束/取消落笔）与选中工具（点选/拖移/四角缩放/字号步进）。
/// </summary>
public sealed partial class EditorWindow
{
    #region 画布交互

    void Canvas_Down(object sender, MouseButtonEventArgs e)
    {
        if (_ocrBar != null) return;
        // 浏览态双击画布 = 在 1:1 与适配之间来回：看图最常做的两件事，值得一个手势。
        // 只在浏览态认——选着工具时第二下是画图的起笔，不能抢。
        if (_tool == Tool.Browse)
        {
            if (e.ClickCount == 2 && e.ChangedButton == MouseButton.Left) ZoomToggleActual();
            return;
        }
        Focus();
        e.Handled = true;
        if (_tool == Tool.Crop)
        {
            BeginCropDrag(e.GetPosition(_canvas));
            return;
        }
        if (_tool == Tool.Select)
        {
            // 选中工具：点标注=选中并可拖移；点空白=取消选中
            var sp = e.GetPosition(_canvas);
            // 先试选中框四角缩放手柄：命中即进入缩放拖拽，优先于移动/重选
            if (_sel != null && _anns.Items.Contains(_sel) && TryBeginResize(sp)) return;
            var hit = HitAnn(sp);
            SetSelection(hit);
            if (hit != null && _canvas.CaptureMouse())
            {
                _moveDrag = true; _moveAnn = hit; _moveStart = _movePress = sp;
            }
            return;
        }
        if (_tool == Tool.Text)
        {
            // 文字：点哪写哪；点到已有文字 = 重新编辑
            var tp = e.GetPosition(_canvas);
            var hit = HitText(tp);
            OpenTextInput(hit != null ? NormToDisp(hit.Points[0]) : tp, hit);
            return;
        }
        if (_tool == Tool.Number)
        {
            // 序号：点哪放哪，编号 = 现有最大 + 1（删除/撤销后自动回退，绝不重号）
            var np = e.GetPosition(_canvas);
            var nc = CurColor;
            var a = MakeAnn(AnnKind.Number, Color.FromArgb(255, nc.R, nc.G, nc.B), CurWidth, new[] { Norm(np) });
            a.Text = Core.NumberBadge.Next(
                _anns.Items.Where(x => x.Kind == AnnKind.Number).Select(x => x.Text)).ToString();
            CommitAnn(a);
            Core.Trace.Log($"editor number #{a.Text}");
            return;
        }
        if (!_canvas.CaptureMouse()) return;
        _pressPos = e.GetPosition(_canvas);
        _dragging = true;
        var n = Norm(_pressPos);
        var c0 = CurColor;
        var color = Color.FromArgb(255, c0.R, c0.G, c0.B);
        float thick = CurWidth;
        switch (_tool)
        {
            case Tool.Line:
                _pending = MakeAnn(AnnKind.Line, color, thick, new[] { n, n });
                _preview = new Line { Stroke = ToWpf(color), StrokeThickness = DispStroke(thick) };
                break;
            case Tool.Rect:
                _pending = MakeAnn(AnnKind.Rect, color, thick, new[] { n, n });
                _preview = new Rectangle { Stroke = ToWpf(color), StrokeThickness = DispStroke(thick), Fill = Brushes.Transparent };
                break;
            case Tool.Ellipse:
                _pending = MakeAnn(AnnKind.Ellipse, color, thick, new[] { n, n });
                _preview = new Ellipse { Stroke = ToWpf(color), StrokeThickness = DispStroke(thick), Fill = Brushes.Transparent };
                break;
            case Tool.Arrow:
                _pending = MakeAnn(AnnKind.Arrow, color, thick, new[] { n, n });
                _preview = new Path { Stroke = ToWpf(color), StrokeThickness = DispStroke(thick), Fill = ToWpf(color) };
                break;
            case Tool.Freehand:
                _pending = MakeAnn(AnnKind.Freehand, color, thick, new[] { n });
                _preview = new Polyline { Stroke = ToWpf(color), StrokeThickness = DispStroke(thick), StrokeLineJoin = PenLineJoin.Round };
                ((Polyline)_preview).Points.Add(_pressPos);
                break;
            case Tool.Highlight:
                // 荧光笔：马克笔宽度（线宽挡位 ×2.5）+ 半透明预览 + 平头帽；标注色仍存不透明，alpha 由类型统一施加
                float ht = thick * 2.5f;
                _pending = MakeAnn(AnnKind.Highlight, color, ht, new[] { n });
                _preview = new Polyline
                {
                    Stroke = ToWpf(Color.FromArgb(Annotation.HighlightAlpha, c0.R, c0.G, c0.B)),
                    StrokeThickness = DispStroke(ht),
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Flat,
                    StrokeEndLineCap = PenLineCap.Flat,
                };
                ((Polyline)_preview).Points.Add(_pressPos);
                break;
            case Tool.Mosaic:
                _pending = MakeAnn(AnnKind.Mosaic, Colors.Black, thick, new[] { n, n });
                _preview = new Grid
                {
                    Width = 0, Height = 0, ClipToBounds = true,
                    Children = { new Rectangle { Stroke = new SolidColorBrush(Acc), StrokeThickness = 1.5,
                        StrokeDashArray = new DoubleCollection { 4, 3 } } },
                };
                break;
        }
        if (_preview != null)
        {
            // Line/Arrow/Freehand/Highlight 的形状内部用绝对画布坐标（X1/Y1、Points、Path 几何），
            // 元素须留在画布原点(0,0)——与提交态渲染一致；若按 _pressPos 落点会被二次偏移→预览跑到屏幕外。
            // Rect/Ellipse/Mosaic 用相对 Width/Height，位置在 Canvas_Move 里按包围盒重设。
            if (_tool is not (Tool.Line or Tool.Arrow or Tool.Freehand or Tool.Highlight))
            {
                Canvas.SetLeft(_preview, _pressPos.X);
                Canvas.SetTop(_preview, _pressPos.Y);
            }
            _canvas.Children.Add(_preview);
        }
        e.Handled = true;
    }

    void Canvas_Move(object sender, MouseEventArgs e)
    {
        if (_cropPress is Point cropPress)
        {
            UpdateCropGuide(CropDragBounds(cropPress, e.GetPosition(_canvas)));
            return;
        }
        if (_resizeDrag)
        {
            ResizeTo(e.GetPosition(_canvas));   // 实时缩放预览（标注 + 选中框一起跟手）
            return;
        }
        if (_moveDrag && _sel != null)
        {
            var mp = e.GetPosition(_canvas);
            // 移动区域或其前序标注时，后续马赛克必须从当前预览位置取色。
            if (_moveAnn != null && (_moveAnn.Kind == AnnKind.Mosaic ||
                _anns.Items.Any(a => a.Kind == AnnKind.Mosaic && !a.HideMosaicSource)))
            {
                _movePreview = MoveAnnotation(_moveAnn, mp - _moveStart, _imgRect);
                RedrawAnns();
                return;
            }
            double dx = mp.X - _movePress.X, dy = mp.Y - _movePress.Y;
            _movePress = mp;
            // Line/Arrow/Freehand/Highlight 元素用绝对内部坐标、未设 Canvas.Left/Top → GetLeft 返回 NaN，
            // 直接 +dx 会把元素甩到 NaN（屏幕外）。NaN 视作 0（元素本就在原点），整体平移才正确。
            static double CL(UIElement el) => double.IsNaN(Canvas.GetLeft(el)) ? 0 : Canvas.GetLeft(el);
            static double CT(UIElement el) => double.IsNaN(Canvas.GetTop(el)) ? 0 : Canvas.GetTop(el);
            foreach (var (el, a) in _annEls)
                if (ReferenceEquals(a, _sel)) { Canvas.SetLeft(el, CL(el) + dx); Canvas.SetTop(el, CT(el) + dy); }
            foreach (var chrome in _selectionChrome)
            {
                Canvas.SetLeft(chrome, CL(chrome) + dx);
                Canvas.SetTop(chrome, CT(chrome) + dy);
            }
            return;
        }
        if (_tool == Tool.Select) { UpdateResizeCursor(e.GetPosition(_canvas)); return; }   // 悬停角手柄→缩放光标
        if (!_dragging || _preview == null) return;
        var p = Constrain(e.GetPosition(_canvas));
        var n = Norm(p);
        // 统一：预览形状存绝对坐标（Canvas 左=0）
        switch (_tool)
        {
            case Tool.Line when _preview is Line ln:
                ln.X1 = _pressPos.X; ln.Y1 = _pressPos.Y; ln.X2 = p.X; ln.Y2 = p.Y;
                break;
            case Tool.Rect:
            case Tool.Ellipse:
                _preview.Width = Math.Abs(p.X - _pressPos.X);
                _preview.Height = Math.Abs(p.Y - _pressPos.Y);
                Canvas.SetLeft(_preview, Math.Min(_pressPos.X, p.X));
                Canvas.SetTop(_preview, Math.Min(_pressPos.Y, p.Y));
                break;
            case Tool.Arrow:
                DrawArrowPath((Path)_preview, _pressPos, p, DispStroke(CurWidth));
                break;
            case Tool.Freehand or Tool.Highlight when _preview is Polyline pl:
                if (_pending != null && AppendStrokePoint(_pending, n)) pl.Points.Add(p);
                break;
            case Tool.Mosaic when _preview is Grid mr && _pending is { } mosaic:
            {
                mosaic.Points[1] = ((float)n.X, (float)n.Y);
                PlaceMosaic(mr, mosaic, MosaicInput(mosaic), _imgRect);
                break;
            }
        }
        if (_pending is { Points.Count: >= 2 } && _tool is Tool.Line or Tool.Rect or Tool.Ellipse or Tool.Arrow)
            _pending.Points[1] = ((float)n.X, (float)n.Y);
    }

    /// <summary>Shift 约束绘制：矩形/圆→正方/正圆，线/箭头→45° 吸附；其余原样。预览与提交两处共用，保证所见即所得。</summary>
    Point Constrain(Point p)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0) return p;
        if (_tool is Tool.Rect or Tool.Ellipse)
        { var (x, y) = Core.ShapeConstraint.Square(_pressPos.X, _pressPos.Y, p.X, p.Y); return new Point(x, y); }
        if (_tool is Tool.Line or Tool.Arrow)
        { var (x, y) = Core.ShapeConstraint.Angle45(_pressPos.X, _pressPos.Y, p.X, p.Y); return new Point(x, y); }
        return p;
    }

    void Canvas_Up(object sender, MouseButtonEventArgs e)
    {
        if (_cropPress is Point cropPress)
        {
            var pointer = e.GetPosition(_canvas);
            EndCropDrag();
            ApplyCropDrag(cropPress, pointer);
            e.Handled = true;
            return;
        }
        if (_resizeDrag)
        {
            var ann = _resizeAnn;
            var scaled = ResizeAt(e.GetPosition(_canvas));
            _resizeDrag = false;
            _resizeAnn = null;
            _resizePreview = null;
            _canvas.ReleaseMouseCapture();
            if (ann != null && scaled != null && _anns.Replace(ann, scaled))
            {
                _order.AnnAdded();
                _sel = scaled;
                RefreshUndo();
                Core.Trace.Log($"editor ann resize kind={ann.Kind}");
            }
            RedrawAnns();
            e.Handled = true;
            return;
        }
        if (_moveDrag)
        {
            _moveDrag = false;
            _canvas.ReleaseMouseCapture();
            var mp = e.GetPosition(_canvas);
            double dx = mp.X - _moveStart.X, dy = mp.Y - _moveStart.Y;
            var moved = _moveAnn; _moveAnn = _movePreview = null;
            if (moved != null && Math.Abs(dx) + Math.Abs(dy) >= 3)
            {
                var m = MoveAnnotation(moved, mp - _moveStart, _imgRect);
                if (_anns.Replace(moved, m)) { _order.AnnAdded(); RefreshUndo(); }
                _sel = m;
                Core.Trace.Log($"editor ann move kind={moved.Kind} d=({dx:F0},{dy:F0})");
            }
            RedrawAnns();
            e.Handled = true;
            return;
        }
        if (!_dragging) return;
        _dragging = false;
        _canvas.ReleaseMouseCapture();
        var p = Constrain(e.GetPosition(_canvas));
        if (_pending is { Kind: AnnKind.Mosaic } mosaic)
        {
            var end = Norm(p);
            mosaic.Points[1] = ((float)end.X, (float)end.Y);
            var frame = Cur();
            if (!MosaicMask.From(mosaic, frame.W, frame.H).Bounds.IsEmpty) CommitAnn(mosaic);
        }
        else if (_pending != null)
        {
            if (_tool is Tool.Line or Tool.Rect or Tool.Ellipse or Tool.Arrow)
            {
                var n = Norm(p);
                if (_pending.Points.Count >= 2) _pending.Points[1] = ((float)n.X, (float)n.Y);
                double dist = Math.Abs(p.X - _pressPos.X) + Math.Abs(p.Y - _pressPos.Y);
                if (dist < 6) { /* 太短：丢弃 */ }
                else CommitAnn(_pending);
            }
            else
            {
                AppendStrokePoint(_pending, Norm(p));
                CommitAnn(_pending);
            }
        }
        _pending = null;
        if (_preview != null) { _canvas.Children.Remove(_preview); _preview = null; }
        e.Handled = true;
    }

    /// <summary>为手绘或高亮补上移动或抬手时的位置，跳过与上一采样重合的点。</summary>
    /// <param name="stroke">正在采样的标注。</param>
    /// <param name="point">归一化后的采样位置。</param>
    /// <returns>添加了新采样时为真。</returns>
    internal static bool AppendStrokePoint(Annotation stroke, Point point)
    {
        var sample = ((float)point.X, (float)point.Y);
        if (stroke.Points.Count > 0 && stroke.Points[^1] == sample) return false;
        stroke.Points.Add(sample);
        return true;
    }

    /// <summary>取消正在进行的画布手势，恢复提交前的标注与选择框。</summary>
    /// <returns>存在需要取消的手势时为真。</returns>
    bool CancelPendingStroke()
    {
        bool redraw = _moveDrag || _resizeDrag;
        if (!redraw && !_dragging && _cropPress == null) return false;
        _dragging = _moveDrag = _resizeDrag = false;
        _moveAnn = _movePreview = _resizeAnn = _resizePreview = null;
        EndCropDrag();
        if (_canvas.IsMouseCaptured) _canvas.ReleaseMouseCapture();
        _pending = null;
        if (_preview != null) { _canvas.Children.Remove(_preview); _preview = null; }
        if (redraw) RedrawAnns();
        return true;
    }
    #endregion

    #region 选中工具：点选→虚线框；拖移/删除都走操作栈可撤销

    Annotation? _sel;
    readonly List<Shape> _selectionChrome = new(5);
    bool _moveDrag;
    Annotation? _moveAnn, _movePreview;
    Point _moveStart, _movePress;
    // 缩放手柄：选中框四角拖拽改大小。归一化点集对所有标注类型通用缩放。
    bool _resizeDrag;
    int _resizeCorner;                              // 0=TL 1=TR 2=BR 3=BL
    Annotation? _resizeAnn;
    Annotation? _resizePreview;
    Point _resizePress;

    readonly List<(UIElement el, Annotation a)> _annEls = new();

    #endregion

    #region 字号步进器：文字工具/选中文字时可见，A−/A+ 调字号
    bool TextRelevant => _tool == Tool.Text || _sel is { Kind: AnnKind.Text or AnnKind.Number };
    bool SelIsText => _sel is { Kind: AnnKind.Text or AnnKind.Number };

    void StepFontSize(int dir)
    {
        float cur = SelIsText ? _sel!.Thickness : CurWidth;
        float nw = Math.Clamp(cur + dir, 1f, 24f);
        if (Math.Abs(nw - cur) < 1e-6) return;   // 已到上下限
        ApplyWidth(nw);                            // 落到宽度槽位（下次文字/绘制沿用）
        if (SelIsText) RestyleSelected(null, nw);  // 选中文字：原位改字号（可撤销）
        UpdateFontStepper();
    }

    void UpdateFontStepper()
    {
        if (_fontLabel == null || !TextRelevant) return;
        float t = SelIsText ? _sel!.Thickness : CurWidth;
        _fontLabel.Text = $"{(int)NekoCapture.Core.AnnFont.FramePx(t)}px";
    }
    #endregion

    #region 缩放手柄

    /// <summary>点集归一化包围盒（不含 AnnBDisp 的描边外扩，缩放以真实几何为准）。</summary>
    static Rect NormBox(List<(float X, float Y)> pts)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (var p in pts) { x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y); }
        return new Rect(x0, y0, Math.Max(1e-4, x1 - x0), Math.Max(1e-4, y1 - y0));
    }

    /// <summary>选中框四角（画布坐标），顺序 TL/TR/BR/BL。供绘制与命中测试共用。</summary>
    List<Point> SelCornersDisp(Annotation a)
    {
        // 文字、序号和单点笔迹没有可拉伸的点集，按下锚点应直接移动。
        if (a.Points.Count < 2) return [];
        var nb = NormBox(a.Points);
        var tl = NormToDisp(((float)nb.X, (float)nb.Y)); var br = NormToDisp(((float)nb.Right, (float)nb.Bottom));
        return new List<Point> { new(tl.X, tl.Y), new(br.X, tl.Y), new(br.X, br.Y), new(tl.X, br.Y) };
    }

    /// <summary>命中四角手柄（容差 9 DIP）→ 进入缩放拖拽。返回是否命中。</summary>
    bool TryBeginResize(Point sp)
    {
        if (_sel == null || _sel.Points.Count == 0) return false;
        int hitC = ResizeCornerAt(sp);
        if (hitC < 0 || !_canvas.CaptureMouse()) return false;
        _resizeCorner = hitC;
        _resizeAnn = _sel;
        _resizePress = sp;
        _resizeDrag = true;
        Core.Trace.Log($"editor resize start corner={hitC}");
        return true;
    }

    /// <summary>预览本次缩放，保持撤销栈与导出读取的标注几何稳定。</summary>
    void ResizeTo(Point sp)
    {
        _resizePreview = ResizeAt(sp);
        RedrawAnns();
    }

    Annotation? ResizeAt(Point sp)
        => _resizeAnn is { } source ? ResizeAnnotation(source, _resizeCorner, Norm(sp) - Norm(_resizePress)) : null;

    Annotation DisplayedAnnotation(Annotation source)
        => ReferenceEquals(source, _resizeAnn) ? _resizePreview ?? source
            : ReferenceEquals(source, _moveAnn) ? _movePreview ?? source : source;

    /// <summary>拖动预览和松手提交共享同一次位移换算，保留马赛克的图案盐和模式。</summary>
    /// <param name="source">开始拖动时的标注。</param>
    /// <param name="delta">从按下到当前位置的画布位移。</param>
    /// <param name="image">原始整帧在画布上的显示范围。</param>
    /// <returns>位置更新后的独立副本。</returns>
    internal static Annotation MoveAnnotation(Annotation source, Vector delta, Rect image)
    {
        var moved = source.CopyAppearance();
        double dx = delta.X / Math.Max(1, image.Width), dy = delta.Y / Math.Max(1, image.Height);
        foreach (var pt in source.Points)
            moved.Points.Add(((float)(pt.X + dx), (float)(pt.Y + dy)));
        return moved;
    }

    /// <summary>按手柄位移生成缩放副本，对角保持固定。</summary>
    /// <param name="source">按下时的原标注。</param>
    /// <param name="corner">手柄，顺序为左上、右上、右下、左下。</param>
    /// <param name="delta">相对于按下位置的归一化位移。</param>
    /// <returns>有几何变化时返回新标注，否则返回空。</returns>
    internal static Annotation? ResizeAnnotation(Annotation source, int corner, Vector delta)
    {
        if (source.Points.Count < 2 || delta == default) return null;
        var bounds = NormBox(source.Points);
        bool left = corner is 0 or 3, top = corner is 0 or 1;
        double ax = left ? bounds.Right : bounds.Left;
        double ay = top ? bounds.Bottom : bounds.Top;
        double w = Math.Max(Math.Min(0.01, bounds.Width), bounds.Width + (left ? -delta.X : delta.X));
        double h = Math.Max(Math.Min(0.01, bounds.Height), bounds.Height + (top ? -delta.Y : delta.Y));
        var resized = source.WithStyle(null, null);
        for (int i = 0; i < resized.Points.Count; i++)
        {
            var point = source.Points[i];
            resized.Points[i] = ((float)(ax + (point.X - ax) * w / bounds.Width),
                                 (float)(ay + (point.Y - ay) * h / bounds.Height));
        }
        return resized.Points.SequenceEqual(source.Points) ? null : resized;
    }

    int ResizeCornerAt(Point sp)
    {
        if (_sel == null || _sel.Points.Count < 2) return -1;
        var corners = SelCornersDisp(_sel);
        int hitC = -1; double best = 9 * 9;
        for (int i = 0; i < 4; i++)
        {
            double dx = sp.X - corners[i].X, dy = sp.Y - corners[i].Y, d2 = dx * dx + dy * dy;
            if (d2 <= best) { best = d2; hitC = i; }
        }
        return hitC;
    }

    /// <summary>悬停在四角附近时切换对角缩放光标。</summary>
    void UpdateResizeCursor(Point sp)
    {
        int hitC = ResizeCornerAt(sp);
        // TL/BR 对角 → ↖↘；TR/BL → ↗↙
        _canvas.Cursor = hitC == 0 || hitC == 2 ? Cursors.SizeNWSE
                       : hitC == 1 || hitC == 3 ? Cursors.SizeNESW : null;
    }

    /// <summary>标注的画布坐标包围盒：文字用元素实测；其余由归一化点折算（Line/Path 几何在元素内部，GetLeft 不可靠）。</summary>
    Rect AnnBDisp(Annotation a)
    {
        if (a.Points.Count == 0) return Rect.Empty;
        if (a.Kind == AnnKind.Text || a.Kind == AnnKind.Number)
            for (int i = _annEls.Count - 1; i >= 0; i--)
                if (ReferenceEquals(_annEls[i].a, a))
                {
                    var el = _annEls[i].el;
                    return new Rect(Canvas.GetLeft(el), Canvas.GetTop(el), Math.Max(6, el.RenderSize.Width), Math.Max(6, el.RenderSize.Height));
                }
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (var pt in a.Points)
        {
            var d = NormToDisp((pt.X, pt.Y));
            x0 = Math.Min(x0, d.X); y0 = Math.Min(y0, d.Y); x1 = Math.Max(x1, d.X); y1 = Math.Max(y1, d.Y);
        }
        double infl = a.Kind == AnnKind.Arrow ? Math.Max(10, DispStroke(a.Thickness) * 4) : 6;
        return new Rect(x0 - infl, y0 - infl, Math.Max(8, x1 - x0) + infl * 2, Math.Max(8, y1 - y0) + infl * 2);
    }

    /// <summary>命中测试：后画在上 → 倒序取顶，包围盒外扩 4px 便于点选。</summary>
    Annotation? HitAnn(Point p)
    {
        var items = _anns.Items;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            var b = AnnBDisp(items[i]);
            if (b.IsEmpty) continue;
            b.Inflate(4, 4);
            if (b.Contains(p)) return items[i];
        }
        return null;
    }

    void DeleteSelected()
    {
        if (_sel == null) return;
        if (_anns.Remove(_sel)) { _order.AnnAdded(); RefreshUndo(); }
        Core.Trace.Log($"editor ann delete kind={_sel.Kind}");
        _sel = null;
        RedrawAnns();
        RefreshToolOptions();
    }

    /// <summary>选中已有标注时改颜色/粗细——原位替换（可撤销），同时该项已是当前默认（后续新标注沿用）。
    /// 传 null 表示该项不改（改色时不动粗细、改粗细时不动颜色）。文字/序号的粗细即字号。</summary>
    void RestyleSelected(Color? wpfColor, float? thickness)
    {
        if (_sel == null || !_anns.Items.Contains(_sel)) return;
        var s = _sel;
        System.Drawing.Color? gdi = wpfColor.HasValue
            ? System.Drawing.Color.FromArgb(wpfColor.Value.A, wpfColor.Value.R, wpfColor.Value.G, wpfColor.Value.B)
            : null;
        bool colorChanged = gdi.HasValue && (gdi.Value.R != s.Color.R || gdi.Value.G != s.Color.G || gdi.Value.B != s.Color.B || gdi.Value.A != s.Color.A);
        bool widthChanged = thickness.HasValue && Math.Abs(s.Thickness - thickness.Value) > 1e-6;
        if (!colorChanged && !widthChanged) return; // 无实际变化 → 不产生撤销项
        var e = s.WithStyle(colorChanged ? gdi : null, widthChanged ? thickness : null);
        if (_anns.Replace(s, e))
        {
            _order.AnnAdded(); RefreshUndo(); _sel = e; RedrawAnns();
            Core.Trace.Log($"editor restyle kind={s.Kind} color={colorChanged} w={widthChanged}");
        }
    }
    #endregion

}
