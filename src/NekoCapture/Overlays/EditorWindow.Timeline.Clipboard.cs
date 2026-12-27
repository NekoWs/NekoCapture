using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>时间轴菜单与选段剪贴板操作。</summary>
public sealed partial class EditorWindow
{
    void Range_OpenMenu(object sender, MouseButtonEventArgs e)
    {
        if (_encoding || _rangeCanvas.IsMouseCaptured) return;
        var menu = BuildTimelineMenu();
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>为当前选段创建使用 Fluent 样式的时间轴菜单。</summary>
    /// <returns>在指针处展开的菜单。</returns>
    internal ContextMenu BuildTimelineMenu()
    {
        var menu = NewWorkspaceMenu(_rangeCanvas);
        menu.Placement = PlacementMode.MousePoint;
        var (a, b) = TrimRange;
        var reset = new MenuItem
        {
            Header = Loc.T(K.Editor.ClearTimelineSelection),
            IsEnabled = a != 0 || b != _seq.Frames.Count - 1,
        };
        reset.Click += (_, _) => ResetTrim();
        menu.Items.Add(reset);

        var copy = new MenuItem { Header = Loc.T(K.Common.Copy) };
        menu.Items.Add(copy);
        AddCopyFormats(copy.Items);
        return menu;
    }

    void ShowCopyMenu(FrameworkElement anchor)
    {
        if (_encoding || _userClosed) return;
        var menu = NewWorkspaceMenu(anchor);
        AddCopyFormats(menu.Items);
        menu.IsOpen = true;
    }

    void AddCopyFormats(ItemCollection items)
    {
        Add("GIF", K.Editor.CopyGifHint, () => CopyTimelineRecording(null));
        var mp4 = Add("MP4", K.Save.CheckingVideo, () => CopyTimelineRecording(VideoFormat.Mp4), false);
        var webm = Add("WebM", K.Save.CheckingVideo, () => CopyTimelineRecording(VideoFormat.WebM), false);
        Add(Loc.F(K.Editor.CurrentFrameFormat, "PNG"), K.Editor.CopyCurrentFrame, CopyCurrentFrame);
        _ = UpdateVideoItemsAsync();

        async Task UpdateVideoItemsAsync()
        {
            (bool Mp4, bool WebM) formats = default;
            try { formats = await SaveService.VideoFormatsAsync().ConfigureAwait(false); }
            catch (Exception error) { Trace.Log($"video format check: {error.GetType().Name}"); }
            if (Dispatcher.HasShutdownStarted) return;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (_userClosed) return;
                mp4.ToolTip = Loc.T(formats.Mp4 ? K.Editor.CopyMp4Hint : K.Editor.FfmpegNotFoundSoVideo);
                webm.ToolTip = Loc.T(formats.WebM ? K.Editor.CopyWebmHint : K.Editor.FfmpegNotFoundSoVideo);
                mp4.IsEnabled = formats.Mp4;
                webm.IsEnabled = formats.WebM;
            });
        }

        MenuItem Add(string label, Str hint, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, ToolTip = Loc.T(hint), IsEnabled = enabled };
            ToolTipService.SetShowOnDisabled(item, true);
            item.Click += (_, _) => action();
            items.Add(item);
            return item;
        }
    }

    async void CopyTimelineRecording(VideoFormat? format, bool saveCopy = false)
    {
        if (_encoding || _userClosed) return;
        ClearOutputFeedback(copy: true);
        var (a, b) = TrimRange;
        int index = Math.Clamp(_index - a, 0, b - a);
        string? path = format is { } video
            ? TempFiles.PathOf($"capture-{Guid.NewGuid():N}{(video == VideoFormat.Mp4 ? ".mp4" : ".webm")}")
            : null;
        bool handedOff = false;
        try
        {
            SaveService.SaveSelection? target = path == null ? null : new(path, 1);
            await StartEncodeAsync(format, target, async (sequence, gif) =>
            {
                SetExportProgress(Loc.T(K.Common.CopyingClipboard));
                var cancellation = _commitCts?.Token ?? default;
                handedOff = path != null;
                bool copied = path == null
                    ? await ClipboardService.SetCaptureAsync(sequence, gif!, index, cancellation)
                    : await ClipboardService.SetTemporaryRecordingFileAsync(path, cancellation);
                if (!copied) cancellation.ThrowIfCancellationRequested();
                if (_userClosed) return;
                if (copied)
                {
                    if (saveCopy) SaveService.MaybeSaveArtifact(sequence, gif);
                    ShowOutputSuccess(copy: true, Loc.T(K.Common.Copied));
                }
                else ShowSnack(Loc.T(K.Common.ClipboardUnavailable));
            }, clipboardCopy: true);
        }
        finally
        {
            if (path != null && !handedOff)
                await Task.Run(() => TempFiles.Drop(path));
        }
    }
}
