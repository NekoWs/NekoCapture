using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>在原图文字和空白处定位插入点，并按阅读顺序选字。</summary>
internal sealed class OcrImageView : FrameworkElement
{
    readonly OcrOutcome _document;
    readonly RotateTransform[] _rotations;
    readonly TextLine[] _lines;
    readonly record struct TextLine(Cell[] Cells, Matrix ToLocal, Rect Bounds, bool Vertical);
    readonly record struct Cell(int Start, int Length, Rect Bounds, int Line, int Word, bool Vertical)
    {
        /// <summary>字符之后的 UTF-16 偏移。</summary>
        public int End => Start + Length;
    }
    int _anchor, _caret;
    Point _pressed;
    bool _selecting, _dragged, _extend;
    Cell? _pressedCell;
    double _zoom;

    /// <summary>创建使用原图像素坐标的选字表面。</summary>
    /// <param name="document">包含原图与识别坐标的结果。</param>
    internal OcrImageView(OcrOutcome document)
    {
        _document = document; Focusable = true; Cursor = Cursors.IBeam;
        Fluent.ApplyKeyboardFocus(this);
        HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center;
        _rotations = new RotateTransform[document.Lines.Count];
        _lines = new TextLine[document.Lines.Count];
        int offset = 0;
        for (int li = 0; li < document.Lines.Count; li++)
        {
            var line = document.Lines[li];
            var rotation = _rotations[li] = new RotateTransform(line.Angle, line.Center.X, line.Center.Y);
            rotation.Freeze();
            var inverse = rotation.Value;
            inverse.Invert();
            var cells = new List<Cell>();
            var lineBounds = Rect.Empty;
            for (int wi = 0; wi < line.Words.Count; wi++)
            {
                var word = line.Words[wi];
                int[] starts = StringInfo.ParseCombiningCharacters(word.Text);
                double Weight(int index)
                {
                    char value = word.Text[starts[index]];
                    return value >= '\u2E80' ? 1 : "ilI.,:;'!|".Contains(value) ? 0.3 : "MWmw@".Contains(value) ? 0.9 : 0.6;
                }
                double total = Enumerable.Range(0, starts.Length).Sum(Weight), at = 0;
                bool vertical = word.Bounds.Height > word.Bounds.Width * 2 && starts.Length > 1;
                for (int ci = 0; ci < starts.Length; ci++)
                {
                    double width = Weight(ci) / total;
                    var bounds = vertical
                        ? new Rect(word.Bounds.X, word.Bounds.Y + at * word.Bounds.Height, word.Bounds.Width, width * word.Bounds.Height)
                        : new Rect(word.Bounds.X + at * word.Bounds.Width, word.Bounds.Y, width * word.Bounds.Width, word.Bounds.Height);
                    if (word.CharacterBounds?.Count == starts.Length) bounds = word.CharacterBounds[ci];
                    int length = (ci + 1 < starts.Length ? starts[ci + 1] : word.Text.Length) - starts[ci];
                    cells.Add(new(offset + word.Start + starts[ci], length, bounds, li, wi, vertical));
                    lineBounds.Union(bounds);
                    at += width;
                }
            }
            _lines[li] = new(cells.ToArray(), inverse, lineBounds, cells.Any(cell => cell.Vertical));
            offset += line.Text.Length + 1;
        }
        Zoom = 1;
    }

    /// <summary>当前原图显示倍率。</summary>
    internal double Zoom
    {
        get => _zoom;
        set
        {
            double zoom = Math.Clamp(value, 0.01, 4);
            if (_zoom == zoom) return;
            _zoom = zoom;
            Width = _document.Image!.PixelWidth * _zoom; Height = _document.Image.PixelHeight * _zoom;
            InvalidateVisual();
        }
    }

    /// <summary>按阅读顺序排列的选中文字。</summary>
    internal string SelectedText => _document.Text[Math.Min(_anchor, _caret)..Math.Max(_anchor, _caret)];
    /// <summary>当前文字选区的 UTF-16 长度。</summary>
    internal int SelectedLength => Math.Abs(_anchor - _caret);
    /// <summary>文字选区变化时通知工具栏。</summary>
    internal event Action? SelectionChanged;

    /// <summary>选择整张图片的全部识别文字。</summary>
    internal void SelectAll() => SelectRange(0, _document.Text.Length);

    /// <summary>以全文 UTF-16 位置更新选区。</summary>
    /// <param name="anchor">固定端点。</param>
    /// <param name="caret">活动端点。</param>
    internal void SelectRange(int anchor, int caret)
    {
        anchor = Math.Clamp(anchor, 0, _document.Text.Length); caret = Math.Clamp(caret, 0, _document.Text.Length);
        if (_anchor == anchor && _caret == caret) return;
        _anchor = anchor; _caret = caret; InvalidateVisual(); SelectionChanged?.Invoke();
    }

