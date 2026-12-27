using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>
/// 编辑器结果交接、导出、胶片条、钉图和识别。
/// </summary>
public sealed partial class EditorWindow : Window
{

    bool _encoding;
    CancellationTokenSource? _commitCts;

    void ApplyEditsToBehavior()
    {
        if (!ManagedOutput || _encoding || _userClosed) return;
        CommitTextInput();
        try
        {
            var (first, last) = MultiFrame ? TrimRange : (_index, _index);
            var output = OutputSnapshot(first, last);
            using var lease = output.Frames as IDisposable;
            PublishOutput(output);
            SaveService.MaybeSaveArtifact(output, null);
            ShowSnack(Loc.T(K.Editor.BehaviorResultReady));
        }
        catch (Exception error)
        {
            Trace.Log($"editor result: {error}");
            ShowSnack(Loc.T(K.Editor.ExportFailed));
            OutputFailed?.Invoke();
        }
    }

    /// <summary>后台烘焙当前帧快照，在原捕获位置显示贴图。</summary>
    async void PinCurrentFrame()
    {
        if (_encoding || _userClosed || _seq.Frames.Count == 0) return;
        using var activity = BackgroundWork.Hold();
        var region = _seq.Region;
        if (_crop.IsCropped)
        {
            var (x, y, w, h) = _crop.ToPixel(_frameW, _frameH);
            region = new RectI(region.X + x, region.Y + y, w, h);
        }
        try
        {
            var frame = await BakeFrameAsync(_index);
            var bitmap = await BackgroundWork.Run(() => BgraImage.ToSource(frame));
            if (_userClosed) return;
            new PinWindow(frame, region, initialBitmap: bitmap).Show();
        }
        catch (Exception ex)
        {
            Trace.Log("pin frame: " + ex);
            if (!_userClosed) ShowSnack(Loc.T(K.Editor.ExportFailed));
        }
    }

