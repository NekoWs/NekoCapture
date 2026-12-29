using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using NekoCapture.Capture;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>说明历史的保留范围，并在移除前锁定和确认具体条目。</summary>
internal sealed partial class CaptureHistoryWindow
{
    private readonly Button _remove;
    private readonly StackPanel _removalPrompt = new() { Tag = "history-removal", Visibility = Visibility.Collapsed };
    private readonly TextBlock _removalText = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
    private Button _keep = null!, _confirmRemoval = null!;
    private CaptureHistory.Entry? _removalTarget;
    private bool _removing;

    /// <summary>首次就绪和空历史仅列出当前筛选下实际开启的收集类型。</summary>
    /// <param name="settings">当前生效的开关和保留上限。</param>
    /// <param name="filter">全部为零，截图为一，录制为二。</param>
    /// <returns>按类型说明上限，没有启用的类型时返回空串。</returns>
    internal static string RetentionHint(AppSettings settings, int filter = 0)
    {
        bool shots = filter != 2 && settings.ScreenshotHistoryEnabled;
        bool clips = filter != 1 && settings.RecordingHistoryEnabled;
        if (shots && clips) return Loc.F(K.History.BothLimits, settings.ScreenshotHistoryLimit, settings.RecordingHistoryLimit);
        if (shots) return Loc.F(K.History.StillLimit, settings.ScreenshotHistoryLimit);
        return clips ? Loc.F(K.History.VideoLimit, settings.RecordingHistoryLimit) : "";
    }

    private StackPanel BuildRemovalPrompt()
    {
        _keep = ActionButton(K.Common.Cancel, () =>
        {
            CancelRemoval();
            return Task.CompletedTask;
        });
        _confirmRemoval = ActionButton(K.History.Confirm, ConfirmRemovalAsync);
        _removalPrompt.Children.Add(_removalText);
        _removalPrompt.Children.Add(new WrapPanel { Children = { _keep, _confirmRemoval } });
        return _removalPrompt;
    }

    private Task RequestRemovalAsync()
    {
        if (_selection is not { } entry || !_remove.IsEnabled || IsClosing) return Task.CompletedTask;
        _removalTarget = entry;
        _removalText.Text = Loc.F(K.History.ConfirmText, entry.Created.LocalDateTime.ToString("G", CultureInfo.CurrentCulture));
        UpdateButtons();
        if (IsActive) _keep.Focus();
        return Task.CompletedTask;
    }

    private void CancelRemoval()
    {
        _removalTarget = null;
        UpdateButtons();
        FocusSelection();
    }

    private void FocusSelection()
    {
        if (IsActive && _list.SelectedItem != null)
            (_list.ItemContainerGenerator.ContainerFromItem(_list.SelectedItem) as ListBoxItem)?.Focus();
    }

    private async Task ConfirmRemovalAsync()
    {
        if (_removalTarget is not { } target || !ReferenceEquals(target, _selection) || IsClosing || _removing) return;
        _removalTarget = null;
        _removing = true;
        _status.Text = Loc.T(K.History.Removing);
        UpdateButtons();
        bool removed = false;
        try { removed = await _history.RemoveAsync(target); }
        catch (Exception error) { Trace.Log("capture archive removal: " + error); }
        finally
        {
            _removing = false;
            if (!IsClosing)
            {
                RefreshEntries();
                if (!removed && ReferenceEquals(target, _selection)) _status.Text = Loc.T(K.History.RemoveFailed);
                FocusSelection();
            }
        }
    }
}
