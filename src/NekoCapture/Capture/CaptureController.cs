using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;

namespace NekoCapture.Services;

/// <summary>捕获状态机。所有方法都在 UI 线程调用（AppHost 已 Dispatch）。</summary>
public sealed partial class CaptureController : IDisposable
{
    /// <summary>
    /// 捕获状态机阶段，<b>唯一</b>写入口是 <see cref="CaptureController"/> 自身，入口方法先读它再决定放行。
    /// <c>Idle</c>=任何捕获入口都可发起、单帧完成路径可开编辑器；<c>SelectingScope</c>=选区窗等待拖框或取消；
    /// <c>Starting</c> 与 <c>Stopping</c> 等待后台后端；<c>Capturing</c>=帧持续入仓；
    /// <c>PreparingEditor</c> 等待首帧；<c>CapturingStill</c> 等待独立截图；
    /// <c>Editing</c>=编辑器持有产物所有权（含 spool 文件）。
    /// </summary>
    public enum Phase { Idle, SelectingScope, Capturing, Editing, Starting, Stopping, PreparingEditor, CapturingStill }

    private readonly SettingsService _settings;
    private readonly LiveCapture _live = new();
    private RegionPickerWindow? _picker;
    private RegionOutlineWindow? _outline;
    private EditorWindow? _editor;
    /// <summary>本次捕获的范围与锁定状态：选区录制时由选区窗交来（可能锁定到某个窗口本体），
    /// 热键直接起录时按存好的范围或光标所在屏现造一个。起录时改写成本次实际捕获范围，供收尾开编辑器用。</summary>
    private Selection? _pendingSel;
    /// <summary>录制状态由选区旁的面板显示。</summary>
    private bool _panelRecording;
    /// <summary>选区完成后，可能重新读取屏幕的动作预留的遮罩退出时间，单位为毫秒。</summary>
    private const int PickerExitMs = 40;
    // 保留最近一次静态截图帧，供托盘「编辑上次截图」在托盘找回编辑器
    private readonly LastStill _lastStill = new();
    // 录制产物按需读取磁盘帧，进入编辑器由 edit.lastvideo 动作触发。
    private CapturedSequence? _lastSequence { get => _products.Video; set => _products.Video = value; }
    // 滚动截图——选区后自动检测滚动并拼接（目标窗保持焦点，用户只管滚）
    private Overlays.ScrollHintWindow? _scrollBar;
    private Overlays.ScrollStageWindow? _scrollStage;       // 取景层：范围外压暗 + 范围描边，鼠标穿透
    private Overlays.ScrollPreviewWindow? _scrollPreview;   // 选区右侧的已拼接长图实时预览
    private bool _scrollAuto;   // 「自动滚动」开关：控制条按钮翻转它，注轮节奏由 ScrollTick 驱动
    private ScrollImageBuffer? _scrollAcc;
    private int _scrollW, _scrollH, _scrollSegs, _scrollPreviewH;
    private RectI _scrollRegion;
    private string _scrollDevice = "";
    private System.Windows.Threading.DispatcherTimer? _scrollTimer;
    private byte[]? _scrollPrevB;   // 上一帧像素，用于停稳判定
    private long _scrollStableSince, _scrollPreviewAt, _autoObserveAt, _autoSettleDeadline;
    private bool _autoAppended;    // 本次注轮已追加内容，停稳后才能注入下一步
    /// <summary>点「完成」之后留在手里的半张长图：完成时落盘的那张 PNG，加上那块区域与所在显示器。
    /// 滚早了头、滚少了尾巴是这条路径最常见的失手，托盘「继续上次滚动」据此接着拼而不是重来。
    /// 像素不留在内存里——长图动辄上百 MB，而它本来就已经在磁盘上了。</summary>
    private (string Png, RectI Region, string Device)? _scrollResume { get => _products.Scroll; set => _products.Scroll = value; }
    // 自动滚动用 SendInput 注真实滚轮，节奏挂在同一个 ScrollTick 上：发一步 → 等这一步被拼上 → 再发下一步
    private bool _autoWaitSettle;   // 已注入一步、正等它停稳，期间采样拼接但不继续注轮
    private int _autoNoNew;         // 连续「停稳且画面没变」次数，数满判到底
    private int _autoNotch = ScrollAutoPolicy.NotchStart;   // 当前步长（滚轮格数）
    private bool _autoCursorSaved;  // 光标是否为注轮移进了选区，退出路径据此还原
    private Native.Win32.POINT _autoCursorHome;   // 注轮前的光标位置，物理像素

