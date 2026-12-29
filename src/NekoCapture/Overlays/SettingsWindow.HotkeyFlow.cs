using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>触发删除同步更新配置，列表在行退场期间连续补位。</summary>
public sealed partial class SettingsWindow
{
    private readonly Dictionary<string, FrameworkElement> _hotRows = new();

    private StackPanel? _hotRecovery, _trayRecovery;
    private (GestureBindingDto Binding, int Position, List<GestureBindingDto> Owner)? _removedTrigger;

    private void DetachHotkeyAnimated(GestureBindingDto binding)
    {
        var bindings = _settings.Current.Gestures.Bindings;
        int at = bindings.IndexOf(binding);
        if (at < 0) return;
        _removedTrigger = (binding, at, bindings);
        _settings.Mutate(settings => settings.Gestures.Bindings.Remove(binding));
        AppHost.Current.InstallHotkeys();
        RefreshTriggerState();
        _hotBoxes.Remove(binding.Id);
        _hotRows.Remove(binding.Id, out var row);
        ShowTriggerRecovery();
        bool keyboard = binding.Source == TriggerSources.Keyboard;
        if (_currentSettingsPage == "binding:" + binding.Id)
            NavigateSettings(keyboard ? "hotkeys" : "tray", true);
        else if (!keyboard) RenderTrayMenu();
        else if (row != null) RemoveSettingsListRow(row, ShowEmptyHotkeyList);
    }

    private void ShowTriggerRecovery()
    {
        _hotRecovery?.Children.Clear();
        _trayRecovery?.Children.Clear();
        var cfg = _settings.Current.Gestures;
        if (_removedTrigger is not { } removed || cfg.Bindings != removed.Owner) return;
        var binding = removed.Binding;
        var host = binding.Source == TriggerSources.Keyboard ? _hotRecovery : _trayRecovery;
        if (host == null) return;
        var bar = new DockPanel { Margin = new Thickness(0, 4, 0, 10) };
        var restore = AboutButton(K.Behaviors.RestoreTrigger);
        restore.Tag = "trigger-restore";
        restore.Margin = new Thickness(8, 0, 0, 0);
        restore.Click += (_, _) =>
        {
            var current = _settings.Current.Gestures;
            if (current.Bindings != removed.Owner || current.Bindings.Any(b => b.Id == binding.Id)) return;
            _removedTrigger = null;
            if (binding.EntryId.Length != 0 && current.Graph.Flow(binding.EntryId) == null) SetBindingBehavior(binding, "");
            current.Bindings.Insert(Math.Min(removed.Position, current.Bindings.Count), binding);
            CommitHotkeys();
            ShowTriggerRecovery();
            if (_currentSettingsPage == "hotkeys") RebuildHotkeys();
            else if (_settingsBodies.TryGetValue("tray", out var tray)) { tray.Children.Clear(); BuildTrayPage(tray); }
        };
        DockPanel.SetDock(restore, Dock.Right); bar.Children.Add(restore);
        bar.Children.Add(WorkflowNote(Loc.F(K.Behaviors.RemovedTrigger, HotkeyDisplayName(binding))));
        host.Children.Add(bar);
        if (host.IsVisible) host.BringIntoView();
    }

    private static void RemoveSettingsListRow(FrameworkElement row, Action? afterRemoval = null)
    {
        if (row.Parent is not Panel host) return;
        row.IsEnabled = false;
        row.IsHitTestVisible = false;
        var shift = new TranslateTransform();
        var transform = new TransformGroup();
        if (row.RenderTransform is { } current) transform.Children.Add(current);
        transform.Children.Add(shift);
        row.RenderTransform = transform;
        row.ClipToBounds = true;
        var span = TimeSpan.FromMilliseconds(Fluent.Motion.StateMs);
        var ease = Fluent.Motion.ElegantEase();
        var shrink = new DoubleAnimation(row.ActualHeight, 0, span) { EasingFunction = ease };
        shrink.Completed += (_, _) =>
        {
            if (row.Parent != host) return;
            host.Children.Remove(row);
            afterRemoval?.Invoke();
        };
        row.BeginAnimation(HeightProperty, shrink);
        row.BeginAnimation(MarginProperty, new ThicknessAnimation(row.Margin, new Thickness(), span) { EasingFunction = ease });
        row.BeginAnimation(OpacityProperty, new DoubleAnimation(row.Opacity, 0, span) { EasingFunction = ease });
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, 10, span) { EasingFunction = ease });
    }
}
