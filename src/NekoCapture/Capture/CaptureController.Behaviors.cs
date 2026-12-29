using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;
using GestureCore;

namespace NekoCapture.Services;

/// <summary>共享行为图的捕获、事件等待与运行隔离。</summary>
public sealed partial class CaptureController
{
    string _behaviorBinding = "";
    KeyChord? _behaviorHoldChord;
    TaskCompletionSource<string>? _editorEvent;
    bool? _consumeStop;

    /// <summary>执行默认捕获菜单项当前配置的行为；菜单项已删除或禁用时不执行。</summary>
    public void BeginImmediateCapture()
    {
        var config = _settings.Current.Gestures;
        var binding = config.Bindings.FirstOrDefault(b => b.Id == "tray.menu." + TrayDefaults.Capture && b.Enabled);
        if (config.Enabled && binding != null) BeginBehavior(config.BindingGraph(binding), binding.EntryId, binding.Id);
    }

    /// <summary>执行行为入口；同一触发再次执行或停止入口结束当前录制。</summary>
    /// <param name="graph">独立的运行快照。</param>
    /// <param name="entryId">行为入口。</param>
    /// <param name="bindingId">启动绑定的稳定标识。</param>
    public void BeginBehavior(BehaviorGraph graph, string entryId, string bindingId)
        => BeginBehavior(graph, entryId, bindingId, null, null);

    /// <summary>按键盘手势的来源执行共享行为。</summary>
    /// <param name="graph">独立的运行快照。</param>
    /// <param name="entryId">行为入口。</param>
    /// <param name="bindingId">启动绑定的稳定标识。</param>
    /// <param name="holdChord">开始长按的组合键。</param>
    /// <param name="releaseChord">与长按成组的松开组合键。</param>
    internal void BeginBehavior(BehaviorGraph graph, string entryId, string bindingId, KeyChord? holdChord, KeyChord? releaseChord)
    {
        if (_disposed || _updateReserved || !graph.IsValid(entryId) || graph.Flow(entryId) == null) return;
        NoteActivity();
        bool stopsRecording = EntryStopsRecording(graph, entryId);
        BehaviorCaptureTarget(bindingId, releaseChord, stopsRecording)?
            .BeginBehaviorCore(graph, entryId, bindingId, holdChord, stopsRecording);
    }

    private void BeginBehaviorCore(BehaviorGraph graph, string entryId, string bindingId, KeyChord? holdChord, bool stopsRecording)
    {
        if (_chainTask is { IsCompleted: false })
        {
            bool stop = bindingId == _behaviorBinding || stopsRecording;
            if (stop && State is Phase.Starting or Phase.Capturing && _recordStopTask == null)
            {
                var active = _chainTask;
                var context = _chainContext;
                var stopping = StopRecordingAsync();
                if (bindingId != _behaviorBinding && stopsRecording && context != null)
                    _chainTask = ResumeBehaviorAfterStop(active, stopping, graph, entryId, bindingId, context);
            }
            else if (stop && _recordCompletion != null && State == Phase.Idle)
            {
                if (_chainContext != null) _chainContext.Cancelled = true;
                DismissRecordPanel();
            }
            return;
        }
        _chainTask = RunBehaviorAsync(graph, entryId, bindingId, holdChord: holdChord);
    }

    static bool EntryStopsRecording(BehaviorGraph graph, string entryId)
    {
        var seen = new HashSet<string>();
        bool Stops(IEnumerable<string> ids)
        {
            foreach (string id in ids)
            {
                if (!seen.Add(id) || graph.Node(id) is not { } node) continue;
                if (node.Action is GestureActions.RecordStop or GestureActions.RecordToggle) return true;
                if (node.Action == GestureActions.CallBehavior && graph.Flow(node.TargetId) is { } call && Stops(call.Steps)) return true;
            }
            return false;
        }
        return graph.Flow(entryId) is { } flow && Stops(flow.Steps);
    }

    async Task<bool> ResumeBehaviorAfterStop(Task<bool> active, Task<bool> stopping, BehaviorGraph graph, string entryId, string bindingId,
        RunContext context)
    {
        using var videoLease = context.HoldVideo();
        try
        {
            bool stopped = await stopping;
            await active;
            return !_disposed && await RunBehaviorAsync(graph, entryId, bindingId, context, stopped);
        }
        catch (Exception ex) { Trace.Log($"stop behavior: {ex.Message}"); return false; }
    }

