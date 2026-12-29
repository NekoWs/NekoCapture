using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>页内路径、滚动位置与共享行为入口。</summary>
public sealed partial class SettingsWindow
{
    private StackPanel GetSettingsBody(string id)
    {
        if (_settingsBodies.TryGetValue(id, out var existing)) return existing;
        var body = new StackPanel { Margin = new Thickness(24, 6, 16, 16), Visibility = Visibility.Collapsed, Tag = id };
        _settingsPages[id].Build(body);
        _settingsBodies[id] = body; _settingsHost.Children.Add(body);
        return body;
    }

    private List<string> CanonicalSettingsPath(string id)
    {
        var path = new List<string>();
        string? next = id;
        while (next != null && _settingsPages.TryGetValue(next, out var page) && !path.Contains(next))
        {
            path.Insert(0, next);
            next = next is "flow" or "new-behavior" && _settingsPages.ContainsKey(_flowReturnPage) ? _flowReturnPage : page.Parent;
        }
        return path;
    }

    private void NavigateSettings(string id, bool animate, Action<StackPanel>? afterLayout = null)
    {
        id = ResolveSettingsPage(id);
        if (id == _currentSettingsPage && !SettingsSearchActive && afterLayout == null) return;
        if (_currentSettingsPage == "presets") _presetWarning?.Children.Clear();
        if (id != "flow" && (_currentSettingsPage == "flow" || _currentSettingsPage == "search" && _settingsSearchReturn == "flow"))
        {
            _behaviorUndo.Clear();
            _behaviorRedo.Clear();
        }
        SaveSettingsScroll();
        ClearSettingsSearchText();
        CloseSettingsPopups();
        var page = _settingsPages[id];
        _settingsTrail.Clear();
        if (IsDetailPage(id)) _settingsTrail.AddRange(CanonicalSettingsPath(id));
        else _settingsLastTab[page.Root] = id;
        _currentSettingsPage = id; _cat = page.Category;
        if (_settingsTabGroup is { } group && ReferenceEquals(SettingsTabIds(), group.Ids))
        {
            PaintSettingsTabs(animate);
            PlaceTabIndicator(animate);
        }
        PaintSettingsNavigation();
        SwitchSettingsPage(page, animate, PrepareBody, afterLayout);

        StackPanel PrepareBody()
        {
            if (!_settingsBodies.TryGetValue(id, out var body)) return GetSettingsBody(id);
            if (id == "hotkeys") RebuildHotkeys();
            else if (id == "overview") { body.Children.Clear(); BuildSettingsOverview(body); }
            else if (id.StartsWith("binding:", StringComparison.Ordinal)) RefreshSettingsBindingDetail();
            else if (id == "flow") RenderBehaviors();
            else if (id == "behaviors") { body.Children.Clear(); BuildSharedBehaviorList(body); }
            else if (id == "tray") { body.Children.Clear(); BuildTrayPage(body); }
            return body;
        }
    }

    private void SaveSettingsScroll()
    {
        // 等待布局时滚动条仍可能持有上一页的值。
        if (_displayedSettingsBody?.Tag is string id && id != "search" && !_settingsScrollPending)
            _settingsScroll[id] = _settingsScroller.VerticalOffset;
    }

    private bool GoBackInSettings()
    {
        if (SettingsSearchActive) _settingsSearchBox.Clear();
        else if (_currentSettingsPage == "flow" && _behaviorPath.Count > 1)
            NavigateBehaviorPath(_behaviorPath.Count - 1);
        else if (_settingsTrail.Count > 1) NavigateSettings(_settingsTrail[^2], true);
        else return false;
        return true;
    }

    private void RefreshSettingsPageTitle(bool animate = true)
    {
        if (_displayedSettingsBody?.Tag is not string id || !_settingsPages.TryGetValue(id, out var page)) return;
        string title = page.Label;
        _settingsTitleVisual.SetTitle(title, animate && _settingsTitleVisual.IsLoaded);
        _settingsHeader.ToolTip = IsDetailPage(id) ? title : null;
    }

    private void RenderSettingsBreadcrumbs(bool animate = false)
    {
        double fromHeight = _settingsCrumbHost.Visibility == Visibility.Visible ? _settingsCrumbHost.ActualHeight : 0;
        _settingsCrumbs.Children.Clear();
        bool visible = _settingsTrail.Count > 1 && !SettingsSearchActive;
        if (!visible) { AnimateSettingsBreadcrumbs(false, fromHeight, animate); return; }
        void Link(string title, string id, bool back = false)
        {
            var button = Fluent.Ui(new Button { Content = title, Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(1), Foreground = Theme.TextDimBrush,
                Padding = new Thickness(7, 4, 7, 4), FontSize = 12, MaxWidth = 250 });
            if (back)
            {
                button.Content = Fluent.Vector("back", 14, Theme.TextDimBrush);
                button.ToolTip = title;
                System.Windows.Automation.AutomationProperties.SetName(button, title);
            }
            button.Click += (_, _) => NavigateSettings(id, true);
            _settingsCrumbs.Children.Add(button);
        }
        Link(Loc.T(K.SettingsNavigation.Back), _settingsTrail[^2], back: true);
        for (int i = 0; i < _settingsTrail.Count - 1; i++)
        {
            if (i > 0)
            {
                var arrow = Fluent.Vector("chevron-right", 10, Theme.TextDimBrush);
                arrow.Margin = new Thickness(5, 0, 5, 0); arrow.VerticalAlignment = VerticalAlignment.Center;
                _settingsCrumbs.Children.Add(arrow);
            }
            string id = _settingsTrail[i];
            Link(_settingsPages[id].Label, id);
        }
        AnimateSettingsBreadcrumbs(true, fromHeight, animate);
    }

