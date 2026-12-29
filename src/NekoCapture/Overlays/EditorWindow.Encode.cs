using System.IO;
using System.Windows;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>编辑快照、输出任务和帧租约交接。</summary>
public sealed partial class EditorWindow : Window
{
    /// <summary>逐帧编码选段，成功后才提交临时文件。</summary>
    Task StartEncodeAsync(VideoFormat? videoFmt, SaveService.SaveSelection? target, Func<CapturedSequence, byte[]?, Task> onDone,
        bool clipboardCopy = false)
    {
        string format = videoFmt == null ? "GIF" : videoFmt == VideoFormat.Mp4 ? "MP4" : "WebM";
        return RunOutputAsync(Loc.F(K.Editor.Exporting, format), Loc.T(K.Editor.ExportFailed), async ct =>
        {
            var (a, b) = TrimRange;
            var sequence = OutputSnapshot(a, b);
            var frames = sequence.Frames;
            using var lease = frames as IDisposable;
            var settings = _settings.Current;
            var matte = HexColor.Parse(settings.VideoMatteColor);
            int? bitrateMbps = settings.TargetVideoBitrateMbps;
            bool encodingFrames = true;
            var progress = new ExportProgress(frames.Count, done => Dispatcher.BeginInvoke(() =>
            {
                if (encodingFrames && !_userClosed && !ct.IsCancellationRequested && _commitCts?.Token == ct)
                    SetExportProgress(format, done, frames.Count);
            }, System.Windows.Threading.DispatcherPriority.Background));
            byte[]? gif = await BackgroundWork.Run(() =>
            {
                if (Environment.GetEnvironmentVariable("NC_TEST_ENCODE_FAIL") == "1")
                    throw new InvalidOperationException("forced encode failure (NC_TEST_ENCODE_FAIL=1)");
                string? temporary = target is { } fileTarget ? OutputTempFile(fileTarget.Path) : null;
                try
                {
                    if (clipboardCopy && temporary != null) Directory.CreateDirectory(TempFiles.Dir);
                    byte[]? bytes = null;
                    if (videoFmt == null)
                    {
                        var delays = FrameMetadata.GifDelays(frames, _fps, editorTiming: true);
                        if (temporary == null) bytes = GifEncoder.Encode(frames, delays, true, progress, ct);
                        else
                        {
                            using var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                            GifEncoder.Write(file, frames, delays, true, progress, ct);
                        }
                    }
                    else
                    {
                        string ffmpeg = FfmpegLocator.Find(videoFmt.Value)
                            ?? throw new InvalidOperationException("ffmpeg not found");
                        VideoEncoder.Encode(frames, ffmpeg, temporary!, videoFmt.Value,
                            sequence.Fps, preserveTiming: true, progress, ct, matte, bitrateMbps);
                    }
                    ct.ThrowIfCancellationRequested();
                    if (temporary != null && target is { } destination) SaveService.PublishSaveTarget(temporary, destination, ct);
                    return bytes;
                }
                finally
                {
                    if (temporary != null) try { File.Delete(temporary); } catch { }
                }
            }, ct);
            encodingFrames = false;
            if (!_userClosed) await onDone(sequence, gif);
        }, reportFailure: !clipboardCopy);
    }

    async Task RunOutputAsync(string status, string failure, Func<CancellationToken, Task> operation, bool reportFailure = false)
    {
        if (_encoding || _userClosed) return;
        using var activity = BackgroundWork.Hold();
        using var cancellation = new CancellationTokenSource();
        _encoding = true;
        _commitCts = cancellation;
        try
        {
            SetExportProgress(status);
            SetWorkspaceBusy(true);
            await operation(cancellation.Token);
        }
        catch (OperationCanceledException) { Trace.Log("encode cancelled"); }
        catch (Exception ex)
        {
            Trace.Log($"encode failed: {ex}");
            if (!_userClosed)
            {
                ShowSnack(ex is SaveService.SaveConflictException ? Loc.T(K.Save.Changed) : failure);
                if (reportFailure) OutputFailed?.Invoke();
            }
        }
        finally
        {
            _commitCts = null;
            _encoding = false;
            if (!_userClosed) SetWorkspaceBusy(false);
        }
    }

    CapturedSequence OutputSnapshot(int first, int last)
    {
        CommitTextInput();
        RectI? crop = null;
        var region = _seq.Region;
        if (_crop.IsCropped)
        {
            var meta = FrameMetadata.At(_seq.Frames, first);
            var (x, y, w, h) = _crop.ToPixel(meta.W, meta.H);
            crop = new RectI(x, y, w, h);
            region = new RectI(region.X + x, region.Y + y, w, h);
        }
        return new CapturedSequence
        {
            Frames = BakedFrameList.Create(_seq.Frames, first, last - first + 1, _anns.Items, crop),
            Region = region, MonitorBounds = _seq.MonitorBounds, MonitorDevice = _seq.MonitorDevice,
            Fps = _fps, DroppedFrames = _seq.DroppedFrames, StartedAt = _seq.StartedAt,
        };
    }

    async Task<CapturedFrame> BakeFrameAsync(int index)
    {
        var output = OutputSnapshot(index, index);
        using var lease = output.Frames as IDisposable;
        return await BackgroundWork.Run(() => output.Frames[0]);
    }

    static string OutputTempFile(string path) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,
        $".fc-export-{Guid.NewGuid():N}{Path.GetExtension(path)}");

    static void SaveOutputPng(CapturedFrame frame, SaveService.SaveSelection target, CancellationToken ct, bool hdr = false)
        => SaveService.WriteSaveTarget(target, temporary => SaveService.WriteStillPng(frame, temporary, hdr, ct), ct);

    void PublishOutput(CapturedSequence sequence)
    {
        if (OutputReady is not { } handlers) return;
        foreach (Action<CapturedSequence> handler in handlers.GetInvocationList())
        {
            var retained = BakedFrameList.Retain(sequence);
            try { handler(retained); }
            catch
            {
                (retained.Frames as IDisposable)?.Dispose();
                throw;
            }
        }
        MarkBehaviorOutput();
    }

    sealed class ExportProgress(int count, Action<int> publish) : IProgress<int>
    {
        long _last;

        /// <summary>合并进度更新，避免长录像导出挤占界面消息队列。</summary>
        /// <param name="value">已处理到的帧数。</param>
        public void Report(int value)
        {
            long now = Environment.TickCount64;
            if (value < count && now - _last < 80) return;
            _last = now;
            publish(value);
        }
    }
}