    async Task<bool> RunBehaviorAsync(BehaviorGraph graph, string entryId, string bindingId,
        RunContext? initial = null, bool? consumeStop = null, KeyChord? holdChord = null)
    {
        var stored = StoredRegion();
        var context = initial ?? new RunContext { Region = stored?.Bounds, DeviceName = stored?.DeviceName ?? "" };
        using var videoLease = context.HoldVideo();
        _chainContext = context;
        _behaviorBinding = bindingId;
        _behaviorHoldChord = holdChord;
        _consumeStop = consumeStop;
        try
        {
            bool unhandledClipboardFailure = false;
            bool completed = await BehaviorRunner.RunAsync(graph, entryId, async (node, emit) =>
            {
                unhandledClipboardFailure = false;
                string port = await RunBehaviorNodeAsync(graph, node, context, emit);
                context.LastEvent = port;
                unhandledClipboardFailure = port == BehaviorPorts.Failed
                    && node.Action is GestureActions.CopyLast or GestureActions.ReadClipboardImage
                    && context.FailureNotice.Length > 0 && !node.ContinueOnFailure
                    && (!node.Branches.TryGetValue(port, out var branch) || branch.Count == 0);
                return port;
            }, () => _disposed);
            // 自定义失败出口优先。只有整条行为因这次读写中止且未处理时才补一条反馈。
            if (!completed && unhandledClipboardFailure && !_disposed && !_updateReserved)
                NoticeToast.Show(context.FailureNotice);
            return completed;
        }
        finally
        {
            _selectionCompletion = _recordCompletion = _scrollCompletion = _delayCompletion = null;
            _editorEvent = null;
            _chainContext = null;
            _behaviorBinding = "";
            _behaviorHoldChord = null;
        }
    }

    async Task<string> RunBehaviorNodeAsync(BehaviorGraph graph, BehaviorNode node, RunContext context, Func<string, Task<bool>> emit)
    {
        if (_disposed) return BehaviorPorts.Cancel;
        string action = node.Action;
        if (action != GestureActions.NotifyToast) context.FailureNotice = "";
        bool ok;
        if (_consumeStop is { } stopSucceeded && action is GestureActions.RecordStop or GestureActions.RecordToggle)
        {
            _consumeStop = null;
            return stopSucceeded ? BehaviorPorts.Done : BehaviorPorts.Failed;
        }
        if (action is GestureActions.Select or GestureActions.SelectOnly)
        {
            bool record = node.RecordMode;
            bool cropNext = action == GestureActions.Select && node.Branches.TryGetValue(BehaviorPorts.Still, out var steps)
                && steps.Count != 0 && graph.Node(steps[0])?.Action is
                    GestureActions.GrabStill or GestureActions.OcrSelection or GestureActions.OcrCopyAll;
            ok = await RunChainStepAsync(GestureActions.Select, context, record,
                action == GestureActions.Select && node.ShowModeSwitch, frozenStillNext: cropNext);
            bool cancelled = context.Cancelled;
            context.Cancelled = false;
            if (!ok) return cancelled ? BehaviorPorts.Cancel : BehaviorPorts.Failed;
            if (action == GestureActions.SelectOnly)
            {
                context.ClickedControl = false;
                return BehaviorPorts.Done;
            }
            return context.RecordMode ? BehaviorPorts.Record : BehaviorPorts.Still;
        }
        if (action == GestureActions.ClearRegion)
        {
            await ClearStoredRegionAsync();
            context.Region = null; context.Window = IntPtr.Zero;
            context.Frozen = context.FrozenWindow = null;
            context.Selected = false;
            context.ClickedControl = false;
            return BehaviorPorts.Done;
        }
        if (action == GestureActions.RequireStored)
        {
            var stored = StoredRegion();
            if (stored == null) return BehaviorPorts.Failed;
            context.Region = stored.Bounds; context.DeviceName = stored.DeviceName;
            context.Window = IntPtr.Zero; context.Frozen = context.FrozenWindow = null;
            context.Selected = false;
            context.ClickedControl = false;
            return BehaviorPorts.Done;
        }
        if (action == GestureActions.SaveResult)
        {
            ok = context.LatestProduct == RunValue.Video
                ? context.Video != null && await SaveService.SaveSequenceAsync(context.Video)
                : context.Still != null && await SaveService.SavePngAsync(context.Still);
            return ok ? BehaviorPorts.Done : BehaviorPorts.Failed;
        }
        if (action == GestureActions.CopyLast && context.LatestProduct == RunValue.Video && context.Text == null)
        {
            if (context.Video is not { } video) return BehaviorPorts.Failed;
            var frames = BakedFrameList.RetainRange(video.Frames, 0, video.Frames.Count);
            using var reader = frames as IDisposable;
            byte[] gif = await BackgroundWork.Run(() => Encoding.GifEncoder.Encode(frames,
                Enumerable.Range(0, frames.Count).Select(i => i + 1 < frames.Count
                    ? Math.Max(10, (int)(FrameMetadata.TimeAt(frames, i + 1) - FrameMetadata.TimeAt(frames, i)))
                    : 1000 / Math.Max(1, video.Fps)).ToArray()));
            var output = new CapturedSequence { Frames = frames, Region = video.Region,
                MonitorBounds = video.MonitorBounds, MonitorDevice = video.MonitorDevice, Fps = video.Fps };
            return ClipboardWriteResult(context, await Encoding.ClipboardService.SetCaptureAsync(output, gif, 0))
                ? BehaviorPorts.Done : BehaviorPorts.Failed;
        }
        if (action == GestureActions.NotifyToast && (context.Still == null
            || context.LastEvent is BehaviorPorts.Failed or BehaviorPorts.Cancel))
        {
            NoticeToast.Show(context.LastEvent == BehaviorPorts.Failed && context.FailureNotice.Length > 0 ? context.FailureNotice : Loc.T(context.LastEvent switch
            {
                BehaviorPorts.Failed => K.Behaviors.ActionFailed,
                BehaviorPorts.Cancel => K.Behaviors.ActionCancelled,
                _ => context.LatestProduct == RunValue.Video ? K.Behaviors.RecordingReady : K.Behaviors.ActionDone,
            }));
            context.FailureNotice = "";
            return BehaviorPorts.Done;
        }
        if (action is GestureActions.EditResult or GestureActions.EditLastStill or GestureActions.EditLastVideo)
            return await RunBehaviorEditorAsync(graph, node, context);
        ok = await RunChainStepAsync(action, context, false, recordingStarted: async () =>
        {
            if (!await emit(BehaviorPorts.Started)) throw new InvalidOperationException("Recording start branch failed");
        });
        bool wasCancelled = context.Cancelled;
        context.Cancelled = false;
        Trace.Log($"behavior {action} ok={ok}");
        return ok ? BehaviorPorts.Done : wasCancelled ? BehaviorPorts.Cancel : BehaviorPorts.Failed;
    }

