using System.Windows;
using System.Windows.Input;
using NekoCapture.Capture;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>选区的鼠标拖框、吸附与调整输入。</summary>
public sealed partial class RegionPickerWindow
{
    private readonly bool _dragPreviewBorder;
    private RectI? _clickedControlBounds;
    private RectI? _hoverOutline;

    /// <summary>本次未调整的选区是否由点按控件产生。</summary>
    /// <param name="region">确认的选区，单位为物理像素。</param>
    /// <returns>点按控件且仍使用其吸附边界时为真。</returns>
    internal bool IsControlClick(RectI region) => _clickedControlBounds is { } clicked && clicked.Equals(region);

    private void OnDown(object sender, MouseButtonEventArgs e)
        => BeginPointer(e.GetPosition(this));

    /// <summary>开始选区、按下边框或执行选区上的按钮。</summary>
    /// <param name="dip">相对本窗的指针位置，单位为 DIP。</param>
    internal void BeginPointer(Point dip)
    {
        if (_finished) return;
        CancelProbe();
        if (HitModeSwitch(dip)) return;
        var point = WindowPosToPhys(dip);
        if (_sel is { } selection)
        {
            if (OverButton(dip, _okButton)) { ConfirmSelection(); return; }
            if (OverButton(dip, _cancelButton)) { Finish(null); return; }
            var kindDown = ProbeAt(dip);
            if (kindDown != GrabKind.None)
            {
                BeginGrab(selection, kindDown, point);
                return;
            }
            HideSelection();
        }
        _clickedControlBounds = null;
        _selHwnd = IntPtr.Zero;
        _drillLock = false;
        if (PreviewBorderAt(point) is { } border)
        {
            BeginGrab(border.Region, border.Kind, point);
            return;
        }
        _hoverOutline = null;
        _dragRawStart = point;
        _dragStart = SnapPreviousPoint(point);
        _dragging = true;
        Cursor = Cursors.Cross;
        if (IsVisible && !CaptureMouse()) _dragging = false;
    }

    private void BeginGrab(RectI region, GrabKind kind, (int X, int Y) point)
    {
        _selAtGrab = region;
        _grab = kind;
        (_grabX, _grabY) = point;
        SetGrabCursor(kind);
        if (IsVisible && !CaptureMouse()) _grab = GrabKind.None;
    }

    private (RectI Region, GrabKind Kind)? PreviewBorderAt((int X, int Y) point)
    {
        if (!_dragPreviewBorder) return null;
        RectI? previous = _snapLastRegion ? _existing : null;
        return HitPreview(_hoverOutline) ?? HitPreview(previous);

        (RectI, GrabKind)? HitPreview(RectI? region)
        {
            if (region is not { W: >= AdjustGeometry.MinSide, H: >= AdjustGeometry.MinSide } outline) return null;
            var kind = AdjustGeometry.Hit(outline, point.X, point.Y, PreviewBorderTolerance);
            return kind is GrabKind.None or GrabKind.Move ? null : (outline, kind);
        }
    }

    private void ShowHoverOutline(Point dip, (int X, int Y) point, RectI? region)
    {
        _hoverOutline = region;
        ShowSpot(region);
        SetGrabCursor(PreviewBorderAt(point)?.Kind ?? GrabKind.None);
        UpdateLoupe(dip, point, region ?? _existing);
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        _pointerPending = e.GetPosition(this);
        if (_snapContent && !_dragging && _grab == GrabKind.None && _sel == null && !_drillLock)
            ScheduleProbe(_pointerPending.Value);
    }