    // 延时截图——独立托盘动作，倒计时后截当前范围（不碰点按/录制状态机）
    private Overlays.CountdownWindow? _delayWindow;
    private System.Windows.Threading.DispatcherTimer? _delayTimer;
    private int _delayLeft;
    private bool _delayOutlineShown;   // 倒计时期间是否显示了范围高亮，收尾时只收自己显示的

    /// <summary>捕获控制器的当前阶段。</summary>
    public Phase State { get; private set; } = Phase.Idle;

    /// <summary>构造捕获控制器。必须在 UI 线程创建：内部全部使用 <c>DispatcherTimer</c>，且所有方法都按 UI 线程调用设计。</summary>
    /// <param name="settings">设置服务：控制器读它的快照、并往里写已存范围与首次教学标记，其生命周期由调用方持有。</param>
    public CaptureController(SettingsService settings)
    {
        _settings = settings;
    }

    /// <summary>
    /// 启动时调用一次：按设置决定开机是否常显范围轮廓，并订阅设置变更做边沿检测。
    /// </summary>
    public void Initialize()
    {
        PickerTiming.Initialize();
        InitializeCaptureHistory();
        _outlineOn = _settings.Current.AlwaysShowRegionOutline;
        if (_outlineOn) ShowOutlineIfStored();
        // 开关的可见副作用必须在拨动瞬间生效：开→立刻显示已存范围轮廓，关→立刻收起。
        // 只在捕获收尾时消费该设置会让"拨了没反应"，用户只能判定开关是坏的。
        _settings.Changed += () =>
        {
            EnsurePickerShellCurrent();
            foreach (var session in CaptureSessions()) session.RefreshRecordingBorder();
            bool on = _settings.Current.AlwaysShowRegionOutline;
            if (on == _outlineOn) return;
            _outlineOn = on;
            if (State is Phase.Capturing or Phase.Stopping) return;
            if (on) ShowOutlineIfStored(); else HideOutline();
        };
        Theme.Changed += EnsurePickerShellCurrent;
        ConfigureIdleTrim();
    }

    bool _outlineOn;   // 上次已应用的「常显轮廓」开关态（Changed 边沿检测用）

    #region 设置范围

    private IntPtr _prevFg; // 触发捕获/选区前的前台窗，关闭编辑器后归还焦点

    /// <summary>窗口截图优先使用预抓本体，缓存未命中时按需捕获；本体失败才回退区域。
    /// 普通区域优先裁定格帧，未定格或快照不可用时实时捕获。</summary>
    /// <param name="freeze">区域回退是否使用开框时的定格帧。</param>
    /// <param name="windowLocked">选区是否吸附到了一只窗口。</param>
    /// <param name="cachedWindow">取定格瞬间预抓到这只窗口的干净画面；没缓存到返回 null。</param>
    /// <param name="liveWindow">实时抓这只窗口的本体；抓不到返回 null。</param>
    /// <param name="frozen">开框瞬间的整屏定格帧；没到位为 null。</param>
    /// <param name="frozenOrigin">定格帧覆盖的显示器范围，用于把选区换算进帧坐标。</param>
    /// <param name="region">选区矩形（物理像素、虚拟桌面绝对坐标）。</param>
    /// <param name="liveRegion">实时抓一块矩形。</param>
    /// <returns>取到的一帧、它对应的矩形，以及这一帧是否按窗口截的。</returns>
    static (CapturedFrame? frame, RectI reg, bool windowCapture) ChooseStillFrame(
        bool freeze, bool windowLocked,
        Func<(CapturedFrame f, RectI r)?> cachedWindow,
        Func<(CapturedFrame f, RectI r)?> liveWindow,
        CapturedFrame? frozen, RectI frozenOrigin, RectI region,
        Func<RectI, CapturedFrame?> liveRegion)
    {
        if (windowLocked)
        {
            var hit = cachedWindow();
            if (hit != null) return (hit.Value.f, hit.Value.r, true);
            var live = liveWindow();
            if (live != null) return (live.Value.f, live.Value.r, true);
        }
        if (freeze && frozen != null)
        {
            // 跨屏窗口超出本屏的部分裁掉，矩形同步收缩到实际裁出的范围（轮廓不超框）
            int rx = region.X - frozenOrigin.X, ry = region.Y - frozenOrigin.Y;
            var cut = BgraImage.Crop(frozen, rx, ry, region.W, region.H);
            if (cut != null)
                return (cut, new RectI(frozenOrigin.X + Math.Clamp(rx, 0, frozen.W),
                    frozenOrigin.Y + Math.Clamp(ry, 0, frozen.H), cut.W, cut.H), false);
        }
        return (liveRegion(region), region, false);
    }

