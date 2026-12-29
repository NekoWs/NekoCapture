using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NekoCapture.Core;
using NekoCapture.Encoding;

namespace NekoCapture.Overlays;

/// <summary>编辑器工作区：输出栏、上下文选项、工具栏、画布与状态。</summary>
public sealed partial class EditorWindow
{
    TextBlock? _titleLabel, _activeToolLabel, _contextHint, _dimensionsLabel;
    RollingTitle? _workspaceTitle, _activeToolTitle;
    TextBlock? _exportLabel;
    Button? _browseButton, _resetCropButton, _zoomButton, _cancelExportButton, _deleteSelectionButton;
    Border? _busyPanel;
    ProgressBar? _exportProgress;
    ContextMenu? _workspaceMenu;
    Grid? _editingSurface;
    Button? _ocrButton, _moreButton;
    bool MultiFrame => _seq.Frames.Count > 1;

    void BuildLayout()
    {
        var root = new Grid();
        for (int i = 0; i < 5; i++) root.RowDefinitions.Add(new RowDefinition
        { Height = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        _root = root;
        Content = root;
        var header = BuildHeader(out var identity, out var workspaceTitleHost);
        root.Children.Add(header);
        _toolsBar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        _activeToolLabel = WorkspaceLabel(Loc.T(K.Editor.Browse), 13);
        _activeToolLabel.FontWeight = FontWeights.SemiBold;
        _activeToolLabel.Foreground = Theme.TextBrush;
        _activeToolLabel.MinWidth = MeasureToolTitleWidth(_activeToolLabel);
        _activeToolTitle = new RollingTitle(_activeToolLabel);
        var activeToolTitleHost = new Grid
        {
            Margin = new Thickness(4, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { _activeToolLabel, _activeToolTitle },
        };
        _toolsBar.Children.Add(activeToolTitleHost);
        _contextHint = WorkspaceLabel(Loc.T(K.Editor.BrowseHint));
        _contextHint.Margin = new Thickness(4, 4, 8, 4);
        _toolsBar.Children.Add(_contextHint);
        BuildStyleOptions(_toolsBar);
        _resetCropButton = TextButton(K.Editor.ResetCrop, ResetCrop);
        _resetCropButton.Visibility = Visibility.Collapsed;
        _toolsBar.Children.Add(_resetCropButton);
        _deleteSelectionButton = TextButton(K.Commands.DeleteObjectName, DeleteSelected, "delete-object");
        _toolsBar.Children.Add(_deleteSelectionButton);
        _toolPanel = Panel(_toolsBar);
        _toolPanel.MinHeight = 48;
        Grid.SetRow(_toolPanel, 1);
        root.Children.Add(_toolPanel);

        var workspace = new Grid();
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var rail = WorkspacePanel(BuildToolRail(), new Thickness(5, 8, 5, 8));
        rail.BorderThickness = new Thickness(0, 0, 1, 0);
        workspace.Children.Add(rail);
        _viewGrid.ClipToBounds = true;
        _viewGrid.Children.Add(_view);
        _viewGrid.Children.Add(_canvas);
        _viewGrid.Children.Add(_cropLayer);
        _viewGrid.Children.Add(_textLayer);
        BuildSnack();
        var viewHost = new Border
        {
            Background = Theme.WindowBgSolidBrush,
            Child = _viewGrid, ClipToBounds = true,
        };
        Grid.SetColumn(viewHost, 1);
        workspace.Children.Add(viewHost);
        Grid.SetRow(workspace, 2);
        root.Children.Add(workspace);
        _editingSurface = workspace;
        if (MultiFrame)
        {
            _playPanel = Panel(BuildTimelinePanel());
            Grid.SetRow(_playPanel, 3);
            root.Children.Add(_playPanel);
        }
        _busyPanel = new Border
        {
            Child = BuildExportPanel(), Width = 360, Margin = new Thickness(14),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Background = Theme.PanelBgSolidBrush, BorderBrush = Theme.StrokeSoftBrush, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 5, 10, 5),
            Opacity = 0, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        Grid.SetRow(_busyPanel, 2);
        root.Children.Add(_busyPanel);
        var status = Panel(BuildStatusBar());
        status.BorderThickness = new Thickness(0);
        Grid.SetRow(status, 4);
        root.Children.Add(status);
        RefreshToolOptions();
        ContentRendered += AnimateWorkspaceEntrance;

        void AnimateWorkspaceEntrance(object? sender, EventArgs args)
        {
            ContentRendered -= AnimateWorkspaceEntrance;
            _workspaceEntered = true;
            if (SystemParameters.ClientAreaAnimation)
            {
                _workspaceTitle?.Enter();
                _activeToolTitle?.Enter();
            }
            var items = new List<FrameworkElement?>();
            AddItems(identity, workspaceTitleHost);
            AddItems(header.Child as Panel, identity);
            items.Add(rail.Child as FrameworkElement);
            AddItems(_toolsBar, activeToolTitleHost);
            AddItems(_playPanel?.Child as Panel);
            AddItems(status.Child as Panel);
            Fluent.CascadeIn(items, risePx: 6, itemMs: Fluent.Motion.QuickMs,
                budgetMs: Fluent.Motion.EditorEnterMs + Fluent.Motion.QuickMs);

            void AddItems(Panel? panel, FrameworkElement? exclude = null)
            {
                if (panel == null) return;
                foreach (var child in panel.Children.OfType<FrameworkElement>())
                    if (child != exclude && child.Visibility == Visibility.Visible) items.Add(child);
            }
        }
    }

    private static double MeasureToolTitleWidth(TextBlock label)
    {
        var space = new Size(double.PositiveInfinity, double.PositiveInfinity);
        string initial = label.Text;
        label.Measure(space);
        double width = Math.Max(62, label.DesiredSize.Width);
        foreach (var tool in ToolCatalog.Tools)
        {
            label.Text = Loc.T(tool.Tip);
            label.Measure(space);
            width = Math.Max(width, label.DesiredSize.Width);
        }
        label.Text = initial;
        return Math.Ceiling(width);
    }

    Border BuildHeader(out StackPanel identity, out Grid titleHost)
    {
        var grid = new Grid { MinHeight = 42 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        identity = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _titleLabel = WorkspaceLabel(Loc.T(MultiFrame ? K.Editor.VideoWorkspace : K.Editor.StillWorkspace), 15);
        _titleLabel.Foreground = Theme.TextBrush;
        _titleLabel.FontWeight = FontWeights.SemiBold;
        _workspaceTitle = new RollingTitle(_titleLabel);
        titleHost = new Grid
        {
            Margin = new Thickness(6, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center,
            Children = { _titleLabel, _workspaceTitle },
        };
        identity.Children.Add(titleHost);
        _undoBtn = CommandIcon("undo", K.Editor.Undo, "undo", UndoAnn);
        _redoBtn = CommandIcon("redo", K.Editor.Redo, "redo", RedoAnn);
        identity.Children.Add(_undoBtn);
        identity.Children.Add(_redoBtn);
        grid.Children.Add(identity);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        _ocrButton = TextButton(K.Common.RecognizeText, OcrCurrentFrame, "ocr");
        var ocrLabel = new TextBlock { Text = Loc.T(K.Common.RecognizeText), Margin = new Thickness(7, 0, 0, 0) };
        _ocrButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { Fluent.Vector("recognize-text", 17), ocrLabel },
        };
        _ocrButton.HorizontalAlignment = HorizontalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetAutomationId(_ocrButton, "editor-ocr");
        Grid.SetColumnSpan(_ocrButton, 2);
        grid.Children.Add(_ocrButton);
        var pin = CommandIcon("pin", K.Editor.PinToScreen, "pin-frame", PinCurrentFrame);
        actions.Children.Add(pin);
        var (copy, copyLabel) = OutputButton(K.Common.Copy, "copy", button =>
        {
            if (MultiFrame) ShowCopyMenu(button);
            else CopyEditorOutput();
        }, "commit", copy: true);
        actions.Children.Add(copy);
        var (save, saveLabel) = MultiFrame
            ? OutputButton(K.Editor.ExportRecording, "export", _ => SaveRecording(), "save-recording")
            : OutputButton(K.Common.Save, "save", _ => SaveFrame(), "save-frame");
        actions.Children.Add(save);
        var more = _moreButton = IconBtn("more", Loc.T(K.Editor.More));
        more.Click += (_, _) => ShowWorkspaceMenu(more);
        actions.Children.Add(more);
        var close = IconBtn("close", Loc.T(K.Common.Close));
        close.Click += (_, _) => RequestEditorClose();
        actions.Children.Add(close);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);
        var unlimited = new Size(double.PositiveInfinity, double.PositiveInfinity);
        _ocrButton.Measure(unlimited);
        actions.Measure(unlimited);
        double fullWidth = _ocrButton.DesiredSize.Width, actionsWidth = actions.DesiredSize.Width;
        double copyTextWidth = copyLabel.DesiredSize.Width;
        grid.SizeChanged += (_, _) =>
        {
            double space = grid.ActualWidth - 2 * actionsWidth;
            bool compact = space < fullWidth + 8;
            copyLabel.Visibility = space < 44 ? Visibility.Collapsed : Visibility.Visible;
            saveLabel.Visibility = space + 2 * copyTextWidth < 44 ? Visibility.Collapsed : Visibility.Visible;
            ocrLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            _ocrButton.Padding = new Thickness(compact ? 6 : 12, 0, compact ? 6 : 12, 0);
        };
        var header = Panel(grid);
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left) return;
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else try { DragMove(); } catch { }
            e.Handled = true;
        };
        RefreshUndo();
        return header;
    }

    FrameworkElement BuildToolRail()
    {
        var tools = new StackPanel();
        _browseButton = CommandIcon("pan", K.Editor.Browse, "tool.X", () => SetTool(Tool.Browse));
        _browseButton.Width = 38;
        _browseButton.Height = 32;
        _browseButton.Margin = new Thickness(4, 1, 4, 1);
        tools.Children.Add(_browseButton);
        for (int i = 0; i < ToolOrder.Length; i++)
        {
            var info = ToolCatalog.Tools[i];
            var tool = ToolOrder[i];
            if (i is 1 or 9) tools.Children.Add(new Border { Height = 8 });
            var button = CommandIcon(info.Icon, info.Tip, "tool." + info.Key, () => SetTool(tool));
            button.Width = 38;
            button.Height = 32;
            button.Margin = new Thickness(4, 1, 4, 1);
            _toolBtns.Add(button);
            tools.Children.Add(button);
        }
        var surface = new Grid();
        _toolSelection = new SelectionHighlight(10);
        surface.Children.Add(_toolSelection);
        surface.Children.Add(tools);
        tools.LayoutUpdated += (_, _) => PlaceToolSelection(_toolSelection.IsMoving);
        RefreshToolHighlight();
        var scroll = new ScrollViewer
        {
            Content = surface, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, 4, 0), Margin = new Thickness(0, 0, -4, 0),
            Tag = "editor-tool-scroll",
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly,
        };
        Fluent.OverlayScroll(scroll);
        scroll.Loaded += (_, _) => _highlightedTool?.BringIntoView();
        return scroll;
    }

