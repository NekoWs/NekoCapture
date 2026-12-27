using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;
using GestureCore;

namespace NekoCapture.Services;

// 本 partial 职责：动作链的异步步骤、运行上下文与产物分派。
/// <summary>异步动作链的执行宿主。</summary>
public sealed partial class CaptureController
{
    RunContext? _chainContext;
    bool _disposed;
    Task<bool>? _chainTask;
    IReadOnlyList<string> _activeChain = Array.Empty<string>();
    TaskCompletionSource<bool>? _selectionCompletion, _recordCompletion, _scrollCompletion, _delayCompletion;

    /// <summary>在 UI 线程按序运行一条动作链。录制中再次触发停止动作会结束当前录制。</summary>
    /// <param name="chain">完整动作序列。</param>
    /// <param name="onFail">失败动作序列。</param>
    /// <param name="fallback">步骤失败策略。</param>
    public void BeginChain(IReadOnlyList<string> chain, IReadOnlyList<string> onFail,
        FallbackPolicy fallback = FallbackPolicy.Stop)
    {
        if (_disposed || _updateReserved) return;
        NoteActivity();
        ChainCaptureTarget(chain).BeginChainCore(chain, onFail, fallback);
    }

    private void BeginChainCore(IReadOnlyList<string> chain, IReadOnlyList<string> onFail, FallbackPolicy fallback)
    {
        if (_chainTask is { IsCompleted: false })
        {
            if (State is Phase.Starting or Phase.Capturing && _recordStopTask == null && SelectionCapture.StopsRecording(chain, _activeChain))
            {
                var active = _chainTask;
                bool sameChain = chain.SequenceEqual(_activeChain);
                var stopping = StopRecordingAsync();
                if (!sameChain && chain.Contains(GestureActions.RecordStop) && !chain.Contains(GestureActions.RecordToggle)
                    && _chainContext is { } context)
                    _chainTask = ResumeStopChain(active, stopping, chain, onFail, fallback, context);
            }
            else if (State == Phase.Idle && _recordCompletion != null
                && SelectionCapture.StopsRecording(chain, _activeChain))
            {
                if (_chainContext != null) _chainContext.Cancelled = true;
                DismissRecordPanel();
            }
            else if (State == Phase.SelectingScope) _picker?.Show();
            return;
        }
        _chainTask = RunChainAsync(chain, onFail, fallback);
    }

    async Task<bool> ResumeStopChain(Task<bool> active, Task<bool> stopping, IReadOnlyList<string> chain,
        IReadOnlyList<string> onFail, FallbackPolicy fallback, RunContext context)
    {
        using var videoLease = context.HoldVideo();
        bool stopped = await stopping;
        await active;
        return !_disposed && await RunChainAsync(chain.Where(n => GestureActions.Canonical(n) != GestureActions.Select
            && (!stopped || n != GestureActions.RecordStop)).ToArray(), onFail, fallback, context);
    }

    async Task<bool> RunChainAsync(IReadOnlyList<string> chain, IReadOnlyList<string> onFail, FallbackPolicy fallback,
        RunContext? initialContext = null)
    {
        var context = initialContext ?? new RunContext();
        using var videoLease = context.HoldVideo();
        _chainContext = context;
        _activeChain = chain.ToArray();
        var switchTargets = new[] { -1, -1 };
        try
        {
            bool ok = await ActionChain.RunIndexedAsync(chain, onFail, fallback, async (index, name) =>
            {
                int origin = index < 0 ? 1 : 0;
                int position = index < 0 ? ~index : index;
                var sequence = origin == 0 ? chain : onFail;
                bool result;
                if (name == GestureActions.Select)
                {
                    int target = SelectionCapture.TargetIndex(sequence, position);
                    switchTargets[origin] = target;
                    bool initialRecord = target >= 0 && SelectionCapture.IsRecording(sequence[target]);
                    bool cropNext = target < 0 || (target == position + 1
                        && SelectionCapture.Resolve(sequence[target], false) == GestureActions.GrabStill);
                    result = await RunChainStepAsync(name, context, initialRecord, frozenStillNext: cropNext);
                    if (result && target < 0)
                    {
                        context.FromSwitch = true;
                        result = await RunChainStepAsync(context.RecordMode ? GestureActions.RecordStart : GestureActions.GrabStill,
                            context, false);
                    }
                }
                else
                {
                    if (position == switchTargets[origin])
                    {
                        switchTargets[origin] = -1;
                        context.FromSwitch = true;
                        name = SelectionCapture.Resolve(name, context.RecordMode);
                    }
                    result = await RunChainStepAsync(name, context, false);
                }
                Trace.Log($"chain step {name} ok={result}");
                return result;
            }, () => context.Cancelled);
            if (context.Still != null && !context.Cancelled)
            {
                if (!chain.Any(ConsumesStill)) ShowContextToast(context);
            }
            return ok;
        }
        finally
        {
            _selectionCompletion = _recordCompletion = _scrollCompletion = _delayCompletion = null;
            _chainContext = null;
            _activeChain = Array.Empty<string>();
        }
    }

