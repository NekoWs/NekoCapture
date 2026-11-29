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
    private string _pickerShellKey = "";
    private System.Windows.Threading.DispatcherTimer? _trimTimer;
    private long _nextTrim;

    /// <summary>把最近一次用户活动推迟到下一次空闲工作集整理之后，避免刚用过的窗口资源被立刻换出。</summary>
    internal void NoteActivity() => _nextTrim = Environment.TickCount64 + 15000;

    /// <summary>
    /// 界面完全空闲时清空本进程工作集：任务管理器的「内存」降到接近 0，
    /// 私有提交不变，页面留在 standby；下一次捕获/菜单从软缺页恢复。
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
        Memory.TrimWorkingSet();
        try
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            process.Refresh();
            Trace.Log($"working set trim {before >> 20}->{process.WorkingSet64 >> 20}MB");
        }
        catch { }
    }

    /// <summary>
    /// 启动空闲时为第一次选区预热窗口：WPF 首次显示 4K 全屏不透明窗要初始化合成设备、字体与大图纹理，
    /// 冷启动要多付一百多毫秒。预热壳隐藏保留，第一次真正打开只更新帧与交互状态。
    /// 已有捕获或启动命令时跳过。
    /// </summary>
    internal void WarmPicker()
    {
        if (_warmupDone || _disposed || State != Phase.Idle || _chainTask is { IsCompleted: false }) return;
        _warmupDone = true;
        var cursor = Win32Wrap.GetCursorPosition();
        var monitor = Monitors.Nearest(cursor.X, cursor.Y);
        _ = WarmPickerAsync(monitor);
    }

    /// <summary>取本次要显示的选区窗：同显示器、同构造设置时复用已渲染的壳，否则重建。</summary>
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
        if (_pickerShell != null && _pickerShellKey == key)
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
            s.SnapContentArea, s.PickerMagnifier, s.WindowCaptureEnabled, s.FreezePregrabMaxWindows,
            s.WindowCaptureShadow, s.PickerRightClickCancel, s.SnapDwellMs, s.SnapLastRegion,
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
        if (_disposed || _pickerShell == null || _pickerShell.IsVisible) return;
        var cursor = Win32Wrap.GetCursorPosition();
        var monitor = Monitors.Nearest(cursor.X, cursor.Y);
        if (_pickerShellKey == PickerShellKey(monitor)) return;
        _pickerShell.Close();
        _pickerShell = null;
        _warmupDone = false;
        if (dispatcher != null && !dispatcher.HasShutdownStarted)
            dispatcher.BeginInvoke(new Action(WarmPicker), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>按真实打开路径抓一帧定格帧并完整显示一次同款选区窗，随后隐藏保留其窗口表面。</summary>
    /// <param name="monitor">要预热的显示器。</param>
    async Task WarmPickerAsync(MonitorInfo monitor)
    {
        long started = Environment.TickCount64;
        Task<(CapturedFrame? Frame, BitmapSource? Image)>? grabTask = null;
        try
        {
            grabTask = _settings.Current.FreezeOnSelect
                ? Task.Factory.StartNew(() =>
                    {
                        var frame = LiveCapture.Grab(monitor.Bounds);
                        BitmapSource? image = null;
                        if (frame != null) try { image = BgraImage.ToSource(frame); } catch { }
                        return (frame, image);
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                : Task.FromResult<(CapturedFrame? Frame, BitmapSource? Image)>((null, null));
            var (frozen, source) = await grabTask;
            if (_disposed) return;
            if (State != Phase.Idle) { _warmupDone = false; return; }
            if (_pickerShell != null) return;
            string key = PickerShellKey(monitor);
            var picker = CreatePicker(monitor, frozen, source, initialRecordMode: false,
                showModeSwitch: true, warmup: true);
            AdoptPickerShell(picker, key);
            picker.Opacity = 0.001;
            var rendered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.ContentRendered += (_, _) => rendered.TrySetResult(true);
            var timeout = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timeout.Tick += (_, _) => { timeout.Stop(); rendered.TrySetResult(false); };
            timeout.Start();
            long tShow = Environment.TickCount64;
            picker.Show();
            Trace.Log($"picker warmup show={Environment.TickCount64 - tShow}ms");
            bool ok = await rendered.Task;
            timeout.Stop();
            if (ok) await Task.Delay(150);
            // 预热壳在显示期间被真实的截图请求接管：它已经进入正常会话，不能再隐藏或清帧。
            if (State != Phase.Idle || ReferenceEquals(_picker, picker)) return;
            picker.Hide();
            picker.ReleaseFrame();
            picker.Opacity = 1;
            bool hadFrame = frozen != null;
            frozen = null; source = null; grabTask = null;
            Trace.Log($"picker warmup frozen={hadFrame} rendered={ok} took={Environment.TickCount64 - started}ms");
        }
        catch (Exception ex)
        {
            Trace.Log("picker warmup: " + ex);
            if (_pickerShell != null) { _pickerShell.Close(); _pickerShell = null; }
        }
        finally
        {
            grabTask = null;
            Memory.Reclaim();
        }
    }
}
