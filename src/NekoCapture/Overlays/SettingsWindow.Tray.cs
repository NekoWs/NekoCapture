using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>托盘页：图标点击与右键菜单项在同一页内编辑，菜单行按住行体即可拖动排序。</summary>
public sealed partial class SettingsWindow
{
    /// <summary>菜单行的标记前缀：拖动排序按它从视觉顺序反查绑定。</summary>
    private const string TrayRowTag = "settings-tray-item:";

    private StackPanel? _trayMenuList;
    private Popup? _trayIconPopup;

    private void BuildTrayPage(StackPanel panel)
    {
        _hotClashSync.Clear();
        _hotBoxes.Clear();
        _triggerConflicts = _settings.Current.Gestures.ConflictOwners();
        var clicks = new StackPanel();
        clicks.Children.Add(TrayBehaviorRow(TriggerSources.TrayClick, K.Triggers.TrayClick));
        clicks.Children.Add(TrayBehaviorRow(TriggerSources.TrayDoubleClick, K.Triggers.TrayDoubleClick));
        panel.Children.Add(SectionHeader(Loc.T(K.Tray.ClickSection)));
        panel.Children.Add(SettingsCard(clicks));

        var heading = SectionHeader(Loc.T(K.Tray.MenuSection));
        heading.ToolTip = Loc.T(K.Tray.EditHint);
        panel.Children.Add(heading);
        _trayRecovery = new StackPanel();
        panel.Children.Add(_trayRecovery);
        ShowTriggerRecovery();
        _trayMenuList = new StackPanel();
        System.Windows.Automation.AutomationProperties.SetHelpText(_trayMenuList, Loc.T(K.Tray.EditHint));
        var menu = new StackPanel();
        menu.Children.Add(_trayMenuList);
        var add = TriggerAddButton(K.Triggers.AddMenuItem, "settings-tray-add", AddTrayMenuItem);
        add.IsEnabled = _settings.Current.Gestures.Graph.Flows.Count < BehaviorGraph.MaxFlows;
        if (!add.IsEnabled) menu.Children.Add(WorkflowNote(Loc.T(K.Behaviors.TooLarge), true));
        add.Margin = new Thickness(0, 6, 0, 0);
        menu.Children.Add(add);
        var card = SettingsCard(menu);
        panel.Children.Add(card);
        RenderTrayMenu();
    }

    /// <summary>单击或双击托盘图标要跑的行为：一个下拉即可，不必进触发详情。</summary>
    /// <param name="source">触发来源，用于找到那一条绑定。</param>
    /// <param name="label">这一行的名称。</param>
    /// <returns>可直接放进卡片的一行。</returns>
    private FrameworkElement TrayBehaviorRow(string source, Str label)
    {
        var rows = new StackPanel();
        var matches = _settings.Current.Gestures.Bindings.Where(item => item.Source == source).OrderBy(item => item.Priority).ToArray();
        if (matches.Length == 0) rows.Children.Add(TrayClickRow(source, label, null));
        foreach (var binding in matches) rows.Children.Add(TrayClickRow(source, label, binding));
        return rows;
    }