    static bool ConsumesStill(string name) => name is GestureActions.CopyLast or GestureActions.EditLastStill
        or GestureActions.EditResult or GestureActions.PinSelection or GestureActions.OcrSelection or GestureActions.OcrCopyAll
        or GestureActions.NotifyToast or GestureActions.SavePng;

    static TaskCompletionSource<bool> Completion() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>仅在下个动作可直接裁切本次定格帧时省去等遮罩退出的时间。</summary>
    /// <param name="context">持有选区与本次定格帧的运行上下文。</param>
    /// <param name="frozenStillNext">截图出口的下一步是否为区域截图。</param>
    /// <returns>选区完全位于已捕获的帧内且无需另取窗口或屏幕像素时为真。</returns>
    internal static bool CanCropImmediately(RunContext context, bool frozenStillNext)
    {
        if (!frozenStillNext || context.RecordMode || context.Window != IntPtr.Zero
            || context.Frozen is not { } frame || context.Region is not { W: > 0, H: > 0 } region) return false;
        long x = (long)region.X - context.FrozenOrigin.X, y = (long)region.Y - context.FrozenOrigin.Y;
        return x >= 0 && y >= 0 && x + region.W <= frame.W && y + region.H <= frame.H;
    }

    static Task WaitPickerExitAsync()
    {
        var completion = Completion();
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Normal)
            { Interval = TimeSpan.FromMilliseconds(PickerExitMs) };
        timer.Tick += (_, _) => { timer.Stop(); completion.TrySetResult(true); };
        timer.Start();
        return completion.Task;
    }

    async Task<bool> RunChainStepAsync(string name, RunContext context, bool initialRecordMode, bool showModeSwitch = true,
        Func<Task>? recordingStarted = null, bool frozenStillNext = false)
    {
        if (_disposed || (context.Cancelled && GestureActions.InfoOf(name).Class != VerbClass.Terminal)) return false;
        var values = (context.Region != null ? RunValue.Region : RunValue.None)
            | (context.Window != IntPtr.Zero ? RunValue.Window : RunValue.None)
            | (context.Still != null ? RunValue.Still : RunValue.None)
            | (context.Video != null ? RunValue.Video : RunValue.None)
            | (State is Phase.Starting or Phase.Capturing ? RunValue.Recording : RunValue.None);
        if (context.LatestProduct == RunValue.None)
        {
            if (HasLastStill) values |= RunValue.Still;
            if (HasLastVideo) values |= RunValue.Video;
        }
        if ((GestureActions.InfoOf(name).Needs & ~values) != RunValue.None) return false;
        switch (name)
        {
            case GestureActions.StoredScope:
                var stored = StoredRegion() ?? FullMonitorAtCursor();
                context.Region = stored.Bounds; context.DeviceName = stored.DeviceName;
                context.Window = IntPtr.Zero; context.Frozen = null; context.FrozenWindow = null;
                context.Selected = false;
                context.ClickedControl = false;
                return true;
            case GestureActions.Select:
                if (State == Phase.Capturing)
                {
                    if (_pendingSel == null) return false;
                    context.RecordMode = initialRecordMode;
                    context.Region = _pendingSel.Value.Bounds;
                    context.DeviceName = _pendingSel.Value.DeviceName;
                    context.ClickedControl = false;
                    return true;
                }
                if (State != Phase.Idle || _scrollStarting || _delayFiring || _scrollTimer != null || _delayTimer != null) return false;
                _selectionCompletion = Completion();
                await OpenChainPickerAsync(context, initialRecordMode, showModeSwitch);
                bool selected = await _selectionCompletion.Task;
                if (selected && !CanCropImmediately(context, frozenStillNext)) await WaitPickerExitAsync();
                return selected;

            case GestureActions.GrabStill:
            case GestureActions.GrabWindow:
            case GestureActions.CaptureFrame:
                return await GrabChainStillAsync(context, name);

            case GestureActions.RecordToggle when State is Phase.Starting or Phase.Capturing:
            case GestureActions.RecordStop:
                bool stopped = await StopRecordingAsync();
                return stopped;

            case GestureActions.RecordStart:
            case GestureActions.RecordToggle:
                if (State != Phase.Idle) return false;
                if (name == GestureActions.RecordToggle && context.Region == null)
                {
                    var region = StoredRegion() ?? FullMonitorAtCursor();
                    context.Region = region.Bounds; context.DeviceName = region.DeviceName;
                }
                if (context.Region == null) return false;
                _pendingSel = new Selection(context.DeviceName, context.Region.Value, context.Window)
                    .WithWindowHonor(_settings.Current.RecordWindowClean);
                context.ClickedControl = false;
                context.Frozen = null; context.FrozenWindow = null;
                _recordingOrder = ++_nextRecordingOrder;
                var recordingCompletion = _recordCompletion = Completion();
                var startedSignal = Completion();
                if (context.Selected && _settings.Current.RecordNeedsStartClick)
                {
                    if (_settings.Current.ShowRecordingBorder) ShowCaptureScope(context.Region.Value);
                    _recordPanel = RecordPanelWindow.ShowArmed(context.Region.Value, context.DeviceName,
                        async () =>
                        {
                            _panelRecording = true;
                            if (!await StartRecordingAsync())
                            {
                                _panelRecording = false;
                                DismissRecordPanel();
                                recordingCompletion.TrySetResult(false);
                            }
                            else { context.Recording = true; startedSignal.TrySetResult(true); }
                        }, async () =>
                        {
                            if (!await StopRecordingAsync())
                            {
                                context.Cancelled = true;
                                RetireCaptureOutline();
                                recordingCompletion.TrySetResult(false);
                            }
                        });
                }
                else
                {
                    if (context.Selected)
                    {
                        _panelRecording = true;
                        _recordPanel = RecordPanelWindow.ShowStarting(context.Region.Value, context.DeviceName, async () => await StopRecordingAsync());
                    }
                    if (!await StartRecordingAsync()) { DismissRecordPanel(); _panelRecording = false; return false; }
                    startedSignal.TrySetResult(true);
                }
                if (_recordPanel is { } panel)
                    panel.Closed += (_, _) => { if (State == Phase.Idle) recordingCompletion.TrySetResult(false); };
                context.Recording = State == Phase.Capturing;
                await Task.WhenAny(startedSignal.Task, recordingCompletion.Task);
                if (startedSignal.Task.IsCompletedSuccessfully && recordingStarted != null)
                {
                    try { await recordingStarted(); }
                    catch
                    {
                        if (State is Phase.Starting or Phase.Capturing) await StopRecordingAsync();
                        await recordingCompletion.Task;
                        throw;
                    }
                }
                bool recorded = await recordingCompletion.Task;
                context.Recording = false;
                return recorded;

            case GestureActions.ScrollCapture:
                if (context.Region == null || State != Phase.Idle || _scrollStarting || _scrollTimer != null) return false;
                _scrollCompletion = Completion();
                var scrollCompletion = _scrollCompletion;
                await StartScrollLoopAsync(context.Region.Value, context.DeviceName);
                return await scrollCompletion.Task;

            case GestureActions.DelayedCapture:
                if (State != Phase.Idle || _delayFiring || _delayTimer != null) return false;
                var delayCompletion = _delayCompletion = Completion();
                BeginDelayedCapture();
                return await delayCompletion.Task;

            case GestureActions.OcrSelection:
            case GestureActions.OcrCopyAll:
                return await RecognizeStoredStillAsync(context, name == GestureActions.OcrCopyAll);
            case GestureActions.CopyLast:
                if (context.Text != null)
                    return ClipboardWriteResult(context, await Encoding.ClipboardService.SetTextAsync(context.Text));
                if (context.Still != null)
                {
                    return ClipboardWriteResult(context,
                        await Encoding.ClipboardService.SetFrameAsync(context.Still, includePng: context.WindowCapture));
                }
                if (context.LatestProduct != RunValue.None || !HasLastStill) return false;
                return await CopyLastStillAsync(context);
            case GestureActions.EditResult:
                if (State != Phase.Idle) return false;
                if (context.LatestProduct == RunValue.Video) return context.Video != null && await OpenEditorAsync(context.Video);
                if (context.LatestProduct != RunValue.Still || context.Still == null) return false;
                return await OpenEditorForFrameAsync(context.Still, context.StillRegion, context.StillDevice);
            case GestureActions.EditLastStill:
                if (context.LatestProduct != RunValue.None && context.Still == null) return false;
                if (State != Phase.Idle || !HasLastStill) return false;
                if (context.Still != null) return await OpenEditorForFrameAsync(context.Still, context.StillRegion, context.StillDevice);
                else return await EditLastStillAsync();
            case GestureActions.EditLastVideo:
                if (context.Video is { } video) return await OpenEditorAsync(video);
                if (context.LatestProduct != RunValue.None) return false;
                return await EditLastVideoAsync();
            case GestureActions.ReadClipboardImage:
                return await ReadClipboardResultAsync(context);
            case GestureActions.PinSelection:
                if (State != Phase.Idle) return false;
                if (context.Still == null && !await GrabChainStillAsync(context, GestureActions.GrabStill, useStoredFallback: true)) return false;
                return await PinFrameAtAsync(context.Still!, context.StillRegion);
            case GestureActions.NotifyToast:
                if (context.Still != null) ShowContextToast(context);
                else if (context.LatestProduct == RunValue.None && HasLastStill) return await ShowLastStillToastAsync();
                else return false;
                return true;
            case GestureActions.SavePng:
                return context.Still != null && await SaveService.SavePngAsync(context.Still);
            case GestureActions.SettingsOpen:
                SettingsWindow.ShowOrFocus(); return true;
            case GestureActions.HelpOpen:
                HelpWindow.ShowOrFocus(); return true;
            case GestureActions.OpenHistory:
                return await ShowCaptureHistoryAsync();
            default:
                return false;
        }
    }

    async Task<bool> GrabChainStillAsync(RunContext context, string name, bool useStoredFallback = false)
    {
        if (State != Phase.Idle) return false;
        var region = name == GestureActions.CaptureFrame ? FullMonitorAtCursor()
            : context.Region is { } bounds ? new ScreenRegion(context.DeviceName, bounds)
            : useStoredFallback ? StoredRegion() ?? FullMonitorAtCursor() : FullMonitorAtCursor();
        bool window = name != GestureActions.CaptureFrame && (name == GestureActions.GrabWindow
            || (_settings.Current.WindowCaptureEnabled && context.Window != IntPtr.Zero));
        if (name == GestureActions.GrabWindow && context.Window == IntPtr.Zero) return false;
        var frozen = name == GestureActions.CaptureFrame ? null : context.Frozen;
        var frozenOrigin = context.FrozenOrigin;
        var cached = context.FrozenWindow;
        var cachedRegion = context.FrozenWindowRegion;
        var target = context.Window;
        bool shadow = _settings.Current.WindowCaptureShadow;
        bool trimControl = name == GestureActions.GrabStill && context.ClickedControl
            && _settings.Current is { SnapContentArea: true, TrimControlBorder: true };
        var (frame, captured, windowCapture, preserveAlpha) = await BackgroundWork.Run(() =>
        {
            var (still, bounds, wholeWindow) = ChooseStillFrame(frozen != null, window,
                () => cached != null ? (cached, cachedRegion) : null,
                () =>
                {
                    try
                    {
                        var (f, r) = WindowCapture.Grab(target, shadow, captureHdr: true);
                        return (f, r);
                    }
                    catch (Exception ex) { Trace.Log($"window capture failed hwnd={target}: {ex}"); return null; }
                }, frozen, frozenOrigin, region.Bounds, r => DesktopSnapshot.GrabRegion(r, region.DeviceName));
            if (trimControl && !wholeWindow && still != null && bounds.Equals(region.Bounds)
                && ControlBorderCrop.TryCrop(still, frozen, bounds.X - frozenOrigin.X, bounds.Y - frozenOrigin.Y) is { } crop)
            {
                var trimmed = new RectI(bounds.X + crop.Bounds.X, bounds.Y + crop.Bounds.Y, crop.Bounds.W, crop.Bounds.H);
                return (crop.Frame, trimmed, false, crop.Transparent);
            }
            return (still, bounds, wholeWindow, wholeWindow);
        });
        if (_disposed || context.Cancelled || State != Phase.Idle) return false;
        if (frame == null || (name == GestureActions.GrabWindow && !windowCapture)) return false;
        Trace.Log($"still source={(windowCapture ? "window" : frozen != null ? "frozen-region" : "live-region")} "
            + $"hwnd={target} cached={cached != null} size={frame.W}x{frame.H}");
        DispatchStill(frame, captured, region.DeviceName, preserveAlpha, context);
        return true;
    }

    void ShowContextToast(RunContext context)
    {
        if (context.Still == null) return;
        ShowFrameToast(context.Still, context.StillRegion, context.StillDevice, context.WindowCapture);
    }
}

