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

    private void DetachHotkeyAnimated(GestureBindingDto binding)
    {
        if (!_settings.Current.Gestures.Bindings.Contains(binding)) return;
        _settings.Mutate(settings => settings.Gestures.Bindings.Remove(binding));
        AppHost.Current.InstallHotkeys();
        foreach (var paint in _hotClashSync) paint();
        _hotBoxes.Remove(binding.Id);
        _hotRows.Remove(binding.Id, out var row);

        if (_currentSettingsPage == "binding:" + binding.Id)
        {
            NavigateSettings("hotkeys", true);
            return;
        }

        if (row != null)
            RemoveSettingsListRow(row, ShowEmptyHotkeyList);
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
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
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
