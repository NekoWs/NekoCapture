using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>捕获列表、类型筛选与按需预览。</summary>
internal sealed partial class CaptureHistoryWindow : Window
{
    private readonly CaptureHistory _history;
    private readonly SettingsService _settings;
    private readonly Func<CapturedSequence, Task<bool>> _openEditor;
    private readonly ObservableCollection<Row> _rows = [];
    private readonly ListBox _list;
    private readonly ComboBox _filter;
    private readonly Button _save, _copy, _edit, _cancel;
    private readonly TextBlock _message, _status;
    private readonly Grid _listSurface = new();
    private readonly Border _stage;
    private readonly StackPanel _emptyActions;
    private readonly Image _preview = new() { Stretch = Stretch.Uniform };
    private readonly Image _outgoingPreview = new() { Stretch = Stretch.Uniform };
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CaptureHistory.Entry? _selection;
    private CancellationTokenSource? _operation;
    private int _previewRequest, _listTransition;
    private bool _previewRunning, _refreshing, _allowClose;

    /// <summary>退场动画是否已开始。</summary>
    internal bool IsClosing { get; private set; }
    /// <summary>完成退场并关闭时结束。</summary>
    internal Task WhenClosed => _closed.Task;

    /// <summary>建立窗口结构，媒体读取推迟到选中后。</summary>
    /// <param name="history">共享档案目录。</param>
    /// <param name="settings">窗口主题和格式默认值来源。</param>
    /// <param name="openEditor">打开对应捕获编辑器的入口。</param>
    internal CaptureHistoryWindow(CaptureHistory history, SettingsService settings, Func<CapturedSequence, Task<bool>> openEditor)
    {
        _history = history;
        _settings = settings;
        _openEditor = openEditor;
        Title = Loc.T(K.Actions.OpenHistoryLabel);
        FontSize = 14;
        Width = 810;
        Height = Math.Min(560, SystemParameters.WorkArea.Height - 36);
        MinWidth = 590;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        UseLayoutRounding = true;
        Fluent.BorderlessNative(this, resizeBorder: 6);
        WindowChrome.GetWindowChrome(this)!.CaptionHeight = Fluent.TitleBarHeight;
        var (titleBar, close) = Fluent.VectorTitleBar("timer", Title, Loc.T(K.Common.Close));
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        close.Click += (_, _) => Close();

        _filter = Fluent.Ui(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 8) });
        _filter.ItemsSource = new[] { Loc.T(K.History.AllTypes), Loc.T(K.Common.Capture), Loc.T(K.Common.Recording) };
        _filter.SelectedIndex = 0;
        AutomationProperties.SetName(_filter, Loc.T(K.History.Filter));

        _list = Fluent.Ui(new ListBox { ItemsSource = _rows, ItemTemplate = RowTemplate() });
        AutomationProperties.SetName(_list, Title);
        _message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 16, 10, 0) };
        var left = new DockPanel { Margin = new Thickness(0, 0, 14, 0) };
        DockPanel.SetDock(_filter, Dock.Top);
        left.Children.Add(_filter);
        _listSurface.Children.Add(_list);
        _listSurface.Children.Add(_message);
        _remove = ActionButton(K.History.Remove, RequestRemovalAsync);
        _remove.Margin = new Thickness(0, 8, 0, 0);
        DockPanel.SetDock(_remove, Dock.Bottom);
        left.Children.Add(_remove);
        var imageLayer = new Grid { Margin = new Thickness(12), ClipToBounds = true };
        imageLayer.Children.Add(_outgoingPreview);
        imageLayer.Children.Add(_preview);
        _emptyActions = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
            Tag = "history-empty-controls" };
        _emptyActions.Children.Add(new TextBlock { Text = Loc.T(K.History.Setup), FontSize = 15,
            Foreground = Theme.TextBrush, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) });
        foreach (var (label, page) in new[] { (K.Common.ScreenshotHistory, "screenshot-history"),
                     (K.Common.RecordingHistory, "recording-history") })
        {
            var link = Fluent.RoundButton(Loc.T(label), Theme.CardBg, Theme.Text, 14, true);
            link.FontSize = 14;
            link.Background = Theme.CardBgBrush;
            link.Foreground = Theme.TextBrush;
            link.BorderThickness = new Thickness(1);
            link.BorderBrush = Theme.StrokeFieldBrush;
            link.Tag = "history-settings:" + page;
            link.HorizontalAlignment = HorizontalAlignment.Center;
            link.Margin = new Thickness(0, 4, 0, 4);
            link.Click += (_, _) => SettingsWindow.ShowOrFocus(page);
            _emptyActions.Children.Add(link);
        }
        imageLayer.Children.Add(_emptyActions);
        _stage = new Border { CornerRadius = new CornerRadius(12), Child = imageLayer };
        _status = new TextBlock { Margin = new Thickness(0, 4, 0, 4), MinHeight = 20, MaxHeight = 42,
            TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis };
        _save = ActionButton(K.Common.SaveAs, SaveSelectedAsync);
        _copy = ActionButton(K.Common.Copy, CopySelectedAsync);
        _edit = ActionButton(K.History.OpenEditor, EditSelectedAsync);
        _list.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left || !_edit.IsEnabled || e.OriginalSource is not DependencyObject source
                || ItemsControl.ContainerFromElement(_list, source) is not ListBoxItem { IsSelected: true }) return;
            e.Handled = true;
            _ = EditSelectedAsync();
        };
        left.Children.Add(_listSurface);

        _edit.ToolTip = _save.ToolTip = _list.ToolTip = Loc.T(K.History.Shortcuts);
        AutomationProperties.SetHelpText(_list, Loc.T(K.History.Shortcuts));
        _status.Style = new Style(typeof(TextBlock))
        {
            Triggers = { new Trigger { Property = TextBlock.TextProperty, Value = "",
                Setters = { new Setter(VisibilityProperty, Visibility.Collapsed) } } },
        };
        _status.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = _status });
        _cancel = ActionButton(K.Common.Cancel, () => { _operation?.Cancel(); return Task.CompletedTask; });
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(_save);
        actions.Children.Add(_copy);
        actions.Children.Add(_edit);
        actions.Children.Add(_cancel);
        var right = new DockPanel();
        var removal = BuildRemovalPrompt();
        DockPanel.SetDock(removal, Dock.Bottom);
        right.Children.Add(removal);
        DockPanel.SetDock(actions, Dock.Bottom);
        DockPanel.SetDock(_status, Dock.Bottom);
        right.Children.Add(actions);
        right.Children.Add(_status);
        right.Children.Add(_stage);
        var content = new Grid { Margin = new Thickness(16, 14, 16, 14) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(225) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        content.Children.Add(left);
        content.Children.Add(right);
        var shell = new DockPanel();
        DockPanel.SetDock(titleBar, Dock.Top);
        shell.Children.Add(titleBar);
        shell.Children.Add(content);
        Content = shell;

        _filter.SelectionChanged += (_, _) => FadeEntries();
        _list.SelectionChanged += (_, _) => { if (!_refreshing) SelectEntry(); };
        PreviewKeyDown += OnKeyDown;
        SourceInitialized += (_, _) => ApplyCaptureAffinity();
        Closing += BeginClose;
        Closed += (_, _) =>
        {
            IsClosing = true;
            _history.Changed -= OnHistoryChanged;
            _settings.Changed -= OnSettingsChanged;
            Theme.Changed -= Paint;
            _operation?.Cancel();
            _closed.TrySetResult();
        };
        _history.Changed += OnHistoryChanged;
        _settings.Changed += OnSettingsChanged;
        Theme.Changed += Paint;
        Paint();
        Fluent.PopupEnter(this);
        ContentRendered += (_, _) =>
        {
            if (IsClosing) return;
            Fluent.CascadeIn([left, _stage, actions]);
            if (IsActive && _list.SelectedItem != null && (!IsKeyboardFocusWithin || IsKeyboardFocused))
                (_list.ItemContainerGenerator.ContainerFromItem(_list.SelectedItem) as ListBoxItem)?.Focus();
        };
        RefreshEntries();
    }

    /// <summary>配合宿主退出直接释放窗口和操作。</summary>
    internal void CloseImmediately()
    {
        _allowClose = true;
        Close();
    }

    private void BeginClose(object? sender, CancelEventArgs e)
    {
        if (_allowClose || IsClosing) return;
        e.Cancel = true;
        IsClosing = true;
        _operation?.Cancel();
        Dispatcher.BeginInvoke(() => { if (!_closed.Task.IsCompleted) Fluent.CloseWithFade(this); }, DispatcherPriority.Normal);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_filter.IsDropDownOpen)
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            if (_removalTarget != null) CancelRemoval();
            else if (_operation != null) _operation.Cancel();
            else Close();
        }
        else if (_filter.IsDropDownOpen || e.Key == Key.ImeProcessed) return;
        else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None && _remove.IsEnabled && _list.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            if (!e.IsRepeat) _ = RequestRemovalAsync();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None && _edit.IsEnabled && _list.IsKeyboardFocusWithin)
        {
            e.Handled = true;
            if (!e.IsRepeat) _ = EditSelectedAsync();
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control && _save.IsEnabled)
        {
            e.Handled = true;
            if (!e.IsRepeat) _ = SaveSelectedAsync();
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _copy.IsEnabled)
        {
            e.Handled = true;
            if (!e.IsRepeat) _ = CopySelectedAsync();
        }
    }

    private void Paint()
    {
        Background = Theme.WindowBgSolidBrush;
        _stage.Background = Theme.NavBgBrush;
        _message.Foreground = _status.Foreground = Theme.TextDimBrush;
        Resources["CaptureListText"] = Theme.TextBrush.CloneCurrentValue();
        Resources["CaptureListDetail"] = Theme.TextDimBrush.CloneCurrentValue();
        _removalText.Foreground = Theme.TextBrush;
        foreach (var button in new[] { _save, _copy, _edit, _cancel, _remove, _keep, _confirmRemoval })
        {
            button.Foreground = Theme.TextBrush;
            button.Background = Theme.CardBgBrush;
            button.BorderBrush = Theme.StrokeFieldBrush;
        }
    }

    private void OnSettingsChanged()
    {
        ApplyCaptureAffinity();
        RefreshEntries();
    }

    private void ApplyCaptureAffinity()
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (Fluent.CaptureSelfAllowed)
            Native.Win32.SetWindowDisplayAffinity(hwnd, Native.Win32.WDA_NONE);
        else Fluent.ExcludeFromCapture(hwnd);
    }

    private void OnHistoryChanged()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (IsVisible && _rows.Count == 0) FadeEntries();
            else RefreshEntries();
        }));
    }

    private void FadeEntries()
    {
        if (IsClosing) return;
        if (!IsVisible) { RefreshEntries(); return; }
        int generation = ++_listTransition;
        var hide = new DoubleAnimation(_listSurface.Opacity, 0, TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs / 2))
        {
            EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn)
        };
        hide.Completed += (_, _) =>
        {
            if (IsClosing || generation != _listTransition) return;
            RefreshEntries();
            _listSurface.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1,
                TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs))
            {
                EasingFunction = Fluent.Motion.ElegantEase()
            });
        };
        _listSurface.BeginAnimation(OpacityProperty, hide);
    }

    private void RefreshEntries()
    {
        if (IsClosing) return;
        int filter = _filter.SelectedIndex;
        var entries = _history.Entries.Where(entry => filter == 0 || (entry.Video == null ? filter == 1 : filter == 2)).ToArray();
        _refreshing = true;
        var selected = _selection;
        var ids = entries.Select(entry => entry.Id).ToHashSet();
        for (int i = _rows.Count - 1; i >= 0; i--)
            if (!ids.Contains(_rows[i].Entry.Id)) _rows.RemoveAt(i);
        for (int i = 0; i < entries.Length; i++)
            if (i >= _rows.Count || _rows[i].Entry.Id != entries[i].Id) _rows.Insert(i, new Row(entries[i]));
        _list.SelectedItem = _rows.FirstOrDefault(row => row.Entry.Id == selected?.Id) ?? _rows.FirstOrDefault();
        _refreshing = false;
        _message.Visibility = entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var settings = _settings.Current;
        string summary = RetentionHint(settings, filter);
        _message.Text = !_history.Ready ? Loc.T(K.History.Loading) :
            summary.Length > 0 ? summary + Environment.NewLine + Loc.T(K.History.Awaiting) :
            Loc.T(filter == 1 ? K.History.NoShots : filter == 2 ? K.History.NoClips : K.History.EnableHint);
        _emptyActions.Visibility = _history.Ready && entries.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectEntry();
    }

    private void SelectEntry()
    {
        var row = _list.SelectedItem as Row;
        string copy = Loc.T(row?.Entry.Video == null ? K.Common.Copy : K.Common.CopyRecording);
        _copy.Content = copy;
        _copy.ToolTip = Loc.T(K.History.Shortcuts);
        AutomationProperties.SetName(_copy, copy);
        if (_selection == row?.Entry) { UpdateButtons(); return; }
        _removalTarget = null;
        _selection = row?.Entry;
        UpdateButtons();
        _status.Text = "";
        _previewRequest++;
        if (!_previewRunning) _ = UpdatePreviewAsync();
    }

    private async Task UpdatePreviewAsync()
    {
        _previewRunning = true;
        try
        {
            while (!IsClosing)
            {
                int request = _previewRequest;
                var entry = _selection;
                BitmapSource? image = null;
                try
                {
                    if (entry != null) image = await BackgroundWork.Run(() => _history.ReadPreview(entry));
                }
                catch (Exception error) { Trace.Log("capture archive preview: " + error); }
                if (IsClosing) break;
                if (request != _previewRequest) continue;
                TransitionPreview(image);
                if (entry != null && image == null && _operation == null)
                    _status.Text = Loc.T(K.History.ReadFailed);
                break;
            }
        }
        finally { _previewRunning = false; }
    }

    private void TransitionPreview(BitmapSource? image)
    {
        if (_preview.Source == null && image == null) return;
        double from = _preview.Opacity;
        _outgoingPreview.Source = _preview.Source;
        _preview.Source = image;
        var duration = TimeSpan.FromMilliseconds(Fluent.Motion.QuickMs);
        var fade = new DoubleAnimation(0, 1, duration) { EasingFunction = Fluent.Motion.ElegantEase() };
        _preview.BeginAnimation(OpacityProperty, fade);
        var exit = new DoubleAnimation(from, 0, duration) { EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn) };
        int request = _previewRequest;
        exit.Completed += (_, _) => { if (request == _previewRequest) _outgoingPreview.Source = null; };
        _outgoingPreview.BeginAnimation(OpacityProperty, exit);
    }

    private static Button ActionButton(Str label, Func<Task> action)
    {
        var button = Fluent.Ui(new Button
        {
            Content = Loc.T(label), FontSize = 14, Padding = new Thickness(9, 7, 9, 7),
            MinHeight = 34, MinWidth = 68, Margin = new Thickness(0, 0, 8, 0)
        });
        button.Click += async (_, _) => await action();
        return button;
    }

    private static DataTemplate RowTemplate()
    {
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Row.Title)));
        title.SetValue(TextBlock.FontSizeProperty, 15.0);
        title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        title.SetResourceReference(TextBlock.ForegroundProperty, "CaptureListText");
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Row.Detail)));
        detail.SetValue(TextBlock.FontSizeProperty, 14.0);
        detail.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        detail.SetValue(TextBlock.MarginProperty, new Thickness(0, 3, 0, 0));
        detail.SetResourceReference(TextBlock.ForegroundProperty, "CaptureListDetail");
        stack.AppendChild(title);
        stack.AppendChild(detail);
        return new DataTemplate { VisualTree = stack };
    }

    private sealed class Row(CaptureHistory.Entry entry)
    {
        /// <summary>本行描述的条目。</summary>
        internal CaptureHistory.Entry Entry => entry;
        /// <summary>按本地时区显示的捕获时间。</summary>
        public string Title => entry.Created.LocalDateTime.ToString("G", CultureInfo.CurrentCulture);
        /// <summary>捕获类型、原始像素尺寸和录制时长。</summary>
        public string Detail => string.Join(" · ", entry.Video is { } video
            ? [Loc.T(K.Common.Recording), $"{entry.Width} × {entry.Height}", FormatDuration(video.DurationMs)]
            : [Loc.T(K.Common.Capture), $"{entry.Width} × {entry.Height}"]);

        private static string FormatDuration(double milliseconds)
        {
            long seconds = (long)Math.Clamp(milliseconds / 1000, 0, long.MaxValue / 1000);
            return $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}";
        }
    }
}
