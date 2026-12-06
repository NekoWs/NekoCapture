using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>共享行为入口、动作卡片与逐层事件出口的编辑。</summary>
public sealed partial class SettingsWindow
{
    StackPanel? _behaviorPanel, _behaviorDetails, _behaviorDetailsHost;
    StackPanel? _behaviorHeader, _behaviorContent, _behaviorBranchContent;
    string _behaviorFlow = "";
    readonly List<string> _behaviorPath = new();
    readonly List<ChainEditor> _behaviorEditors = new();
    ChainEditor? _behaviorRootEditor;
    TabControl? _behaviorFlowTabs, _behaviorBranchTabs;
    (string Id, string Name)[] _behaviorTabEntries = Array.Empty<(string, string)>();
    string[] _behaviorRenderedPath = Array.Empty<string>();
    bool _behaviorTabSync;
    string _behaviorBranchNode = "", _behaviorBranchPort = "";

    void BuildBehaviors(StackPanel panel)
    {
        _behaviorPanel = panel;
        _behaviorHeader = new StackPanel();
        _behaviorContent = new StackPanel();
        panel.Children.Add(_behaviorHeader); panel.Children.Add(_behaviorContent);
        _behaviorFlowTabs = null;
        RenderBehaviors();
    }

    void RenderBehaviors()
    {
        if (_behaviorPanel == null || _behaviorHeader == null || _behaviorContent == null) return;
        var cfg = _settings.Current.Gestures;
        var graph = cfg.Graph;
        var flow = graph.Flow(_behaviorFlow) ?? graph.Flows.FirstOrDefault();
        _behaviorFlow = flow?.Id ?? "";
        RefreshSettingsPageTitle();
        var entries = graph.Flows.Select(entry => (entry.Id, cfg.FlowName(entry))).ToArray();
        if (_behaviorFlowTabs == null || !_behaviorTabEntries.SequenceEqual(entries))
        {
            _behaviorTabEntries = entries;
            RenderBehaviorHeader();
        }
        UpdateBehaviorTab(_behaviorFlowTabs!, graph.Flows.IndexOf(flow!));
        RenderBehaviorTabContent(_behaviorContent, () => RenderBehaviorBody(flow));
    }

    void RenderBehaviorTabContent(Panel host, Action render)
    {
        ClearPageEntrance(host);
        render();
        if (_cat == 1 && !_refreshingTheme && host.IsLoaded && host.IsVisible && SystemParameters.ClientAreaAnimation)
            AnimatePageEntrance(host);
    }

    void RenderBehaviorHeader()
    {
        if (_behaviorHeader == null) return;
        var cfg = _settings.Current.Gestures;
        var graph = cfg.Graph;
        _behaviorHeader.Children.Clear();
        var tabs = new DockPanel { Margin = new Thickness(0, 4, 0, 12), LastChildFill = true };
        var add = BehaviorButton(Loc.T(K.Behaviors.Add), () =>
        {
            var entry = new BehaviorFlow();
            _settings.Current.Gestures.Graph.Flows.Add(entry); _behaviorFlow = entry.Id; _behaviorPath.Clear();
            CommitBehaviorGraph(); RenderBehaviors();
        }, backing: Theme.WindowBgSolid);
        add.BorderBrush = Theme.StrokeSoftBrush;
        add.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(add, Dock.Right); tabs.Children.Add(add);
        var (rail, headerTabs) = BehaviorTabs(graph.Flows.Select(entry => (cfg.FlowName(entry), (Action)(() =>
            {
                if (_behaviorFlow == entry.Id) return;
                _behaviorFlow = entry.Id; _behaviorPath.Clear(); RenderBehaviors();
            }))), graph.Flows.FindIndex(entry => entry.Id == _behaviorFlow));
        _behaviorFlowTabs = headerTabs;
        rail.Margin = new Thickness(0, 0, 8, 0);
        tabs.Children.Add(rail);
        _behaviorHeader.Children.Add(tabs);
    }

