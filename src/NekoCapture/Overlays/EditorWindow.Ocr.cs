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
    bool _directOcrBusy;

    async void OcrCurrentFrame() =>
        await RecognizeFrameAsync(frame => OcrService.RecognizeAsync(frame, includeImage: false));

    /// <summary>识别包含裁剪和标注的当前帧快照，预览退出后丢弃迟到的结果。</summary>
    /// <param name="recognize">返回帧内文字和原始像素坐标的识别操作。</param>
    /// <returns>识别、预览挂载或直接复制操作的完成任务。</returns>
    internal async Task RecognizeFrameAsync(Func<CapturedFrame, Task<OcrOutcome>> recognize)
    {
        if (_ocrBar != null) { ExitOcr(); return; }
        if (_directOcrBusy || _encoding || _userClosed || _seq.Frames.Count == 0 || _canvas.IsMouseCaptured || _panning) return;
        using var activity = BackgroundWork.Hold();
        bool preview = _settings.Current.OcrShowResult;
        _directOcrBusy = !preview;
        Border? request = null;
        bool Stale() => _userClosed || preview && _ocrBar != request;
        try
        {
            CommitTextInput();
            if (preview) request = BeginOcr();
            else ShowSnack(Loc.T(K.Common.RecognizeText2));
            var frame = await BakeFrameAsync(_index);
            if (Stale()) return;
            var outcome = await recognize(frame);
            if (Stale()) return;
            if (outcome.Status != OcrStatus.Success || preview && outcome.Lines.Count == 0)
            {
                ExitOcr();
                ShowSnack(OcrService.Feedback(outcome.Status == OcrStatus.Success ? OcrStatus.Empty : outcome.Status, 0));
                return;
            }
            if (preview)
            {
                var selection = new OcrSelection(outcome, ExitOcr, new Size(frame.W, frame.H));
                _ocrSelection = selection;
                _ocrBar!.Child = selection.Toolbar;
                selection.TextPane.Width = 284;
                Grid.SetColumn(selection.TextPane, 2);
                _editingSurface!.Children.Add(selection.TextPane);
                selection.View.HorizontalAlignment = HorizontalAlignment.Left;
                selection.View.VerticalAlignment = VerticalAlignment.Top;
                _viewGrid.Children.Add(selection.View);
                PositionOcrSelection();
                if (IsActive) selection.View.Focus();
            }
            else
            {
                var text = OcrService.Normalize(outcome.Text);
                bool copied = await ClipboardService.SetTextAsync(text);
                if (_userClosed) return;
                if (copied) ShowOutputSuccess(copy: true, OcrService.Feedback(OcrStatus.Success, text.Length));
                else ShowSnack(Loc.T(K.Common.ClipboardUnavailable));
            }
            Trace.Log($"ocr ok {outcome.Text.Length} chars");
        }
        catch (Exception ex)
        {
            Trace.Log($"ocr failed: {ex.Message}");
            if (Stale()) return;
            ExitOcr();
            ShowSnack(Loc.T(K.Common.RecognitionFailed));
        }
        finally { if (!preview) _directOcrBusy = false; }
    }

    Border BeginOcr()
    {
        CaptureToast.DismissCurrent();
        if (_playing) TogglePlay();
        _ocrBar = new Border
        {
            Child = new TextBlock
            {
                Text = Loc.T(K.Common.RecognizeText2), Foreground = Theme.TextBrush,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            },
        };
        Grid.SetRow(_ocrBar, 1);
        _root!.Children.Add(_ocrBar);
        SetOcrControls(true);
        if (IsActive) Focus();
        return _ocrBar;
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
        foreach (var (button, command, _, _) in _workspaceButtons)
            if (command != null && command != "ocr" && !command.StartsWith("zoom-", StringComparison.Ordinal))
                button.IsEnabled = !active;
        _ocrButton!.BorderBrush = active ? Theme.AccentBrush : Theme.StrokeSoftBrush;
        if (_sel != null) RedrawAnns();
    }
}