    FrameworkElement BuildStatusBar()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _dimensionsLabel = WorkspaceLabel("");
        _dimensionsLabel.Margin = new Thickness(4, 0, 14, 0);
        grid.Children.Add(_dimensionsLabel);
        _hud.TextTrimming = TextTrimming.CharacterEllipsis;
        _hud.Margin = new Thickness(0);
        Grid.SetColumn(_hud, 1);
        grid.Children.Add(_hud);
        var handoff = BehaviorOutputRow();
        Grid.SetColumn(handoff, 2);
        grid.Children.Add(handoff);
        var zoom = new StackPanel { Orientation = Orientation.Horizontal };
        var zoomOut = TextButton(K.Commands.ZoomOutName, () => ZoomStep(1 / 1.25), "zoom-out");
        zoomOut.Content = Fluent.Vector("minus", 13); zoomOut.Padding = new Thickness(5, 0, 5, 0);
        _zoomButton = TextButton(K.Editor.FitView, ShowZoomMenu, "zoom-fit");
        _zoomButton.MinWidth = 66;
        var zoomIn = TextButton(K.Commands.ZoomInName, () => ZoomStep(1.25), "zoom-in");
        zoomIn.Content = Fluent.Vector("plus", 13); zoomIn.Padding = new Thickness(5, 0, 5, 0);
        foreach (var button in new[] { zoomOut, _zoomButton, zoomIn })
        { button.Height = 26; button.BorderThickness = new Thickness(0); zoom.Children.Add(button); }
        Grid.SetColumn(zoom, 3);
        grid.Children.Add(zoom);
        return grid;
    }

    FrameworkElement BuildExportPanel()
    {
        var grid = new Grid { Margin = new Thickness(4, 2, 4, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var status = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        _exportLabel = WorkspaceLabel(Loc.T(K.Editor.BuildingFilmStrip));
        _exportLabel.Margin = new Thickness(0, 0, 0, 6);
        _exportProgress = Fluent.Ui(new ProgressBar { Height = 3, Minimum = 0, Maximum = 100, Foreground = new SolidColorBrush(Theme.Accent) });
        status.Children.Add(_exportLabel);
        status.Children.Add(_exportProgress);
        grid.Children.Add(status);
        _cancelExportButton = TextButton(K.Editor.CancelExport, CancelExport);
        Grid.SetColumn(_cancelExportButton, 1);
        grid.Children.Add(_cancelExportButton);
        return grid;
    }

    void BuildSnack()
    {
        _snackText = new TextBlock { Foreground = Brushes.White, FontSize = 13, TextAlignment = TextAlignment.Center,
            MaxWidth = 440, TextWrapping = TextWrapping.Wrap };
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_snackText, System.Windows.Automation.AutomationLiveSetting.Polite);
        _snack = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x20, 0x22, 0x26)),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 8, 14, 8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(20), Opacity = 0, Visibility = Visibility.Collapsed,
            IsHitTestVisible = false, Child = _snackText,
        };
        _viewGrid.Children.Add(_snack);
    }

    void FitMinWidthToToolbar()
    {
        MinWidth = Math.Min(720, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(520, SystemParameters.WorkArea.Height);
    }
}
