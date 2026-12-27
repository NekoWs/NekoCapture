using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NekoCapture.Core;
using NekoCapture.Encoding;

namespace NekoCapture.Overlays;

/// <summary>编辑器和桌面共用的原图选字、上方工具栏与可收起的全文区。</summary>
internal sealed class OcrSelection
{
    string _text;
    readonly Func<string, Task<bool>> _copyText;
    readonly Action _exit;
    readonly TextBlock _status;
    readonly Button _selectAll, _copy, _copyAll, _toggle;
    readonly ProgressBar _progress;
    Button? _feedback;
    (string Text, int Revision)? _copying;
    bool _pending;
    readonly TextBox _fullText;
    bool _syncing;
    int _revision;

    /// <summary>覆盖原图的文字命中层。</summary>
    internal OcrImageView View { get; }

    /// <summary>随可用宽度收缩的选字操作栏。</summary>
    internal Viewbox Toolbar { get; }

    /// <summary>按需展开的右侧全文区。</summary>
    internal Border TextPane { get; }

    /// <summary>全文区显隐改变时通知需要手动定位的宿主。</summary>
    internal event Action? TextPaneChanged;

    /// <summary>创建独立的选区和复制反馈状态。</summary>
    /// <param name="document">当前帧的识别结果。等待识别时只提供原图或尺寸。</param>
    /// <param name="exit">退出当前选字层。</param>
    /// <param name="sourceSize">复用宿主画面时的帧像素尺寸。</param>
    /// <param name="zoom">桌面预览的缩放操作组。</param>
    /// <param name="copyText">剪贴板写入操作，默认通过剪贴板服务执行。</param>
    internal OcrSelection(OcrOutcome document, Action exit, Size? sourceSize = null,
        FrameworkElement? zoom = null, Func<string, Task<bool>>? copyText = null)
    {
        _text = document.Text;
        _pending = document.Status == OcrStatus.Empty;
        _exit = exit;
        _copyText = copyText ?? (text => ClipboardService.SetTextAsync(text));
        View = new OcrImageView(document, sourceSize);
        AutomationProperties.SetName(View, Loc.T(K.Capture.SelectTextOnImage));
        _fullText = Fluent.Ui(new TextBox
        {
            IsReadOnly = true, IsReadOnlyCaretVisible = true, IsInactiveSelectionHighlightEnabled = true,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Theme.WindowBgSolidBrush, BorderBrush = Theme.StrokeFieldBrush,
            BorderThickness = new Thickness(1), FontSize = 14, Padding = new Thickness(10),
            Foreground = Theme.TextBrush,
        });
        var label = new TextBlock { Text = Loc.T(K.OcrResult.FullText), Foreground = Theme.TextBrush,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 1, 4, 9) };
        AutomationProperties.SetLabeledBy(_fullText, label);
        DockPanel.SetDock(label, Dock.Top);
        TextPane = new Border
        {
            Visibility = Visibility.Collapsed, Background = Theme.PanelBgSolidBrush, Padding = new Thickness(10),
            BorderBrush = Theme.StrokeBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Child = new DockPanel { Children = { label, _fullText } },
        };
        _fullText.IsKeyboardFocusWithinChanged += (_, _) =>
            _fullText.BorderBrush = _fullText.IsKeyboardFocusWithin ? Theme.AccentBrush : Theme.StrokeFieldBrush;
        _fullText.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            _syncing = true;
            try { View.SelectRange(_fullText.SelectionStart, _fullText.SelectionStart + _fullText.SelectionLength); }
            finally { _syncing = false; }
        };
        View.SelectionChanged += () => { SyncText(); RefreshSelection(); };

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Fluent.Vector("recognize-text", 20, Theme.AccentBrush);
        icon.Margin = new Thickness(9, 0, 7, 0);
        row.Children.Add(icon);
        _status = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center, FontSize = 13, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _progress = Fluent.Ui(new ProgressBar
        {
            Height = 3, Margin = new Thickness(0, 0, 14, 3), VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
        });
        row.Children.Add(new Grid { Width = Loc.IsEnglish ? 158 : 104, Children = { _status, _progress } });
        _selectAll = AddButton(K.Common.SelectAll);
        _selectAll.Click += (_, _) => View.SelectAll();
        _copy = AddButton(K.Capture.CopySelection);
        _copy.Click += async (_, _) => await Copy(View.SelectedText, _copy);
        _copyAll = AddButton(K.Capture.CopyAll);
        _copyAll.Click += async (_, _) => await Copy(_text, _copyAll);
        _toggle = AddButton(K.OcrResult.ToggleText);
        _toggle.Click += (_, _) => ToggleText();
        if (zoom != null) row.Children.Add(zoom);
        row.Children.Add(new Border { Background = Theme.StrokeBrush, Width = 1, Height = 18, Margin = new Thickness(5, 0, 5, 0) });
        var close = Fluent.VectorButton("close", Loc.T(K.OcrResult.Exit), 36, 17);
        close.Focusable = true;
        close.Click += (_, _) => _exit();
        row.Children.Add(close);
        Toolbar = new Viewbox
        {
            StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Border
            {
                Background = Theme.PanelBgSolidBrush, BorderBrush = Theme.StrokeBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Padding = new Thickness(5, 2, 5, 2), Child = row,
            },
        };
        AutomationProperties.SetAutomationId(Toolbar, "ocr-toolbar");
        if (!_pending) InstallMenus();
        RefreshState();

        Button AddButton(Str name)
        {
            var button = Fluent.Ui(new Button
            {
                Content = Loc.T(name), Height = 36, Padding = new Thickness(13, 0, 13, 0), FontSize = 14,
                Margin = new Thickness(2), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
                Background = Theme.PanelBgSolidBrush,
            });
            AutomationProperties.SetName(button, Loc.T(name));
            var style = new Style(typeof(Button));
            style.Triggers.Add(new Trigger { Property = Button.IsPressedProperty, Value = true,
                Setters = { new Setter(UIElement.OpacityProperty, 0.64) } });
            style.Triggers.Add(new Trigger { Property = UIElement.IsEnabledProperty, Value = false,
                Setters = { new Setter(UIElement.OpacityProperty, 0.4) } });
            button.Style = style;
            row.Children.Add(button);
            return button;
        }
    }

    /// <summary>同一帧完成识别，原位启用选字和复制。</summary>
    /// <param name="document">带有文字位置的识别结果。</param>
    internal void Complete(OcrOutcome document)
    {
        if (!_pending) return;
        _pending = false;
        _text = document.Text;
        View.SetDocument(document);
        InstallMenus();
        RefreshState();
    }

    void RefreshState()
    {
        _progress.IsIndeterminate = _pending;
        _progress.Visibility = _pending ? Visibility.Visible : Visibility.Collapsed;
        _selectAll.IsEnabled = _toggle.IsEnabled = _copyAll.IsEnabled = !_pending;
        RefreshToggle();
        RefreshSelection(repaint: true);
    }

    void ToggleText()
    {
        bool show = TextPane.Visibility != Visibility.Visible;
        TextPane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        RefreshToggle();
        TextPaneChanged?.Invoke();
        if (show)
        {
            SyncText();
            if (Toolbar.IsVisible) _fullText.Focus();
        }
        else if (Toolbar.IsVisible) View.Focus();
    }

    void RefreshToggle()
    {
        bool show = TextPane.Visibility == Visibility.Visible;
        _toggle.Foreground = show ? new SolidColorBrush(Fluent.AccentTextOn(Theme.WindowBgSolid)) : Theme.TextBrush;
        _toggle.Background = show ? Theme.WindowBgSolidBrush : Theme.PanelBgSolidBrush;
        _toggle.BorderBrush = show ? Theme.AccentBrush : Brushes.Transparent;
    }

    /// <summary>随宿主主题调整强调色对比度，并重绘选字层。</summary>
    internal void RefreshTheme()
    {
        RefreshToggle();
        RefreshSelection(repaint: true);
        View.InvalidateVisual();
    }

    void SyncText()
    {
        if (_syncing || TextPane.Visibility != Visibility.Visible) return;
        _syncing = true;
        try
        {
            if (_fullText.Text.Length == 0) _fullText.Text = _text;
            _fullText.Select(View.SelectionStart, View.SelectedLength);
            int line = _fullText.GetLineIndexFromCharacterIndex(View.SelectionStart);
            if (line >= 0 && (line < _fullText.GetFirstVisibleLineIndex() || line > _fullText.GetLastVisibleLineIndex()))
                _fullText.ScrollToLine(line);
        }
        finally { _syncing = false; }
    }

    void RefreshSelection(bool repaint = false)
    {
        _revision++;
        if (_feedback != null)
        {
            _feedback.Content = AutomationProperties.GetName(_feedback);
            _feedback = null;
            repaint = true;
        }
        bool selected = View.SelectedLength > 0;
        if (repaint || _copy.IsEnabled != selected)
        {
            _copy.IsEnabled = selected;
            MarkCopyAction(_copy, selected);
            MarkCopyAction(_copyAll, !selected && !_pending);
        }
        _selectAll.BorderBrush = selected && View.SelectedLength == _text.Length ? Theme.AccentBrush : Brushes.Transparent;
        _status.Foreground = _pending || selected ? Theme.TextBrush : Theme.TextDimBrush;
        _status.Text = _pending ? Loc.T(K.OcrResult.Recognizing)
            : selected ? Loc.F(K.Capture.SelectedCharacters, View.SelectedLength) : Loc.T(K.OcrResult.DragToSelect);
        _status.ToolTip = selected || _pending ? _status.Text : Loc.T(K.Capture.SelectTextOnImage);
    }

    static void MarkCopyAction(Button button, bool primary)
    {
        button.Background = primary ? Theme.AccentBrush : Theme.PanelBgSolidBrush;
        button.Foreground = primary ? new SolidColorBrush(Fluent.OnAccentColor(Theme.Accent)) : Theme.TextBrush;
    }

    async Task Copy(string text, Button button)
    {
        if (_pending || text.Length == 0 || text == _copying?.Text) return;
        RefreshSelection();
        int revision = _revision;
        _copying = (text, revision);
        bool copied;
        try
        {
            var write = _copyText(text);
            if (!write.IsCompleted && await Task.WhenAny(write, Task.Delay(300)) != write && revision == _revision)
            {
                _status.Text = Loc.T(K.OcrResult.Copying);
                _status.ToolTip = Loc.T(K.Common.CopyingClipboard);
            }
            copied = await write;
        }
        catch (Exception error)
        {
            Trace.Log($"OCR copy failed: {error.GetType().Name}");
            copied = false;
        }
        finally { if (_copying?.Revision == revision) _copying = null; }
        if (revision != _revision) return;
        _feedback = button;
        button.Background = copied ? Theme.SuccessBrush : Theme.DangerBrush;
        button.Foreground = new SolidColorBrush(Fluent.OnAccentColor(copied ? Theme.Success : Theme.Danger));
        var icon = Fluent.Vector(copied ? "check" : "close", 20);
        button.Content = new Grid { Children = {
            new TextBlock { Text = AutomationProperties.GetName(button), Visibility = Visibility.Hidden }, icon,
        } };
        if (Toolbar.IsVisible && SystemParameters.ClientAreaAnimation)
            icon.BeginAnimation(UIElement.OpacityProperty, Fluent.NavigationMotion(0, 1, Fluent.Motion.QuickMs));
        _status.Foreground = copied ? Theme.SuccessBrush : Theme.DangerBrush;
        _status.Text = Loc.T(copied ? K.Common.Copied : K.OcrResult.CopyFailed);
        _status.ToolTip = copied ? _status.Text : Loc.T(K.Common.ClipboardUnavailable);
        if (!Toolbar.IsVisible) return;
        await Task.Delay(Fluent.Motion.OutputFeedbackHoldMs);
        if (revision == _revision && Toolbar.IsVisible) RefreshSelection();
    }

    /// <summary>优先处理选字键位，避免宿主同时复制图像或关闭编辑器。</summary>
    /// <param name="mods">当前修饰键。</param>
    /// <param name="key">当前主键。</param>
    /// <param name="repeat">是否由长按产生的连发。</param>
    /// <returns>是否已消费按键。</returns>
    internal bool HandleKey(ModifierKeys mods, Key key, bool repeat = false)
    {
        if (mods == ModifierKeys.Control && key == Key.C)
        {
            if (!repeat) _ = Copy(View.SelectedText, _copy);
        }
        else if (mods == ModifierKeys.Control && key == Key.A) View.SelectAll();
        else if (mods == ModifierKeys.Shift && key is Key.Left or Key.Right && !_fullText.IsKeyboardFocusWithin)
            View.ExtendSelection(key == Key.Right);
        else if (key == Key.Escape)
        {
            bool dragging = View.IsMouseCaptured;
            if (dragging) View.ReleaseMouseCapture();
            if (dragging || View.SelectedLength > 0) View.SelectRange(0, 0);
            else if (TextPane.Visibility == Visibility.Visible) ToggleText();
            else _exit();
        }
        else return false;
        return true;
    }

    void InstallMenus()
    {
        var menu = Fluent.Ui(new ContextMenu());
        var copy = new MenuItem { Header = Loc.T(K.Capture.CopySelection) };
        copy.Click += async (_, _) => await Copy(View.SelectedText, _copy);
        var all = new MenuItem { Header = Loc.T(K.Capture.CopyAll) };
        all.Click += async (_, _) => await Copy(_text, _copyAll);
        var select = new MenuItem { Header = Loc.T(K.Common.SelectAll) };
        select.Click += (_, _) => View.SelectAll();
        menu.Items.Add(copy); menu.Items.Add(all); menu.Items.Add(new Separator()); menu.Items.Add(select);
        menu.Opened += (_, _) => copy.IsEnabled = View.SelectedLength > 0;
        View.ContextMenu = menu;

        // 在文本框的类处理程序前接管复制，键盘与菜单共用剪贴板服务。
        CommandManager.AddPreviewExecutedHandler(TextPane, async (_, e) =>
        {
            if (e.Command != ApplicationCommands.Copy) return;
            e.Handled = true;
            await Copy(_fullText.SelectedText, _copy);
        });
        CommandManager.AddPreviewCanExecuteHandler(TextPane, (_, e) =>
        {
            if (e.Command != ApplicationCommands.Copy) return;
            e.Handled = true;
            e.CanExecute = _fullText.SelectionLength > 0;
        });
        var textMenu = Fluent.Ui(new ContextMenu());
        textMenu.Items.Add(new MenuItem
        {
            Header = Loc.T(K.Common.Copy), Command = ApplicationCommands.Copy, CommandTarget = _fullText,
        });
        textMenu.Items.Add(new MenuItem
        {
            Header = Loc.T(K.Common.SelectAll), Command = ApplicationCommands.SelectAll, CommandTarget = _fullText,
        });
        _fullText.ContextMenu = textMenu;
    }
}
