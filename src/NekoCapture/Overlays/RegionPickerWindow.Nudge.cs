using System.Windows;
using NekoCapture.Core;
using NekoCapture.Native;

namespace NekoCapture.Overlays;

/// <summary>选区内按物理像素微调鼠标；键盘连发逐次投递，关闭后丢弃未执行位移。</summary>
public sealed partial class RegionPickerWindow
{
    private void AttachNudgeKeys(long session)
    {
        var bindings = new PickerNudgeBindings(Services.AppHost.Current?.Settings?.Current ?? new AppSettings());
        Services.HotkeyManager.PickerNudgeKey = (key, mods) =>
        {
            var (dx, dy) = bindings.Resolve(key, mods);
            if (dx == 0 && dy == 0) return false;
            PostPickerInput(session, () => NudgeCursor(dx, dy), System.Windows.Threading.DispatcherPriority.Input);
            return true;
        };
    }

    private void NudgeCursor(int dx, int dy)
    {
        if (_finished || !IsVisible || !Win32.GetCursorPos(out var cursor)) return;
        var (x, y) = PickerNudgeBindings.Offset(cursor.X, cursor.Y, dx, dy, _monitorPhys);
        if (x == cursor.X && y == cursor.Y) return;
        if (!Win32.SetCursorPos(x, y)) return;
        var point = PointFromScreen(new Point(x, y));
        _pointerPending = point;
        if (_snapContent && !_dragging && _grab == GrabKind.None && _sel == null && !_drillLock) ScheduleProbe(point);
    }
}