    private FrameworkElement TrayClickRow(string source, Str label, GestureBindingDto? binding)
    {
        var enabled = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        var edit = TrayBindingButton(() => binding);
        edit.IsEnabled = binding != null;
        var select = BindingTargetSelector();
        var combo = FlowCombo(binding?.EntryId ?? "", id =>
        {
            if (binding == null)
            {
                if (id.Length == 0) return;
                binding = new GestureBindingDto { Id = "user." + Guid.NewGuid().ToString("N"), Source = source };
                _settings.Current.Gestures.Bindings.Add(binding);
                edit.IsEnabled = true;
                edit.Tag = "tray-details:" + binding.Id;
                enabled.Content = EnableSwitch(binding, () => { });
            }
            select(binding, id);
            CommitHotkeys();
        });
        combo.Tag = "tray-action:" + source;
        if (binding != null) enabled.Content = EnableSwitch(binding, () => { });
        var controls = new DockPanel { HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(edit, Dock.Right); controls.Children.Add(edit);
        controls.Children.Add(enabled);
        controls.Children.Add(combo);
        var note = WorkflowNote("", true);
        void Paint()
        {
            note.Text = binding == null || !binding.Enabled || binding.EntryId.Length == 0 ? "" : BindingStatus(binding);
            note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            combo.Opacity = binding?.Enabled == false ? 0.65 : 1;
        }
        _hotClashSync.Add(Paint);
        Paint();
        return new StackPanel { Children = { LabeledRow(Loc.T(label), controls, Loc.T(K.Triggers.TargetHint)), note } };
    }

    private static bool IsTrayMenuItem(GestureBindingDto binding) => binding.Source == TriggerSources.TrayMenu;

    /// <summary>按设置重建菜单行：增删项与换图标顺序都走这里，行本身不带入场，节奏由页切换给。</summary>
    private void RenderTrayMenu()
    {
        CloseTrayIconPopup();
        if (_trayMenuList == null) return;
        _trayMenuList.Children.Clear();
        foreach (var binding in _settings.Current.Gestures.Bindings.Where(IsTrayMenuItem))
            _trayMenuList.Children.Add(TrayMenuItemRow(binding));
    }

    /// <summary>一条菜单项：图标、名称、行为与删除都在这一行里完成；按住行体可拖动改顺序。</summary>
    /// <param name="binding">这一条托盘菜单绑定。</param>
    /// <returns>一行。</returns>
    private FrameworkElement TrayMenuItemRow(GestureBindingDto binding)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var handle = TrayIconHandle(binding);
        handle.Margin = new Thickness(0, 0, 8, 0);
        grid.Children.Add(handle);

        var name = TrayMenuName(binding);
        Grid.SetColumn(name, 1); grid.Children.Add(name);

        var select = BindingTargetSelector();
        var behavior = FlowCombo(binding.EntryId, id =>
        {
            select(binding, id);
            CommitHotkeys();
            if (handle.Child is SvgIcon icon) icon.Icon = TrayMenuIcons.Resolve(_settings.Current.Gestures, binding);
            if (binding.Name.Length != 0) return;
            grid.Children.Remove(name);
            name = TrayMenuName(binding); Grid.SetColumn(name, 1); grid.Children.Add(name);
        });
        behavior.MaxWidth = 178;
        behavior.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(behavior, 2); grid.Children.Add(behavior);

        var edit = TrayBindingButton(() => binding);
        Grid.SetColumn(edit, 3); grid.Children.Add(edit);
        var remove = TrayDeleteButton(binding);
        Grid.SetColumn(remove, 4); grid.Children.Add(remove);

        var card = new Border
        {
            Child = grid,
            Tag = TrayRowTag + binding.Id,
            Background = Theme.RowBgBrush,
            BorderBrush = Theme.StrokeSoftBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 3, 6, 3),
            Cursor = Cursors.SizeAll,
            Margin = new Thickness(0, 2, 0, 2),
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        System.Windows.Automation.AutomationProperties.SetName(card, HotkeyDisplayName(binding));
        card.MouseLeftButtonDown += (_, e) => BeginTrayDrag(card, e);
        card.MouseMove += (_, e) => MoveTrayDrag(e);
        card.MouseLeftButtonUp += (_, e) => EndTrayDrag(e);
        card.LostMouseCapture += (_, _) => AbortTrayDrag(card);
        return card;
    }

