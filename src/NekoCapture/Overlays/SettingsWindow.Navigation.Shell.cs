using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>设置窗口的侧栏、搜索与内容区。</summary>
public sealed partial class SettingsWindow
{
    private readonly Dictionary<string, Button> _settingsNav = new();
    private Border _selBar = null!;
    private string? _settingsNavHover;
    private string? _settingsIndicatorRoot;
    private Grid _settingsHost = null!;
    private ScrollViewer _settingsScroller = null!;
    private Border _settingsHeadingHost = null!;
    private Grid _settingsHeading = null!;
    private TextBlock _settingsHeader = null!;
    private SettingsTitleVisual _settingsTitleVisual = null!;
    private TextBlock _settingsSummary = null!;
    private Button _settingsAddBehavior = null!;
    private WrapPanel _settingsCrumbs = null!;
    private Border _settingsCrumbHost = null!;
    private TextBox _settingsSearchBox = null!;

    /// <summary>左侧导航的分类及其顺序。</summary>
    private static readonly (string Id, Str Title, string Icon)[] SettingsNavRoots =
    {
        ("overview", K.SettingsNavigation.Overview, "home"),
        ("hotkeys", K.Settings.Hotkeys, "keyboard"),
        ("tray", K.Tray.Title, "tray"),
        ("capture", K.Common.Capture, "crop"),
        ("record", K.Common.Recording, "video"),
        ("appearance", K.Common.Appearance, "palette"),
        ("system", K.Settings.System, "settings"),
        ("about", K.About.Title, "info"),
    };

