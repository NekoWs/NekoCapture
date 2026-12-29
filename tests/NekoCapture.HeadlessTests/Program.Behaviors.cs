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

        engine.OnKeyDown(chord.Key, chord.Mods, 2000);
        engine.ResetInput();
        engine.Tick(2400);
        engine.OnKeyUp(chord.Key, chord.Mods, 2401);
        Require(!engine.NeedsTick && invoker.Events.Count == 3, "Suspending a pending hold must not fire it on resume.");
        engine.OnKeyDown(chord.Key, chord.Mods, 3000);
        engine.OnKeyUp(chord.Key, chord.Mods, 3050);
        Require(invoker.Events.Count == 4 && invoker.Events[^1] == TriggerKind.Tap, "Resetting pending input must preserve all bindings.");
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
        TestBehaviorSnapshot();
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
            var history = scheme.Bindings.Single(binding => binding.Id == BehaviorPresets.History);
            calls.Clear();
            ok = BehaviorRunner.RunAsync(scheme.Graph, history.EntryId, node =>
            {
                calls.Add(node.Action);
                return Task.FromResult(BehaviorPorts.Done);
            }).GetAwaiter().GetResult();
            Require(ok && calls.SequenceEqual(new[] { GestureActions.OpenHistory })
                && history.Chord == BehaviorPresets.HistoryChord, $"Invalid history shortcut in {id}.");
        }
        TestHistoryShortcutMigration();
    }

    static void TestBehaviorSnapshot()
    {
        var config = GestureConfig.CreateCurrentDefaults();
        var binding = config.Bindings.First();
        var selection = config.Graph.Nodes.First(n => n.Action == GestureActions.Select);
        selection.ExposedParameters = [nameof(BehaviorNode.RecordMode)];
        binding.Overrides[selection.Id] = new()
        {
            [nameof(BehaviorNode.RecordMode)] = System.Text.Json.JsonSerializer.SerializeToElement(!selection.RecordMode)
        };
        var snapshot = config.BindingGraph(binding);
        var node = snapshot.Node(selection.Id)!;
        Require(node.RecordMode != selection.RecordMode, "触发参数应仅作用于运行副本。");
        node.Branches[BehaviorPorts.Still].Clear();
        node.ExposedParameters!.Clear();
        snapshot.Flow(binding.EntryId)!.Steps.Clear();
        Require(selection.Branches[BehaviorPorts.Still].Count > 0 && selection.ExposedParameters.Count == 1
            && config.Graph.Flow(binding.EntryId)!.Steps.Count > 0, "运行副本不能改写共享列表。");
    }

    static void TestHistoryShortcutMigration()
    {
        var config = GestureConfig.CreateCurrentDefaults();
        var saved = BehaviorPresets.Create(BehaviorPresets.Single);
        config.CustomScheme = saved;
        config.TriggerRevision = 1;
        RestoreLegacyTrayClick(config.Bindings, config.Graph);
        RestoreLegacyTrayClick(saved.Bindings, saved.Graph);
        RemoveHistory(config.Bindings, config.Graph);
        RemoveHistory(saved.Bindings, saved.Graph);
        Require(config.Migrate(), "An older preset must acquire the history shortcut.");
        config.NormalizePreset();
        Require(config.ActivePreset == BehaviorPresets.Dual, "Adding history must preserve an untouched built-in preset.");
        Require(saved.Bindings.Any(binding => binding.Id == BehaviorPresets.History), "A saved custom scheme also needs history.");
        Require(!config.Migrate(), "History shortcut migration must report changes once.");

        var customized = new GestureConfig { Enabled = false, TriggerRevision = 1 };
        var occupied = new GestureBindingDto
        {
            Id = "user.shortcut", Chord = "shift+alt+control+h", Trigger = nameof(TriggerKind.Hold), Enabled = false,
            Actions = [GestureActions.HelpOpen],
        };
        customized.Bindings.Add(occupied);
        Require(customized.Migrate(), "An older customized scheme must acquire the history shortcut.");
        var history = customized.Bindings.Single(binding => binding.Id == BehaviorPresets.History);
        Require(history.Chord == BehaviorPresets.AlternateHistoryChord && !customized.Enabled
            && occupied.Chord == "shift+alt+control+h" && !occupied.Enabled,
            "An occupied chord must be preserved, even for a disabled binding with a different trigger kind.");
        RemoveHistory(customized.Bindings, customized.Graph);
        Require(!customized.Migrate() && customized.Bindings.Count == 1,
            "A removed history shortcut must stay removed.");
        customized.TriggerRevision = 1;
        customized.Bindings.Clear();
        Require(customized.Migrate() && customized.Bindings.Single().Id == BehaviorPresets.History,
            "An older scheme with no shortcuts must also receive the new history shortcut.");

        var full = new GestureConfig { TriggerRevision = 1 };
        while (full.Graph.Flows.Count < BehaviorGraph.MaxFlows) full.Graph.Flows.Add(new BehaviorFlow());
        Require(full.Migrate() && full.Graph.IsValid() && full.Bindings.Count == 0,
            "Migration must preserve a valid graph whose flow list is full.");

        var extraChord = new GestureConfig { TriggerRevision = 1, Bindings = [occupied,
            new GestureBindingDto { Id = "user.alternate", Chord = BehaviorPresets.AlternateHistoryChord }] };
        Require(extraChord.Migrate()
            && extraChord.Bindings.Single(binding => binding.Id == BehaviorPresets.History).Chord == "Ctrl+Alt+Shift+J",
            "When both preferred chords are already assigned, another free candidate must be selected.");
        RemoveHistory(extraChord.Bindings, extraChord.Graph);
        foreach (string key in new[] { "J", "L", "Y" })
            extraChord.Bindings.Add(new GestureBindingDto { Id = "user." + key, Chord = "Ctrl+Alt+Shift+" + key });
        extraChord.TriggerRevision = 1;
        Require(extraChord.Migrate()
            && extraChord.Bindings.Single(binding => binding.Id == BehaviorPresets.History).Chord.Length == 0,
            "When every candidate chord is assigned, the new trigger must remain available for key assignment.");
    }

    static void RestoreLegacyTrayClick(List<GestureBindingDto> bindings, BehaviorGraph graph)
    {
        var settings = graph.Flow(TrayDefaults.Settings)!;
        graph.Nodes.RemoveAll(node => settings.Steps.Contains(node.Id));
        graph.Flows.Remove(settings);
        bindings.Single(binding => binding.Source == TriggerSources.TrayClick).EntryId = TrayDefaults.Capture;
    }

    static void RemoveHistory(List<GestureBindingDto> bindings, BehaviorGraph graph)
    {
        var flow = graph.Flow(BehaviorPresets.History)!;
        graph.Nodes.RemoveAll(node => flow.Steps.Contains(node.Id));
        graph.Flows.Remove(flow);
        bindings.RemoveAll(binding => binding.Id == BehaviorPresets.History);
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
