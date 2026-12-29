using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Input;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>行为详情中的撤销与重做，仅覆盖本次编辑影响的行为和触发参数。</summary>
public sealed partial class SettingsWindow
{
    private sealed record BehaviorEdit(BehaviorGraph Graph, string Preset, BehaviorScheme? Custom,
        Dictionary<GestureBindingDto, Dictionary<string, Dictionary<string, JsonElement>>> Overrides,
        string[] Path, Dictionary<string, string> Ports);
    private readonly List<BehaviorEdit> _behaviorUndo = new(), _behaviorRedo = new();
    private Button? _undoBehavior, _redoBehavior;

    private BehaviorEdit CaptureEdit()
    {
        var config = _settings.Current.Gestures;
        return new(config.Graph.Snapshot(), config.ActivePreset,
            config.ActivePreset == BehaviorPresets.Custom ? null : config.CustomScheme,
            config.Bindings.Where(binding => binding.Overrides.Count != 0).ToDictionary(binding => binding,
                binding => binding.Overrides.ToDictionary(pair => pair.Key, pair => new Dictionary<string, JsonElement>(pair.Value))),
            _behaviorPath.ToArray(), new(_behaviorPorts));
    }

    private BehaviorEdit CaptureEditForNewBehavior() => CaptureEdit() with
    {
        Path = [], Ports = new(), Preset = BehaviorPresets.Custom, Custom = null,
    };

    private void StartBehaviorEdit()
    {
        _behaviorUndo.Clear();
        _behaviorRedo.Clear();
        _behaviorPorts.Clear();
        _behaviorPath.Clear();
        _showBehaviorMap = _showBehaviorUsers = false;
    }

    private void ChangeBehavior(Action change)
    {
        var before = CaptureEdit();
        change();
        _behaviorRedo.Clear();
        _behaviorUndo.Add(before);
        // 大方案减少保留的层数，避免每个编辑快照长时间持有整张行为图。
        int limit = Math.Clamp(24000 / Math.Max(1, before.Graph.Nodes.Count), 4, 40);
        if (_behaviorUndo.Count > limit) _behaviorUndo.RemoveRange(0, _behaviorUndo.Count - limit);
        CommitBehaviorGraph();
        RefreshBehaviorStatus();
    }

    private void RestoreBehavior(bool undo)
    {
        var take = undo ? _behaviorUndo : _behaviorRedo;
        if (take.Count == 0 || _currentSettingsPage != "flow") return;
        var target = take[^1];
        take.RemoveAt(take.Count - 1);
        (undo ? _behaviorRedo : _behaviorUndo).Add(CaptureEdit());
        _behaviorPath.Clear(); _behaviorPath.AddRange(target.Path);
        _behaviorPorts.Clear();
        foreach (var (node, port) in target.Ports) _behaviorPorts[node] = port;
        _settings.Mutate(settings =>
        {
            var config = settings.Gestures;
            config.Graph = target.Graph;
            config.ActivePreset = target.Preset;
            if (target.Custom != null) config.CustomScheme = target.Custom;
            foreach (var binding in config.Bindings)
                binding.Overrides = target.Overrides.GetValueOrDefault(binding) ?? new();
        });
        AppHost.Current.InstallHotkeys();
        RenderBehaviors();
    }

    private bool BehaviorHistoryKey(KeyEventArgs e)
    {
        if (_currentSettingsPage != "flow" || e.Key is not (Key.Z or Key.Y)
            || e.KeyboardDevice.Modifiers != ModifierKeys.Control
            || SettingsInputOwnsEscape(e.OriginalSource as System.Windows.DependencyObject) || _settingsSearchBox.IsKeyboardFocusWithin) return false;
        RestoreBehavior(e.Key == Key.Z);
        return true;
    }
}
