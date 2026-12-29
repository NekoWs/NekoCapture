using System.Windows;
using System.Windows.Controls;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>从快捷键、搜索结果或选区分支直接定位截图、停止录制和编辑器输出后的动作。</summary>
public sealed partial class SettingsWindow
{
    private static (BehaviorNode Pick, BehaviorNode Capture)? CaptureBranch(GestureConfig cfg, GestureBindingDto binding)
    {
        if (cfg.Graph.Flow(binding.EntryId)?.Steps.FirstOrDefault() is not { } id
            || EffectiveNode(cfg.Graph, id, binding) is not { Action: GestureActions.Select } pick
            || pick.Branches.GetValueOrDefault(DefaultPort(pick)) is not { Count: > 0 } actions
            || cfg.Graph.Node(actions[0]) is not { } capture) return null;
        // 多个同级录制步骤可能在停止事件之外处理录像，保留原列表的入口。
        if (pick.RecordMode ? actions.Count != 1 || capture.Action is not (GestureActions.RecordStart or GestureActions.RecordToggle)
            : capture.Action is not (GestureActions.GrabStill or GestureActions.GrabWindow or GestureActions.ScrollCapture)) return null;
        return (pick, capture);
    }

    private void IndexCaptureBranch(GestureBindingDto binding, BehaviorFlow flow, HashSet<(string, string)> indexed)
    {
        var cfg = _settings.Current.Gestures;
        if (CaptureBranch(cfg, binding) is not { } branch || !indexed.Add((flow.Id, DefaultPort(branch.Pick)))) return;
        bool recording = branch.Pick.RecordMode;
        var title = recording ? K.Behaviors.EditAfterStop : K.Behaviors.EditAfterShot;
        Str[] keywords = recording ? [K.Behaviors.FindRecording, K.Behaviors.FindAfterStop]
            : [K.Behaviors.FindCopy, K.Behaviors.FindSave, K.Behaviors.FindEdit, K.Behaviors.FindAfterShot];
        string[] aliases = keywords.SelectMany(term => (term.Zh + " " + term.En).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(NormalizeSettingsQuery).Distinct().ToArray();
        string hint = Loc.F(K.Common.LabelWithContext, TriggerSummary(binding), cfg.FlowName(flow));
        _workflowSearch.Add(new("flow", title, NormalizeSettingsQuery(title.Zh + title.En), aliases, hint,
            NormalizeSettingsQuery(hint), binding.Id));
    }

    private void OpenCaptureBranch(GestureBindingDto binding)
    {
        if (CaptureBranch(_settings.Current.Gestures, binding) is not { } branch) return;
        var page = BindingPage(binding);
        _settingsPages[page.Id] = page;
        _flowReturnPage = page.Id;
        StartBehaviorEdit();
        _settingsScroll.Remove("flow");
        _behaviorFlow = binding.EntryId;
        _behaviorPath.Add(branch.Pick.Id);
        _behaviorPorts[branch.Pick.Id] = DefaultPort(branch.Pick);
        if (branch.Pick.RecordMode)
        {
            _behaviorPath.Add(branch.Capture.Id);
            _behaviorPorts[branch.Capture.Id] = BehaviorPorts.Done;
        }
        NavigateSettings("flow", true, _ => RevealActionSettings());
    }

    private void AddFollowUpLinks(StackPanel panel, List<string> ids)
    {
        var graph = _settings.Current.Gestures.Graph;
        if (ids.Count == 0 || graph.Node(ids[^1]) is not { } last) return;
        var bar = new WrapPanel();
        void Link(Str title, params BehaviorNode[] nodes)
        {
            if (nodes.Any(node => _behaviorPath.Contains(node.Id)) || _behaviorPath.Count + nodes.Length > 33) return;
            var button = AboutButton(title);
            button.Margin = new Thickness(0, 4, 8, 2);
            button.Tag = "behavior-follow:" + nodes[^1].Id;
            button.Click += (_, _) =>
            {
                if (_showBehaviorMap && graph.Flow(_behaviorFlow) is { } flow)
                {
                    _showBehaviorMap = false;
                    RefreshBehaviorMap(flow);
                }
                foreach (var node in nodes)
                {
                    _behaviorPath.Add(node.Id);
                    _behaviorPorts[node.Id] = DefaultPort(node);
                }
                RenderBehaviorDetails();
                RevealActionSettings();
            };
            bar.Children.Add(button);
        }
        static bool Editor(BehaviorNode node) =>
            node.Action is GestureActions.EditLastStill or GestureActions.EditLastVideo or GestureActions.EditResult;
        if (last.Action is GestureActions.RecordStart or GestureActions.RecordToggle)
        {
            Link(K.Behaviors.EditAfterStop, last);
            if (last.Branches.GetValueOrDefault(BehaviorPorts.Done) is [var id] && graph.Node(id) is { } edit && Editor(edit))
                Link(K.Behaviors.EditAfterOutput, last, edit);
        }
        else if (Editor(last)) Link(K.Behaviors.EditAfterOutput, last);
        if (bar.Children.Count > 0) panel.Children.Add(bar);
    }
}
