using System.Windows;
using System.Windows.Input;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>录制时间轴的播放定位与选段手势。</summary>
public sealed partial class EditorWindow
{
    int? _timelineSelectionAnchor;
    bool? _timelineDragStart;
    double _timelineGrabOffset;

    void Range_Down(object sender, MouseButtonEventArgs e)
    {
        if (_encoding || !MultiFrame) return;
        Focus();
        if (e.ClickCount == 2) ResetTrim();
        else
        {
            bool extendSelection = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            Point pointer = e.GetPosition(_rangeCanvas);
            double width = _rangeCanvas.ActualWidth;
            bool? handle = extendSelection ? null : TimelineHandleAt(pointer, width);
            if (handle is bool start)
            {
                if (_rangeCanvas.CaptureMouse())
                {
                    if (_playing) TogglePlay();
                    _timelineSelectionAnchor = null;
                    var (a, b) = TrimRange;
                    _timelineGrabOffset = pointer.X - (start ? a : b) * TimelineFrameWidth(width);
                    _timelineDragStart = start;
                    _rangeCanvas.Cursor = Cursors.SizeWE;
                }
            }
            else
            {
                SeekTimeline(TimelineIndex(pointer.X), extendSelection);
                if (!extendSelection) _rangeCanvas.CaptureMouse();
            }
        }
        e.Handled = true;
    }

    void Range_Move(object sender, MouseEventArgs e)
    {
        Point pointer = e.GetPosition(_rangeCanvas);
        if (!_rangeCanvas.IsMouseCaptured)
        {
            UpdateTimelineCursor(pointer);
            return;
        }
        if (_encoding || e.LeftButton != MouseButtonState.Pressed) return;
        if (_timelineDragStart is bool start)
            DragTimelineHandle(start, TimelineIndex(pointer.X - _timelineGrabOffset));
        else SeekTimeline(TimelineIndex(pointer.X), extendSelection: false);
        e.Handled = true;
    }

    void Range_Up(object sender, MouseButtonEventArgs e)
    {
        if (!_rangeCanvas.IsMouseCaptured) return;
        Point pointer = e.GetPosition(_rangeCanvas);
        if (_timelineDragStart is bool start)
            DragTimelineHandle(start, TimelineIndex(pointer.X - _timelineGrabOffset));
        _rangeCanvas.ReleaseMouseCapture();
        UpdateTimelineCursor(pointer);
        e.Handled = true;
    }

    int TimelineIndex(double x) => RangeDragState.XToIdx(x, _rangeCanvas.ActualWidth, _seq.Frames.Count);

    void UpdateTimelineCursor(Point pointer) => _rangeCanvas.Cursor =
        !_encoding && TimelineHandleAt(pointer, _rangeCanvas.ActualWidth).HasValue ? Cursors.SizeWE : Cursors.Hand;

    /// <summary>按绘制位置命中最近的范围端点；端点接近时以两端中点区分。</summary>
    /// <param name="pointer">指针的轨道局部坐标。</param>
    /// <param name="width">轨道宽度。</param>
    /// <returns>起点为 <see langword="true"/>，终点为 <see langword="false"/>，无命中为 <see langword="null"/>。</returns>
    internal bool? TimelineHandleAt(Point pointer, double width)
    {
        if (!MultiFrame || width < 8 || pointer.Y < TimelineHandleTop || pointer.Y > TimelineHandleTop + TimelineHandleHeight)
            return null;
        var (a, b) = TrimRange;
        double px = TimelineFrameWidth(width);
        var left = TimelineHandleBounds(a * px, width);
        var right = TimelineHandleBounds(b * px, width);
        double leftCenter = left.X + left.Width / 2;
        double rightCenter = right.X + right.Width / 2;
        double leftDistance = Math.Abs(pointer.X - leftCenter);
        double rightDistance = Math.Abs(pointer.X - rightCenter);
        if (Math.Min(leftDistance, rightDistance) > RangeDragState.HandlePx) return null;
        return pointer.X <= (leftCenter + rightCenter) / 2;
    }

    /// <summary>移动指定端点，保留另一端和至少两帧。</summary>
    /// <param name="start">是否移动起点。</param>
    /// <param name="index">指针对应的帧下标。</param>
    internal void DragTimelineHandle(bool start, int index)
    {
        if (_encoding || !MultiFrame) return;
        _timelineSelectionAnchor = null;
        var before = TrimRange;
        if (start) _rd.SetA(index); else _rd.SetB(index);
        if (TrimRange != before) DrawRange();
    }

    /// <summary>暂停播放并定位。连续 Shift 点击从第一次操作前的播放位置伸缩选段。</summary>
    /// <param name="index">目标帧下标。</param>
    /// <param name="extendSelection">是否更新选段。</param>
    internal void SeekTimeline(int index, bool extendSelection)
    {
        if (_encoding || !MultiFrame) return;
        if (_playing) TogglePlay();
        index = Math.Clamp(index, 0, _seq.Frames.Count - 1);
        if (extendSelection)
        {
            int anchor = _timelineSelectionAnchor ??= _index;
            if (anchor != index)
            {
                _rd.A = Math.Min(anchor, index);
                _rd.B = Math.Max(anchor, index);
            }
        }
        else _timelineSelectionAnchor = null;
        Show(index);
    }

    /// <summary>当前导出或播放的闭区间，未选段时覆盖完整录制。</summary>
    internal (int a, int b) TrimRange { get { _rd.Count = _seq.Frames.Count; return _rd.Effective; } }
}