    /// <inheritdoc/>
    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        drawing.PushTransform(new ScaleTransform(_zoom, _zoom));
        drawing.DrawImage(_document.Image, new Rect(0, 0, _document.Image!.PixelWidth, _document.Image.PixelHeight));
        var accent = Theme.Accent;
        var selection = new SolidColorBrush(Color.FromArgb(100, accent.R, accent.G, accent.B));
        var outline = new Pen(new SolidColorBrush(Color.FromArgb(85, accent.R, accent.G, accent.B)), 1 / _zoom);
        int start = Math.Min(_anchor, _caret), end = Math.Max(_anchor, _caret);
        for (int i = 0; i < _document.Lines.Count; i++)
        {
            drawing.PushTransform(_rotations[i]);
            foreach (var word in _document.Lines[i].Words)
                drawing.DrawRoundedRectangle(null, outline, word.Bounds, 2 / _zoom, 2 / _zoom);
            var cells = _lines[i].Cells;
            if (start < end && cells.Length > 0 && cells[0].Start < end && cells[^1].End > start)
                foreach (var cell in cells)
                {
                    if (cell.Start >= end) break;
                    if (cell.End > start) drawing.DrawRectangle(selection, null, cell.Bounds);
                }
            drawing.Pop();
        }
        drawing.Pop();
    }

    (Cell Cell, Point Local)? Hit(Point point, bool nearbyOnly)
    {
        (Cell Cell, Point Local)? hit = null;
        double closest = double.PositiveInfinity, closestBand = double.PositiveInfinity;
        foreach (var line in _lines)
        {
            if (line.Bounds.IsEmpty) continue;
            var local = line.ToLocal.Transform(point);
            double dx = Outside(local.X, line.Bounds.Left, line.Bounds.Right);
            double dy = Outside(local.Y, line.Bounds.Top, line.Bounds.Bottom);
            double band = nearbyOnly ? 0 : line.Vertical ? dx : dy;
            if ((nearbyOnly && (dx > 3 || dy > 3)) || band > closestBand) continue;
            foreach (var cell in line.Cells)
            {
                var bounds = cell.Bounds;
                dx = Outside(local.X, bounds.Left, bounds.Right);
                dy = Outside(local.Y, bounds.Top, bounds.Bottom);
                double distance = cell.Vertical ? 4 * dx * dx + dy * dy : dx * dx + 4 * dy * dy;
                if ((nearbyOnly && (dx > 3 || dy > 3)) || (band == closestBand && distance >= closest)) continue;
                closestBand = band; closest = distance; hit = (cell, local);
                if (nearbyOnly && distance == 0) return hit;
            }
        }
        return hit;
    }

    static double Outside(double point, double start, double end) => Math.Max(0, Math.Max(start - point, point - end));

    static int Caret((Cell Cell, Point Local) hit)
    {
        var cell = hit.Cell;
        bool after = cell.Vertical ? hit.Local.Y >= cell.Bounds.Y + cell.Bounds.Height / 2
            : hit.Local.X >= cell.Bounds.X + cell.Bounds.Width / 2;
        return after ? cell.End : cell.Start;
    }

    Point ImagePoint(MouseEventArgs e) { var point = e.GetPosition(this); return new Point(point.X / _zoom, point.Y / _zoom); }

    void SelectWord(Cell cell, bool wholeLine)
    {
        var members = _lines[cell.Line].Cells;
        if (wholeLine) SelectRange(members[0].Start, members[^1].End);
        else SelectRange(members.First(member => member.Word == cell.Word).Start, members.Last(member => member.Word == cell.Word).End);
    }

    /// <summary>从原图上的文字或空白设置拖选端点。</summary>
    /// <param name="point">原图中的按下坐标，单位为像素。</param>
    /// <param name="extend">是否保留原有锚点。</param>
    /// <param name="clickCount">连续点击次数。</param>
    /// <returns>是否已启动一个需要跟踪移动的选区。</returns>
    internal bool BeginPointerSelection(Point point, bool extend, int clickCount)
    {
        _selecting = false;
        var nearby = Hit(point, true);
        var pressed = nearby is { } text && text.Cell.Bounds.Contains(text.Local) ? nearby : null;
        if (clickCount >= 2 && pressed is { } clicked)
        {
            SelectWord(clicked.Cell, clickCount >= 3);
            return false;
        }
        if ((pressed ?? Hit(point, false)) is not { } hit) return false;
        _pressed = point;
        _pressedCell = pressed?.Cell;
        _selecting = true;
        _dragged = false;
        _extend = extend;
        int caret = Caret(hit);
        SelectRange(extend ? _anchor : caret, caret);
        return true;
    }

    /// <summary>移动活动端点，越过拖动阈值后按阅读顺序扩展选区。</summary>
    /// <param name="point">原图中的指针坐标，单位为像素。</param>
    /// <returns>是否正在拖动选区。</returns>
    internal bool MovePointerSelection(Point point)
    {
        if (!_selecting) return false;
        if (!_dragged)
        {
            var delta = point - _pressed;
            if (Math.Abs(delta.X) * _zoom < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(delta.Y) * _zoom < SystemParameters.MinimumVerticalDragDistance) return false;
            _dragged = true;
        }
        if (Hit(point, false) is { } hit) SelectRange(_anchor, Caret(hit));
        return true;
    }

    /// <summary>提交释放位置；文字上的单击选词，空白处的单击只放置端点。</summary>
    /// <param name="point">原图中的释放坐标，单位为像素。</param>
    internal void EndPointerSelection(Point point)
    {
        if (!_selecting) return;
        if (!MovePointerSelection(point) && !_extend && _pressedCell is { } cell) SelectWord(cell, false);
        _selecting = false;
    }

    /// <inheritdoc/>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        ToolTip = null;
        if (BeginPointerSelection(ImagePoint(e), (Keyboard.Modifiers & ModifierKeys.Shift) != 0, e.ClickCount)
            && !CaptureMouse()) _selecting = false;
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var point = ImagePoint(e);
        if (IsMouseCaptured)
        {
            if (MovePointerSelection(point))
                BringIntoView(new Rect(point.X * _zoom, point.Y * _zoom, 1, 1));
        }
        else if (Hit(point, true) is { } hovered)
            ToolTip = _document.Lines[hovered.Cell.Line].Words[hovered.Cell.Word].Text;
        else ToolTip = null;
    }

    /// <inheritdoc/>
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        EndPointerSelection(ImagePoint(e));
        ReleaseMouseCapture();
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _selecting = false;
        base.OnLostMouseCapture(e);
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.A && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape && (SelectedLength > 0 || IsMouseCaptured))
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
            SelectRange(0, 0);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }
}
