using System.Windows.Media.Imaging;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;

namespace NekoCapture.Services;

// 本 partial 职责：选区窗复用与启动期首帧预热。
/// <summary>选区窗复用与首帧预热。</summary>
public sealed partial class CaptureController
{
    private bool _warmupDone;
    private RegionPickerWindow? _pickerShell;
    private PickerDevice? _pickerDevice;
    private string _pickerShellKey = "";
    private System.Windows.Threading.DispatcherTimer? _trimTimer;
    private long _nextTrim;

    /// <summary>把最近一次用户活动推迟到下一次空闲工作集整理之后，避免刚用过的窗口资源被立刻换出。</summary>
    internal void NoteActivity() => _nextTrim = Environment.TickCount64 + 15000;

    /// <summary>
    /// 界面完全空闲时裁剪本进程工作集。加速开启时保留轻量的预热工作集。
    /// </summary>
    private void TrimWorkingSetIfIdle()
    {
        if (_disposed || State != Phase.Idle) return;
        if (Environment.TickCount64 < _nextTrim) return;
        if (ResidentBridge.Busy || ResidentBridge.Saving) return;
        var app = System.Windows.Application.Current;
        if (app == null || app.Windows.Cast<System.Windows.Window>().Any(window => window.IsVisible)) return;
        _nextTrim = Environment.TickCount64 + 15000;
        long before = 0;
        try { using var process = System.Diagnostics.Process.GetCurrentProcess(); before = process.WorkingSet64; } catch { }
        // 小工作集不反复裁剪。大图处理后先裁剪，再让设备初始化触及下次取帧所需的页面。
        if (_settings.Current.HotkeyBoost && before is > 0 and <= (96L << 20)) return;
        Memory.TrimWorkingSet();
        if (_pickerDevice != null && _settings.Current is { HotkeyBoost: true, FreezeOnSelect: true })
        {
            var cursor = Win32Wrap.GetCursorPosition();
            _pickerDevice.Warm(Monitors.Nearest(cursor.X, cursor.Y));
        }
        try
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            process.Refresh();
            Trace.Log($"working set trim {before >> 20}->{process.WorkingSet64 >> 20}MB");
        }
        catch { }
    }

    /// <summary>空闲时准备隐藏选区窗口与可选的 HDR 设备，不读取屏幕。已有捕获时跳过。</summary>
    internal void WarmPicker()
    {
        if (_warmupDone || _disposed || State != Phase.Idle || _chainTask is { IsCompleted: false }) return;
        _warmupDone = true;
        var cursor = Win32Wrap.GetCursorPosition();
        var monitor = Monitors.Nearest(cursor.X, cursor.Y);
        if (_pickerShell != null) return;
        RegionPickerWindow? picker = null;
        try
        {
            long started = Environment.TickCount64;
            string key = PickerShellKey(monitor);
            picker = CreatePicker(monitor, null, null, initialRecordMode: false, showModeSwitch: true, warmup: true);
            picker.PrepareHidden();
            AdoptPickerShell(picker, key);
            if (_settings.Current is { HotkeyBoost: true, FreezeOnSelect: true })
                (_pickerDevice ??= new()).Warm(monitor);
            Trace.Log($"picker warmup hidden took={Environment.TickCount64 - started}ms");
        }
        catch (Exception ex)
        {
            picker?.Close();
            Trace.Log("picker warmup: " + ex);
        }
    }

    /// <summary>取本次要显示的选区窗，复用适配当前显示器、设置与背景帧的窗口。</summary>
    /// <param name="monitor">本次选区覆盖的显示器。</param>
    /// <param name="frozen">开框瞬间的整屏定格帧。</param>
    /// <param name="source">已转换的定格位图。</param>
    /// <param name="recordMode">初始是否为录制模式。</param>
    /// <param name="showModeSwitch">是否显示截图与录制模式按钮。</param>
    /// <returns>尚未显示的选区窗。</returns>
    RegionPickerWindow AcquirePicker(MonitorInfo monitor, CapturedFrame? frozen, BitmapSource? source,
        bool recordMode, bool showModeSwitch)
    {
        string key = PickerShellKey(monitor);
        if (_pickerShell != null && _pickerShellKey == key && _pickerShell.CanReuse(source))
        {
            _pickerShell.Reopen(_settings.Current.ShowLastRegion ? StoredRegion()?.Bounds : null,
                frozen, source, recordMode, showModeSwitch);
            return _pickerShell;
        }
        if (_pickerShell != null) { _pickerShell.Close(); _pickerShell = null; }
        var picker = CreatePicker(monitor, frozen, source, recordMode, showModeSwitch, warmup: false);
        AdoptPickerShell(picker, key);
        return picker;
    }

    /// <summary>把新窗口登记为可复用壳；窗口真被关闭时立即断开引用，避免下次对已销毁窗口 Show。</summary>
    /// <param name="picker">选区窗实例。</param>
    /// <param name="key">构造设置键。</param>
    void AdoptPickerShell(RegionPickerWindow picker, string key)
    {
        _pickerShell = picker; _pickerShellKey = key;
        picker.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_pickerShell, picker)) return;
            _pickerShell = null; _pickerShellKey = "";
        };
    }

    /// <summary>影响选区窗可视树与行为的构造设置；任一项变化都必须重建壳。</summary>
    /// <param name="monitor">选区窗覆盖的显示器。</param>
    /// <returns>可比较的稳定键。</returns>
    string PickerShellKey(MonitorInfo monitor)
    {
        var s = _settings.Current;
        var (sx, sy) = Monitors.DpiScaleOf(monitor);
        return string.Join('|', monitor.DeviceName, monitor.Bounds.X, monitor.Bounds.Y, monitor.Bounds.W, monitor.Bounds.H,
            (int)Math.Round(sx * 1000), (int)Math.Round(sy * 1000),
            s.SnapContentArea, s.TrimControlBorder, s.PickerMagnifier, s.WindowCaptureEnabled, s.FreezePregrabMaxWindows,
            s.WindowCaptureShadow, s.PickerRightClickCancel, s.SnapDwellMs, s.SnapLastRegion, s.DragPreviewBorder,
            s.FreezeOnSelect, s.ColorCopyFormat, Loc.IsEnglish, Theme.IsDark, Theme.Accent.R, Theme.Accent.G, Theme.Accent.B);
    }

    /// <summary>设置、语言或调色板变化后让预热壳失效并在空闲时重建，下一次打开仍走复用路径。</summary>
    void EnsurePickerShellCurrent()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            if (!dispatcher.HasShutdownStarted)
                dispatcher.BeginInvoke(new Action(EnsurePickerShellCurrent));
            return;
        }
        if (_settings.Current is not { HotkeyBoost: true, FreezeOnSelect: true })
        {
            _pickerDevice?.Dispose();
            _pickerDevice = null;
        }
        if (_disposed || _pickerShell == null || _pickerShell.IsVisible) return;
        var cursor = Win32Wrap.GetCursorPosition();
        var monitor = Monitors.Nearest(cursor.X, cursor.Y);
        if (_pickerShellKey == PickerShellKey(monitor))
        {
            if (_pickerDevice == null && _settings.Current is { HotkeyBoost: true, FreezeOnSelect: true })
                (_pickerDevice = new()).Warm(monitor);
            return;
        }
        _pickerShell.Close();
        _pickerShell = null;
        _warmupDone = false;
        if (dispatcher != null && !dispatcher.HasShutdownStarted)
            dispatcher.BeginInvoke(new Action(WarmPicker), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

}
