using System.Text.Json;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestBehaviorEditing()
    {
        string[][] expected =
        [
            [GestureActions.Select, GestureActions.GrabStill, GestureActions.CopyLast],
            [GestureActions.Select, GestureActions.GrabStill, GestureActions.SaveResult],
            [GestureActions.Select, GestureActions.GrabStill, GestureActions.EditResult],
            [GestureActions.Select, GestureActions.GrabStill, GestureActions.PinSelection],
            [GestureActions.Select, GestureActions.OcrCopyAll],
            [GestureActions.Select, GestureActions.RecordStart, GestureActions.EditLastVideo],
            [GestureActions.CaptureFrame, GestureActions.CopyLast],
            [GestureActions.Select, GestureActions.ScrollCapture, GestureActions.CopyLast],
        ];
        var graph = new BehaviorGraph();
        Require(expected.Length == BehaviorTemplate.All.Length, "Every template needs an execution check.");
        foreach (var (template, sequence) in BehaviorTemplate.All.Zip(expected))
        {
            var flow = new BehaviorFlow();
            graph.Flows.Add(flow);
            Require(template.Apply(graph, flow) && graph.IsValid(flow.Id) && !template.Apply(graph, flow),
                "Templates must create a valid flow without overwriting existing steps.");
            var saved = JsonSerializer.Deserialize<BehaviorGraph>(JsonSerializer.Serialize(graph))!;
            var visited = new List<string>();
            bool Execute(bool cancel)
            {
                visited.Clear();
                return BehaviorRunner.RunAsync(saved, flow.Id, node =>
                {
                    visited.Add(node.Action);
                    return Task.FromResult(node.Action switch
                    {
                        GestureActions.Select when cancel => BehaviorPorts.Cancel,
                        GestureActions.Select => node.RecordMode ? BehaviorPorts.Record : BehaviorPorts.Still,
                        GestureActions.EditResult or GestureActions.EditLastVideo => BehaviorPorts.Saved,
                        _ => BehaviorPorts.Done,
                    });
                }).GetAwaiter().GetResult();
            }
            Require(Execute(false) && visited.SequenceEqual(sequence), $"Unexpected steps for {template.Name.Id}.");
            if (sequence[0] != GestureActions.Select) continue;
            Require(!saved.Node(flow.Steps.Single())!.ShowModeSwitch && !Execute(true) && visited.SequenceEqual([GestureActions.Select]),
                "Cancelling a template must not save, copy or modify anything.");
        }

        var config = new GestureConfig { Graph = graph };
        var first = graph.Flows.First();
        Require(config.UniqueFlowName(first.Name) == first.Name + " 2" && config.UniqueFlowName(first.Name, first) == first.Name,
            "Repeated templates need distinct names without counting the new flow itself.");
        var select = graph.Node(first.Steps.Single())!;
        var shared = select.Branches[BehaviorPorts.Still].Last();
        select.Branches[BehaviorPorts.Record].Add(shared);
        var callers = new BehaviorFlow { Name = "Parent" };
        graph.Flows.Add(callers);
        var call = graph.Add(GestureActions.CallBehavior); call.TargetId = first.Id; callers.Steps.Add(call.Id);
        var ancestor = new BehaviorFlow { Name = "Top" };
        graph.Flows.Add(ancestor);
        var parent = graph.Add(GestureActions.CallBehavior); parent.TargetId = callers.Id; ancestor.Steps.Add(parent.Id);
        var indexed = new BehaviorEditing(config);
        Require(indexed.SharedStep(shared) && !indexed.SharedStep(select.Id)
            && indexed.Callers(first.Id).Single() == callers && indexed.CircularTargets(call).SetEquals([callers.Id, ancestor.Id]),
            "Shared steps, callers and indirect cycles must be detected before edits.");
        var duplicate = indexed.Duplicate(first)!;
        var newSelect = graph.Node(duplicate.Steps.Single())!;
        Require(newSelect.Id != select.Id && newSelect.Branches[BehaviorPorts.Record].Single() != shared
            && newSelect.Branches[BehaviorPorts.Record].Single() == newSelect.Branches[BehaviorPorts.Still].Last() && graph.IsValid(),
            "A copy must preserve shared branches internally and isolate their nodes from the original.");
        var inactive = new GestureBindingDto { Id = "off", Enabled = false, EntryId = first.Id };
        var direct = new GestureBindingDto { Id = "direct", EntryId = ancestor.Id, Chord = "Ctrl+F5" };
        config.Bindings.AddRange([inactive, direct]);
        void Override(BehaviorNode node, string flow) => direct.Overrides[node.Id] = new()
            { [nameof(BehaviorNode.TargetId)] = JsonSerializer.SerializeToElement(flow) };
        Override(call, duplicate.Id);
        Require(new BehaviorEditing(config).Users(duplicate.Id).Single() == direct
            && new BehaviorEditing(config).Users(first.Id).Contains(inactive),
            "Disabled direct bindings and effective target overrides still need deletion protection.");
        Override(parent, first.Id);
        Require(!new BehaviorEditing(config).Users(duplicate.Id).Any(), "A stale unreachable override must not block deletion.");
        Override(parent, ancestor.Id);
        Require(graph.IsValid() && !config.RunnableFlow(direct) && config.ToBindings().Count == 0,
            "An override creating a cycle must not consume its key.");
        direct.Overrides.Clear();
        var priority = new GestureBindingDto { Id = "priority", Chord = direct.Chord, EntryId = first.Id, Priority = direct.Priority - 1 };
        var blank = new BehaviorFlow();
        graph.Flows.Add(blank);
        var empty = new GestureBindingDto { Id = "empty", Chord = direct.Chord, EntryId = blank.Id, Priority = priority.Priority - 1 };
        config.Bindings.AddRange([priority, empty]);
        Require(config.ToBindings().Count == 2 && config.ConflictOwners().Single().Value == priority
            && config.ConflictIds().SetEquals([direct.Id]), "Priority must match the engine and empty entries must not claim keys.");
        direct.Source = priority.Source = empty.Source = TriggerSources.TrayClick;
        Require(TriggerExecution.TrayClicks(config).Single == priority.Id && config.ConflictOwners()[direct.Id] == priority,
            "Tray clicks and settings must resolve to the same effective binding.");

        var full = new BehaviorGraph();
        for (int i = 0; i < BehaviorGraph.MaxNodes - 1; i++) full.Add(GestureActions.CopyLast);
        var target = new BehaviorFlow();
        full.Flows.Add(target);
        Require(BehaviorTemplate.All.All(template => !template.Apply(full, target)) && target.Steps.Count == 0 &&
            full.Nodes.Count == BehaviorGraph.MaxNodes - 1, "At the capacity limit templates must not leave partial edits.");
    }
}