    /// <summary>在画布底部显示反馈，退场中的提示从当前透明度恢复。</summary>
    /// <param name="msg">提示文案。</param>
    void ShowSnack(string msg)
    {
        if (_snack is not { } snack || _snackText == null) return;
        _snackText.Text = msg;
        bool visible = snack.Visibility == Visibility.Visible;
        if (!visible || _snackLeaving)
        {
            double opacity = visible ? snack.Opacity : 0;
            var shift = _snackShift ??= new TranslateTransform(0, 6);
            double y = shift.Y;
            var duration = TimeSpan.FromMilliseconds(Fluent.Motion.HoverMs);
            var ease = Fluent.Motion.ElegantEase();
            _snackLeaving = false;
            snack.RenderTransform = shift;
            snack.Opacity = 1;
            shift.Y = 0;
            snack.BeginAnimation(OpacityProperty, new DoubleAnimation(opacity, 1, duration)
                { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, 0, duration)
                { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
            snack.Visibility = Visibility.Visible;
        }
        _snackGen++;
        if (_snackTimer == null)
        {
            _snackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
            _snackTimer.Tick += (_, _) =>
            {
                _snackTimer!.Stop();
                int closing = _snackGen;
                _snackLeaving = true;
                var fade = new DoubleAnimation(snack.Opacity, 0, TimeSpan.FromMilliseconds(Fluent.Motion.DissolveMs))
                    { EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn), FillBehavior = FillBehavior.Stop };
                fade.Completed += (_, _) =>
                {
                    if (closing != _snackGen) return;
                    snack.Visibility = Visibility.Collapsed;
                    snack.BeginAnimation(OpacityProperty, null);
                    snack.RenderTransform = null;
                    _snackShift = null;
                    _snackLeaving = false;
                };
                snack.Opacity = 0;
                snack.BeginAnimation(OpacityProperty, fade);
            };
        }
        _snackTimer.Stop();
        _snackTimer.Start();
    }
    /// <summary>生成胶片条——小窗问「抽多少帧 / 每 N 帧取一次」（参数记忆），
    /// 确定后按时间轴裁剪范围取子集、折算裁剪与标注（与导出同口径），后台烘焙抽样帧，
    /// 渲染成一张逐帧图直接复制剪贴板（不落盘）。生成中复用 _encoding 互斥锁防并发导出。</summary>
    async void GenerateFilmStrip()
    {
        if (_encoding || _seq.Frames.Count == 0) return;
        using var activity = BackgroundWork.Hold();
        var (a, b) = TrimRange;
        int count = b - a + 1;
        // 弹窗预览和成片共用冻结的遮挡范围及裁剪框，仅在读取抽样帧时合成。
        var subset = OutputSnapshot(a, b).Frames;
        using var reader = subset as IDisposable;
        _encoding = true;
        SetExportProgress(Loc.T(K.Editor.BuildingFilmStrip));
        SetWorkspaceBusy(true);
        try
        {
            var dlg = new FilmStripDialog(this, count, _settings.Current.AgentStripFrames, (k, token) =>
            {
                var preview = AgentStrip.SampleIndices(count, k, 1);
                return AgentStrip.RenderMapped(i => BakedFrameList.Read(subset, preview[i], token), preview,
                    FilmStripDialog.PreviewCell, decimate: true, cancellation: token);
            });
            bool confirmed = dlg.ShowDialog() == true;
            await dlg.PreviewFinished;
            if (!confirmed || _userClosed) return;
            int frames = dlg.Frames;
            _settings.Mutate(s => s.AgentStripFrames = frames);
            var picks = AgentStrip.SampleIndices(count, frames, 1);
            using var cancellation = new CancellationTokenSource();
            _commitCts = cancellation;
            ClearOutputFeedback(copy: true);
            SetExportProgress(Loc.T(K.Editor.BuildingFilmStrip));
            var img = await BackgroundWork.Run(() => AgentStrip.RenderMapped(
                i => BakedFrameList.Read(subset, picks[i], cancellation.Token), picks,
                cancellation: cancellation.Token), cancellation.Token);
            if (_userClosed) return;
            bool copied = await ClipboardService.SetImageAsync(img, cancellation.Token);
            if (!copied) cancellation.Token.ThrowIfCancellationRequested();
            if (copied) ShowOutputSuccess(copy: true, Loc.F(K.Editor.FilmStripCopiedFrames, picks.Count));
            else if (!_userClosed) ShowSnack(Loc.T(K.Common.ClipboardUnavailable));
            Trace.Log($"filmstrip {picks.Count}/{count} frames");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Trace.Log("filmstrip: " + ex.Message);
            if (!_userClosed) ShowSnack(Loc.T(K.Editor.FilmStripFailed));
        }
        finally { _commitCts = null; _encoding = false; if (!_userClosed) SetWorkspaceBusy(false); }
    }

    async Task<SaveService.SaveSelection?> SelectSaveTargetAsync(string name, string? filter = null, int selected = 1)
    {
        SaveService.SaveSelection? result = null;
        await RunOutputAsync(Loc.T(K.Save.Preparing), Loc.T(K.Common.SaveFailed), async ct =>
        {
            if (filter == null)
                (filter, selected) = SaveService.RecordingFilter(_settings.Current.RecordFormat, await SaveService.VideoFormatsAsync(ct));
            string folder = await BackgroundWork.Run(SaveService.ResolveFolder, ct).WaitAsync(ct);
            if (_userClosed || ct.IsCancellationRequested) return;
            result = SaveService.ChooseSavePath(this, filter, name, selected, folder);
        });
        return _userClosed ? null : result;
    }

    async void SaveFrame()
    {
        if (_encoding || _userClosed) return;
        CommitTextInput();
        bool canSaveHdr = !MultiFrame && _anns.Items.Count == 0 && Cur().Hdr != null;
        string filter = Loc.T(K.Common.PngImagePng);
        if (canSaveHdr) filter += "|" + Loc.T(K.Common.HdrPngImagePng);
        int selected = canSaveHdr && _settings.Current.PreferHdrPng ? 2 : 1;
        if (await SelectSaveTargetAsync($"frame-{_times[_index] / 1000.0:0.0}.png", filter, selected) is not { } target) return;
        bool hdr = canSaveHdr && target.FilterIndex == 2;
        ClearOutputFeedback(copy: false);
        await RunOutputAsync(Loc.F(K.Editor.Exporting, hdr ? "HDR PNG" : "PNG"), Loc.T(K.Common.SaveFailed), async ct =>
        {
            var output = OutputSnapshot(_index, _index);
            using var lease = output.Frames as IDisposable;
            await BackgroundWork.Run(() => { SaveOutputPng(output.Frames[0], target, ct, hdr); return true; }, ct);
            if (_userClosed) return;
            ShowOutputSuccess(copy: false, Loc.F(K.Editor.Exported, Path.GetFileName(target.Path)));
            if (!MultiFrame) PublishOutput(output);
        }, reportFailure: !MultiFrame);
    }

    async void SaveRecording()
    {
        if (_encoding || _userClosed) return;
        // 测试专用（与 NC_TEST_ENCODE_FAIL 同约定）：置 NC_TEST_EXPORT=<路径> 则跳过存盘对话框，
        // 直接按扩展名导出，使「录制→编辑器→ffmpeg 落盘」全链路可确定性 e2e + ffprobe 核对。正常用户环境永不置位。
        string? testExport = Environment.GetEnvironmentVariable("NC_TEST_EXPORT");
        if (!string.IsNullOrEmpty(testExport)) { DispatchSave(SaveService.InspectTarget(testExport)); return; }
        if (await SelectSaveTargetAsync("capture") is { } target) DispatchSave(target);
    }

    /// <summary>按确认路径的扩展名分派录制导出。</summary>
    void DispatchSave(SaveService.SaveSelection target)
    {
        ClearOutputFeedback(copy: false);
        string path = target.Path;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".mp4" or ".webm" or ".gif"))
        {
            ShowSnack(Loc.T(K.Common.ExtensionMismatch));
            return;
        }
        VideoFormat? format = ext == ".gif" ? null : ext == ".mp4" ? VideoFormat.Mp4 : VideoFormat.WebM;
        _ = StartEncodeAsync(format, target, (output, _) =>
        {
            Trace.Log($"recording saved {path}");
            ShowOutputSuccess(copy: false, Loc.F(K.Editor.Exported, Path.GetFileName(path)));
            PublishOutput(output);
            return Task.CompletedTask;
        });
    }

    async void SaveAfterimage()
    {
        if (_encoding || _userClosed) return;
        if (await SelectSaveTargetAsync("afterimage.png", Loc.T(K.Common.PngImagePng)) is not { } target) return;
        ClearOutputFeedback(copy: false);
        await RunOutputAsync(Loc.F(K.Editor.Exporting, "PNG"), Loc.T(K.Common.SaveFailed), async ct =>
        {
            var output = OutputSnapshot(0, _seq.Frames.Count - 1);
            using var lease = output.Frames as IDisposable;
            await BackgroundWork.Run(() =>
            {
                var baked = BgraImage.Afterimage(output.Frames, 5, ct);
                SaveOutputPng(baked, target, ct);
                return true;
            }, ct);
            ShowOutputSuccess(copy: false, Loc.F(K.Editor.Exported, Path.GetFileName(target.Path)));
        });
    }
}