    /// <summary>打开选区，产物由选区开关决定。</summary>
    public void BeginScopeSelection() => BeginChain(new[] { GestureActions.Select }, Array.Empty<string>());

    /// <summary>按当前设置创建选区窗，供正式打开与隐藏预热使用。</summary>
    /// <param name="monitor">选区窗覆盖的显示器。</param>
    /// <param name="frozen">开框瞬间的整屏定格帧；null = 实时模式或抓取失败。</param>
    /// <param name="source">定格帧已转换的 WPF 位图；可在后台线程预先转换。</param>
    /// <param name="initialRecordMode">初始是否为录制模式。</param>
    /// <param name="showModeSwitch">是否显示截图与录制模式按钮。</param>
    /// <param name="warmup">true = 准备隐藏的窗口表面，等待正式选区请求。</param>
    /// <returns>尚未显示的选区窗。</returns>
    RegionPickerWindow CreatePicker(MonitorInfo monitor, CapturedFrame? frozen,
        System.Windows.Media.Imaging.BitmapSource? source, bool initialRecordMode,
        bool showModeSwitch, bool warmup)
    {
        var s = _settings.Current;
        var picker = new RegionPickerWindow(monitor,
            existing: s.ShowLastRegion ? StoredRegion()?.Bounds : null,
            snapContent: s.SnapContentArea, magnifier: s.PickerMagnifier,
            colorFormat: Core.ColorFormat.Parse(s.ColorCopyFormat),
            windowCapture: true, freeze: s.FreezeOnSelect,
            pregrabMax: s.WindowCaptureEnabled ? s.FreezePregrabMaxWindows : 0,
            windowShadow: s.WindowCaptureShadow, frozenScreen: frozen,
            rightClickCancel: s.PickerRightClickCancel, recordMode: initialRecordMode,
            showModeSwitch: true, snapDwellMs: s.SnapDwellMs, snapLastRegion: s.SnapLastRegion,
            warmup: warmup, frozenSource: source, trimControlBorder: s.TrimControlBorder,
            dragPreviewBorder: s.DragPreviewBorder);
        picker.ShowModeSwitch(showModeSwitch);
        return picker;
    }

    async Task OpenChainPickerAsync(RunContext context, bool initialRecordMode, bool showModeSwitch = true)
    {
        var timing = PickerTiming.Begin(context);
        try { await OpenPickerAsync(context, initialRecordMode, showModeSwitch, timing); }
        catch
        {
            timing?.Finish("failed");
            throw;
        }
    }