    async Task<string> RunBehaviorEditorAsync(BehaviorGraph graph, BehaviorNode node, RunContext context)
    {
        string action = node.Action;
        if (_disposed || _editorEvent != null) return BehaviorPorts.Cancel;
        bool video = action == GestureActions.EditLastVideo
            || action == GestureActions.EditResult && context.LatestProduct == RunValue.Video;
        bool opened = video && context.Video is { } sequence && State == Phase.Idle
            ? await OpenEditorAsync(sequence)
            : await RunChainStepAsync(action, context, false);
        if (_disposed) return BehaviorPorts.Cancel;
        if (!opened || _editor is not { } editor) return BehaviorPorts.Failed;
        var closed = _editorEvent = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CapturedSequence? snapshot = null;
        bool outputFailed = false;
        bool AcceptsOutput() => !_disposed && !closed.Task.IsCompleted && ReferenceEquals(_editor, editor);
        void SaveSnapshot(CapturedSequence output)
        {
            if (!AcceptsOutput())
            {
                ReleaseFrames(output.Frames);
                return;
            }
            if (snapshot != null) ReleaseFrames(snapshot.Frames);
            snapshot = output;
        }
        void Closed() => closed.TrySetResult(_disposed ? BehaviorPorts.Cancel : BehaviorPorts.Closed);
        void Failed()
        {
            if (AcceptsOutput()) outputFailed = true;
        }
        editor.OutputReady += SaveSnapshot;
        editor.OutputFailed += Failed;
        editor.ClosedByUser += Closed;
        try
        {
            editor.ManagedOutput = true;
            if (node.Branches.TryGetValue(BehaviorPorts.Saved, out var saved) && saved.FirstOrDefault() is { } id
                && graph.Node(id) is { } next)
                editor.ShowBehaviorFollowUp(video && next.Action == GestureActions.CopyLast
                    ? Loc.T(K.Common.CopyRecording) : GestureActions.LabelOf(next.Action));
            string exit = await closed.Task;
            if (_disposed || exit == BehaviorPorts.Cancel) return BehaviorPorts.Cancel;
            if (snapshot is not { } output) return outputFailed ? BehaviorPorts.Failed : BehaviorPorts.Closed;

            if (video)
            {
                context.Video = output;
                snapshot = null;
            }
            else
            {
                var frame = await BackgroundWork.Run(() => output.Frames[0]);
                if (_disposed) return BehaviorPorts.Cancel;
                context.Still = frame;
                context.StillRegion = output.Region;
                context.StillDevice = output.MonitorDevice;
                _lastStill.Set(frame, context.StillRegion, context.StillDevice, context.WindowCapture);
            }
            context.LatestProduct = video ? RunValue.Video : RunValue.Still;
            context.Text = null;
            return BehaviorPorts.Saved;
        }
        catch (Exception ex)
        {
            Trace.Log("editor output: " + ex);
            return _disposed ? BehaviorPorts.Cancel : BehaviorPorts.Failed;
        }
        finally
        {
            editor.OutputReady -= SaveSnapshot;
            editor.OutputFailed -= Failed;
            editor.ClosedByUser -= Closed;
            _editorEvent = null;
            if (snapshot != null) ReleaseFrames(snapshot.Frames);
        }
    }
}
