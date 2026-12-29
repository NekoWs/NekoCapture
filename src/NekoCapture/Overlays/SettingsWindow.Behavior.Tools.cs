using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>行为编辑工具、使用者导航和常用模板。</summary>
public sealed partial class SettingsWindow
{
    private TextBlock? _flowWarning, _flowUses, _orderHint;
    private StackPanel? _flowMap, _flowLinks, _flowNotice;
    private Button? _openMap;
    private bool _showBehaviorMap, _showBehaviorUsers;
    private Action<bool>? _toggleBehaviorUsers;

    private void BuildBehaviorTools(StackPanel body, BehaviorFlow flow)
    {
        var cfg = _settings.Current.Gestures;
        var header = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        var title = WorkflowHeading(Loc.T(K.Hotkeys.ChainTitle));
        var name = new ContentControl { Content = title, VerticalAlignment = VerticalAlignment.Center };
        _undoBehavior = BehaviorIcon("undo", K.Behaviors.UndoEdit, () => RestoreBehavior(true));
        _redoBehavior = BehaviorIcon("redo", K.Behaviors.RedoEdit, () => RestoreBehavior(false));
        _undoBehavior.Tag = "behavior-undo";
        _redoBehavior.Tag = "behavior-redo";
        right.Children.Add(_undoBehavior);
        right.Children.Add(_redoBehavior);
        right.Children.Add(BehaviorIcon("edit", K.Behaviors.Rename, () =>
            name.Content = RenameBox(cfg.FlowName(flow), text =>
            {
                ChangeBehavior(() => flow.Name = text.Trim());
                name.Content = title;
            }, () => name.Content = title, K.Behaviors.Rename)));
        right.Children.Add(BehaviorIcon("copy", K.Behaviors.Duplicate, () => DuplicateBehavior(flow)));
        var trash = BehaviorIcon("trash", K.Behaviors.Delete, () => ConfirmDeleteBehavior(flow));
        trash.Tag = "behavior-delete";
        right.Children.Add(trash);
        DockPanel.SetDock(right, Dock.Right); header.Children.Add(right);
        header.Children.Add(name); body.Children.Add(header);
        _flowWarning = WorkflowNote("", true);
        _flowNotice = new StackPanel();
        body.Children.Add(_flowWarning);
        body.Children.Add(_flowNotice);
        _flowUses = WorkflowNote("");
        _flowUses.Margin = new Thickness(0, 4, 0, 6);
        body.Children.Add(_flowUses);
        _flowLinks = new StackPanel();
        body.Children.Add(_flowLinks);
    }

    private void BuildBehaviorFooter(StackPanel body, BehaviorFlow flow)
    {
        var bar = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
        _openMap = AboutButton(K.Behaviors.ShowMap);
        _openMap.Tag = "behavior-map";
        _openMap.Margin = new Thickness(0, 2, 8, 2);
        _openMap.Click += (_, _) => { _showBehaviorMap = !_showBehaviorMap; RefreshBehaviorMap(flow); };
        bar.Children.Add(_openMap);
        var keys = _settings.Current.Gestures.Bindings.Where(item => item.EntryId == flow.Id && item.Source == TriggerSources.Keyboard).ToArray();
        var pending = keys.FirstOrDefault(item => item.Enabled && string.IsNullOrWhiteSpace(item.Chord));
        var link = AboutButton(pending != null ? K.Behaviors.WaitingKey : keys.Length > 0 ? K.Behaviors.AddKeyAgain : K.Behaviors.LinkKey);
        link.Tag = "behavior-link-key";
        link.Click += (_, _) =>
        {
            if (pending != null) { OpenShortcutCapture(pending); return; }
            var binding = new GestureBindingDto { Id = "user." + Guid.NewGuid().ToString("N"), EntryId = flow.Id };
            _settings.Mutate(settings => settings.Gestures.Bindings.Add(binding));
            ShowAddedHotkey(binding);
        };
        bar.Children.Add(link);
        var saved = WorkflowNote(Loc.T(K.Behaviors.SavedLive));
        saved.VerticalAlignment = VerticalAlignment.Center;
        saved.Margin = new Thickness(10, 4, 0, 4);
        bar.Children.Add(saved);
        body.Children.Add(bar);
        _flowMap = new StackPanel();
        body.Children.Add(_flowMap);
        RefreshBehaviorStatus();
    }

