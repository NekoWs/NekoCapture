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
            next = next == "flow" && _settingsPages.ContainsKey(_flowReturnPage) ? _flowReturnPage : page.Parent;
        }
        return path;
    }

    private void NavigateSettings(string id, bool animate, Action<StackPanel>? afterLayout = null)
    {
        id = ResolveSettingsPage(id);
        if (id == _currentSettingsPage && !SettingsSearchActive && afterLayout == null) return;
        SaveSettingsScroll();
        ClearSettingsSearchText();
        ClosePalettePickers();
        CloseTrayIconPopup();
        var page = _settingsPages[id];
        _settingsTrail.Clear();
        if (IsDetailPage(id)) _settingsTrail.AddRange(CanonicalSettingsPath(id));
        else _settingsLastTab[page.Root] = id;
        _currentSettingsPage = id; _cat = page.Category;
        if (_settingsTabChips.Count > 0 && ReferenceEquals(SettingsTabIds(), _settingsTabIds))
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
        else if (_settingsTrail.Count > 1) NavigateSettings(_settingsTrail[^2], true);
        else return false;
        return true;
    }

    private void RefreshSettingsPageTitle(bool animate = false, int direction = 0)
    {
        if (_displayedSettingsBody?.Tag is not string id || !_settingsPages.TryGetValue(id, out var page)) return;
        string title = page.Label;
        if (!string.Equals(_settingsHeader.Text, title, StringComparison.Ordinal))
            _settingsTitleVisual.SetTitle(title, animate, direction);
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
        _flowReturnPage = _currentSettingsPage.StartsWith("binding:", StringComparison.Ordinal) ? _currentSettingsPage : "behaviors";
        _behaviorFlow = flowId; _behaviorPath.Clear();
        NavigateSettings("flow", true);
    }

    private void BuildSharedBehaviorList(StackPanel panel)
    {
        foreach (var flow in _settings.Current.Gestures.Graph.Flows)
            panel.Children.Add(BuildBehaviorOverviewEntry(flow));
    }

    private void AddSettingsBehavior() => CreateSettingsBehavior(null);

    private void CreateSettingsBehavior(GestureBindingDto? binding)
    {
        var flow = new BehaviorFlow(); _settings.Current.Gestures.Graph.Flows.Add(flow);
        if (binding != null) SetBindingBehavior(binding, flow.Id);
        CommitBehaviorGraph();
        if (_displayedSettingsBody is { Tag: "behaviors" } list)
            list.Children.Add(BuildBehaviorOverviewEntry(flow));
        OpenSettingsFlow(flow.Id);
    }

    /// <summary>详情页：从列表点进去的那几页，靠面包屑回去，不进页内分页条。</summary>
    /// <param name="id">页标识。</param>
    /// <returns>是详情页返回 true。</returns>
    private static bool IsDetailPage(string id) =>
        id == "flow" || id.StartsWith("binding:", StringComparison.Ordinal);
}