    /// <summary>行首的图标按钮：点一下在指针下方弹出图标清单，选一枚即换。</summary>
    /// <param name="binding">这一条托盘菜单绑定。</param>
    /// <returns>可点的图标方块。</returns>
    private Border TrayIconHandle(GestureBindingDto binding)
    {
        var icon = Fluent.Vector(TrayMenuIcons.Resolve(_settings.Current.Gestures, binding), 16, Theme.TextBrush);
        var button = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(6), Background = Theme.CardBgBrush,
            BorderBrush = Theme.StrokeSoftBrush, BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand, Focusable = true, Child = icon,
            ToolTip = Loc.T(K.Triggers.MenuIcon),
        };
        Fluent.ApplyKeyboardFocus(button);
        Fluent.ChipHover(button);
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ShowTrayIconPopup(button, binding);
        };
        button.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            ShowTrayIconPopup(button, binding);
        };
        return button;
    }

    /// <summary>图标清单的小窗：贴在图标按钮下方，一格里一枚字形，首行是「跟随行为」。</summary>
    /// <param name="target">挂在哪个按钮下面。</param>
    /// <param name="binding">这一条托盘菜单绑定。</param>
    private void ShowTrayIconPopup(FrameworkElement target, GestureBindingDto binding)
    {
        CloseTrayIconPopup();
        var body = new StackPanel();
        var auto = Fluent.Ui(new Button
        {
            Content = Loc.T(K.Triggers.AutoIcon), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(2, 2, 2, 6), BorderThickness = new Thickness(1),
            BorderBrush = binding.MenuIcon.Length == 0 ? Theme.AccentBrush : Theme.StrokeSoftBrush,
            Tag = "settings-tray-icon:auto",
        });
        auto.Click += (_, _) => PickTrayIcon(binding, "");
        body.Children.Add(auto);
        var grid = new UniformGrid { Columns = 6 };
        foreach (var icon in TrayMenuIcons.All)
        {
            var cell = Fluent.Ui(new Button
            {
                Content = Fluent.Vector(icon.Icon, 17), ToolTip = Loc.T(icon.Label), Tag = "settings-tray-icon:" + icon.Id,
                Width = 36, Height = 36, Margin = new Thickness(2), Padding = new Thickness(4),
                BorderThickness = new Thickness(1),
                BorderBrush = icon.Id == binding.MenuIcon ? Theme.AccentBrush : Brushes.Transparent,
                Background = icon.Id == binding.MenuIcon ? Theme.RowBgBrush : Brushes.Transparent,
            });
            System.Windows.Automation.AutomationProperties.SetName(cell, Loc.T(icon.Label));
            cell.Click += (_, _) => PickTrayIcon(binding, icon.Id);
            grid.Children.Add(cell);
        }
        body.Children.Add(grid);
        var card = new Border
        {
            Background = Theme.CardBgBrush, BorderBrush = Theme.StrokeBrush, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(8),
            Child = body,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.35, Color = Colors.Black },
        };
        var popup = new Popup
        {
            Child = card, PlacementTarget = target, Placement = PlacementMode.Bottom, StaysOpen = false,
            AllowsTransparency = true,
        };
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        WireSettingsPopupEscape(popup);
        popup.Closed += (_, _) => { if (ReferenceEquals(_trayIconPopup, popup)) _trayIconPopup = null; };
        _trayIconPopup = popup;
        Fluent.OpenPopup(popup);
        auto.Focus();
    }

    /// <summary>选中一枚图标：只改这一行的字形，整页不重建，列表因此不会闪。</summary>
    /// <param name="binding">这一条托盘菜单绑定。</param>
    /// <param name="id">图标标识；空串选「跟随行为」。</param>
    private void PickTrayIcon(GestureBindingDto binding, string id)
    {
        if (_trayIconPopup is { } popup) DismissSettingsPopup(popup);
        binding.MenuIcon = id;
        CommitHotkeys();
        var row = _trayMenuList?.Children.OfType<Border>()
            .FirstOrDefault(item => (item.Tag as string) == TrayRowTag + binding.Id);
        if (row?.Child is Grid grid && grid.Children.OfType<Border>().FirstOrDefault() is { Child: SvgIcon icon })
            icon.Icon = TrayMenuIcons.Resolve(_settings.Current.Gestures, binding);
    }

    private void CloseTrayIconPopup()
    {
        var popup = _trayIconPopup;
        _trayIconPopup = null;
        if (popup != null) popup.IsOpen = false;
    }

    /// <summary>菜单项名称：点铅笔就地改名，回车或失焦落盘。</summary>
    /// <param name="binding">这一条托盘菜单绑定。</param>
    /// <returns>名称那一格。</returns>
    private FrameworkElement TrayMenuName(GestureBindingDto binding)
    {
        var host = new ContentControl { VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, ClipToBounds = true };
        void Show()
        {
            var row = new DockPanel();
            var rename = SettingsListAction("edit", K.Hotkeys.RenameThisHotkey, () =>
            {
                host.Content = RenameBox(HotkeyDisplayName(binding), value =>
                {
                    binding.Name = value.Trim(); CommitHotkeys(); Show();
                }, Show);
            });
            rename.Width = 22; rename.Height = 20; rename.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(rename, Dock.Right);
            row.Children.Add(rename);
            string title = HotkeyDisplayName(binding);
            row.Children.Add(new TextBlock
            {
                Text = title, ToolTip = title, FontSize = 15, Foreground = Theme.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                Opacity = binding.Enabled ? 1 : 0.6,
            });
            host.Content = row;
        }
        Show();
        return host;
    }

    /// <summary>删除一枚菜单项并立刻重排，右键菜单下次打开就是新内容。</summary>
    /// <param name="binding">要删的那一条。</param>
    /// <returns>图标按钮。</returns>
    private Button TrayDeleteButton(GestureBindingDto binding)
    {
        var button = SettingsListAction("trash", K.Settings.DeleteThisHotkey, () => DetachHotkeyAnimated(binding));
        button.Width = 24; button.Height = 22;
        button.Margin = new Thickness(8, 0, 0, 0);
        return button;
    }

    /// <summary>新建独立托盘菜单项并进入详情。</summary>
    private void AddTrayMenuItem()
    {
        if (_settings.Current.Gestures.Graph.Flows.Count >= BehaviorGraph.MaxFlows) return;
        GestureBindingDto? binding = null;
        _settings.Mutate(settings => binding = settings.Gestures.AddTrayMenu(settings.Gestures.UniqueFlowName(Loc.T(K.Triggers.NewMenuItem))));
        AppHost.Current.InstallHotkeys();
        if (binding != null) OpenSettingsBinding(binding);
    }

    /// <summary>行为下拉：只列共享行为入口，空串表示不执行。</summary>
    /// <param name="selected">当前行为标识。</param>
    /// <param name="save">选中后落盘。</param>
    /// <returns>可直接放进一行右侧的下拉框。</returns>
    private ComboBox FlowCombo(string selected, Action<string> save)
    {
        var combo = BehaviorEntryPicker(selected, save);
        combo.MinWidth = 118;
        combo.MaxWidth = 216;
        return combo;
    }

    private Button TrayBindingButton(Func<GestureBindingDto?> read)
    {
        var edit = SettingsListAction("chevron-right", K.SettingsNavigation.EditEntry, () =>
        {
            if (read() is { } binding) OpenSettingsBinding(binding);
        });
        edit.Margin = new Thickness(4, 0, 0, 0);
        edit.Tag = "tray-details:" + read()?.Id;
        return edit;
    }
}
