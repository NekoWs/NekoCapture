using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using NekoCapture.Capture;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

// 本 partial 职责：选区窗的会话启停与复用。隐藏保留已完成首帧的窗口表面，
// 下次打开只更新定格帧和交互状态，避免每个 4K 全屏窗重新付一次合成与布局成本。
/// <summary>选区窗的会话启停与复用。</summary>
public sealed partial class RegionPickerWindow
{
    private bool _sessionActive;
    private long _sessionVersion;

    /// <summary>在隐藏状态创建 HWND 和布局；实际选区请求才将窗口加入桌面。</summary>
    internal void PrepareHidden()
    {
        new WindowInteropHelper(this).EnsureHandle();
        if (Content is FrameworkElement surface)
        {
            var size = new Size(Width, Height);
            surface.Measure(size);
            surface.Arrange(new Rect(size));
        }
    }

    /// <summary>判断当前窗口表面是否适配下一次捕获。</summary>
    /// <param name="source">本次定格帧对应的位图。</param>
    /// <returns>已有背景位图或窗口支持透明回退时为真。</returns>
    internal bool CanReuse(BitmapSource? source) => !_opaqueFreeze || source != null;

    /// <summary>
    /// 结束本次选区并隐藏窗口，保留已渲染的窗口表面供下次复用。
    /// 与 <see cref="Window.Close"/> 的差别是 HWND 与 DWM 表面都不销毁，下次 Show 不再重走首帧初始化。
    /// </summary>
    internal void Dismiss()
    {
        if (!IsVisible) return;
        _finished = true;
        EndSession();
        if (IsMouseCaptured) ReleaseMouseCapture();
        Hide();
        long bigBytes = (_snapFrame?.PixelBytes ?? 0)
            + System.Threading.Interlocked.Read(ref _pregrabBytes);
        ReleaseFrame();
        ReclaimAfterClose(bigBytes);
    }

    /// <summary>在后台取帧期间重置隐藏窗口的视觉树，不启用输入或窗口预抓。</summary>
    /// <param name="existing">上次选区；null = 干净屏。</param>
    /// <param name="recordMode">初始是否为录制模式。</param>
    /// <param name="showModeSwitch">是否显示截图与录制模式按钮。</param>
    internal void PrepareReopen(RectI? existing, bool recordMode, bool showModeSwitch)
    {
        Result = null;
        Opacity = 1;
        _dragging = false;
        _grab = GrabKind.None;
        _sel = null;
        _hoverOutline = null;
        _clickedControlBounds = null;
        _selHwnd = IntPtr.Zero;
        _selHwndBounds = default;
        _drillLock = false;
        _curElem = null;
        _hoverWindows = null;
        _hoverWindowsUntil = 0;
        _probeWindow = IntPtr.Zero;
        _lastRgb = null;
        _loupeHexText = "";
        _pointerDip = new Point(double.NaN, double.NaN);
        CancelProbe();
        _existing = existing;

        if (_spotPath != null) _spotPath.Data = BuildMask(new Rect(0, 0, Width, Height), null);
        if (_holeFill != null) _holeFill.Data = null;
        _spotStroke.Visibility = Visibility.Collapsed;
        _badge.Visibility = Visibility.Collapsed;
        if (_loupe != null) _loupe.Visibility = Visibility.Collapsed;
        foreach (var handle in _handles) if (handle != null) handle.Visibility = Visibility.Collapsed;
        if (_okButton != null) _okButton.Visibility = Visibility.Collapsed;
        if (_cancelButton != null) _cancelButton.Visibility = Visibility.Collapsed;
        SetButtonHover(false, false);

        _prev.Width = 0; _prev.Height = 0; _prev.Visibility = Visibility.Collapsed;
        if (existing != null)
        {
            var r = ToDip(existing.Value);
            Canvas.SetLeft(_prev, r.X); Canvas.SetTop(_prev, r.Y);
            _prev.Width = r.Width; _prev.Height = r.Height;
            _prev.Visibility = Visibility.Visible;
        }

        _canvas.BeginAnimation(OpacityProperty, null);
        _hint.BeginAnimation(OpacityProperty, null);
        _prev.BeginAnimation(OpacityProperty, null);
        if (_prev.RenderTransform is System.Windows.Media.ScaleTransform scale)
        {
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1; scale.ScaleY = 1;
        }
        _canvas.Opacity = 1;
        _hint.Opacity = 1;
        _prev.Opacity = 1;
        RecordMode = recordMode;
        ShowModeSwitch(showModeSwitch);
        PaintModeSwitch();
        UpdateRecordingHint();
        Cursor = Cursors.Cross;
    }