    private void OpenSettingsFlow(string flowId)
    {
        if (_settings.Current.Gestures.Graph.Flow(flowId) == null) return;
        if (_currentSettingsPage is not ("flow" or "new-behavior"))
            _flowReturnPage = _currentSettingsPage.StartsWith("binding:", StringComparison.Ordinal) || _currentSettingsPage == "tray"
                ? _currentSettingsPage : "behaviors";
        StartBehaviorEdit();
        _behaviorFlow = flowId;
        _settingsScroll.Remove("flow");
        var cfg = _settings.Current.Gestures;
        if (cfg.Bindings.FirstOrDefault(b => "binding:" + b.Id == _flowReturnPage && b.EntryId == flowId) is { } binding
            && cfg.Graph.Flow(flowId)?.Steps.FirstOrDefault() is { } first
            && cfg.BindingGraph(binding).Node(first) is { Action: GestureActions.Select } node)
            _behaviorPorts[first] = DefaultPort(node);
        if (_currentSettingsPage == "flow")
        {
            RenderBehaviors();
            _settingsScroller.ScrollToTop();
        }
        else NavigateSettings("flow", true);
    }

    private void BuildSharedBehaviorList(StackPanel panel)
    {
        var config = _settings.Current.Gestures;
        var index = new BehaviorEditing(config);
        var intro = WorkflowNote(Loc.T(K.Behaviors.Intro));
        intro.Margin = new Thickness(2, 0, 2, 12);
        panel.Children.Add(intro);
        _settingsAddBehavior.IsEnabled = config.Graph.Flows.Count < BehaviorGraph.MaxFlows;
        if (!_settingsAddBehavior.IsEnabled) panel.Children.Add(WorkflowNote(Loc.T(K.Behaviors.TooLarge), true));
        foreach (var flow in config.Graph.Flows)
            panel.Children.Add(BuildBehaviorOverviewEntry(flow, index));
    }

    private void AddSettingsBehavior() => CreateSettingsBehavior(null);

    private void CreateSettingsBehavior(GestureBindingDto? binding)
    {
        _flowReturnPage = binding == null ? "behaviors" : "binding:" + binding.Id;
        _settingsScroll.Remove("new-behavior");
        NavigateSettings("new-behavior", true);
    }

    private void BuildBehaviorChooser(StackPanel panel)
    {
        var body = new StackPanel();
        body.Children.Add(BehaviorTemplates(null));
        var blank = AboutButton(K.Behaviors.Blank);
        blank.HorizontalAlignment = HorizontalAlignment.Left;
        blank.Margin = new Thickness(0, 14, 0, 2);
        blank.Tag = "behavior-blank";
        blank.Click += (_, _) => AddBehavior(null);
        body.Children.Add(blank);
        panel.Children.Add(AboutCard(body));
    }

    private void AddBehavior(BehaviorTemplate? template)
    {
        var cfg = _settings.Current.Gestures;
        if (cfg.Graph.Flows.Count >= BehaviorGraph.MaxFlows || template?.Fits(cfg.Graph) == false)
        {
            NoticeToast.Show(Loc.T(K.Behaviors.TooLarge));
            return;
        }
        var binding = cfg.Bindings.FirstOrDefault(b => "binding:" + b.Id == _flowReturnPage);
        var flow = new BehaviorFlow();
        cfg.Graph.Flows.Add(flow);
        if (binding != null) SetBindingBehavior(binding, flow.Id);
        var empty = template == null ? null : CaptureEditForNewBehavior();
        if (template?.Apply(cfg.Graph, flow) == true) flow.Name = cfg.UniqueFlowName(flow.Name, flow);
        CommitBehaviorGraph();
        OpenSettingsFlow(flow.Id);
        if (empty == null) return;
        _behaviorUndo.Add(empty);
        _undoBehavior!.IsEnabled = true;
    }

    /// <summary>详情页：从列表点进去的那几页，靠面包屑回去，不进页内分页条。</summary>
    /// <param name="id">页标识。</param>
    /// <returns>是详情页返回 true。</returns>
    private static bool IsDetailPage(string id) =>
        id is "flow" or "new-behavior" || id.StartsWith("binding:", StringComparison.Ordinal);
}
