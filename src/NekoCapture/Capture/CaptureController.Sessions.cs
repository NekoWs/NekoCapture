using NekoCapture.Capture;

using NekoCapture.Core;
using NekoCapture.Overlays;
using GestureCore;

namespace NekoCapture.Services;

/// <summary>并行捕获使用独立状态、后端与行为等待，共享最近产物。</summary>
public sealed partial class CaptureController
{
    private sealed class SharedProducts
    {
        /// <summary>最近录制，所有捕获会话共用一份所有权。</summary>
        internal CapturedSequence? Video;
        /// <summary>可继续拼接的长图缓存。</summary>
        internal (string Png, RectI Region, string Device)? Scroll;
        /// <summary>各捕获会话共用的档案目录。</summary>
        internal CaptureHistory? History;
        /// <summary>各行为共享的查询窗口。</summary>
        internal CaptureHistoryWindow? HistoryWindow;
    }

    private readonly SharedProducts _products = new();
    private readonly bool _ownsProducts = true;
    private CaptureController? _nextCapture;
    private static long _nextRecordingOrder;
    private long _recordingOrder;

    private CaptureController(CaptureController parent) : this(parent._settings)
    {
        _products = parent._products;
        _lastStill = parent._lastStill;
        _ownsProducts = false;
    }

    private IEnumerable<CaptureController> CaptureSessions()
    {
        for (CaptureController? session = this; session != null; session = session._nextCapture) yield return session;
    }

    private CaptureController AvailableCaptureSession()
    {
        var interactive = CaptureSessions().FirstOrDefault(session => session.State == Phase.SelectingScope
            || session._recordCompletion is { Task.IsCompleted: false } && session.State == Phase.Idle
            || session._scrollStarting || session._scrollFinishing || session._scrollBar != null
            || session._delayWindow != null || session._delayFiring);
        if (interactive != null) return interactive;
        CaptureController last = this;
        foreach (var session in CaptureSessions())
        {
            last = session;
            if (session.State == Phase.Idle && (session._chainTask == null || session._chainTask.IsCompleted)) return session;
        }
        return last._nextCapture = new CaptureController(this);
    }

    private bool WaitingForRecording => State is Phase.Starting or Phase.Capturing or Phase.Stopping
        || _recordCompletion is { Task.IsCompleted: false } && State == Phase.Idle;

    private CaptureController? BehaviorCaptureTarget(string binding, KeyChord? releaseChord, bool stop)
    {
        var owner = CaptureSessions().Where(session => session.WaitingForRecording)
            .Select(session => (Session: session, Priority: RecordingTriggerPriority(binding, releaseChord, stop,
                session._behaviorBinding, session._behaviorHoldChord)))
            .Where(candidate => candidate.Priority > 0)
            .OrderByDescending(candidate => candidate.Priority)
            .ThenByDescending(candidate => candidate.Session._recordingOrder).FirstOrDefault().Session;
        return owner ?? (releaseChord != null && stop ? null : AvailableCaptureSession());
    }

    /// <summary>匹配正在等待的录制；同一触发优先于通用停止入口。</summary>
    /// <param name="binding">本次触发标识。</param>
    /// <param name="releaseChord">与长按成组的松开组合键。</param>
    /// <param name="stop">入口是否显式停止或切换录制。</param>
    /// <param name="owner">候选录制的触发标识。</param>
    /// <param name="ownerChord">候选录制的长按组合键。</param>
    /// <returns>不匹配为 0，通用停止为 1，指定录制为 2。</returns>
    internal static int RecordingTriggerPriority(string binding, KeyChord? releaseChord, bool stop,
        string owner, KeyChord? ownerChord)
    {
        if (stop && releaseChord != null) return releaseChord.Equals(ownerChord) ? 2 : 0;
        if (binding == owner) return 2;
        return stop ? 1 : 0;
    }

    private CaptureController ChainCaptureTarget(IReadOnlyList<string> chain) =>
        CaptureSessions().Where(session => session.WaitingForRecording
            && SelectionCapture.StopsRecording(chain, session._activeChain))
            .MaxBy(session => (chain.SequenceEqual(session._activeChain), session._recordingOrder)) ?? AvailableCaptureSession();

    private void DismissRecordPanel()
    {
        var panel = _recordPanel; _recordPanel = null;
        if (panel?.IsLoaded == true) panel.Close();
    }

    private void ReleaseLocalCaptureBuffers()
    {
        _live.ReleaseIdleBuffers();
        if (!_ownsProducts)
        {
            _pickerDevice?.Dispose();
            _pickerDevice = null;
        }
        _nextCapture?.ReleaseLocalCaptureBuffers();
    }
}