    private void RefreshBehaviorStatus()
    {
        var cfg = _settings.Current.Gestures;
        if (cfg.Graph.Flow(_behaviorFlow) is not { } flow || _flowUses == null || _flowWarning == null) return;
        RefreshSettingsPageTitle();
        _undoBehavior!.IsEnabled = _behaviorUndo.Count > 0;
        _redoBehavior!.IsEnabled = _behaviorRedo.Count > 0;
        if (_orderHint != null)
            _orderHint.Text = Loc.T(flow.Steps.Count == 0 ? K.Behaviors.FirstHint :
                flow.Steps.Count == 1 && cfg.Graph.Node(flow.Steps[0]) is { Action: GestureActions.Select, ShowModeSwitch: true }
                    ? K.Behaviors.PickOrder : K.Behaviors.OrderHint);
        _flowWarning.Visibility = cfg.Graph.IsValid(flow.Id) ? Visibility.Collapsed : Visibility.Visible;
        _flowWarning.Text = BehaviorParameters.Reachable(cfg.Graph, flow.Id)
            .Any(node => node.Action == GestureActions.CallBehavior && cfg.Graph.Flow(node.TargetId) == null)
            ? Loc.T(K.Behaviors.ChooseCall) : Loc.T(K.Behaviors.Invalid);
        var index = new BehaviorEditing(cfg);
        RefreshBehaviorUsers(index, flow);
        _flowNotice!.Children.Clear();
        RefreshBehaviorMap(flow);
    }

    private void RefreshBehaviorUsers(BehaviorEditing index, BehaviorFlow flow)
    {
        if (_flowUses == null || _flowLinks == null) return;
        var cfg = _settings.Current.Gestures;
        var triggers = index.Users(flow.Id).ToArray();
        var parents = index.Callers(flow.Id).ToArray();
        _flowLinks.Children.Clear();
        _toggleBehaviorUsers = null;
        _flowUses.Tag = "behavior-users-label";
        _flowUses.Text = Loc.T(K.Behaviors.UnlinkedHint);
        _flowUses.Visibility = triggers.Length + parents.Length == 0 && flow.Steps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (triggers.Length + parents.Length == 0) return;

        string caption = BehaviorUseLabel(index, flow);
        var links = new WrapPanel { Visibility = Visibility.Collapsed };
        void AddLink(string label, Action open)
        {
            var button = BehaviorButton(label, open);
            button.Content = new TextBlock { Text = label, MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis };
            button.ToolTip = label;
            AutomationProperties.SetName(button, label);
            links.Children.Add(button);
        }
        var arrow = Fluent.Vector("chevron-down", 10, Theme.TextDimBrush);
        arrow.VerticalAlignment = VerticalAlignment.Center;
        arrow.Margin = new Thickness(8, 0, 0, 0);
        var hint = WorkflowNote(Loc.T(K.Behaviors.Shared));
        void Expand(bool expand)
        {
            _showBehaviorUsers = expand;
            if (expand && links.Children.Count == 0)
            {
                foreach (var binding in triggers) AddLink(TriggerSummary(binding), () => OpenSettingsBinding(binding));
                foreach (var parent in parents) AddLink(cfg.FlowName(parent), () => OpenSettingsFlow(parent.Id));
            }
            hint.Visibility = expand && triggers.Length + parents.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            links.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            arrow.RenderTransformOrigin = new Point(0.5, 0.5);
            arrow.RenderTransform = new System.Windows.Media.RotateTransform(expand ? 180 : 0);
        }
        _toggleBehaviorUsers = Expand;
        var toggle = BehaviorButton(caption, () => Expand(!_showBehaviorUsers));
        var label = new DockPanel();
        DockPanel.SetDock(arrow, Dock.Right); label.Children.Add(arrow);
        label.Children.Add(new TextBlock { Text = caption, TextTrimming = TextTrimming.CharacterEllipsis });
        toggle.Padding = new Thickness(0, 4, 4, 4);
        toggle.Content = label; toggle.HorizontalAlignment = HorizontalAlignment.Left;
        toggle.ToolTip = caption;
        toggle.Tag = "behavior-users";
        AutomationProperties.SetName(toggle, caption);
        _flowLinks.Children.Add(toggle);
        _flowLinks.Children.Add(hint);
        _flowLinks.Children.Add(links);
        _flowLinks.Margin = new Thickness(0, 0, 0, 4);
        Expand(_showBehaviorUsers);
    }

