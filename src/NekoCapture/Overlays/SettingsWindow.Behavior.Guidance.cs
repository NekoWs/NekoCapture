using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>根据当前事件已产生的截图或录像，提供一键追加和步骤依赖说明。</summary>
public sealed partial class SettingsWindow
{
    private StackPanel? _actionGuidance;
    private TextBlock? _modeOverrides;

    private void RefreshModeOverrides(BehaviorNode node)
    {
        if (_modeOverrides == null || node.Action != GestureActions.Select) return;
        var cfg = _settings.Current.Gestures;
        var overrides = cfg.Bindings.Where(binding => binding.Overrides.TryGetValue(node.Id, out var values)
            && (values.ContainsKey(nameof(BehaviorNode.RecordMode)) || values.ContainsKey(nameof(BehaviorNode.ShowModeSwitch))))
            .Select(binding =>
            {
                var active = EffectiveNode(cfg.Graph, node.Id, binding)!;
                var mode = GestureActions.PortLabel(active.Action, DefaultPort(active));
                return $"{TriggerSummary(binding)} → {mode}";
            }).ToArray();
        _modeOverrides.Visibility = overrides.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        string modes = string.Join("  ·  ", overrides);
        _modeOverrides.Text = Loc.T(K.Behaviors.ModeOverride) + (modes.Length is > 0 and <= 82 ? "  " + modes : "");
        _modeOverrides.ToolTip = modes;
    }

    private void RefreshActionGuidance()
    {
        var graph = _settings.Current.Gestures.Graph;
        if (_actionGuidance == null || graph.Node(_behaviorBranchNode) is not { } owner || _behaviorEditors.Count < 2) return;
        _actionGuidance.Children.Clear();
        var chain = _behaviorEditors[^1];
        string port = _behaviorBranchPort;
        var ids = owner.Branches.GetValueOrDefault(port) ?? [];
        if (port is not (BehaviorPorts.Cancel or BehaviorPorts.Failed or BehaviorPorts.Started or BehaviorPorts.Closed))
            AddFollowUpLinks(_actionGuidance, ids);
        if (ids.Any(id => graph.Node(id) is { } node && node.Branches.Values.Any(steps => steps.Count > 0)))
        {
            // 子步骤可能切换产物或打开编辑器，不能把外层的录制重复推荐为新的编辑任务。
            if (graph.Flow(_behaviorFlow) is { } flow)
            {
                var preview = WorkflowNote(SequenceSummary(_settings.Current.Gestures, flow, branch: ids));
                preview.Tag = "behavior-nested-sequence";
                _actionGuidance.Children.Add(preview);
            }
            return;
        }
        string[] actions = ids.Select(id => graph.Node(id)?.Action ?? "").ToArray();
        if (port is BehaviorPorts.Cancel or BehaviorPorts.Failed or BehaviorPorts.Started or BehaviorPorts.Closed) return;
        var output = GestureActions.InfoOf(owner.Action).Produces;
        if (port == BehaviorPorts.Saved)
            output = owner.Action == GestureActions.EditLastVideo ? RunValue.Video :
                owner.Action == GestureActions.EditLastStill ? RunValue.Still : RunValue.Still | RunValue.Video;
        foreach (string action in actions)
        {
            var next = GestureActions.InfoOf(action).Produces;
            if (next != RunValue.None) output = next;
            if (action is GestureActions.CallBehavior or GestureActions.OcrSelection or GestureActions.OcrCopyAll
                or GestureActions.EditResult or GestureActions.EditLastStill or GestureActions.EditLastVideo) output = RunValue.None;
        }
        if ((output & (RunValue.Still | RunValue.Video)) == 0) return;

        var bar = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var heading = WorkflowNote(Loc.T(K.Behaviors.Suggestions));
        heading.VerticalAlignment = VerticalAlignment.Center;
        heading.Margin = new Thickness(2, 0, 8, 0);
        bar.Children.Add(heading);
        void Offer(string icon, Str label, string action)
        {
            if (actions.Contains(action)) return;
            var button = AboutButton(label);
            button.Tag = "behavior-quick:" + action;
            button.ToolTip = GestureActions.All.First(item => item.Name == action).Description;
            button.Margin = new Thickness(0, 2, 6, 2);
            button.Padding = new Thickness(8, 5, 8, 5);
            button.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    Fluent.Vector(icon, 12, Theme.TextDimBrush),
                    new TextBlock { Text = Loc.T(label), Margin = new Thickness(5, 0, 0, 0) },
                },
            };
            AutomationProperties.SetName(button, Loc.T(label));
            button.Click += (_, _) => chain.Append(action);
            bar.Children.Add(button);
        }
        Offer("copy", K.Behaviors.AddCopy, GestureActions.CopyLast);
        if (!actions.Contains(GestureActions.SavePng)) Offer("save", K.Behaviors.AddSave, GestureActions.SaveResult);
        if (port != BehaviorPorts.Saved) Offer("edit", K.Behaviors.AddEdit, GestureActions.EditResult);
        if (output == RunValue.Still) Offer("pin", K.Behaviors.AddPin, GestureActions.PinSelection);
        if (bar.Children.Count > 1) _actionGuidance.Children.Add(bar);
        if (_settings.Current.AutoSaveCopy && output == RunValue.Still &&
            actions.Any(action => action is GestureActions.SavePng or GestureActions.SaveResult))
            _actionGuidance.Children.Add(WorkflowNote(Loc.T(K.Behaviors.AutoCopyWarning)));
    }

    private string? ActionPrerequisite(BehaviorNode node)
    {
        var graph = _settings.Current.Gestures.Graph;
        if (_behaviorPath.Count != 1 || graph.Flow(_behaviorFlow) is not { } flow) return null;
        // 其他入口可能将结果传入此行为，仅在独立入口给出缺少前置步骤的建议。
        var index = new BehaviorEditing(_settings.Current.Gestures);
        if (index.Callers(flow.Id).Any() || index.Users(flow.Id).Any(binding => binding.EntryId != flow.Id)) return null;
        RunValue available = RunValue.None;
        foreach (string id in flow.Steps.TakeWhile(id => id != node.Id))
        {
            if (graph.Node(id) is not { } step || step.Action == GestureActions.CallBehavior
                || step.Branches.Values.Any(children => children.Count != 0)) return null;
            available |= GestureActions.InfoOf(step.Action).Produces;
        }
        return node.Action switch
        {
            GestureActions.RecordStart or GestureActions.ScrollCapture when (available & RunValue.Region) == 0 =>
                Loc.T(K.Behaviors.NeedRegion),
            GestureActions.SavePng when (available & RunValue.Still) == 0 => Loc.T(K.Behaviors.NeedStill),
            GestureActions.SaveResult when (available & (RunValue.Still | RunValue.Video)) == 0 => Loc.T(K.Behaviors.NeedResult),
            _ => null,
        };
    }
}