    private FrameworkElement BuildSettingsShell()
    {
        var dock = new DockPanel { UseLayoutRounding = true };
        var (bar, close) = Fluent.VectorTitleBar("crop", Loc.T(K.Common.Settings), Loc.T(K.Common.Close));
        close.Click += (_, _) => Fluent.CloseWithFade(this);
        System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        DockPanel.SetDock(bar, Dock.Top); dock.Children.Add(bar);
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        var side = new DockPanel { Margin = new Thickness(12, 14, 10, 10) };
        var search = BuildSettingsSearchBox(); DockPanel.SetDock(search, Dock.Top); side.Children.Add(search);
        var nav = new StackPanel();
        foreach (var (id, title, iconId) in SettingsNavRoots)
        {
            var button = NavigationButton(id, Loc.T(title), iconId);
            button.Click += (_, _) => NavigateSettings(_settingsLastTab.GetValueOrDefault(id, SettingsLanding[id]), true);
            button.MouseEnter += (_, _) => { _settingsNavHover = id; PaintSettingsNavigation(); };
            button.MouseLeave += (_, _) => { _settingsNavHover = null; PaintSettingsNavigation(); };
            _settingsNav[id] = button; nav.Children.Add(button);
        }
        var navLayers = new Grid(); navLayers.Children.Add(nav);
        var indicatorLayer = new Canvas { IsHitTestVisible = false };
        _selBar = new Border { Width = 3, Height = 18, CornerRadius = new CornerRadius(2), Background = Theme.AccentBrush };
        Canvas.SetLeft(_selBar, 5); indicatorLayer.Children.Add(_selBar); navLayers.Children.Add(indicatorLayer);
        var navFrame = new Border { Child = navLayers, Background = Theme.NavBgBrush, CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Top };
        var navScroll = new ScrollViewer { Content = navFrame, Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Fluent.OverlayScroll(navScroll);
        side.Children.Add(navScroll); layout.Children.Add(side);
        var divider = new Border { Background = Theme.StrokeSoftBrush }; Grid.SetColumn(divider, 1); layout.Children.Add(divider);
        var right = new DockPanel();
        _settingsCrumbs = new WrapPanel { Margin = new Thickness(0, 11, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        _settingsCrumbHost = new Border { Child = _settingsCrumbs, Margin = new Thickness(24, 0, 24, 0),
            Visibility = Visibility.Collapsed, ClipToBounds = true };
        DockPanel.SetDock(_settingsCrumbHost, Dock.Top); right.Children.Add(_settingsCrumbHost);
        _settingsHeader = new TextBlock { FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = Theme.TextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis };
        System.Windows.Automation.AutomationProperties.SetHeadingLevel(_settingsHeader, System.Windows.Automation.AutomationHeadingLevel.Level1);
        _settingsSummary = new TextBlock { FontSize = 12, Foreground = Theme.TextDimBrush,
            Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap };
        _settingsTitleVisual = new SettingsTitleVisual(_settingsHeader);
        var titleLayer = new Grid { Children = { _settingsHeader, _settingsTitleVisual } };
        var headingText = new StackPanel();
        headingText.Children.Add(titleLayer); headingText.Children.Add(_settingsSummary);
        _settingsHeading = new Grid { VerticalAlignment = VerticalAlignment.Top };
        _settingsHeading.ColumnDefinitions.Add(new ColumnDefinition());
        _settingsHeading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _settingsHeading.Children.Add(headingText);
        _settingsAddBehavior = TriggerAddButton(K.Behaviors.Add, "settings-new-behavior", AddSettingsBehavior, primary: true);
        _settingsAddBehavior.HorizontalAlignment = HorizontalAlignment.Right;
        _settingsAddBehavior.VerticalAlignment = VerticalAlignment.Center;
        _settingsAddBehavior.Margin = new Thickness(12, 0, 0, 0);
        _settingsAddBehavior.Visibility = Visibility.Collapsed;
        Grid.SetColumn(_settingsAddBehavior, 1);
        _settingsHeading.Children.Add(_settingsAddBehavior);
        _settingsHeadingHost = new Border
        {
            Child = _settingsHeading, Margin = new Thickness(24, 16, 24, 10), ClipToBounds = true,
        };
        DockPanel.SetDock(_settingsHeadingHost, Dock.Top); right.Children.Add(_settingsHeadingHost);
        _settingsTabs = new WrapPanel { VerticalAlignment = VerticalAlignment.Top };
        _settingsTabIndicator = new SelectionHighlight(10);
        _settingsTabCanvas = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        _settingsTabCanvas.Children.Add(_settingsTabIndicator);
        _settingsTabCanvas.Children.Add(_settingsTabs);
        _settingsTabRail = Fluent.TabRailFrame(_settingsTabCanvas);
        _settingsTabHost = new Border { Child = _settingsTabRail, Margin = new Thickness(24, 0, 24, 0),
            Height = 0, Visibility = Visibility.Collapsed, ClipToBounds = true };
        DockPanel.SetDock(_settingsTabHost, Dock.Top); right.Children.Add(_settingsTabHost);
        // 页签高度只随分组项与可用宽度变化；在 LayoutUpdated 中重新 Measure 会再安排一次布局。
        right.SizeChanged += (_, args) => { if (args.WidthChanged) AnimateSettingsTabStrip(animate: false); };
        _settingsTabs.LayoutUpdated += (_, _) => PlaceTabIndicator(_settingsTabIndicator.IsMoving);

        _settingsHost = new Grid { ClipToBounds = true };
        _settingsScroller = new ScrollViewer { Content = _settingsHost, Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(_settingsScroller, "SettingsContent");
        Fluent.OverlayScroll(_settingsScroller); right.Children.Add(_settingsScroller);
        Grid.SetColumn(right, 2); layout.Children.Add(right); dock.Children.Add(layout);
        if (_animateEntrance) _settingsHost.Loaded += PlayInitialEntrance;
        _repaint.Add(() => PaintSettingsNavigation(false));
        _repaint.Add(() => PaintSettingsTabs(false));
        return new Border { Background = Theme.WindowBgSolidBrush, BorderBrush = Theme.StrokeBrush, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Child = dock };

        void PlayInitialEntrance(object sender, RoutedEventArgs args)
        {
            _settingsHost.Loaded -= PlayInitialEntrance;
            if (!SystemParameters.ClientAreaAnimation || _displayedSettingsBody is not { } initial) return;
            _settingsTitleVisual.Enter();
            AnimateSettingsHeadingEntrance();
            if (_settingsTabHost.Visibility == Visibility.Visible)
                Fluent.FadeTabContent(_settingsTabRail, true, delayMs: Fluent.Motion.TitleEntranceDelayMs, initialOpacity: 0);
            Fluent.CascadeIn([search, navFrame], risePx: 4, itemMs: Fluent.Motion.PageRowEntranceMs);
            Fluent.CascadeRows(nav, risePx: 0, itemMs: Fluent.Motion.PageRowEntranceMs, leadMs: Fluent.Motion.TitleEntranceDelayMs);
            AnimatePageEntrance(initial, Fluent.Motion.PageEntranceDelayMs);
        }
    }

    /// <summary>左侧导航的一行：图标 + 页名，选中态由 <see cref="PaintSettingsNavigation"/> 统一刷。</summary>
    /// <param name="id">根标识，也是页内分页条的分组键。</param>
    /// <param name="title">当前语言的页名。</param>
    /// <param name="iconId">行首 SVG 图标标识。</param>
    /// <returns>可点的导航行。</returns>
    private Button NavigationButton(string id, string title, string iconId)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(15, 0, 10, 0) };
        var icon = Fluent.Vector(iconId, 16, new SolidColorBrush(Theme.TextDim)); icon.Width = 22;
        icon.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(icon);
        var label = new TextBlock { Text = title, Tag = "settings-page", VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0), FontSize = 13, Foreground = new SolidColorBrush(Theme.TextDim) };
        row.Children.Add(label);
        var button = Fluent.Ui(new Button { Content = row, Height = 38, Padding = new Thickness(0),
            Background = new SolidColorBrush(Theme.NavBg), BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1),
            FocusVisualStyle = null, HorizontalContentAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 1, 0, 1), Tag = id },
            animateHover: false);
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        button.IsKeyboardFocusedChanged += (_, _) =>
            button.BorderBrush = button.IsKeyboardFocused ? Theme.AccentBrush : Brushes.Transparent;
        return button;
    }

    private static Button SettingsSurfaceButton(object content, double radius = 10)
    {
        var template = Fluent.RoundedButtonTemplate(false);
        template.VisualTree.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        template.VisualTree.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
        template.VisualTree.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(BorderThicknessProperty));
        template.VisualTree.FirstChild.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        var button = Fluent.Ui(new Button { Content = content, Background = Theme.CardBgBrush, Foreground = Theme.TextBrush,
            BorderBrush = Theme.StrokeSoftBrush, BorderThickness = new Thickness(1), Padding = new Thickness(15),
            Cursor = Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Stretch, Template = template });
        Fluent.ChipHover(button);
        return button;
    }

    private Button SettingsEntry(string title, string summary, string iconId, Action open, bool compact = false)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        double gap = compact ? 10 : 14;
        var icon = Fluent.Vector(iconId, 16, Theme.TextDimBrush); icon.Margin = new Thickness(0, 0, gap, 0);
        icon.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(icon);
        var label = new StackPanel();
        label.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = Theme.TextBrush, TextWrapping = TextWrapping.Wrap });
        if (summary.Length > 0)
            label.Children.Add(new TextBlock { Text = summary, FontSize = 12, Foreground = Theme.TextDimBrush,
                Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(label, 1); row.Children.Add(label);
        var arrow = Fluent.Vector("chevron-right", 11, Theme.TextDimBrush); arrow.Margin = new Thickness(gap, 0, 0, 0);
        arrow.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(arrow, 2); row.Children.Add(arrow);
        var button = SettingsSurfaceButton(row); StyleSettingsCard(button);
        if (compact) button.Padding = new Thickness(12, 10, 12, 10);
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        button.Click += (_, _) => open();
        return button;
    }

    private Button SettingsPageEntry(string id, bool compact = false)
    {
        var page = _settingsPages[id];
        return SettingsEntry(page.Label, Loc.T(page.Summary), page.Icon, () => NavigateSettings(id, true), compact);
    }

    private void PaintSettingsNavigation(bool animate = true)
    {
        string root = _settingsPages.TryGetValue(_currentSettingsPage, out var current) ? current.Root : "overview";
        int ms = animate && IsLoaded ? Fluent.Motion.HoverMs : 0;
        foreach (var (id, button) in _settingsNav)
        {
            bool selected = id == root && !SettingsSearchActive;
            Color backing = Fluent.NavBacking(Theme.NavBg, selected, id == _settingsNavHover);
            TintColor((SolidColorBrush)button.Background, backing, ms);
            var row = (StackPanel)button.Content;
            TintColor((SolidColorBrush)((SvgIcon)row.Children[0]).Foreground, Fluent.NavInk(backing, selected, true), ms);
            TintColor((SolidColorBrush)((TextBlock)row.Children[1]).Foreground, Fluent.NavInk(backing, selected, false), ms);
        }
        int index = _settingsNav.Keys.ToList().IndexOf(root);
        _selBar.Visibility = SettingsSearchActive || index < 0 ? Visibility.Collapsed : Visibility.Visible;
        if (index < 0) return;
        if (_settingsIndicatorRoot == root) return;
        _settingsIndicatorRoot = root;
        double top = index * 40 + 11;
        double from = Canvas.GetTop(_selBar);
        Canvas.SetTop(_selBar, top);
        if (ms > 0 && double.IsFinite(from))
            _selBar.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(from, top, TimeSpan.FromMilliseconds(Fluent.Motion.StateMs))
                { FillBehavior = FillBehavior.Stop, EasingFunction = Fluent.Motion.ElegantEase() });
    }
}
