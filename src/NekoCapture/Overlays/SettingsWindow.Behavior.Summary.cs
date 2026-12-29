using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>列表、触发详情和行为编辑共用的执行摘要。</summary>
public sealed partial class SettingsWindow
{
    private static TextBlock WorkflowNote(string text, bool warning = false) => new()
    {
        Text = text, FontSize = 14, TextWrapping = TextWrapping.Wrap,
        Foreground = warning ? new SolidColorBrush(Theme.Danger) : Theme.TextDimBrush,
        Margin = new Thickness(0, 4, 0, 4),
    };

    private string TriggerSummary(GestureBindingDto binding)
    {
        string label = binding.Source switch
        {
            TriggerSources.Keyboard => binding.Chord.Length == 0 ? Loc.F(K.Behaviors.UnnamedKey, HotkeyDisplayName(binding))
                : $"{binding.Chord} {Loc.T(GestureConfig.TriggerLabel(binding.Trigger))}".TrimEnd(),
            TriggerSources.TrayMenu => Loc.F(K.Common.LabelWithContext, Loc.T(K.Triggers.TrayMenu), HotkeyDisplayName(binding)),
            _ => Loc.T(TriggerSources.Label(binding.Source)),
        };
        return binding.Enabled ? label : Loc.F(K.Common.LabelWithContext, label, Loc.T(K.Behaviors.Disabled));
    }

    private static string StepLabel(GestureConfig config, BehaviorNode? node)
    {
        if (node == null) return Loc.T(K.Behaviors.Invalid);
        if (node.Action != GestureActions.CallBehavior) return GestureActions.LabelOf(node.Action);
        return config.Graph.Flow(node.TargetId) is { } target ? Loc.F(K.Hotkeys.ConnectedBehavior, config.FlowName(target))
            : Loc.T(K.Behaviors.ChooseCall);
    }

    private static string PortTitle(BehaviorNode node, string port) => port switch
    {
        BehaviorPorts.Still => Loc.T(K.Triggers.AfterStillChoice),
        BehaviorPorts.Record => Loc.T(K.Triggers.AfterRecordChoice),
        _ => GestureActions.PortLabel(node.Action, port),
    };

    private static bool InactiveMode(BehaviorNode node, string port) =>
        port is BehaviorPorts.Still or BehaviorPorts.Record && !node.ShowModeSwitch
            && node.RecordMode != (port == BehaviorPorts.Record);

    private static string PortHint(BehaviorNode node, string port) => port switch
    {
        BehaviorPorts.Still or BehaviorPorts.Record => Loc.F(InactiveMode(node, port) ? K.Behaviors.InactiveMode : K.Behaviors.AfterPick,
            GestureActions.PortLabel(node.Action, port)),
        BehaviorPorts.Failed => Loc.T(K.Behaviors.AfterFail),
        BehaviorPorts.Cancel => Loc.T(K.Behaviors.AfterCancel),
        BehaviorPorts.Saved => Loc.T(K.Behaviors.EditorSaved),
        BehaviorPorts.Closed => Loc.T(K.Behaviors.EditorClosed),
        BehaviorPorts.Started => Loc.T(K.Behaviors.During),
        BehaviorPorts.Done when node.Action is GestureActions.RecordStart or GestureActions.RecordToggle => Loc.T(K.Behaviors.Recorded),
        _ => Loc.F(K.Behaviors.Then, GestureActions.LabelOf(node.Action)),
    };

    private static string DefaultPort(BehaviorNode node)
    {
        if (node.Action == GestureActions.Select) return node.RecordMode ? BehaviorPorts.Record : BehaviorPorts.Still;
        if (node.Action is GestureActions.RecordStart or GestureActions.RecordToggle) return BehaviorPorts.Done;
        return GestureActions.PortsOf(node.Action)[0];
    }

    private static BehaviorNode? EffectiveNode(BehaviorGraph graph, string id, GestureBindingDto? source)
    {
        var node = graph.Node(id);
        if (node == null || source == null || !source.Overrides.TryGetValue(id, out var values)) return node;
        var copy = node.Snapshot();
        BehaviorParameters.Apply(copy, values);
        return copy;
    }

