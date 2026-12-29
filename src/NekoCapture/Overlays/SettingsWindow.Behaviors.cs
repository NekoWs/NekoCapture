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
    StackPanel? _behaviorDetails, _behaviorDetailsHost, _behaviorContent, _behaviorBranchContent;
    string _behaviorFlow = "";
    readonly List<string> _behaviorPath = new();
    readonly List<ChainEditor> _behaviorEditors = new();
    ChainEditor? _behaviorRootEditor;
    TabControl? _behaviorBranchTabs;
    string[] _behaviorRenderedPath = Array.Empty<string>();
    bool _behaviorTabSync;
    string _behaviorBranchNode = "", _behaviorBranchPort = "";

    void BuildBehaviors(StackPanel panel)
    {
        _behaviorContent = panel;
        RenderBehaviors();
    }

    void RenderBehaviors()
    {
        if (_behaviorContent == null) return;
        var graph = _settings.Current.Gestures.Graph;
        var flow = graph.Flow(_behaviorFlow) ?? graph.Flows.FirstOrDefault();
        _behaviorFlow = flow?.Id ?? "";
        ClearPageEntrance(_behaviorContent);
        _behaviorContent.Children.Clear(); _behaviorEditors.Clear();
        ResetBehaviorDetails();
        _behaviorDetailsHost = null;
        if (flow == null) { BuildSharedBehaviorList(_behaviorContent); return; }
        var body = new StackPanel();
        BuildBehaviorTools(body, flow);
        if (flow.Steps.Count == 0) body.Children.Add(WorkflowNote(Loc.T(K.Behaviors.FirstHint)));
        if (_behaviorPath.Count == 0 && flow.Steps.FirstOrDefault() is { } first) _behaviorPath.Add(first);
        _behaviorRootEditor = BehaviorChain(() => flow.Steps, list => flow.Steps = list, null);
        body.Children.Add(_behaviorRootEditor.Root);
        if (flow.Steps.Count == 0)
        {
            var examples = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var choose = AboutButton(K.Behaviors.UseStarter);
            choose.HorizontalAlignment = HorizontalAlignment.Left;
            choose.Margin = new Thickness(2, 4, 0, 0);
            choose.Tag = "behavior-example-open";
            choose.Click += (_, _) =>
            {
                choose.Visibility = Visibility.Collapsed;
                examples.Children.Add(BehaviorTemplates(flow));
            };
            body.Children.Add(choose);
            body.Children.Add(examples);
        }
        BuildBehaviorFooter(body, flow);
        _behaviorContent.Children.Add(AboutCard(body));
        _behaviorDetailsHost = new StackPanel();
        _behaviorContent.Children.Add(_behaviorDetailsHost);
        RenderBehaviorDetails();
    }

    void RenderBehaviorTabContent(Panel host, Action render)
    {
        ClearPageEntrance(host);
        render();
        if (_cat == 1 && !_refreshingTheme && host.IsLoaded && host.IsVisible && SystemParameters.ClientAreaAnimation)
            AnimatePageEntrance(host);
    }

    ChainEditor BehaviorChain(Func<List<string>> get, Action<List<string>> set, BehaviorNode? owner)
    {
        var graph = _settings.Current.Gestures.Graph;
        var editor = new ChainEditor(() => get().ToArray(), _ => ActionCatalog(), values =>
        {
            var previous = get();
            if (previous.SequenceEqual(values)) return;
            bool added = values.Length > previous.Count;
            bool emptyChange = owner == null && (values.Length == 0 || previous.Count == 0);
            if (added && (values.Length > 2048 || graph.Nodes.Count + (values[^1] == GestureActions.Select ? 3 : 1) > BehaviorGraph.MaxNodes
                || owner != null && _behaviorPath.Count + (values[^1] == GestureActions.Select ? 1 : 0) > 32))
            {
                _flowNotice?.Children.Add(WorkflowNote(Loc.T(K.Behaviors.TooLarge), true));
                return;
            }
            ChangeBehavior(() =>
            {
                var steps = values.Select(id => graph.Node(id)?.Id ?? AddBehaviorNode(id).Id).ToList();
                set(steps);
                if (owner == null)
                {
                    if (added || !_behaviorPath.Any() || !steps.Contains(_behaviorPath[0]))
                    {
                        _behaviorPath.Clear();
                        if (steps.Count > 0) _behaviorPath.Add(added ? steps[^1] : steps[0]);
                    }
                }
                else if (added && graph.Node(steps[^1])?.Action == GestureActions.CallBehavior)
                    _behaviorPath.Add(steps[^1]);
            });
            if (emptyChange) RenderBehaviors();
            else
            {
                RenderBehaviorDetails();
                RefreshBranchLabels();
                RefreshActionGuidance();
            }
            if (added && values[^1] == GestureActions.CallBehavior) RevealActionSettings();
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
            RevealActionSettings();
            foreach (var view in _behaviorEditors.ToArray()) view.Render();
        }, id => _behaviorPath.Contains(id), () => SuggestedActions(graph, get(), owner),
            owner != null ? K.Behaviors.AddFollow : get().Count == 0 ? K.Behaviors.AddFirst : K.Behaviors.AddMain);
        _behaviorEditors.Add(editor);
        editor.Root.Margin = new Thickness(0, owner == null && get().Count == 0 ? 12 : 0, 0, 0);
        editor.Root.Tag = owner == null ? "behavior-root" : "behavior-steps:" + owner.Id;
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
            RenderBehaviorBreadcrumbs(node);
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
        _actionGuidance = null;
        _modeOverrides = null;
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
        if (new BehaviorEditing(_settings.Current.Gestures).SharedStep(node.Id))
            _behaviorDetails.Children.Add(WorkflowNote(Loc.T(K.Behaviors.SharedAction)));
        if (ActionPrerequisite(node) is { } warning) _behaviorDetails.Children.Add(WorkflowNote(warning, true));
        var definition = GestureActions.All.FirstOrDefault(action => action.Name == node.Action);
        if (_behaviorActionTitle is { } title)
        {
            title.ToolTip = definition.Name == null ? null : definition.Description;
            System.Windows.Automation.AutomationProperties.SetHelpText(title, definition.Name == null ? "" : definition.Description);
        }
        if (node.Action is GestureActions.SavePng or GestureActions.SaveResult && _settings.Current.AutoSaveCopy)
            _behaviorDetails.Children.Add(WorkflowNote(Loc.T(K.Behaviors.AutoCopyWarning)));
        if (node.Action == GestureActions.CallBehavior)
        {
            var blocked = new BehaviorEditing(_settings.Current.Gestures).CircularTargets(node);
            _behaviorDetails.Children.Add(BehaviorEntryRow(node.TargetId, id => ChangeBehavior(() => node.TargetId = id), blocked));
        }
        var ports = GestureActions.PortsOf(node.Action);
        string selected = SelectedPort(node, ports);
        var (rail, tabs) = BehaviorTabs(ports.Select(port => (GestureActions.PortLabel(node.Action, port), (Action)(() =>
            { _behaviorPorts[node.Id] = port; RenderBehaviorDetails(); }))), Array.IndexOf(ports, selected));
        _behaviorBranchTabs = tabs;
        tabs.Tag = "behavior-ports";
        rail.Margin = new Thickness(0, 6, 0, 4);
        _behaviorDetails.Children.Add(rail);
        _behaviorBranchContent = new StackPanel();
        _behaviorBranchNode = _behaviorBranchPort = "";
        _behaviorDetails.Children.Add(_behaviorBranchContent);
        RenderBehaviorBranch(node);
        _modeOverrides = null;
        if (node.Action == GestureActions.Select)
        {
            var options = new StackPanel();
            _modeOverrides = WorkflowNote("");
            _modeOverrides.Tag = "behavior-mode-overrides";
            options.Children.Add(_modeOverrides);
            RefreshModeOverrides(node);
            options.Children.Add(ToggleRow("capture", Loc.T(K.Behaviors.ShowSwitch),
                Loc.T(K.Triggers.ModeSwitchHint), node.ShowModeSwitch, value =>
                {
                    ChangeBehavior(() => node.ShowModeSwitch = value);
                    RefreshPortHint(node);
                }));
            options.Children.Add(BehaviorModeRow(node));
            options.Children.Add(BehaviorExposureSettings(node));
            _behaviorDetails.Children.Add(SelectionOptions(options));
        }
        else _behaviorDetails.Children.Add(BehaviorExposureSettings(node));
    }

    string SelectedPort(BehaviorNode node, string[] ports) =>
        _behaviorPorts.TryGetValue(node.Id, out string? selected) && ports.Contains(selected) ? selected : DefaultPort(node);

    void RefreshBranchLabels()
    {
        if (_behaviorBranchTabs == null || _settings.Current.Gestures.Graph.Node(_behaviorBranchNode) is not { } node) return;
        string[] ports = GestureActions.PortsOf(node.Action);
        for (int i = 0; i < ports.Length; i++)
        {
            var item = (TabItem)_behaviorBranchTabs.Items[i];
            string label = GestureActions.PortLabel(node.Action, ports[i]);
            int count = node.Branches.GetValueOrDefault(ports[i])?.Count ?? 0;
            item.Header = count == 0 ? label : $"{label}  {count}";
            item.Tag = ports[i];
            item.ToolTip = PortHint(node, ports[i]);
            System.Windows.Automation.AutomationProperties.SetName(item, label);
            System.Windows.Automation.AutomationProperties.SetHelpText(item, (string)item.ToolTip);
        }
    }

    void RefreshPortHint(BehaviorNode node)
    {
        RefreshModeOverrides(node);
        if (_behaviorBranchNode == node.Id && _behaviorBranchContent?.Children[0] is TextBlock note)
            UpdatePortWarning(note, node, _behaviorBranchPort);
        RefreshBranchLabels();
    }

    private static void UpdatePortWarning(TextBlock note, BehaviorNode node, string port)
    {
        bool inactive = InactiveMode(node, port);
        note.Visibility = inactive ? Visibility.Visible : Visibility.Collapsed;
        note.Text = inactive ? PortHint(node, port) : "";
    }

    void RenderBehaviorBranch(BehaviorNode node)
    {
        if (_behaviorBranchContent == null || _behaviorBranchTabs == null) return;
        var ports = GestureActions.PortsOf(node.Action);
        string selected = SelectedPort(node, ports);
        int target = Array.IndexOf(ports, selected);
        UpdateBehaviorTab(_behaviorBranchTabs, target);
        if (_behaviorBranchNode == node.Id && _behaviorBranchPort == selected) return;
        _behaviorBranchNode = node.Id; _behaviorBranchPort = selected;
        RenderBehaviorTabContent(_behaviorBranchContent, () =>
        {
            _behaviorBranchContent.Children.Clear();
            _behaviorEditors.RemoveAll(e => !ReferenceEquals(e, _behaviorRootEditor));
            RefreshBranchLabels();
            var warning = WorkflowNote("", true);
            UpdatePortWarning(warning, node, selected);
            _behaviorBranchContent.Children.Add(warning);
            var chain = BehaviorChain(() => node.Branches.GetValueOrDefault(selected) ?? new(),
                list => node.Branches[selected] = list, node);
            _behaviorBranchContent.Children.Add(chain.Root);
            _actionGuidance = new StackPanel();
            _behaviorBranchContent.Children.Add(_actionGuidance);
            RefreshActionGuidance();
            if (selected is BehaviorPorts.Cancel or BehaviorPorts.Failed)
                _behaviorBranchContent.Children.Add(ToggleRow("chevron-right", Loc.T(K.Behaviors.Continue),
                    Loc.T(K.Behaviors.ContinueHint), selected == BehaviorPorts.Failed ? node.ContinueOnFailure : node.ContinueOnCancel,
                    enabled => ChangeBehavior(() =>
                    {
                        if (selected == BehaviorPorts.Failed) node.ContinueOnFailure = enabled;
                        else node.ContinueOnCancel = enabled;
                    })));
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
        var retained = cfg.Graph.Nodes.Select(node => node.Id).ToHashSet();
        foreach (var binding in cfg.Bindings)
            foreach (string id in binding.Overrides.Keys.Where(id => !retained.Contains(id)).ToArray())
                binding.Overrides.Remove(id);
        _settings.Mutate(s => s.Gestures = cfg);
        AppHost.Current.InstallHotkeys();
    }

    FrameworkElement BehaviorEntryRow(string selected, Action<string> save, HashSet<string>? blocked = null) =>
        LabeledRow(Loc.T(K.Behaviors.Entry), BehaviorEntryPicker(selected, save, blocked), Loc.T(K.Triggers.TargetHint));

    ComboBox BehaviorEntryPicker(string selected, Action<string> save, HashSet<string>? blocked = null)
    {
        var cfg = _settings.Current.Gestures;
        var combo = Fluent.Ui(new ComboBox { MaxWidth = 260, HorizontalAlignment = HorizontalAlignment.Left });
        combo.Items.Add(new ComboBoxItem { Content = Loc.T(K.Behaviors.Empty), Tag = "" });
        foreach (var flow in cfg.Graph.Flows)
        {
            bool cycle = blocked?.Contains(flow.Id) == true;
            var item = new ComboBoxItem { Content = cfg.FlowName(flow), Tag = flow.Id, IsEnabled = !cycle,
                ToolTip = cycle ? Loc.T(K.Behaviors.CallLoop) : SequenceSummary(cfg, flow) };
            ToolTipService.SetShowOnDisabled(item, true);
            combo.Items.Add(item);
        }
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == selected) ?? combo.Items[0];
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem { Tag: string id }) save(id); };
        return combo;
    }

    FrameworkElement BehaviorModeRow(BehaviorNode node)
    {
        var combo = ModeCombo(node.RecordMode ? BehaviorPorts.Record : BehaviorPorts.Still, false, mode =>
        {
            ChangeBehavior(() => node.RecordMode = mode == BehaviorPorts.Record);
            _behaviorPorts[node.Id] = mode;
            RenderBehaviorBranch(node);
            RefreshPortHint(node);
        });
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
