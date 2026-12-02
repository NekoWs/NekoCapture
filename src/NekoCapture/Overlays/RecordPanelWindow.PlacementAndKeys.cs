using System.Windows;
using System.Windows.Input;
using NekoCapture.Core;
using GC = GestureCore;

namespace NekoCapture.Overlays;

/// <summary>录制面板的选区定位、尺寸测量与准备阶段按键。</summary>
public sealed partial class RecordPanelWindow
{
    readonly string _confirmChord, _cancelChord;
    readonly (uint Vk, GC.ModifierKeys Mods) _confirmKey, _cancelKey;
    bool _panelBelow;

    static string ValidPanelChord(string? chord, string fallback) => EditorChord.Parse(chord) != null ? chord! : fallback;

    bool HandleReadyKey(uint vk, GC.ModifierKeys modifiers)
    {
        if (!_armed || _finished) return false;
        if (_cancelKey == (vk, modifiers)) { Dispatcher.BeginInvoke(new Action(() => { if (_armed) StopRequested(); })); return true; }
        if (_confirmKey != (vk, modifiers)) return false;
        Dispatcher.BeginInvoke(new Action(StartRequested)); return true;
    }

    static (uint, GC.ModifierKeys) PanelChord(string text)
    {
        var chord = EditorChord.Parse(text)!.Value;
        var mods = GC.ModifierKeys.None;
        if (chord.Mods.HasFlag(ModifierKeys.Control)) mods |= GC.ModifierKeys.Control;
        if (chord.Mods.HasFlag(ModifierKeys.Alt)) mods |= GC.ModifierKeys.Alt;
        if (chord.Mods.HasFlag(ModifierKeys.Shift)) mods |= GC.ModifierKeys.Shift;
        if (chord.Mods.HasFlag(ModifierKeys.Windows)) mods |= GC.ModifierKeys.Win;
        return ((uint)KeyInterop.VirtualKeyFromKey(chord.Key), mods);
    }

    void ReleaseReadyKeys()
    {
        if (Services.HotkeyManager.ArmedRecordKey == HandleReadyKey) Services.HotkeyManager.ArmedRecordKey = null;
        RefreshReadyKeys();
    }

    void ResizePanel()
    {
        _stop.InvalidateMeasure();
        if (_stop.Parent is FrameworkElement row) row.InvalidateMeasure();
        if (_card.Child is FrameworkElement content) content.InvalidateMeasure();
        _card.InvalidateMeasure();
        _card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var bounds = SeparatePanel(PanelBounds(_regionDip, _workDip, _card.DesiredSize, _panelBelow));
        if (bounds.Top >= _regionDip.Bottom) _panelBelow = true;
        else if (bounds.Bottom <= _regionDip.Top) _panelBelow = false;
        if (IsLoaded)
        {
            // 同时提交位置和尺寸，保持靠选区的边界。
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            Native.Win32.SetWindowPos(hwnd, IntPtr.Zero,
                (int)Math.Round(bounds.Left * _monitorScaleX), (int)Math.Round(bounds.Top * _monitorScaleY),
                (int)Math.Ceiling(bounds.Width * _monitorScaleX), (int)Math.Ceiling(bounds.Height * _monitorScaleY),
                Native.Win32.SWP_NOZORDER | Native.Win32.SWP_NOACTIVATE);
        }
        Height = bounds.Height; Width = bounds.Width; Left = bounds.Left; Top = bounds.Top;
        if (IsLoaded) UpdateLayout();
    }

    static Rect PanelBounds(Rect region, Rect work, Size size, bool preferBelow)
    {
        const double gap = 10;
        double x = region.X + (region.Width - size.Width) / 2;
        double above = region.Top - size.Height - gap;
        double below = region.Bottom + gap;
        double y = above < work.Top + 8 || (preferBelow && below + size.Height <= work.Bottom - 8) ? below : above;
        return new Rect(Math.Clamp(x, work.Left + 8, Math.Max(work.Left + 8, work.Right - size.Width - 8)),
            Math.Clamp(y, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - size.Height - 8)), size.Width, size.Height);
    }
}
