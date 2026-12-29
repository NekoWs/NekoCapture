using System.Windows;
using System.Windows.Controls;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>在编辑器当前画面上识别和选择文字，保留缩放、平移和工具状态。</summary>
public sealed partial class EditorWindow
{
    Border? _ocrBar;
    OcrSelection? _ocrSelection;
    CancellationTokenSource? _ocrCancellation;
    bool _directOcrBusy;

    async void OcrCurrentFrame() =>
        await RecognizeFrameAsync((frame, token) => OcrService.RecognizeAsync(frame, false, null, token));

    /// <summary>识别包含裁剪和标注的当前帧快照，预览退出后丢弃迟到的结果。</summary>
    /// <param name="recognize">返回帧内文字和原始像素坐标的识别操作。</param>
    /// <returns>识别、预览挂载或直接复制操作的完成任务。</returns>
    internal async Task RecognizeFrameAsync(Func<CapturedFrame, CancellationToken, Task<OcrOutcome>> recognize)
    {
        if (_ocrBar != null) { ExitOcr(); return; }
        if (_directOcrBusy || _encoding || _userClosed || _seq.Frames.Count == 0 || _canvas.IsMouseCaptured || _panning) return;
        using var activity = BackgroundWork.Hold();
        bool preview = _settings.Current.OcrShowResult;
        _directOcrBusy = !preview;
        using var request = new CancellationTokenSource();
        _ocrCancellation = request;
        bool Stale() => _userClosed || request.IsCancellationRequested;
        try
        {
            CommitTextInput();
            if (preview) BeginOcr();
            else ShowSnack(Loc.T(K.OcrResult.Recognizing));
            var frame = await BakeFrameAsync(_index);
            if (Stale()) return;
            var outcome = await recognize(frame, request.Token);
            if (Stale()) return;
            if (outcome.Status != OcrStatus.Success || preview && outcome.Lines.Count == 0)
            {
                ExitOcr();
                ShowSnack(OcrService.Feedback(outcome.Status == OcrStatus.Success ? OcrStatus.Empty : outcome.Status, 0));
                return;
            }
            if (preview)
            {
                _ocrSelection!.Complete(outcome);
            }
            else
            {
                var (text, message) = await OcrService.DeliverAsync(outcome, false, value => ClipboardService.SetTextAsync(value));
                if (_userClosed) return;
                if (text != null) ShowOutputSuccess(copy: true, message!);
                else ShowSnack(message!);
            }
            Trace.Log($"ocr ok {outcome.Text.Length} chars");
        }
        catch (OperationCanceledException) when (Stale()) { }
        catch (Exception ex)
        {
            Trace.Log($"ocr failed: {ex.Message}");
            if (Stale()) return;
            ExitOcr();
            ShowSnack(Loc.T(K.Common.RecognitionFailed));
        }
        finally
        {
            if (_ocrCancellation == request) _ocrCancellation = null;
            if (!preview) _directOcrBusy = false;
        }
    }

    void BeginOcr()
    {
        CaptureToast.DismissCurrent();
        if (_playing) TogglePlay();
        var meta = FrameMetadata.At(_seq.Frames, _index);
        var (_, _, w, h) = _crop.ToPixel(meta.W, meta.H);
        var selection = _ocrSelection = new OcrSelection(new(OcrStatus.Empty, ""), ExitOcr, new Size(w, h));
        _ocrBar = new Border { Child = selection.Toolbar };
        Grid.SetRow(_ocrBar, 1);
        _root!.Children.Add(_ocrBar);
        selection.TextPane.Width = 284;
        Grid.SetColumn(selection.TextPane, 2);
        _editingSurface!.Children.Add(selection.TextPane);
        selection.View.HorizontalAlignment = HorizontalAlignment.Left;
        selection.View.VerticalAlignment = VerticalAlignment.Top;
        _viewGrid.Children.Add(selection.View);
        PositionOcrSelection();
        SetOcrControls(true);
        if (IsActive) selection.View.Focus();
    }

    void PositionOcrSelection()
    {
        if (_ocrSelection is not { } selection) return;
        var bounds = CropBounds;
        selection.View.SetDisplaySize(bounds.Size);
        selection.View.Margin = new Thickness(bounds.Left, bounds.Top, 0, 0);
    }

    void ExitOcr()
    {
        if (_ocrBar == null) return;
        _ocrCancellation?.Cancel();
        if (_ocrSelection is { } selection)
        {
            if (selection.View.IsMouseCaptured) selection.View.ReleaseMouseCapture();
            _viewGrid.Children.Remove(selection.View);
            _editingSurface!.Children.Remove(selection.TextPane);
            _ocrSelection = null;
        }
        _root!.Children.Remove(_ocrBar);
        _ocrBar = null;
        SetOcrControls(false);
        RefreshUndo();
        if (IsActive) Focus();
    }

    void SetOcrControls(bool active)
    {
        // 隐藏原工具行并保留行高，识别前后的画布坐标保持一致。
        _toolsBar!.Visibility = active ? Visibility.Hidden : Visibility.Visible;
        _cropLayer.Visibility = active ? Visibility.Hidden : Visibility.Visible;
        _canvas.IsHitTestVisible = !active && _tool != Tool.Browse;
        if (_playPanel != null) _playPanel.IsEnabled = !active;
        _moreButton!.IsEnabled = !active;
        if (_acceptEdits != null) _acceptEdits.IsEnabled = !active && !_encoding;
        foreach (var (button, command, _, _) in _workspaceButtons)
            if (command != null && command != "ocr" && !command.StartsWith("zoom-", StringComparison.Ordinal))
                button.IsEnabled = !active;
        _ocrButton!.BorderBrush = active ? Theme.AccentBrush : Theme.StrokeSoftBrush;
        if (_sel != null) RedrawAnns();
    }
}