    /// <summary>确认复用后挂接本次快照并启动交互。调用方随后显示窗口。</summary>
    /// <param name="frozen">定格帧，实时模式或取帧失败时为空。</param>
    /// <param name="source">可供界面线程直接使用的位图。</param>
    /// <param name="timing">本次复用的分段计时。</param>
    internal void Reopen(CapturedFrame? frozen, BitmapSource? source, PickerTiming? timing = null)
    {
        _warmup = false;
        _finished = false;
        SetFrame(frozen, source);
        if (_freezeBg != null)
        {
            _freezeBg.BeginAnimation(OpacityProperty, null);
            _freezeBg.Opacity = _opaqueFreeze || _snap != null ? 1 : 0;
        }
        timing?.Mark("attachBitmap");
        StartSession(timing);
        if (_freeze && _snap == null) StartFreezeSnapshot();
        if (_freeze && _windowCapture && _pregrabMax > 0) DeferWindowPregrab();
    }

    /// <summary>显示或隐藏截图/录制模式开关；仅选区入口隐藏它，但复用同一个已渲染的壳。</summary>
    /// <param name="show">true = 显示两段模式开关。</param>
    internal void ShowModeSwitch(bool show)
    {
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (_modeSwitch != null) _modeSwitch.Visibility = visibility;
        if (_modeCapture != null) _modeCapture.Visibility = visibility;
        if (_modeRecord != null) _modeRecord.Visibility = visibility;
    }

    /// <summary>替换窗口背景的定格帧；不启动动画，打开时直接呈现当前屏幕。</summary>
    /// <param name="frozen">定格帧的原始像素；null = 没有可用定格帧。</param>
    /// <param name="source">已转换的 WPF 位图；null 且 <paramref name="frozen"/> 非空时在本线程转换。</param>
    internal void SetFrame(CapturedFrame? frozen, System.Windows.Media.Imaging.BitmapSource? source)
    {
        _snapFrame = frozen;
        _snapBgra = frozen?.Bgra;
        _snapW = frozen?.W ?? 0;
        _snap = source;
        if (_snap == null && frozen != null)
            try { _snap = Services.BgraImage.ToSource(frozen); } catch { _snap = null; }
        if (_freezeBg != null) _freezeBg.Source = _snap;
    }

    /// <summary>释放隐藏窗口持有的大图与窗口预抓缓存，避免常驻壳把 4K 像素一直留在内存里。</summary>
    internal void ReleaseFrame()
    {
        SetFrame(null, null);
        // CroppedBitmap 持有整屏位图，隐藏放大镜本身不会断开引用。
        if (_loupeImg != null) _loupeImg.Source = null;
        lock (_winCache)
        {
            _frameGeneration++;
            _winCache.Clear();
            _pregrabBytes = 0;
            _pregrabStarted = false;
        }
    }

    /// <summary>本次选区开始接管全局键、顶层巡检与指针采样；重复调用安全。</summary>
    private void StartSession(PickerTiming? timing = null)
    {
        if (_sessionActive) return;
        _sessionActive = true;
        long session = ++_sessionVersion;
        _topTimer.Start();
        StartPointerUpdates();
        AttachNudgeKeys(session);
        timing?.Mark("pointer");
        Services.HotkeyManager.PickerActive = true;
        timing?.Mark("inputHook");
        Services.HotkeyManager.PickerKey = vk => OnPickerKey(vk, session);
    }

    private void PostPickerInput(long session, Action action,
        System.Windows.Threading.DispatcherPriority priority = System.Windows.Threading.DispatcherPriority.Normal)
    {
        Dispatcher.BeginInvoke(priority, new Action(() =>
        {
            if (_sessionActive && !_finished && session == _sessionVersion) action();
        }));
    }

    /// <summary>结束本次选区对全局键与采样的接管；隐藏窗口后不再拦截用户按键。</summary>
    private void EndSession()
    {
        FirstRenderTiming?.Finish("hidden");
        FirstRenderTiming = null;
        if (!_sessionActive) return;
        _sessionActive = false;
        _topTimer.Stop();
        StopPointerUpdates();
        Services.HotkeyManager.PickerActive = false;
        Services.HotkeyManager.PickerNudgeKey = null;
        Services.HotkeyManager.PickerKey = null;
    }
}