    private void UpdatePointer(Point dipMove)
    {
        if (_clickPending) return;
        // 模式开关常显在屏幕上方：指针停在它上面给手型，但拖框与抓边角期间不打断
        if (_grab == GrabKind.None && !_dragging
            && (OverButton(dipMove, _modeCapture) || OverButton(dipMove, _modeRecord)))
        { SetButtonHover(false, false); Cursor = Cursors.Hand; return; }
        var p = WindowPosToPhys(dipMove);
        if (_grab != GrabKind.None) { DragAdjust(p); return; }
        if (_sel != null) { ProbeAt(dipMove); return; }
        if (_dragging)
        {
            var rect = DragRectAt(p, out var end);
            ShowSpot(rect);
            UpdateLoupe(dipMove, end, rect);
        }
        else
        {
            if (PreviewBorderAt(p) is { } border)
            {
                CancelProbe();
                if (!_hoverOutline.Equals(border.Region)) ShowSpot(border.Region);
                _hoverOutline = border.Region;
                SetGrabCursor(border.Kind);
                UpdateLoupe(dipMove, p, border.Region);
                return;
            }
            if (PreferredPreviousRegionAt(p) is { } previous)
            {
                CancelProbe(); _curElem = null; ShowHoverOutline(dipMove, p, previous); return;
            }
            // Tab 上钻锁定：光标未明显移动就保持锁定的父容器，否则鼠标一抖就被 hover 吸附回子控件。
            if (_drillLock)
            {
                if ((dipMove - _drillAnchor).Length <= 6)
                {
                    if (_curElem != null) ShowHoverOutline(dipMove, p, _curElem.Rect);
                    return;
                }
                _drillLock = false;   // 明显移动→解锁，恢复常规吸附
            }
            if (_snapContent)
            {
                ScheduleProbe(dipMove);
                var eh = _curElem;
                if (eh != null && eh.Rect.Contains(p.X, p.Y))
                {
                    ShowHoverOutline(dipMove, p, eh.Rect);
                    return;
                }
            }
            _curElem = null;
            var hit = SnapWindowAt(p);
            ShowHoverOutline(dipMove, p, PreviousRegionAt(p) ?? hit);
        }
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
        => EndPointer(e.GetPosition(this));

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_dragging && _grab == GrabKind.None) return;
        _dragging = false;
        _grab = GrabKind.None;
        if (_finished) return;
        CancelProbe();
        UpdatePointer(e.GetPosition(this));
    }

    /// <summary>提交抬手位置，完成选区拖拽或点按。</summary>
    /// <param name="dip">相对本窗的指针位置，单位为 DIP。</param>
    internal void EndPointer(Point dip)
    {
        if (_finished || (!_dragging && _grab == GrabKind.None)) return;
        var p = WindowPosToPhys(dip);
        if (_grab != GrabKind.None)
        {
            DragAdjust(p);
            _grab = GrabKind.None;
            _pointerPending = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (_sel != null) ProbeAt(dip);
            else if (Math.Abs(p.X - _grabX) < PreviewBorderTolerance && Math.Abs(p.Y - _grabY) < PreviewBorderTolerance)
                ClickAt(p);
            else
            {
                _hoverOutline = null;
                UpdatePointer(dip);
            }
            return;
        }
        _dragging = false;
        _pointerPending = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (Math.Abs(p.X - _dragRawStart.X) < AdjustGeometry.MinSide
            || Math.Abs(p.Y - _dragRawStart.Y) < AdjustGeometry.MinSide)
        {
            ClickAt(p);
            return;
        }
        var rect = DragRectAt(p, out _);
        if (rect.W == 0 || rect.H == 0)
        {
            UpdatePointer(dip);
            return;
        }
        CancelProbe();
        _selHwnd = IntPtr.Zero;
        if (!Editable) { Finish(rect); return; }
        ShowSelection(rect);
    }

    private void ClickAt((int X, int Y) p)
    {
        if (_snapContent && PreferredPreviousRegionAt(p) == null) SelectClickedElement(p);
        else CompleteClick(p, null);
    }

    private void CompleteClick((int X, int Y) p, ElementHit? element)
    {
        var previous = PreviousRegionAt(p);
        var window = _windowCapture && (previous == null || element != null) ? WindowHitForCapture(p) : null;
        bool wholeWindow = element != null && window is { } target && IsWholeWindowElement(element.Rect, target.Hwnd, target.Bounds);
        Trace.Log($"picker click candidate={window?.Hwnd ?? IntPtr.Zero} element={element?.Rect} wholeWindow={wholeWindow}");
        if (!wholeWindow && element is { Rect.W: >= 8, Rect.H: >= 8 } && element.Rect.Contains(p.X, p.Y))
        {
            _selHwnd = IntPtr.Zero;
            _clickedControlBounds = element.Rect;
            if (!Editable) { Finish(element.Rect); return; }
            ShowSelection(element.Rect);
            return;
        }
        if (previous is { } stored)
        {
            _selHwnd = IntPtr.Zero;
            if (!Editable) Finish(stored); else ShowSelection(stored);
            return;
        }
        if (window is { } selected)
        {
            if (!Editable) { Finish(selected.Bounds, selected.Hwnd); return; }
            ShowSelection(selected.Bounds);
            _selHwnd = selected.Hwnd;
            _selHwndBounds = selected.Bounds;
            return;
        }
        var hit = SnapWindowAt(p, fresh: true);
        _selHwnd = IntPtr.Zero;
        var baseRect = hit ?? _existing ?? _monitorPhys;
        if (!Editable) { Finish(baseRect); return; }
        ShowSelection(baseRect);
    }

    private static bool IsWholeWindowElement(RectI element, IntPtr hwnd, RectI frame)
    {
        uint dpi = Native.Win32.GetDpiForWindow(hwnd);
        if (SnapPick.MatchesWindowBounds(element, frame, dpi)) return true;
        return Native.Win32.GetWindowRect(hwnd, out var bounds)
            && SnapPick.MatchesWindowBounds(element,
                new RectI(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top), dpi);
    }

}