    async Task OpenPickerAsync(RunContext context, bool initialRecordMode, bool showModeSwitch, PickerTiming? timing)
    {
        var cursor = Win32Wrap.GetCursorPosition();
        var monitor = Monitors.Nearest(cursor.X, cursor.Y);
        timing?.Mark("monitor");
        State = Phase.SelectingScope;
        CaptureToast.DismissCurrent();
        HideOutline();
        _pickerWarmth?.NoteRequest();
        long tGrab = Environment.TickCount64;
        bool boost = HotkeyPriority.Active && _settings.Current.HotkeyBoost;
        var device = _settings.Current is { HotkeyBoost: true, FreezeOnSelect: true } ? _pickerDevice ??= new() : null;
        timing?.Mark(_settings.Current.FreezeOnSelect ? "freeze" : "live");
        // 取帧和位图转换都放到后台，避免整屏像素处理阻塞界面线程。
        var grab = _settings.Current.FreezeOnSelect
            ? Task.Factory.StartNew(() =>
                {
                    timing?.Mark("grabThread");
                    using var priority = new HotkeyPriority(boost);
                    var frame = DesktopSnapshot.Grab(monitor, device, timing);
                    timing?.Mark(frame == null ? "noFrame" : "grabbed");
                    System.Windows.Media.Imaging.BitmapSource? image = null;
                    if (frame != null) try { image = BgraImage.ToPickerSource(frame); } catch { }
                    timing?.Mark(image == null ? "noBitmap" : "bitmap");
                    return (frame, image);
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
            : Task.FromResult<(CapturedFrame? Frame, System.Windows.Media.Imaging.BitmapSource? Image)>((null, null));
        (RegionPickerWindow? Shell, RectI? Region) prepared = default;
        long layout = timing == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        if (!grab.IsCompleted && _pickerShell is { IsVisible: false } shell && _pickerShellKey == PickerShellKey(monitor))
        {
            prepared = (shell, _settings.Current.ShowLastRegion ? StoredRegion()?.Bounds : null);
            shell.PrepareReopen(prepared.Region, initialRecordMode, showModeSwitch);
            timing?.Layout(layout);
        }
        var (frozen, source) = await grab;
        timing?.Mark("uiResume");
        using var showPriority = new HotkeyPriority(boost && _settings.Current.HotkeyBoost);
        Trace.Log($"picker frozen dt={Environment.TickCount64 - tGrab}ms");
        if (_disposed || context.Cancelled)
        {
            timing?.Finish("cancelled");
            _selectionCompletion?.TrySetResult(false);
            if (!_disposed) State = Phase.Idle;
            return;
        }
        long tBuild = Environment.TickCount64;
        var previous = _pickerShell;
        _picker = AcquirePicker(monitor, frozen, source, initialRecordMode, showModeSwitch, prepared, timing);
        timing?.Mark(ReferenceEquals(_picker, previous) ? "reused" : "built");
        var selectionCompletion = _selectionCompletion;
        _picker.Result += async (region, hwnd) =>
        {
            try
            {
                var picker = _picker;
                _picker = null;
                State = Phase.Idle;
                if (_ownsProducts && !_disposed && _settings.Current is { HotkeyBoost: true, FreezeOnSelect: true })
                    device?.Warm(monitor);
                if (region != null)
                {
                    context.Selected = true;
                    context.Region = region;
                    context.DeviceName = monitor.DeviceName;
                    context.Window = hwnd;
                    context.RecordMode = picker?.RecordMode == true;
                    context.ClickedControl = !context.RecordMode && picker?.IsControlClick(region.Value) == true;
                    context.Frozen = picker?.FrozenFrame;
                    context.FrozenOrigin = picker?.FrozenOrigin ?? monitor.Bounds;
                    context.FrozenWindow = null;
                    if (picker != null && picker.TryGetCachedWindow(hwnd, out var frame, out var bounds))
                    {
                        context.FrozenWindow = frame;
                        context.FrozenWindowRegion = bounds;
                    }
                    await _settings.MutateAsync(s =>
                    {
                        s.RegionMonitorId = monitor.DeviceName;
                        s.RegionX = region.Value.X; s.RegionY = region.Value.Y;
                        s.RegionW = region.Value.W; s.RegionH = region.Value.H;
                    });
                }
                else context.Cancelled = true;
                selectionCompletion?.TrySetResult(region != null && !_disposed);
            }
            catch (Exception ex)
            {
                Trace.Log("selection result: " + ex);
                selectionCompletion?.TrySetResult(false);
            }
        };
        Trace.Log($"picker built dt={Environment.TickCount64 - tBuild}ms");
        long tShow = Environment.TickCount64;
        _picker.FirstRenderTiming = timing;
        timing?.BeginShow();
        _picker.Show();
        timing?.EndShow();
        Trace.Log($"picker shown dt={Environment.TickCount64 - tShow}ms");
        // 选区已显示时再唤醒剪贴板进程，利用拖选时间恢复后台服务。
        Encoding.ClipboardBroker.WarmUp();
    }
    #endregion

    #region 捕获

    /// <summary>产物就绪后按设置收起临时描边或恢复常显轮廓。</summary>
    void RetireCaptureOutline()
    {
        if (Core.CaptureGuards.OnCaptureFinished(_settings.Current.AlwaysShowRegionOutline, StoredRegion() != null)
            == Core.CaptureGuards.AfterCaptureOutline.KeepPersistent)
            ShowOutlineIfStored();
        else if (_outline != null && _outline.IsVisible)
        {
            if (_settings.Current.ShowRecordingBorder) _outline.FadeAway(0.25);
            else _outline.HideSilently();
        }
    }

    /// <summary>为编辑器保留独立帧租约，并在关闭时释放租约及归还焦点。</summary>
    async Task<bool> OpenEditorAsync(CapturedSequence seq)
    {
        if (_disposed || _updateReserved || State != Phase.Idle) return false;
        State = Phase.PreparingEditor;
        CapturedSequence? retained = null;
        (CapturedFrame Frame, System.Windows.Media.Imaging.BitmapSource Bitmap) first;
        try
        {
            retained = BakedFrameList.Retain(seq);
            seq = retained;
            first = await BackgroundWork.Run(() =>
            {
                var frame = seq.Frames[0];
                return (frame, BgraImage.ToSource(frame));
            });
            if (_disposed)
            {
                await BackgroundWork.Run(() => { (seq.Frames as IDisposable)?.Dispose(); return true; });
                return false;
            }
        }
        catch (Exception ex)
        {
            Trace.Log("editor prepare: " + ex);
            if (retained != null) ReleaseFrames(retained.Frames);
            if (!_disposed) State = Phase.Idle;
            return false;
        }
        State = Phase.Editing;
        Trace.Log($"open editor frames={seq.Frames.Count}");
        _editor = new EditorWindow(_settings, seq, first.Frame, first.Bitmap);
        _editor.ClosedByUser += () =>
        {
            _editor = null;
            State = Phase.Idle;
            // 释放编辑器持有的磁盘句柄或烘焙帧租约。
            ReleaseFrames(seq.Frames);
            // 焦点归还给捕获前正在使用的窗口（测试形态下不做：归还也是一次 SetForegroundWindow）
            try { if (!TestNoForeground && _prevFg != IntPtr.Zero && Native.Win32.IsWindow(_prevFg)) ForegroundNow(_prevFg); } catch { }
            _prevFg = IntPtr.Zero;
            // 窗口拆除后请求优化回收，不等待终结器或压缩整堆。
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(
                () => Memory.Reclaim(),
                System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        };
        // Show 默认 ShowActivated=true，激活本身就是一次抢前台，绕开 ForceForeground 里的开关；
        // 测试形态下必须一起关掉，否则「不抢前台」只对 Activate 那半边成立。
        _editor.ShowActivated = !TestNoForeground;
        _editor.Show();
        ForceForeground(_editor);
        return true;
    }

    /// <summary>把一次按键直投当前编辑器的分派表。编辑器窗未激活时 WPF 不会路由键盘，
    /// 测试通道经此进入与真实按键同一个入口。调用方是主实例的消息专用窗，
    /// 那条路只在 NC_TEST_NO_FG=1 的测试形态下受理命令。</summary>
    /// <param name="mods">修饰键状态。</param>
    /// <param name="key">WPF 键。</param>
    /// <returns>有编辑器在开并已分派返回真。</returns>
    public bool FeedEditorKey(System.Windows.Input.ModifierKeys mods, System.Windows.Input.Key key)
    {
        if (_editor == null) return false;
        _editor.FeedKeyForTest(mods, key);
        return true;
    }
    #endregion

    #region 轮廓

    void ShowOutlineIfStored()
    {
        var r = StoredRegion();
        if (r != null) ShowOutline(r.Bounds);
    }

    void ShowOutline(RectI region)
    {
        if (!_settings.Current.AlwaysShowRegionOutline) return;
        _outline ??= new RegionOutlineWindow();
        _outline.SetRegion(region);
        _outline.ShowNoActivate();
        Trace.Log($"outline: persistent show {region}");
    }

    void FlashOutline(RectI region)
    {
        _outline ??= new RegionOutlineWindow();
        _outline.SetRegion(region);
        _outline.ShowNoActivate();
        _outline.Flash();
        Trace.Log($"outline: flash {region}");
    }

    void HideOutline()
    {
        _outline?.HideSilently();
        Trace.Log("outline: hide");
    }

    /// <summary>
    /// 按实际捕获范围显示录制描边；描边位于区域外，自身界面排除沿用 WDA 策略。
    /// </summary>
    void ShowCaptureScope(RectI region)
    {
        _outline ??= new RegionOutlineWindow();
        _outline.SetRegion(region);
        _outline.ShowNoActivate();
        _outline.Flash();
        Trace.Log("recording scope outline shown req=" + region);
    }

    void CloseEditor()
    {
        if (_editor != null)
        {
            var ed = _editor;
            _editor = null;
            State = Phase.Idle;
            ed.CloseByController();
        }
    }

    private static async void ReleaseFrames(IReadOnlyList<CapturedFrame> frames)
    {
        try { await BackgroundWork.Run(() => { (frames as IDisposable)?.Dispose(); return true; }); }
        catch (Exception ex) { Trace.Log("frame release: " + ex); }
    }

    /// <summary>
    /// 释放控制器持有的产物与后端，并归还自动滚动期间借用的光标位置。
    /// 编辑器在关闭时释放自己的帧租约。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseEditor();
        _nextCapture?.Dispose(); _nextCapture = null;
        if (_chainContext != null) _chainContext.Cancelled = true;
        _selectionCompletion?.TrySetResult(false);
        _recordCompletion?.TrySetResult(false);
        _scrollCompletion?.TrySetResult(false);
        _delayCompletion?.TrySetResult(false);
        _editorEvent?.TrySetResult(BehaviorPorts.Cancel);
        ScrollCancel();
        DelayCancel();
        _trimTimer?.Stop(); _trimTimer = null;
        _pickerWarmth?.Dispose(); _pickerWarmth = null;
        _pickerDevice?.Dispose(); _pickerDevice = null;
        _outline?.HideSilently(); _outline?.Close(); _outline = null;
        if (_picker != null) { _picker.Close(); _picker = null; }
        if (_pickerShell != null) { _pickerShell.Close(); _pickerShell = null; }
        if (_recordCompletion != null) DismissRecordPanel();
        ReleaseRecording();
        RestoreAutoCursor();
        if (_ownsProducts)
        {
            _settings.Changed -= RefreshCaptureHistoryLimits;
            _products.HistoryWindow?.CloseImmediately();
            _lastStill.Clear();
            if (_lastSequence != null) ReleaseFrames(_lastSequence.Frames);
            _lastSequence = null;
        }
        _live.Dispose();
    }
}

static class Win32Wrap
{
    /// <summary>取当前鼠标位置。</summary>
    /// <returns>物理像素、虚拟桌面绝对坐标（与 <see cref="RectI"/> 同一坐标系，非 DIP）。</returns>
    public static (int X, int Y) GetCursorPosition()
    {
        Native.Win32.GetCursorPos(out var p);
        return (p.X, p.Y);
    }
    #endregion

}
