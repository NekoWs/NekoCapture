using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NekoCapture.Core;
using NekoCapture.Encoding;

namespace NekoCapture.Overlays;

/// <summary>并排显示原图选字与识别全文；消息模式显示识别反馈。</summary>
public sealed class OcrResultWindow : Window
{
    readonly OcrImageView? _view;

    /// <summary>打开非模态原图选字窗口。</summary>
    /// <param name="result">带原图和文字坐标的成功识别结果。</param>
    public static void Show(OcrOutcome result)
    {
        if (result.Image == null || result.Lines.Count == 0) { ShowMessage(Loc.T(K.Capture.NoTextRecognized)); return; }
        var window = new OcrResultWindow(result, null, text => ClipboardService.SetTextAsync(text));
        window.Show(); window.Activate();
    }

    /// <summary>打开识别反馈消息。</summary>
    /// <param name="message">待显示的短句。</param>
    public static void ShowMessage(string message)
    {
        var window = new OcrResultWindow(null, message, text => ClipboardService.SetTextAsync(text));
        window.Show(); window.Activate();
    }

    /// <summary>创建 OCR 结果或识别反馈窗口。</summary>
    /// <param name="result">识别结果，消息模式传入空值。</param>
    /// <param name="message">消息模式显示的短句。</param>
    /// <param name="copyText">将指定文字写入剪贴板的操作。</param>
    internal OcrResultWindow(OcrOutcome? result, string? message, Func<string, Task<bool>> copyText)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowInTaskbar = false; Topmost = true; Title = "NekoCapture OCR";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = result == null ? ResizeMode.NoResize : ResizeMode.CanResizeWithGrip;
        var area = SystemParameters.WorkArea;
        Width = result == null ? 400 : Math.Min(Math.Clamp(result.Value.Image!.PixelWidth + 350, 800, 1360), area.Width * 0.85);
        double fit = result == null ? 1 : Math.Min(1, Math.Max(1, (Width - 40) * 0.6) / result.Value.Image!.PixelWidth);
        Height = result == null ? 210 : Math.Min(Math.Clamp(result.Value.Image!.PixelHeight * fit + 100, 340, 760), area.Height * 0.85);
        if (result != null) { MinWidth = Math.Min(560, Width); MinHeight = Math.Min(340, Height); }
        var root = new Border { CornerRadius = new CornerRadius(12), Background = Theme.WindowBgSolidBrush,
            BorderBrush = Theme.StrokeBrush, BorderThickness = new Thickness(1) };
        var dock = new DockPanel();
        var (bar, close) = Fluent.TitleBar("\uE8C1", Loc.T(K.Common.RecognizeText), Loc.T(K.Common.Close));
        close.Click += (_, _) => Fluent.CloseWithFade(this);
        DockPanel.SetDock(bar, Dock.Top); dock.Children.Add(bar);
        if (result is { } document)
        {
            _view = new OcrImageView(document);
            BuildResultContent(dock, document, copyText);
        }
        else dock.Children.Add(new TextBlock { Text = message, FontSize = 14, Foreground = Theme.TextBrush,
            TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(28, 10, 28, 18),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        root.Child = dock; Content = root;
        Fluent.InstallCaptionDrag(this, close);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Fluent.CloseWithFade(this); } };
        Fluent.PopupEnter(this);
    }

    void BuildResultContent(DockPanel dock, OcrOutcome document, Func<string, Task<bool>> copyText)
    {
        var view = _view!;
        var scroll = new ScrollViewer { Content = view, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Theme.PanelBgSolidBrush,
            CanContentScroll = false };
        var panes = new Grid { Margin = new Thickness(14, 0, 14, 6) };
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        panes.Children.Add(scroll);
        var textPane = new DockPanel();
        Grid.SetColumn(textPane, 2);
        panes.Children.Add(textPane);
        string fullTextLabel = Loc.T(K.OcrResult.FullText);
        var label = new TextBlock { Text = fullTextLabel, Foreground = Theme.TextBrush, Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(label, Dock.Top); textPane.Children.Add(label);
        var fullText = Fluent.Ui(new TextBox
        {
            Text = document.Text,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Theme.PanelBgSolidBrush,
            Foreground = Theme.TextBrush,
            BorderBrush = Theme.StrokeFieldBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            FontSize = 14,
        });
        AutomationProperties.SetName(fullText, fullTextLabel);
        fullText.IsKeyboardFocusWithinChanged += (_, _) =>
            fullText.BorderBrush = fullText.IsKeyboardFocusWithin ? Theme.AccentBrush : Theme.StrokeFieldBrush;
        textPane.Children.Add(fullText);
        var footer = new DockPanel { Margin = new Thickness(14, 6, 14, 14), LastChildFill = true };
        var commands = new StackPanel { Orientation = Orientation.Horizontal };
        var copy = Fluent.RoundButton(Loc.T(K.Capture.CopySelection), Theme.Accent, Fluent.OnAccentColor(Theme.Accent), 12, true);
        copy.IsEnabled = false; copy.Opacity = 0.45; copy.Margin = new Thickness(0, 0, 8, 0);
        var all = Fluent.RoundButton(Loc.T(K.Capture.CopyAll), Theme.CardBg, Theme.Text, 12, true);
        commands.Children.Add(copy); commands.Children.Add(all);
        DockPanel.SetDock(commands, Dock.Right); footer.Children.Add(commands);
        var zoom = Fluent.Ui(new ComboBox { MinWidth = 88, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
        zoom.Items.Add(new ComboBoxItem { Content = Loc.T(K.Capture.FitImage), Tag = 0.0 });
        foreach (double value in new[] { 1.0, 1.5, 2.0, 3.0 })
            zoom.Items.Add(new ComboBoxItem { Content = value.ToString("P0"), Tag = value });
        DockPanel.SetDock(zoom, Dock.Left); footer.Children.Add(zoom);
        var status = new TextBlock { Text = Loc.T(K.Capture.SelectTextOnImage), Foreground = Theme.TextDimBrush,
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        footer.Children.Add(status); DockPanel.SetDock(footer, Dock.Bottom); dock.Children.Add(footer);
        dock.Children.Add(panes);
        ContentRendered += (_, _) => Fluent.CascadeIn([scroll, textPane, footer], risePx: 0);
        int statusGeneration = 0;
        bool textActive = false;
        string SelectedText() => textActive ? fullText.SelectedText : view.SelectedText;
        copy.Click += async (_, _) => await Copy(SelectedText());
        all.Click += async (_, _) => await Copy(document.Text);
        void RefreshZoom()
        {
            if (zoom.SelectedItem is not ComboBoxItem { Tag: double scale }) return;
            view.Zoom = scale > 0 ? scale : Math.Min(1, Math.Min(Math.Max(1, scroll.ViewportWidth - 2) / document.Image!.PixelWidth,
                Math.Max(1, scroll.ViewportHeight - 2) / document.Image.PixelHeight));
        }
        zoom.SelectionChanged += (_, _) => RefreshZoom();
        scroll.ScrollChanged += (_, e) =>
        {
            if (e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0) RefreshZoom();
        };
        void RefreshSelection()
        {
            statusGeneration++;
            int count = textActive ? fullText.SelectionLength : view.SelectedLength;
            copy.IsEnabled = count > 0;
            copy.Opacity = copy.IsEnabled ? 1 : 0.45;
            status.Text = count > 0 ? Loc.F(K.Capture.SelectedCharacters, count)
                : textActive ? "" : Loc.T(K.Capture.SelectTextOnImage);
        }
        view.GotKeyboardFocus += (_, _) => { textActive = false; RefreshSelection(); };
        fullText.GotKeyboardFocus += (_, _) => { textActive = true; RefreshSelection(); };
        view.SelectionChanged += () => { if (!textActive) RefreshSelection(); };
        fullText.SelectionChanged += (_, _) => { if (textActive) RefreshSelection(); };
        async Task Copy(string text)
        {
            if (text.Length == 0) return;
            int generation = ++statusGeneration;
            bool copied = await copyText(text);
            if (IsVisible && generation == statusGeneration)
                status.Text = Loc.T(copied ? K.Common.Copied : K.Common.ClipboardUnavailable);
        }
        PreviewKeyDown += async (_, e) =>
        {
            if (fullText.IsKeyboardFocusWithin || (Keyboard.Modifiers & ModifierKeys.Control) == 0 || e.Key != Key.C) return;
            e.Handled = true; await Copy(SelectedText());
        };
        var menu = Fluent.Ui(new ContextMenu { Background = Theme.PanelBgSolidBrush, Foreground = Theme.TextBrush });
        var menuCopy = new MenuItem { Header = Loc.T(K.Capture.CopySelection) };
        menuCopy.Click += async (_, _) => await Copy(view.SelectedText);
        var menuAll = new MenuItem { Header = Loc.T(K.Capture.CopyAll) };
        menuAll.Click += async (_, _) => await Copy(document.Text);
        var selectAll = new MenuItem { Header = Loc.T(K.Common.SelectAll) };
        selectAll.Click += (_, _) => view.SelectAll();
        menu.Items.Add(menuCopy); menu.Items.Add(menuAll); menu.Items.Add(new Separator()); menu.Items.Add(selectAll);
        menu.Opened += (_, _) => menuCopy.IsEnabled = view.SelectedLength > 0;
        view.ContextMenu = menu;
        // 在文本框的类处理程序之前接管复制，统一经剪贴板服务写入。
        CommandManager.AddPreviewExecutedHandler(textPane, async (_, e) =>
        {
            if (e.Command != ApplicationCommands.Copy) return;
            e.Handled = true;
            await Copy(fullText.SelectedText);
        });
        CommandManager.AddPreviewCanExecuteHandler(textPane, (_, e) =>
        {
            if (e.Command != ApplicationCommands.Copy) return;
            e.Handled = true;
            e.CanExecute = fullText.SelectionLength > 0;
        });
        var textMenu = Fluent.Ui(new ContextMenu { Background = Theme.PanelBgSolidBrush, Foreground = Theme.TextBrush });
        textMenu.Items.Add(new MenuItem
        {
            Header = Loc.T(K.Common.Copy), Command = ApplicationCommands.Copy, CommandTarget = fullText,
        });
        textMenu.Items.Add(new MenuItem
        {
            Header = Loc.T(K.Common.SelectAll), Command = ApplicationCommands.SelectAll, CommandTarget = fullText,
        });
        fullText.ContextMenu = textMenu;
        Loaded += (_, _) => { zoom.SelectedIndex = 0; RefreshZoom(); view.Focus(); };
    }
}
