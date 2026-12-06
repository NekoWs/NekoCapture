using System.Windows.Input;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>录制时间轴的播放定位与选段手势。</summary>
public sealed partial class EditorWindow
{
    int? _timelineSelectionAnchor;

    void Range_Down(object sender, MouseButtonEventArgs e)
    {
        if (_encoding) return;
        Focus();
        if (e.ClickCount == 2) ResetTrim();
        else
        {
            bool extendSelection = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            SeekTimeline(TimelineIndex(e), extendSelection);
            if (!extendSelection) _rangeCanvas.CaptureMouse();
        }
        e.Handled = true;
    }

    void Range_Move(object sender, MouseEventArgs e)
    {
        if (!_rangeCanvas.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        SeekTimeline(TimelineIndex(e), extendSelection: false);
        e.Handled = true;
    }

    void Range_Up(object sender, MouseButtonEventArgs e)
    {
        if (!_rangeCanvas.IsMouseCaptured) return;
        _rangeCanvas.ReleaseMouseCapture();
        e.Handled = true;
    }

    int TimelineIndex(MouseEventArgs e) =>
        RangeDragState.XToIdx(e.GetPosition(_rangeCanvas).X, _rangeCanvas.ActualWidth, _seq.Frames.Count);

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