    private void ConfirmDeleteBehavior(BehaviorFlow flow)
    {
        if (_flowNotice == null || _flowLinks == null) return;
        var cfg = _settings.Current.Gestures;
        var index = new BehaviorEditing(cfg);
        _flowNotice.Children.Clear();
        if (index.Users(flow.Id).Any() || index.Callers(flow.Id).Any())
        {
            _flowNotice.Children.Add(WorkflowNote(Loc.T(K.Behaviors.InUse), true));
            _toggleBehaviorUsers?.Invoke(true);
            return;
        }
        _flowNotice.Children.Add(WorkflowNote(Loc.F(K.Behaviors.RemoveCheck, cfg.FlowName(flow)), true));
        var cancel = AboutButton(K.Common.Cancel);
        cancel.Click += (_, _) => _flowNotice.Children.Clear();
        var remove = AboutButton(K.Behaviors.Delete);
        remove.Margin = new Thickness(8, 0, 0, 0);
        remove.Tag = "behavior-confirm-delete";
        remove.Click += (_, _) =>
        {
            var current = new BehaviorEditing(cfg);
            if (current.Users(flow.Id).Any() || current.Callers(flow.Id).Any() || !cfg.Graph.Flows.Remove(flow)) return;
            StartBehaviorEdit(); _behaviorFlow = "";
            CommitBehaviorGraph();
            NavigateSettings("behaviors", true);
        };
        _flowNotice.Children.Add(new WrapPanel { Children = { cancel, remove } });
    }

    private void DuplicateBehavior(BehaviorFlow source, GestureBindingDto? binding = null)
    {
        var config = _settings.Current.Gestures;
        if (new BehaviorEditing(config).Duplicate(source, binding) is not { } flow)
        {
            string message = Loc.T(config.Graph.IsValid(source.Id) ? K.Behaviors.TooLarge : K.Behaviors.Invalid);
            if (_currentSettingsPage == "flow" && _flowNotice != null)
            {
                _flowNotice.Children.Clear();
                _flowNotice.Children.Add(WorkflowNote(message, true));
            }
            else NoticeToast.Show(message);
            return;
        }
        CommitBehaviorGraph();
        OpenSettingsFlow(flow.Id);
    }

    private FrameworkElement BehaviorTemplates(BehaviorFlow? flow)
    {
        var body = new StackPanel();
        body.Children.Add(WorkflowHeading(Loc.T(K.Behaviors.Templates)));
        body.Children.Add(WorkflowNote(Loc.T(flow == null ? K.Behaviors.CreateHint : K.Behaviors.TemplateHint)));
        var tiles = new UniformGrid { Columns = 2, Margin = new Thickness(-4, 4, -4, -4) };
        foreach (var template in BehaviorTemplate.All)
        {
            var tile = SettingsEntry(Loc.T(template.Name), "", template.Icon, () =>
            {
                if (flow == null) { AddBehavior(template); return; }
                var graph = _settings.Current.Gestures.Graph;
                if (flow.Steps.Count != 0) return;
                if (!template.Fits(graph)) { _flowNotice?.Children.Add(WorkflowNote(Loc.T(K.Behaviors.TooLarge), true)); return; }
                ChangeBehavior(() =>
                {
                    bool autoName = flow.Name.Length == 0;
                    if (template.Apply(graph, flow) && autoName)
                        flow.Name = _settings.Current.Gestures.UniqueFlowName(flow.Name, flow);
                });
                RenderBehaviors();
            }, compact: true);
            tile.Tag = "behavior-template:" + template.Name.Id;
            tile.Margin = new Thickness(4);
            tile.MinHeight = 50;
            tiles.Children.Add(tile);
        }
        body.Children.Add(tiles);
        return body;
    }
}
