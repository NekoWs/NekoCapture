using NekoCapture.Core;
using NekoCapture.Runtime;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

/// <summary>验证托盘入口、旧配置升级与单击和双击的互斥判定。</summary>
static partial class Program
{
    static void TestTrayClicks()
    {
        var config = GestureConfig.CreateCurrentDefaults();
        var single = config.Bindings.Single(binding => binding.Source == TriggerSources.TrayClick);
        var twice = config.Bindings.Single(binding => binding.Source == TriggerSources.TrayDoubleClick);
        Require(single.EntryId == TrayDefaults.Settings && twice.EntryId == TrayDefaults.Capture
            && config.FlowActions(single.EntryId).SequenceEqual(new[] { GestureActions.SettingsOpen }),
            "Defaults must open settings on single click and capture on double click.");

        var gate = new TrayClickGate();
        var clicks = TriggerExecution.TrayClicks(config);
        gate.Configure(clicks.Single, clicks.Double);
        gate.Press();
        Require(gate.Release() == "" && gate.Pending && gate.Flush() == single.Id && gate.Flush() == "",
            "An isolated first release must fire the single binding once after the double-click window.");

        single.EntryId = twice.EntryId;
        clicks = TriggerExecution.TrayClicks(config);
        gate.Configure(clicks.Single, clicks.Double);
        gate.Press();
        Require(gate.Release() == "" && gate.Pending && gate.DoubleClick() == twice.Id
            && gate.Release() == "" && gate.Flush() == "",
            "Matching action chains must still wait for and dispatch only the double binding.");

        gate.Press();
        gate.Release();
        Require(gate.DoubleClick() == twice.Id, "A confirmed double click must dispatch on its own.");
        gate.Press();
        Require(gate.Release() == "" && gate.Flush() == single.Id,
            "A new press must be accepted after a double click that received no trailing release.");

        gate.Press();
        gate.Release();
        twice.Enabled = false;
        clicks = TriggerExecution.TrayClicks(config);
        gate.Configure(clicks.Single, clicks.Double);
        Require(gate.Flush() == "", "Changed bindings must cancel an outstanding single.");
        gate.Press();
        Require(gate.Release() == single.Id && !gate.Pending,
            "Single click must stay immediate when the double binding is disabled.");

        TestTrayMigration();
    }

    static void TestTrayMigration()
    {
        var stock = GestureConfig.CreateCurrentDefaults();
        var custom = BehaviorPresets.Create(BehaviorPresets.Single);
        RestoreLegacyTrayClick(stock.Bindings, stock.Graph);
        RestoreLegacyTrayClick(custom.Bindings, custom.Graph);
        var customSingle = custom.Bindings.Single(binding => binding.Source == TriggerSources.TrayClick);
        customSingle.EntryId = TrayDefaults.Scroll;
        stock.CustomScheme = custom;
        stock.TriggerRevision = 2;
        Require(stock.Migrate(), "Revision two must acquire the settings action.");
        stock.NormalizePreset();
        Require(stock.ActivePreset == BehaviorPresets.Dual && stock.CustomScheme == custom
            && stock.Bindings.Single(binding => binding.Source == TriggerSources.TrayClick).EntryId == TrayDefaults.Settings
            && customSingle.EntryId == TrayDefaults.Scroll && custom.Graph.Flow(TrayDefaults.Settings) != null
            && !stock.Migrate(), "Only the stock binding must change and migration must preserve the saved scheme.");

        var edited = GestureConfig.CreateCurrentDefaults();
        RestoreLegacyTrayClick(edited.Bindings, edited.Graph);
        RemoveHistory(edited.Bindings, edited.Graph);
        var editedSingle = edited.Bindings.Single(binding => binding.Source == TriggerSources.TrayClick);
        edited.Graph.Node(edited.Graph.Flow(TrayDefaults.Capture)!.Steps[0])!.ShowModeSwitch = false;
        var collision = edited.Graph.Add(GestureActions.HelpOpen);
        edited.Graph.Flows.Add(new BehaviorFlow { Id = TrayDefaults.Settings, Steps = [collision.Id] });
        edited.TriggerRevision = 2;
        Require(edited.Migrate() && editedSingle.EntryId == TrayDefaults.Capture
            && edited.Graph.Flow(BehaviorPresets.History) == null
            && edited.FlowActions(TrayDefaults.Settings).Single() == GestureActions.HelpOpen
            && edited.FlowActions(TrayDefaults.Settings + ".1").Single() == GestureActions.SettingsOpen,
            "Migration must preserve custom capture, removed history and an occupied settings identifier.");

        var disabled = GestureConfig.CreateCurrentDefaults();
        RestoreLegacyTrayClick(disabled.Bindings, disabled.Graph);
        var disabledSingle = disabled.Bindings.Single(binding => binding.Source == TriggerSources.TrayClick);
        disabledSingle.Enabled = false;
        disabled.TriggerRevision = 2;
        Require(disabled.Migrate() && !disabledSingle.Enabled && disabledSingle.EntryId == TrayDefaults.Capture,
            "Migration must preserve disabled bindings.");

        var incomplete = GestureConfig.CreateCurrentDefaults();
        RestoreLegacyTrayClick(incomplete.Bindings, incomplete.Graph);
        incomplete.CustomScheme = new BehaviorScheme { Graph = new BehaviorGraph { Flows = [new BehaviorFlow { Steps = null! }] } };
        incomplete.TriggerRevision = 2;
        Require(incomplete.Migrate() && incomplete.Graph.Flow(TrayDefaults.Settings) != null,
            "An incomplete saved scheme must not block migration of an active stock scheme.");
    }
}
