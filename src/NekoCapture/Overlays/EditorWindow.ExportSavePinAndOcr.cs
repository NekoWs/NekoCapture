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
    /// <summary>识别当前帧，在原图上选字或按设置直接复制全文。
    /// 后台任务持有只读帧直到识别完成；关窗后跳过界面反馈。</summary>
    async void OcrCurrentFrame()
    {
        if (_ocrBusy || _seq.Frames.Count == 0) return;
        using var activity = BackgroundWork.Hold();
        _ocrBusy = true;
        ShowSnack(Loc.T(K.Common.RecognizeText2));
        try
        {
            var frame = Cur();
            bool preview = _settings.Current.OcrShowResult;
            var outcome = await OcrService.RecognizeAsync(frame, preview);
            if (_userClosed) return; // 识别期间关窗：跳过提示
            switch (outcome.Status)
            {
                case OcrStatus.Success:
                    var text = OcrService.Normalize(outcome.Text);
                    if (preview)
                        OcrResultWindow.Show(outcome);
                    else
                    {
                        if (!await ClipboardService.SetTextAsync(text)) { ShowSnack(Loc.T(K.Common.ClipboardUnavailable)); break; }
                        ShowOutputSuccess(copy: true, OcrService.Feedback(OcrStatus.Success, text.Length));
                    }
                    Trace.Log($"ocr ok {text.Length} chars");
                    break;
                case OcrStatus.NoEngine:
                case OcrStatus.ComponentMissing:
                case OcrStatus.Failed:
                    ShowSnack(OcrService.Feedback(outcome.Status, 0));
                    Trace.Log("ocr no-engine");
                    break;
                default:
                    ShowSnack(OcrService.Feedback(OcrStatus.Empty, 0));
                    Trace.Log("ocr empty");
                    break;
            }
        }
        catch (Exception ex)
        {
            Trace.Log($"ocr failed: {ex.Message}");
            if (!_userClosed) ShowSnack(Loc.T(K.Common.RecognitionFailed));
        }
        finally { _ocrBusy = false; }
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
        // UI 线程快照（后台只读）：弹窗预览与成片读同一批帧，抽样口径一致
        IReadOnlyList<CapturedFrame> subset = BakedFrameList.RetainRange(_seq.Frames, a, count);
        var anns = new List<Drawing.Annotation>(_anns.Items);
        var cropSnap = _crop.Current; bool cropOn = _crop.IsCropped;

        using var reader = subset as IDisposable;
        _encoding = true;
        SetExportProgress(Loc.T(K.Editor.BuildingFilmStrip));
        SetWorkspaceBusy(true);
        try
        {
            var dlg = new FilmStripDialog(this, count, _settings.Current.AgentStripFrames, (k, token) =>
            {
                var preview = AgentStrip.SampleIndices(count, k, 1);
                return AgentStrip.RenderMapped(i => subset[preview[i]], preview,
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
                i => BakeForStrip(new[] { subset[picks[i]] }, anns, cropSnap, cropOn)[0], picks,
                cancellation: cancellation.Token), cancellation.Token);
            if (_userClosed) return;
            bool copied = await ClipboardService.SetImageAsync(img, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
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

    /// <summary>按时间轴裁剪与标注烘焙给定帧，与导出同口径；只烘焙要上格的那几帧，长录制也秒级。</summary>
    /// <param name="fs">抽样出来的帧，UI 线程快照，后台只读。</param>
    /// <param name="anns">使用全帧坐标的有序标注。</param>
    /// <param name="crop">裁剪框（归一化），仅在 <paramref name="cropOn"/> 为真时生效。</param>
    /// <param name="cropOn">是否开了裁剪。</param>
    /// <returns>烘焙完成的帧，与 <paramref name="fs"/> 一一对应，可直接交给 <see cref="AgentStrip.Render"/>.</returns>
    static IReadOnlyList<CapturedFrame> BakeForStrip(
        IReadOnlyList<CapturedFrame> fs, List<Drawing.Annotation> anns, CropState.Norm crop, bool cropOn)
    {
        IReadOnlyList<CapturedFrame> frames = Drawing.Bake.Apply(fs, anns);
        if (cropOn && frames.Count > 0)
        {
            int fw = frames[0].W, fh = frames[0].H;
            var (cx, cy, cw, ch) = CropState.ToPixelOf(crop, fw, fh);
            frames = Drawing.Bake.Crop(frames, cx, cy, cw, ch);
        }
        return frames;
    }

    async void SaveFrame()
    {
        if (_encoding || _userClosed) return;
        CommitTextInput();
        bool canSaveHdr = !MultiFrame && _anns.Items.Count == 0 && Cur().Hdr != null;
        string filter = Loc.T(K.Common.PngImagePng);
        if (canSaveHdr) filter += "|" + Loc.T(K.Common.HdrPngImagePng);
        var dlg = NewSaveDialog(filter, $"frame-{_times[_index] / 1000.0:0.0}.png");
        if (canSaveHdr && _settings.Current.PreferHdrPng) dlg.FilterIndex = 2;
        if (dlg.ShowDialog(this) != true) return;
        bool hdr = canSaveHdr && dlg.FilterIndex == 2;
        string path = EnsureExt(dlg.FileName, ".png");
        ClearOutputFeedback(copy: false);
        await RunOutputAsync(Loc.F(K.Editor.Exporting, hdr ? "HDR PNG" : "PNG"), Loc.T(K.Common.SaveFailed), async ct =>
        {
            var output = OutputSnapshot(_index, _index);
            using var lease = output.Frames as IDisposable;
            await BackgroundWork.Run(() => { SaveOutputPng(output.Frames[0], path, ct, hdr); return true; }, ct);
            if (_userClosed) return;
            ShowOutputSuccess(copy: false, Loc.F(K.Editor.Exported, Path.GetFileName(path)));
            if (!MultiFrame) PublishOutput(output);
        }, reportFailure: !MultiFrame);
    }

    void SaveRecording()
    {
        if (_encoding || _userClosed) return;
        // 测试专用（与 NC_TEST_ENCODE_FAIL 同约定）：置 NC_TEST_EXPORT=<路径> 则跳过存盘对话框，
        // 直接按扩展名导出，使「录制→编辑器→ffmpeg 落盘」全链路可确定性 e2e + ffprobe 核对。正常用户环境永不置位。
        string? testExport = Environment.GetEnvironmentVariable("NC_TEST_EXPORT");
        if (!string.IsNullOrEmpty(testExport)) { DispatchSave(testExport); return; }
        var labels = Loc.T(K.Editor.Mp4VideoMp4WebmVideo).Split('|');
        (RecordFormat Format, string Ext, int Label)[] formats = [
            (RecordFormat.Mp4, ".mp4", 0), (RecordFormat.WebM, ".webm", 2), (RecordFormat.Gif, ".gif", 4)];
        var available = formats.Where(item => item.Format == RecordFormat.Gif || FfmpegLocator.Find(
            item.Format == RecordFormat.Mp4 ? VideoFormat.Mp4 : VideoFormat.WebM) != null).ToArray();
        int selected = Array.FindIndex(available, item => item.Format == _settings.Current.RecordFormat);
        if (selected < 0) selected = available.Length - 1;
        var filter = string.Join("|", available.Select(item => $"{labels[item.Label]}|{labels[item.Label + 1]}"));
        var dlg = NewSaveDialog(filter, "capture");
        dlg.FilterIndex = selected + 1;
        if (dlg.ShowDialog(this) != true) return;
        DispatchSave(dlg.FileName);
    }

    /// <summary>按扩展名分派导出：.mp4/.webm 走 ffmpeg，其余走 GIF。</summary>
    void DispatchSave(string path)
    {
        ClearOutputFeedback(copy: false);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".mp4" or ".webm")
        {
            var fmt = ext == ".mp4" ? VideoFormat.Mp4 : VideoFormat.WebM;
            if (FfmpegLocator.Find(fmt) == null)
            {
                ShowSnack(Loc.T(K.Editor.FfmpegNotFoundSoVideo));
                return;
            }
            path = EnsureExt(path, ext);
            _ = StartEncodeAsync(fmt, path, (output, _) =>
            {
                ShowOutputSuccess(copy: false, Loc.F(K.Editor.Exported, Path.GetFileName(path)));
                Trace.Log($"video saved {path}");
                PublishOutput(output);
                return Task.CompletedTask;
            });
        }
        else
        {
            path = EnsureExt(path, ".gif");
            _ = StartEncodeAsync(null, path, (output, _) =>
            {
                Trace.Log($"gif saved {path}");
                ShowOutputSuccess(copy: false, Loc.F(K.Editor.Exported, Path.GetFileName(path)));
                PublishOutput(output);
                return Task.CompletedTask;
            });
        }
    }

    async void SaveAfterimage()
    {
        if (_encoding || _userClosed) return;
        var dlg = NewSaveDialog(Loc.T(K.Common.PngImagePng), "afterimage.png");
        if (dlg.ShowDialog(this) != true) return;
        string path = EnsureExt(dlg.FileName, ".png");
        ClearOutputFeedback(copy: false);
        await RunOutputAsync(Loc.F(K.Editor.Exporting, "PNG"), Loc.T(K.Common.SaveFailed), async ct =>
        {
            var output = OutputSnapshot(0, _seq.Frames.Count - 1);
            using var lease = output.Frames as IDisposable;
            await BackgroundWork.Run(() =>
            {
                var baked = BgraImage.Afterimage(output.Frames, 5, ct);
                SaveOutputPng(baked, path, ct);
                return true;
            }, ct);
            ShowOutputSuccess(copy: false, Loc.F(K.Editor.Exported, Path.GetFileName(path)));
        });
    }

    static string EnsureExt(string path, string ext)
        => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? path : path + ext;

    static Microsoft.Win32.SaveFileDialog NewSaveDialog(string filter, string defaultName)
    {
        // 默认目录与「自动保存副本」保持一致：尊重用户自定义 AutoSavePath，非法/未设则回退 Pictures\NekoCapture
        string dir = SaveService.ResolveFolder();
        return new() { Filter = filter, FileName = defaultName, InitialDirectory = dir };
    }
}
