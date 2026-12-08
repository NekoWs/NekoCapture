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
        string filter = Loc.T(video ? K.Editor.Mp4VideoMp4WebmVideo : K.Common.PngImagePng);
        if (!video && entry.HasHdr) filter += "|" + Loc.T(K.Common.HdrPngImagePng);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = "capture-" + entry.Created.LocalDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture),
            Filter = filter,
            FilterIndex = video ? _settings.Current.RecordFormat switch { RecordFormat.Mp4 => 1, RecordFormat.WebM => 2, _ => 3 }
                : entry.HasHdr && _settings.Current.PreferHdrPng ? 2 : 1,
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        bool hdr = !video && entry.HasHdr && dialog.FilterIndex == 2;
        string path = dialog.FileName;
        var format = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp4" => RecordFormat.Mp4,
            ".webm" => RecordFormat.WebM,
            ".gif" => RecordFormat.Gif,
            _ => dialog.FilterIndex switch { 1 => RecordFormat.Mp4, 2 => RecordFormat.WebM, _ => RecordFormat.Gif }
        };
        string extension = !video ? ".png" : format switch { RecordFormat.Mp4 => ".mp4", RecordFormat.WebM => ".webm", _ => ".gif" };
        if (!string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
        {
            _status.Text = Loc.T(K.History.ExtensionMismatch);
            return;
        }
        await RunOperationAsync(Loc.F(K.Editor.Exporting, hdr ? "HDR PNG" : extension[1..].ToUpperInvariant()), K.Common.SaveFailed, async ct =>
        {
            if (!video) await Task.Run(() => _history.SaveStillAsAsync(entry, path, ct, hdr), ct);
            else
            {
                if (format != RecordFormat.Gif && await BackgroundWork.Run(() =>
                    FfmpegLocator.Find(format == RecordFormat.Mp4 ? VideoFormat.Mp4 : VideoFormat.WebM), ct) == null)
                    return Loc.T(K.Editor.FfmpegNotFoundSoVideo);
                var sequence = await BackgroundWork.Run(() => _history.ReadVideo(entry, ct), ct);
                using var lease = sequence.Frames as IDisposable;
                await SaveService.SaveSequenceAsAsync(sequence, path, format, ct);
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
            ct.ThrowIfCancellationRequested();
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
        _status.Text = status;
        UpdateButtons();
        try
        {
            string result = await operation(cancellation.Token);
            if (!IsClosing) _status.Text = result;
        }
        catch (OperationCanceledException) { if (!IsClosing) _status.Text = Loc.T(K.History.OperationCancelled); }
        catch (Exception error)
        {
            Trace.Log("capture archive operation: " + error);
            if (!IsClosing) _status.Text = Loc.T(failure);
        }
        finally
        {
            _operation = null;
            if (!IsClosing) UpdateButtons();
        }
    }

    private void UpdateButtons()
    {
        bool busy = _operation != null;
        _list.IsHitTestVisible = _filter.IsEnabled = !busy;
        _save.IsEnabled = _copy.IsEnabled = _edit.IsEnabled = !busy && _selection != null;
        _cancel.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
    }
}