    private static string SequenceSummary(GestureConfig config, BehaviorFlow flow, GestureBindingDto? binding = null,
        IReadOnlyList<string>? branch = null)
    {
        var graph = config.Graph;
        // 摘要展示成功路径。共享节点允许重复出现，预览长度限制也截断无效回路。
        string Sequence(IEnumerable<string> steps, string? mode)
        {
            var labels = new List<string>();
            void Append(IEnumerable<string> list, string prefix = "", bool merged = false)
            {
                foreach (string id in list)
                {
                    if (labels.Count >= 6) { if (labels.Count == 6) labels.Add("…"); return; }
                    var node = EffectiveNode(graph, id, binding);
                    if (node == null) { labels.Add(Loc.T(K.Behaviors.Invalid)); return; }
                    string port = DefaultPort(node);
                    if (node.Action == GestureActions.Select && mode != null) { port = mode; mode = null; }
                    bool follow = node.Branches.TryGetValue(port, out var children) && children.Count > 0;
                    if (node.Action == GestureActions.Select)
                    {
                        string selected = GestureActions.PortLabel(node.Action, port);
                        if (follow && graph.Node(children![0]) is { } first &&
                            (port == BehaviorPorts.Still && first.Action == GestureActions.GrabStill ||
                             port == BehaviorPorts.Record && first.Action == GestureActions.RecordStart))
                        {
                            labels.Add(prefix + Loc.T(port == BehaviorPorts.Still ? K.Behaviors.ShotRegion : K.Behaviors.RecordRegion));
                            Append(children, merged: true);
                        }
                        else
                        {
                            labels.Add(prefix + Loc.F(follow ? K.Behaviors.SummaryMode : K.Behaviors.UnusedMode, selected));
                            if (follow) Append(children!);
                        }
                    }
                    else
                    {
                        if (!merged) labels.Add(prefix + StepLabel(config, node));
                        bool showEvent = port == BehaviorPorts.Saved || node.Action is GestureActions.RecordStart or GestureActions.RecordToggle;
                        if (follow) Append(children!, showEvent ? PortTitle(node, port) + " · " : "");
                    }
                    merged = false;
                    prefix = "";
                }
            }
            Append(steps);
            return labels.Count == 0 ? Loc.T(K.Behaviors.NoActions) : string.Join(" → ", labels);
        }

        if (branch != null) return Sequence(branch, null);
        if (binding == null && flow.Steps.FirstOrDefault() is { } first
            && graph.Node(first) is { Action: GestureActions.Select } select
            && (select.ShowModeSwitch || config.Bindings.Any(item => item.EntryId == flow.Id && item.Overrides.ContainsKey(first)
                && EffectiveNode(graph, first, item) is { } active && (active.ShowModeSwitch || active.RecordMode != select.RecordMode))))
            return Sequence(flow.Steps, BehaviorPorts.Still) + Environment.NewLine + Sequence(flow.Steps, BehaviorPorts.Record);
        return Sequence(flow.Steps, null);
    }

    private string BehaviorUseLabel(BehaviorEditing index, BehaviorFlow flow)
    {
        var cfg = _settings.Current.Gestures;
        string[] users = index.Users(flow.Id).Select(binding =>
                binding.Source == TriggerSources.TrayMenu && binding.Enabled && HotkeyDisplayName(binding) == cfg.FlowName(flow)
                    ? Loc.T(K.Triggers.TrayMenu) : TriggerSummary(binding))
            .Concat(index.Callers(flow.Id).Select(cfg.FlowName)).ToArray();
        return users.Length == 0 ? Loc.T(K.Behaviors.Unlinked)
            : Loc.F(users.Length > 1 ? K.Behaviors.SharedUses : K.Behaviors.Uses, string.Join("  ·  ", users));
    }

    private string BindingStatus(GestureBindingDto binding)
    {
        var cfg = _settings.Current.Gestures;
        if (!binding.Enabled) return "";
        if (!cfg.Enabled) return Loc.T(K.Behaviors.Paused);
        if (binding.Source == TriggerSources.Keyboard && binding.ToBinding() == null)
            return Loc.T(K.Behaviors.MissingKey);
        if (cfg.Graph.Flow(binding.EntryId) is not { } flow) return Loc.T(K.Behaviors.NoConnection);
        if (flow.Steps.Count == 0) return Loc.T(K.Behaviors.NoSteps);
        if (!cfg.RunnableFlow(binding)) return Loc.T(K.Behaviors.Invalid);
        return _triggerConflicts.TryGetValue(binding.Id, out var first)
            ? Loc.F(binding.Source == TriggerSources.Keyboard ? K.Behaviors.Conflict : K.Behaviors.TrayConflict, HotkeyDisplayName(first)) : "";
    }
}
