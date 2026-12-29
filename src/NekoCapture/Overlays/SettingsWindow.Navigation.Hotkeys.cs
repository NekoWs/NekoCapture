using System.Windows;
using System.Windows.Controls;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>快捷键概要、独立详情和共享行为跳转。</summary>
public sealed partial class SettingsWindow
{
    private bool _rebuildingSettingsBinding;

    private void BuildInterfaceKeys(StackPanel panel)
    {
        var ui = new StackPanel();
        ui.Children.Add(ConfirmKeyRow()); ui.Children.Add(CancelKeyRow());
        ui.Children.Add(ToastCopyRow()); Cardify(ui); panel.Children.Add(ui);
        BuildPickerNudgeKeys(panel);
        BuildEditorKeys(panel);
    }

    private void OpenSettingsBinding(GestureBindingDto binding, Action<StackPanel>? afterLayout = null)
    {
        var page = BindingPage(binding);
        _settingsPages[page.Id] = page;
        NavigateSettings(page.Id, true, afterLayout);
    }

    private SettingsPage BindingPage(GestureBindingDto binding)
    {
        bool key = binding.Source == TriggerSources.Keyboard;
        string source = key ? "hotkeys" : "tray";
        return new("binding:" + binding.Id, source, source, K.Hotkeys.Shortcut, Str.Empty, key ? "keyboard" : "tray", key ? 0 : 11,
            panel => BuildSettingsBindingDetail(panel, binding), () => HotkeyDisplayName(binding));
    }

    private void RefreshBindingSource(GestureBindingDto binding)
    {
        var page = BindingPage(binding);
        _settingsPages[page.Id] = page;
        _cat = page.Category;
        _settingsTrail.Clear();
        _settingsTrail.AddRange(CanonicalSettingsPath(page.Id));
        PaintSettingsNavigation();
        RenderSettingsBreadcrumbs();
    }

    private void BuildSettingsBindingDetail(StackPanel panel, GestureBindingDto binding)
    {
        _hotClashSync.Clear();
        _triggerConflicts = _settings.Current.Gestures.ConflictOwners();
        _hotBoxes.Clear();
        panel.Children.Add(BuildBindingInputCard(binding));
        panel.Children.Add(BuildBindingBehaviorCard(binding));
    }

    private void RefreshSettingsBindingDetail()
    {
        if (_rebuildingSettingsBinding || !_currentSettingsPage.StartsWith("binding:", StringComparison.Ordinal)) return;
        var binding = _settings.Current.Gestures.Bindings.FirstOrDefault(b => "binding:" + b.Id == _currentSettingsPage);
        if (binding == null) return;
        if (!_settingsBodies.TryGetValue(_currentSettingsPage, out var panel)) return;
        _rebuildingSettingsBinding = true;
        try { _hotClashSync.Clear(); _hotBoxes.Clear(); panel.Children.Clear(); BuildSettingsBindingDetail(panel, binding); }
        finally { _rebuildingSettingsBinding = false; }
    }

    private void InvalidateSettingsBindings()
    {
        foreach (string id in _settingsPages.Keys.Where(id => id.StartsWith("binding:", StringComparison.Ordinal)).ToArray())
        {
            if (_settingsBodies.Remove(id, out var body)) _settingsHost.Children.Remove(body);
            _settingsPages.Remove(id); _settingsScroll.Remove(id);
        }
    }
}
