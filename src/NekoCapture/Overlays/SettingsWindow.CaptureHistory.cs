using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>截图与录制历史的收集开关和保留数量设置。</summary>
public sealed partial class SettingsWindow
{
    private void BuildScreenshotHistorySettings(StackPanel page) =>
        BuildCaptureHistorySettings(page, "screenshot-history", "capture", K.Common.ScreenshotHistory,
            _settings.Current.ScreenshotHistoryEnabled, enabled => _settings.Mutate(s => s.ScreenshotHistoryEnabled = enabled),
            () => _settings.Current.ScreenshotHistoryLimit, limit => _settings.Mutate(s => s.ScreenshotHistoryLimit = limit));

    private void BuildRecordingHistorySettings(StackPanel page) =>
        BuildCaptureHistorySettings(page, "recording-history", "video", K.Common.RecordingHistory,
            _settings.Current.RecordingHistoryEnabled, enabled => _settings.Mutate(s => s.RecordingHistoryEnabled = enabled),
            () => _settings.Current.RecordingHistoryLimit, limit => _settings.Mutate(s => s.RecordingHistoryLimit = limit));

    private void BuildCaptureHistorySettings(StackPanel page, string id, string icon, Str title,
        bool enabled, Action<bool> setEnabled, Func<int> getLimit, Action<int> setLimit)
    {
        string toggleHint = Loc.T(K.Settings.CaptureHistoryToggleHint);
        page.Children.Add(ToggleRow(icon, Loc.T(title), toggleHint, enabled, setEnabled));
        page.Children.Add(UiNote(toggleHint));

        int min = AppSettings.CaptureHistoryMinLimit;
        int max = AppSettings.CaptureHistoryMaxLimit;
        string label = Loc.T(K.Settings.CaptureHistoryLimit);
        string hint = string.Format(Loc.T(K.Settings.CaptureHistoryLimitHint), min, max);
        var combo = new SettingsNumberCombo
        {
            Tag = id + "-limit",
            IsEditable = true,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = hint,
        };
        Fluent.Ui(combo);
        AutomationProperties.SetName(combo, label);
        AutomationProperties.SetHelpText(combo, hint);
        foreach (int preset in new[] { min, 5, 10, 20, 50, max })
            combo.Items.Add(preset.ToString());
        var refresh = BindNumericField(combo, () => getLimit(), value => setLimit((int)value),
            text => int.TryParse(text, out int value) ? Math.Clamp(value, min, max) : null,
            value => value.ToString("0"));
        _repaint.Add(() =>
        {
            Fluent.StyleComboEditable(combo);
            refresh();
        });

        var row = ChipRow("numbered-marker", hint, label);
        Grid.SetColumn(combo, 2);
        row.Children.Add(combo);
        page.Children.Add(row);
        page.Children.Add(UiNote(hint));
        Cardify(page);

        var openHistory = AboutButton(K.Actions.OpenHistoryLabel);
        openHistory.HorizontalAlignment = HorizontalAlignment.Right;
        openHistory.Margin = new Thickness(0, 8, 0, 0);
        openHistory.Click += async (_, _) => await AppHost.Current.Controller.ShowCaptureHistoryAsync();
        page.Children.Add(openHistory);
    }
}
