using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>在原图文字和空白处定位插入点，并按阅读顺序选字。</summary>
internal sealed class OcrImageView : FrameworkElement
{
    OcrOutcome _document;
    RotateTransform[] _rotations = [];
    TextLine[] _lines = [];
    readonly record struct TextLine(Cell[] Cells, Matrix ToLocal, Rect Bounds, bool Vertical, TextRun[] Runs);
    readonly record struct TextRun(int First, int Last, Rect Bounds, bool Vertical);
    readonly record struct Cell(int Start, int Length, Rect Bounds, int Line, int Word, bool Vertical)
    {
        /// <summary>字符之后的 UTF-16 偏移。</summary>
        public int End => Start + Length;
    }
    int _anchor, _caret;
    int[]? _characterStarts;
    Point _pressed;
    bool _selecting, _dragged, _extend;
    Cell? _pressedCell;
    readonly Size _sourceSize;
    double _scaleX, _scaleY;

    /// <summary>创建使用原图像素坐标的选字表面。</summary>
    /// <param name="document">包含原图与识别坐标的结果。</param>
    /// <param name="sourceSize">复用宿主画面时传入识别帧的像素尺寸。</param>
    internal OcrImageView(OcrOutcome document, Size? sourceSize = null)
    {
        _sourceSize = sourceSize ?? new Size(document.Image!.PixelWidth, document.Image.PixelHeight);
        Focusable = true;
        Fluent.ApplyKeyboardFocus(this);
        HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center;
        SetDocument(document);
        SetDisplaySize(_sourceSize);
    }

    /// <summary>在原有缩放和滚动位置装入当前帧的文字坐标。</summary>
    /// <param name="document">同一帧的识别结果；缺省位图沿用已显示的原图。</param>
    internal void SetDocument(OcrOutcome document)
    {
        _document = document with { Image = document.Image ?? _document.Image };
        _anchor = _caret = 0;
        _characterStarts = null;
        Cursor = document.Status == OcrStatus.Success ? Cursors.IBeam : Cursors.AppStarting;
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
            _lines[li] = new(cells.ToArray(), inverse, lineBounds, cells.Any(cell => cell.Vertical), BuildRuns(cells));
            offset += line.Text.Length + 1;
        }
        InvalidateVisual();
    }

    // 合并同一行内相邻的字框，保留表格列间的空隙。拖选只需重算首尾两段。
    static TextRun[] BuildRuns(List<Cell> cells)
    {
        var runs = new List<TextRun>();
        for (int i = 0; i < cells.Count;)
        {
            int first = i;
            var (bounds, vertical) = (cells[i].Bounds, cells[i].Vertical);
            for (++i; i < cells.Count && cells[i].Vertical == vertical; i++)
            {
                var next = cells[i].Bounds;
                double gap = vertical ? Math.Max(next.Top - bounds.Bottom, bounds.Top - next.Bottom)
                    : Math.Max(next.Left - bounds.Right, bounds.Left - next.Right);
                double overlap = vertical ? Math.Min(bounds.Right, next.Right) - Math.Max(bounds.Left, next.Left)
                    : Math.Min(bounds.Bottom, next.Bottom) - Math.Max(bounds.Top, next.Top);
                if (overlap <= 0 || gap > (vertical ? bounds.Width : bounds.Height) * 0.72) break;
                bounds.Union(next);
            }
            runs.Add(new(first, i - 1, bounds, vertical));
        }
        return runs.ToArray();
    }

    /// <summary>将识别坐标映射到实际画面，两个方向分别对齐裁剪取整后的边界。</summary>
    /// <param name="size">原图显示尺寸，单位为 DIP。</param>
    internal void SetDisplaySize(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0 || Width == size.Width && Height == size.Height) return;
        _scaleX = size.Width / _sourceSize.Width;
        _scaleY = size.Height / _sourceSize.Height;
        Width = size.Width;
        Height = size.Height;
        InvalidateVisual();
    }

    /// <summary>按阅读顺序排列的选中文字。</summary>
    internal string SelectedText => _document.Text.Substring(SelectionStart, SelectedLength);
    /// <summary>选区左端在全文中的 UTF-16 偏移。</summary>
    internal int SelectionStart => Math.Min(_anchor, _caret);
    /// <summary>当前文字选区的 UTF-16 长度。</summary>
    internal int SelectedLength => Math.Abs(_anchor - _caret);
    /// <summary>文字选区变化时通知工具栏。</summary>
    internal event Action? SelectionChanged;

    /// <summary>选择整张图片的全部识别文字。</summary>
    internal void SelectAll() => SelectRange(0, _document.Text.Length);

    /// <summary>从当前活动端点逐字调整选区，组合字符和代理项保持完整。</summary>
    /// <param name="forward">向后一个字符移动为真，向前为假。</param>
    internal void ExtendSelection(bool forward)
    {
        var starts = _characterStarts ??= StringInfo.ParseCombiningCharacters(_document.Text);
        int index = Array.BinarySearch(starts, _caret);
        int next = index >= 0 ? index + (forward ? 1 : -1) : ~index - (forward ? 0 : 1);
        SelectRange(_anchor, next < 0 ? 0 : next >= starts.Length ? _document.Text.Length : starts[next]);
    }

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
        drawing.PushTransform(new ScaleTransform(_scaleX, _scaleY));
        var imageBounds = new Rect(_sourceSize);
        if (_document.Image != null) drawing.DrawImage(_document.Image, imageBounds);
        else drawing.DrawRectangle(Brushes.Transparent, null, imageBounds);
        var accent = Theme.Accent;
        var selection = new SolidColorBrush(Color.FromArgb(90, accent.R, accent.G, accent.B));
        var hint = new Pen(new SolidColorBrush(Color.FromArgb(128, accent.R, accent.G, accent.B)), 1 / _scaleX);
        int start = Math.Min(_anchor, _caret), end = Math.Max(_anchor, _caret);
        for (int i = 0; i < _document.Lines.Count; i++)
        {
            drawing.PushTransform(_rotations[i]);
            var cells = _lines[i].Cells;
            foreach (var run in _lines[i].Runs)
            {
                var bounds = run.Bounds;
                if (run.Vertical)
                    drawing.DrawLine(hint, new Point(bounds.Right + 1 / _scaleX, bounds.Top),
                        new Point(bounds.Right + 1 / _scaleX, bounds.Bottom));
                else
                    drawing.DrawLine(hint, new Point(bounds.Left, bounds.Bottom + 1 / _scaleY),
                        new Point(bounds.Right, bounds.Bottom + 1 / _scaleY));
                if (start == end || cells[run.First].Start >= end || cells[run.Last].End <= start) continue;
                if (cells[run.First].Start < start || cells[run.Last].End > end)
                {
                    bounds = Rect.Empty;
                    for (int j = run.First; j <= run.Last && cells[j].Start < end; j++)
                        if (cells[j].End > start) bounds.Union(cells[j].Bounds);
                    if (bounds.IsEmpty) continue;
                }
                bounds.Inflate(0, 1 / _scaleY);
                drawing.DrawRoundedRectangle(selection, null, bounds, 2 / _scaleX, 2 / _scaleY);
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

    Point ImagePoint(MouseEventArgs e) { var point = e.GetPosition(this); return new Point(point.X / _scaleX, point.Y / _scaleY); }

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
            if (Math.Abs(delta.X) * _scaleX < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(delta.Y) * _scaleY < SystemParameters.MinimumVerticalDragDistance) return false;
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
                BringIntoView(new Rect(point.X * _scaleX, point.Y * _scaleY, 1, 1));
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
