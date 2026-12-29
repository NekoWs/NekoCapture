using System.Globalization;
using System.IO;
using System.Windows;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>通过后台媒体任务执行所选捕获的保存、复制与编辑。</summary>
internal sealed partial class CaptureHistoryWindow
{
    private async Task SaveSelectedAsync()
    {
        if (_selection is not { } entry || _operation != null || IsClosing) return;
        bool video = entry.Video != null;
        string name = "capture-" + entry.Created.LocalDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string filter = Loc.T(K.Common.PngImagePng);
        int initial = entry.HasHdr && _settings.Current.PreferHdrPng ? 2 : 1;
        if (video)
        {
            (bool Mp4, bool WebM)? formats = null;
            await RunOperationAsync(Loc.T(K.Save.Preparing), K.Common.SaveFailed, async ct =>
            {
                var available = await SaveService.VideoFormatsAsync(ct);
                ct.ThrowIfCancellationRequested();
                formats = available;
                return "";
            });
            if (formats == null || IsClosing || entry != _selection) return;
            (filter, initial) = SaveService.RecordingFilter(_settings.Current.RecordFormat, formats.Value);
        }
        else if (entry.HasHdr) filter += "|" + Loc.T(K.Common.HdrPngImagePng);
        if (SaveService.ChooseSavePath(this, filter, name, initial) is not { } target) return;
        bool hdr = !video && entry.HasHdr && target.FilterIndex == 2;
        string path = target.Path;
        string extension = Path.GetExtension(path).ToLowerInvariant();
        var format = extension switch { ".mp4" => RecordFormat.Mp4, ".webm" => RecordFormat.WebM, _ => RecordFormat.Gif };
        await RunOperationAsync(Loc.F(K.Editor.Exporting, hdr ? "HDR PNG" : extension[1..].ToUpperInvariant()), K.Common.SaveFailed, async ct =>
        {
            if (!video) await Task.Run(() => _history.SaveStillAsAsync(entry, target, ct, hdr), ct);
            else
            {
                var sequence = await BackgroundWork.Run(() => _history.ReadVideo(entry, ct), ct);
                using var lease = sequence.Frames as IDisposable;
                await SaveService.SaveSequenceAsAsync(sequence, target, format, ct);
            }
            return Loc.F(K.Editor.Exported, Path.GetFileName(path));
        });
    }

    private Task CopySelectedAsync()
    {
        if (_selection is not { } entry) return Task.CompletedTask;
        return RunOperationAsync(Loc.T(K.History.PreparingCopy), K.Common.ClipboardUnavailable, async ct =>
        {
            bool copied;
            if (entry.Video == null)
            {
                var frame = await BackgroundWork.Run(() => _history.ReadStill(entry, includeHdr: false), ct);
                copied = await ClipboardService.SetFrameAsync(frame, entry.Alpha, ct);
            }
            else
            {
                var sequence = await BackgroundWork.Run(() => _history.ReadVideo(entry, ct), ct);
                using var lease = sequence.Frames as IDisposable;
                var bytes = await BackgroundWork.Run(() => GifEncoder.Encode(sequence.Frames,
                    FrameMetadata.GifDelays(sequence.Frames, sequence.Fps, editorTiming: false), ct: ct), ct);
                copied = await ClipboardService.SetCaptureAsync(sequence, bytes, 0, ct);
            }
            if (!copied) ct.ThrowIfCancellationRequested();
            return Loc.T(copied ? K.Common.Copied : K.Common.ClipboardUnavailable);
        });
    }

    private Task EditSelectedAsync()
    {
        if (_selection is not { } entry) return Task.CompletedTask;
        return RunOperationAsync("", K.History.EditFailed, async ct =>
        {
            var sequence = await BackgroundWork.Run(() =>
            {
                if (entry.Video != null) return _history.ReadVideo(entry, ct);
                var frame = _history.ReadStill(entry);
                var monitor = Monitors.Nearest(0, 0).Bounds;
                return new CapturedSequence
                {
                    Frames = [frame], MonitorBounds = monitor,
                    Region = new RectI(monitor.X, monitor.Y, frame.W, frame.H)
                };
            }, ct);
            using var lease = sequence.Frames as IDisposable;
            ct.ThrowIfCancellationRequested();
            return await _openEditor(sequence) ? "" : Loc.T(K.History.EditFailed);
        });
    }

    private async Task RunOperationAsync(string status, Str failure, Func<CancellationToken, Task<string>> operation)
    {
        if (_operation != null || IsClosing) return;
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        var original = _selection;
        bool Current() => !IsClosing && original == _selection;
        _status.Text = status;
        UpdateButtons();
        try
        {
            string result = await operation(cancellation.Token);
            if (Current()) _status.Text = result;
        }
        catch (OperationCanceledException) { if (Current()) _status.Text = Loc.T(K.History.OperationCancelled); }
        catch (Exception error)
        {
            Trace.Log("capture archive operation: " + error);
            if (Current()) _status.Text = Loc.T(error is SaveService.SaveConflictException ? K.Save.Changed : failure);
        }
        finally
        {
            _operation = null;
            if (!IsClosing) UpdateButtons();
        }
    }

    private void UpdateButtons()
    {
        bool confirming = _removalTarget != null;
        bool busy = _operation != null || _removing || confirming;
        _list.IsEnabled = _filter.IsEnabled = !busy;
        _save.IsEnabled = _copy.IsEnabled = _edit.IsEnabled = !busy && _selection != null;
        _remove.IsEnabled = !busy && _selection != null;
        _remove.Visibility = _selection != null && !confirming ? Visibility.Visible : Visibility.Collapsed;
        _removalPrompt.Visibility = confirming ? Visibility.Visible : Visibility.Collapsed;
        if (_selection == null || confirming) _status.Visibility = Visibility.Collapsed;
        else _status.ClearValue(VisibilityProperty);
        _cancel.Visibility = _operation != null ? Visibility.Visible : Visibility.Collapsed;
        _save.Visibility = _copy.Visibility = _edit.Visibility = _selection == null || confirming ? Visibility.Collapsed : Visibility.Visible;
    }
}
