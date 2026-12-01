using GestureCore;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

/// <summary>通过手势引擎和行为执行器验证输入及事件顺序。</summary>
static partial class Program
{
    static void TestHold()
    {
        var invoker = new TriggerLog();
        var engine = new GestureEngine(invoker);
        var chord = new KeyChord(ModifierKeys.Alt, 82);
        engine.SetBindings(new[] { TriggerKind.Tap, TriggerKind.Hold, TriggerKind.HoldRelease }.Select(kind =>
            new GestureBinding { Chord = chord, Trigger = kind, LongPressMs = 200 }));

        Require(engine.OnKeyDown(chord.Key, chord.Mods, 0), "The capture key must be claimed on press.");
        engine.Tick(199);
        Require(invoker.Events.Count == 0, "Hold fired before the threshold.");
        Require(engine.OnKeyUp(chord.Key, chord.Mods, 199), "The claimed key must also be claimed on release.");
        Require(invoker.Events.SequenceEqual(new[] { TriggerKind.Tap }), "Short press did not trigger Tap.");

        engine.OnKeyDown(chord.Key, chord.Mods, 1000);
        engine.Tick(1200);
        engine.Tick(1250);
        engine.OnKeyUp(chord.Key, chord.Mods, 1260);
        Require(invoker.Events.SequenceEqual(new[] { TriggerKind.Tap, TriggerKind.Hold, TriggerKind.HoldRelease }),
            "Long press must emit one Hold followed by one HoldRelease.");
    }

    sealed class TriggerLog : IChainInvoker
    {
        /// <summary>记下收到的触发类型。</summary>
        public List<TriggerKind> Events { get; } = new();
        /// <inheritdoc/>
        public void BeginBinding(GestureBinding binding) { }
        /// <inheritdoc/>
        public bool Invoke(string actionName) => false;
        /// <inheritdoc/>
        public bool InvokeChain(GestureBinding binding)
        {
            Events.Add(binding.Trigger);
            return true;
        }
    }

    static void TestRecordingRoute()
    {
        var release = new KeyChord(ModifierKeys.Alt, 82);
        var held = new KeyChord(ModifierKeys.Alt, 82);
        var other = new KeyChord(ModifierKeys.Alt, 65);
        Require(CaptureController.RecordingTriggerPriority("release", release, true, "hold", held) == 2,
            "Release did not target the recording from its own chord.");
        Require(CaptureController.RecordingTriggerPriority("release", release, true, "other", other) == 0,
            "Release may not stop a recording from another chord.");
        Require(CaptureController.RecordingTriggerPriority("release", release, true, "tray", null) == 0,
            "Release may not stop a tray recording.");
        Require(CaptureController.RecordingTriggerPriority("hotkey", null, false, "hotkey", null) == 2,
            "Retriggering a shortcut must target its own recording.");
        Require(CaptureController.RecordingTriggerPriority("stop", null, true, "other", other) == 1,
            "An explicit stop must be able to target an active recording.");
        var preset = BehaviorPresets.Create(BehaviorPresets.Separate);
        var config = new GestureConfig { Graph = preset.Graph, Bindings = preset.Bindings };
        var hold = config.Bindings.Single(binding => binding.Trigger == nameof(TriggerKind.Hold));
        var releaseBinding = config.Bindings.Single(binding => binding.Trigger == nameof(TriggerKind.HoldRelease));
        var presetChord = releaseBinding.ToBinding()!.Chord;
        Require(config.HasHoldBinding(presetChord), "The separate preset must pair HoldRelease with Hold.");
        hold.Enabled = false;
        Require(!config.HasHoldBinding(presetChord), "A disabled Hold must not claim a standalone release binding.");
    }

    static void TestPresets()
    {
        foreach (string id in new[] { BehaviorPresets.Dual, BehaviorPresets.Separate, BehaviorPresets.Single })
        {
            var scheme = BehaviorPresets.Create(id);
            Require(scheme.Bindings.All(binding => scheme.Graph.IsValid(binding.EntryId)), $"Invalid entry in {id}.");
            var calls = new List<string>();
            var shortcut = scheme.Bindings.First();
            bool ok = BehaviorRunner.RunAsync(scheme.Graph, shortcut.EntryId, node =>
            {
                calls.Add(node.Action);
                return Task.FromResult(node.Action == GestureActions.Select ? BehaviorPorts.Still : BehaviorPorts.Done);
            }).GetAwaiter().GetResult();
            string[] expected = id == BehaviorPresets.Separate ? [GestureActions.SelectOnly]
                : [GestureActions.Select, GestureActions.GrabStill, GestureActions.NotifyToast];
            Require(ok && calls.SequenceEqual(expected), $"Unexpected default capture actions in {id}.");
        }
    }

    static void TestBehaviorEvents()
    {
        var graph = new BehaviorGraph();
        var record = graph.Add(GestureActions.RecordStart);
        var started = graph.Add(GestureActions.NotifyToast);
        var save = graph.Add(GestureActions.SaveResult);
        var onFailure = graph.Add(GestureActions.NotifyToast);
        var sibling = graph.Add(GestureActions.CopyLast);
        record.Branches[BehaviorPorts.Started].Add(started.Id);
        record.Branches[BehaviorPorts.Done].Add(save.Id);
        save.Branches[BehaviorPorts.Failed].Add(onFailure.Id);
        save.ContinueOnFailure = true;
        var entry = new BehaviorFlow { Steps = [record.Id, sibling.Id] };
        graph.Flows.Add(entry);

        var calls = new List<string>();
        bool ok = BehaviorRunner.RunAsync(graph, entry.Id, async (node, emit) =>
        {
            calls.Add(node.Id);
            if (node == record) Require(await emit(BehaviorPorts.Started), "The start branch did not complete.");
            await Task.Yield();
            return node == save ? BehaviorPorts.Failed : BehaviorPorts.Done;
        }).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Require(ok && calls.SequenceEqual(new[] { record.Id, started.Id, save.Id, onFailure.Id, sibling.Id }),
            "Start, completion, failure branch, and sibling were not executed in order.");
    }
}