    void RenderBehaviorBody(BehaviorFlow? flow)
    {
        if (_behaviorContent == null) return;
        _behaviorContent.Children.Clear(); _behaviorEditors.Clear();
        ResetBehaviorDetails();
        var cfg = _settings.Current.Gestures;
        var graph = cfg.Graph;
        if (flow == null) { _behaviorDetailsHost = null; return; }
        if (!graph.IsValid(flow.Id))
            _behaviorContent.Children.Add(new TextBlock { Text = Loc.T(K.Behaviors.Invalid),
                Foreground = new SolidColorBrush(Theme.Danger), TextWrapping = TextWrapping.Wrap,
                FontSize = 13, Margin = new Thickness(2, 0, 2, 10) });
        var body = new StackPanel();
        var header = new DockPanel { Margin = new Thickness(2, 0, 2, 10), LastChildFill = true };
        var right = new WrapPanel { MaxWidth = 230, VerticalAlignment = VerticalAlignment.Center };
        var chainTitle = WorkflowHeading(Loc.T(K.Hotkeys.ChainTitle));
        var nameHost = new ContentControl { Content = chainTitle, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(SettingsListAction("edit", K.Behaviors.Rename, () =>
            nameHost.Content = RenameBox(cfg.FlowName(flow), text =>
            {
                flow.Name = text.Trim();
                CommitBehaviorGraph();
                RefreshSettingsPageTitle();
                nameHost.Content = chainTitle;
            }, () => nameHost.Content = chainTitle)));
        right.Children.Add(BehaviorIcon("trash", K.Behaviors.Delete, () =>
        {
            graph.Flows.Remove(flow);
            _behaviorPath.Clear(); _behaviorFlow = "";
            CommitBehaviorGraph();
            NavigateSettings(_settingsPages.ContainsKey(_flowReturnPage) ? _flowReturnPage : "behaviors", true);
        }));
        DockPanel.SetDock(right, Dock.Right); header.Children.Add(right);
        header.Children.Add(nameHost); body.Children.Add(header);
        var rootEditor = BehaviorChain(() => flow.Steps, list => flow.Steps = list, null);
        _behaviorRootEditor = rootEditor;
        body.Children.Add(rootEditor.Root);
        _behaviorContent.Children.Add(AboutCard(body));
        _behaviorDetailsHost = new StackPanel();
        _behaviorContent.Children.Add(_behaviorDetailsHost);
        if (_behaviorPath.Count == 0 && flow.Steps.FirstOrDefault() is { } first) _behaviorPath.Add(first);
        rootEditor.Render();
        RenderBehaviorDetails();
    }

    ChainEditor BehaviorChain(Func<List<string>> get, Action<List<string>> set, BehaviorNode? owner)
    {
        var graph = _settings.Current.Gestures.Graph;
        var editor = new ChainEditor(() => get().ToArray(), _ => ActionCatalog(), values =>
        {
            bool added = owner == null && values.Length > get().Count;
            var steps = values.Select(id => graph.Node(id)?.Id ?? AddBehaviorNode(id).Id).ToList();
            set(steps);
            CommitBehaviorGraph();
            RefreshSettingsPageTitle();
            if (added)
            {
                _behaviorPath.Clear();
                _behaviorPath.Add(steps[^1]);
                RenderBehaviorDetails();
            }
            else if (_behaviorPath.Any(id => graph.Node(id) == null))
            {
                _behaviorPath.RemoveAll(id => graph.Node(id) == null);
                RenderBehaviorDetails();
            }
        }, id => GestureActions.LabelOf(graph.Node(id)?.Action), index =>
        {
            var list = get(); if (index < 0 || index >= list.Count) return;
            int depth = owner == null ? 0 : _behaviorPath.IndexOf(owner.Id) + 1;
            if (_behaviorPath.Count == depth + 1 && _behaviorPath[^1] == list[index]) return;
            if (owner == null) _behaviorPath.Clear();
            else
            {
                int at = _behaviorPath.IndexOf(owner.Id);
                if (at >= 0) _behaviorPath.RemoveRange(at + 1, _behaviorPath.Count - at - 1);
            }
            _behaviorPath.Add(list[index]); RenderBehaviorDetails();
            foreach (var view in _behaviorEditors.ToArray()) view.Render();
        }, id => _behaviorPath.Contains(id));
        _behaviorEditors.Add(editor);
        editor.Root.ToolTip = get().Count == 0 ? Loc.T(K.Hotkeys.DefaultNothing) : Loc.T(K.Behaviors.Description);
        return editor;
    }

    BehaviorNode AddBehaviorNode(string action)
    {
        var graph = _settings.Current.Gestures.Graph;
        var node = graph.Add(action);
        if (action == GestureActions.Select)
        {
            node.Branches[BehaviorPorts.Still].Add(graph.Add(GestureActions.GrabStill).Id);
            node.Branches[BehaviorPorts.Record].Add(graph.Add(GestureActions.RecordStart).Id);
        }
        return node;
    }

    void RenderBehaviorDetails()
    {
        if (_behaviorDetailsHost is not { } host) return;
        var cfg = _settings.Current.Gestures;
        var graph = cfg.Graph;
        _behaviorPath.RemoveAll(id => graph.Node(id) == null);
        if (_behaviorPath.Count == 0 && graph.Flow(_behaviorFlow)?.Steps.FirstOrDefault() is { } first)
            _behaviorPath.Add(first);
        if (_behaviorPath.Count == 0 || graph.Node(_behaviorPath[^1]) is not { } node)
        {
            if (_behaviorDetails == null) return;
            TransitionContent(host, () =>
            {
                host.Children.Clear();
                ResetBehaviorDetails();
                _behaviorEditors.RemoveAll(editor => !ReferenceEquals(editor, _behaviorRootEditor));
            }, direction: 0);
            return;
        }
        if (_behaviorRenderedPath.SequenceEqual(_behaviorPath) && _behaviorBranchContent != null)
        {
            RenderBehaviorBranch(node); return;
        }
        int direction = _behaviorPath.Count < _behaviorRenderedPath.Length ? -1 : 1;
        bool sameAncestors = _behaviorPath.Count > 1
            && _behaviorRenderedPath.SkipLast(1).SequenceEqual(_behaviorPath.SkipLast(1));
        _behaviorRenderedPath = _behaviorPath.ToArray();
        void Render()
        {
            RenderBehaviorBreadcrumbs(node);
            RenderBehaviorDetailsBody(node);
        }
        if (_behaviorDetails is { } details)
            TransitionContent(details, Render, direction, stableChildren: sameAncestors ? 1 : 0);
        else
            TransitionContent(host, () =>
            {
                var breadcrumbs = new WrapPanel { Margin = new Thickness(0, 0, 0, 7) };
                var title = WorkflowHeading("");
                title.Margin = new Thickness(0, 0, 0, 8);
                var panel = new StackPanel { Children = { breadcrumbs, title } };
                _behaviorBreadcrumbs = breadcrumbs;
                _behaviorActionTitle = title;
                _behaviorDetails = panel;
                Render();
                host.Children.Add(AboutCard(panel));
            }, direction: 0);
    }

    void ResetBehaviorDetails()
    {
        _behaviorDetails = null;
        _behaviorBreadcrumbs = null;
        _behaviorActionTitle = null;
        _behaviorCrumbs.Clear();
        _behaviorBranchTabs = null;
        _behaviorBranchContent = null;
        _behaviorBranchNode = _behaviorBranchPort = "";
        _behaviorRenderedPath = Array.Empty<string>();
    }

    void RenderBehaviorDetailsBody(BehaviorNode node)
    {
        if (_behaviorDetails == null) return;
        if (_behaviorDetails.Children.Count > 2)
            _behaviorDetails.Children.RemoveRange(2, _behaviorDetails.Children.Count - 2);
        _behaviorEditors.RemoveAll(e => !ReferenceEquals(e, _behaviorRootEditor));
        if (node.Action == GestureActions.Select)
        {
            _behaviorDetails.Children.Add(ToggleRow("capture", Loc.T(K.Behaviors.ShowSwitch),
                Loc.T(K.Actions.ScopeSelectDesc), node.ShowModeSwitch, value =>
                { node.ShowModeSwitch = value; CommitBehaviorGraph(); }));
            _behaviorDetails.Children.Add(BehaviorModeRow(node));
        }
        if (node.Action == GestureActions.CallBehavior)
            _behaviorDetails.Children.Add(BehaviorEntryRow(node.TargetId, id => { node.TargetId = id; CommitBehaviorGraph(); }));
        _behaviorDetails.Children.Add(BehaviorExposureSettings(node));
        var ports = GestureActions.PortsOf(node.Action);
        var events = WorkflowHeading(Loc.T(K.Behaviors.Events));
        events.Margin = new Thickness(0, 14, 0, 5);
        _behaviorDetails.Children.Add(events);
        string selected = _behaviorPorts.TryGetValue(node.Id, out string? value) && ports.Contains(value) ? value : ports[0];
        var (rail, tabs) = BehaviorTabs(ports.Select(port => (GestureActions.PortLabel(node.Action, port), (Action)(() =>
            { _behaviorPorts[node.Id] = port; RenderBehaviorDetails(); }))), Array.IndexOf(ports, selected));
        _behaviorBranchTabs = tabs;
        rail.Margin = new Thickness(0, 4, 0, 8);
        _behaviorDetails.Children.Add(rail);
        _behaviorBranchContent = new StackPanel();
        _behaviorBranchNode = _behaviorBranchPort = "";
        _behaviorDetails.Children.Add(_behaviorBranchContent);
        RenderBehaviorBranch(node);
    }

    void RenderBehaviorBranch(BehaviorNode node)
    {
        if (_behaviorBranchContent == null || _behaviorBranchTabs == null) return;
        var ports = GestureActions.PortsOf(node.Action);
        string selected = _behaviorPorts.TryGetValue(node.Id, out var value) && ports.Contains(value) ? value : ports[0];
        int target = Array.IndexOf(ports, selected);
        UpdateBehaviorTab(_behaviorBranchTabs, target);
        if (_behaviorBranchNode == node.Id && _behaviorBranchPort == selected) return;
        _behaviorBranchNode = node.Id; _behaviorBranchPort = selected;
        RenderBehaviorTabContent(_behaviorBranchContent, () =>
        {
            _behaviorBranchContent.Children.Clear();
            _behaviorEditors.RemoveAll(e => !ReferenceEquals(e, _behaviorRootEditor));
            if (!node.Branches.ContainsKey(selected)) node.Branches[selected] = new();
            var chain = BehaviorChain(() => node.Branches[selected], list => node.Branches[selected] = list, node);
            _behaviorBranchContent.Children.Add(chain.Root);
            if (selected is BehaviorPorts.Cancel or BehaviorPorts.Failed)
                _behaviorBranchContent.Children.Add(ToggleRow("chevron-right", Loc.T(K.Behaviors.Continue),
                    Loc.T(K.Hotkeys.RunsInOrderDragToReorder), selected == BehaviorPorts.Failed ? node.ContinueOnFailure : node.ContinueOnCancel,
                    enabled => { if (selected == BehaviorPorts.Failed) node.ContinueOnFailure = enabled; else node.ContinueOnCancel = enabled;
                        CommitBehaviorGraph(); }));
        });
    }

    readonly Dictionary<string, string> _behaviorPorts = new();

    void NavigateBehaviorPath(int depth)
    {
        if (_behaviorPath.Count <= depth) return;
        _behaviorPath.RemoveRange(depth, _behaviorPath.Count - depth);
        RenderBehaviorDetails();
        foreach (var editor in _behaviorEditors.ToArray()) editor.Render();
    }

    void CommitBehaviorGraph()
    {
        var cfg = _settings.Current.Gestures;
        cfg.Graph.Collect();
        _settings.Mutate(s => s.Gestures = cfg);
        AppHost.Current.InstallHotkeys();
        if (!cfg.Graph.IsValid()) NoticeToast.Show(Loc.T(K.Behaviors.Invalid));
    }

    FrameworkElement BehaviorEntryRow(string selected, Action<string> save) =>
        LabeledRow(Loc.T(K.Behaviors.Entry), BehaviorEntryPicker(selected, save), Loc.T(K.Behaviors.Description));

    ComboBox BehaviorEntryPicker(string selected, Action<string> save)
    {
        var cfg = _settings.Current.Gestures;
        var combo = Fluent.Ui(new ComboBox { MaxWidth = 260, HorizontalAlignment = HorizontalAlignment.Left });
        combo.Items.Add(new ComboBoxItem { Content = Loc.T(K.Behaviors.Empty), Tag = "" });
        foreach (var flow in cfg.Graph.Flows)
            combo.Items.Add(new ComboBoxItem { Content = cfg.FlowName(flow), Tag = flow.Id });
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == selected) ?? combo.Items[0];
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem { Tag: string id }) save(id); };
        return combo;
    }

    FrameworkElement BehaviorModeRow(BehaviorNode node)
    {
        var combo = ModeCombo(node.RecordMode ? BehaviorPorts.Record : BehaviorPorts.Still, false, mode =>
        { node.RecordMode = mode == BehaviorPorts.Record; CommitBehaviorGraph(); });
        return LabeledRow(Loc.T(K.Behaviors.InitialMode), combo, Loc.T(K.Actions.ScopeSelectDesc));
    }

    static ComboBox ModeCombo(string selected, bool includeDefault, Action<string> save)
    {
        var combo = Fluent.Ui(new ComboBox { HorizontalAlignment = HorizontalAlignment.Left });
        if (includeDefault) combo.Items.Add(new ComboBoxItem { Content = Loc.T(K.Behaviors.NodeDefault), Tag = "" });
        combo.Items.Add(new ComboBoxItem { Content = Loc.T(K.Common.Capture), Tag = BehaviorPorts.Still });
        combo.Items.Add(new ComboBoxItem { Content = Loc.T(K.Common.Recording), Tag = BehaviorPorts.Record });
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == selected) ?? combo.Items[0];
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem { Tag: string mode }) save(mode); };
        return combo;
    }
}
