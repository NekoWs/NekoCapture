using System.IO;
using System.Windows;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;

namespace NekoCapture.Services;

/// <summary>管理共享档案目录和查询窗口的生命周期。</summary>
public sealed partial class CaptureController
{
    private (int Still, int Video) _historyLimits;

    private void InitializeCaptureHistory()
    {
        var settings = _settings.Current;
        _historyLimits = (settings.ScreenshotHistoryLimit, settings.RecordingHistoryLimit);
        _products.History = new CaptureHistory(Path.Combine(SettingsService.Dir, "capture-history"),
            _historyLimits.Still, _historyLimits.Video);
        _settings.Changed += RefreshCaptureHistoryLimits;
    }

    private void RefreshCaptureHistoryLimits()
    {
        var settings = _settings.Current;
        var limits = (settings.ScreenshotHistoryLimit, settings.RecordingHistoryLimit);
        if (_historyLimits == limits || _products.History is not { } history) return;
        _historyLimits = limits;
        _ = history.ApplyLimits(limits.Item1, limits.Item2);
    }

    /// <summary>打开或激活共享的捕获查询窗口；像素按所选条目加载。</summary>
    /// <returns>窗口已打开或激活为 true。</returns>
    internal async Task<bool> ShowCaptureHistoryAsync()
    {
        if (_disposed || _updateReserved || _products.History is not { } history) return false;
        if (_products.HistoryWindow is { } closing && closing.IsClosing)
            await closing.WhenClosed;
        if (_disposed || _updateReserved) return false;
        if (_products.HistoryWindow is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            ForceForeground(existing);
            return true;
        }

        long started = Environment.TickCount64;
        var window = new CaptureHistoryWindow(history, _settings,
            sequence => AvailableCaptureSession().OpenEditorAsync(sequence))
        {
            ShowActivated = !TestNoForeground
        };
        _products.HistoryWindow = window;
        window.Closed += (_, _) => _products.HistoryWindow = null;
        window.Show();
        ForceForeground(window);
        Trace.Log($"capture archive shown dt={Environment.TickCount64 - started}ms");
        return true;
    }
}
