using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>截图与录制的设置分组及子选项。</summary>
public sealed partial class SettingsWindow
{
    private void BuildSelectionSettings(StackPanel panel)
    {
        var controls = new StackPanel();
        controls.Children.Add(EditableSelectionRow());
        controls.Children.Add(ToggleRow("resize-region", Loc.T(K.Settings.DragPreviewBorder), Loc.T(K.Settings.DragPreviewBorderHint),
            _settings.Current.DragPreviewBorder, v => _settings.Mutate(s => s.DragPreviewBorder = v)));
        controls.Children.Add(ToggleRow("mouse-cancel", Loc.T(K.Settings.RightClickCancelsPicker), Loc.T(K.Settings.RightClickCancelsPickerTip),
            _settings.Current.PickerRightClickCancel, v => _settings.Mutate(s => s.PickerRightClickCancel = v)));
        controls.Children.Add(ToggleRow("magnifier", Loc.T(K.Settings.SelectionMagnifier), Loc.T(K.Settings.WhileYouDragOrHover),
            _settings.Current.PickerMagnifier, v => _settings.Mutate(s => s.PickerMagnifier = v)));
        controls.Children.Add(ColorFormatRow());
        AddSettingsSection(panel, K.Settings.SelectionControls, controls);
        AddSettingsSection(panel, K.Settings.SelectionSnapping, BuildSelectionSnapping());

        var pregrab = DependentSettings(SliderRow("windows", Loc.T(K.Settings.WindowsPreCapturedOnFreeze), Loc.T(K.Settings.WhenBothFreezeTheScreen),
            0, 16, 1, _settings.Current.FreezePregrabMaxWindows,
            v => v <= 0 ? Loc.T(K.Settings.None) : Loc.F(K.Settings.Windows, v),
            v => _settings.Mutate(s => s.FreezePregrabMaxWindows = (int)v)), _settings.Current.FreezeOnSelect);
        var timing = new StackPanel();
        timing.Children.Add(ToggleRow("freeze", Loc.T(K.Settings.FreezeTheScreenWhileSelecting), Loc.T(K.Settings.TheInstantTheSelectionHotkey),
            _settings.Current.FreezeOnSelect, v =>
            {
                _settings.Mutate(s => s.FreezeOnSelect = v);
                SetDependentSettings(pregrab, v);
            }));
        timing.Children.Add(pregrab);
        timing.Children.Add(DelayRow());
        AddSettingsSection(panel, K.Settings.CaptureTiming, timing);
    }

    private StackPanel BuildSelectionSnapping()
    {
        var rows = new StackPanel();
        var options = new StackPanel { Margin = new Thickness(24, 0, 0, 0), IsEnabled = _settings.Current.SnapContentArea };
        options.Opacity = options.IsEnabled ? 1 : 0.5;
        options.Children.Add(SnapDwellRow());
        options.Children.Add(ToggleRow("trim-border", Loc.T(K.Settings.TrimControlBorder), Loc.T(K.Settings.TrimControlBorderHint),
            _settings.Current.TrimControlBorder, v => _settings.Mutate(s => s.TrimControlBorder = v)));
        rows.Children.Add(ToggleRow("snap", Loc.T(K.Settings.SnapToControls), Loc.T(K.Settings.HoveringSnapsToASpecific),
            _settings.Current.SnapContentArea, v =>
            {
                _settings.Mutate(s => s.SnapContentArea = v);
                options.IsEnabled = v;
                double target = v ? 1 : 0.5;
                double from = options.Opacity;
                options.Opacity = target;
                options.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(Fluent.Motion.StateMs))
                    { FillBehavior = FillBehavior.Stop, EasingFunction = Fluent.Motion.ElegantEase() });
            }));
        rows.Children.Add(options);

        var shadow = DependentSettings(ToggleRow("window-shadow", Loc.T(K.Settings.IncludeTheShadowInWindow), Loc.T(K.Settings.WithTheSwitchAbove),
            _settings.Current.WindowCaptureShadow, v => _settings.Mutate(s => s.WindowCaptureShadow = v)),
            _settings.Current.WindowCaptureEnabled);
        rows.Children.Add(ToggleRow("window", Loc.T(K.Settings.ClickAWindowToCapture), Loc.T(K.Settings.ClickingAWindowThePicker),
            _settings.Current.WindowCaptureEnabled, v =>
            {
                _settings.Mutate(s => s.WindowCaptureEnabled = v);
                SetDependentSettings(shadow, v);
            }));
        rows.Children.Add(shadow);

        var snapLast = DependentSettings(ToggleRow("snap", Loc.T(K.Settings.SnapLastRegion), Loc.T(K.Settings.SnapLastRegionHint),
            _settings.Current.SnapLastRegion, v => _settings.Mutate(s => s.SnapLastRegion = v)), _settings.Current.ShowLastRegion);
        rows.Children.Add(ToggleRow("recent-region", Loc.T(K.Settings.ShowTheLastSelection), Loc.T(K.Settings.AfterTheSelectionHotkey),
            _settings.Current.ShowLastRegion, v =>
            {
                _settings.Mutate(s => s.ShowLastRegion = v);
                SetDependentSettings(snapLast, v);
            }));
        rows.Children.Add(snapLast);
        return rows;
    }

    private void BuildCaptureFeedback(StackPanel panel)
    {
        panel.Children.Add(ToggleRow("outline", Loc.T(K.Settings.AlwaysShowTheCaptureOutline), Loc.T(K.Settings.KeepsTheCurrentCaptureRegion),
            _settings.Current.AlwaysShowRegionOutline, v => _settings.Mutate(s => s.AlwaysShowRegionOutline = v)));
        panel.Children.Add(OutlineFadeRow());
        panel.Children.Add(ToastRow());
        panel.Children.Add(CaptureSoundRow());

        Cardify(panel);
    }

    private void BuildRecordingQuality(StackPanel panel)
    {
        var fps = DependentSettings(SliderRow("speed", Loc.T(K.Settings.RecordingFrameRate), Loc.T(K.Settings.FramesCapturedPerSecondWhile),
            AppSettings.FpsMin, AppSettings.FpsMax, 5, _settings.Current.Fps,
            v => $"{v:0} fps", v => _settings.Mutate(s => s.Fps = (int)v)), !_settings.Current.FollowMonitorRefresh);
        int hz = Core.DisplayRefresh.RateOf(Capture.Monitors.All().FirstOrDefault(m => m.IsPrimary)?.DeviceName);
        var frameRate = new StackPanel();
        frameRate.Children.Add(ToggleRow("screen-refresh", Loc.T(K.Settings.RecordAtFullMonitorRefresh),
            (hz > 0 ? Loc.F(K.Settings.TheRecordingFrameRateThen2, hz, hz)
                    : Loc.T(K.Settings.TheRecordingFrameRateThen))
            + Environment.NewLine + Loc.T(K.Settings.HighRefreshPanelsAtHz),
            _settings.Current.FollowMonitorRefresh,
            v =>
            {
                _settings.Mutate(s => s.FollowMonitorRefresh = v);
                SetDependentSettings(fps, !v);
            }));
        frameRate.Children.Add(fps);
        AddSettingsSection(panel, K.Settings.FrameRateControl, frameRate);

        var content = new StackPanel();
        content.Children.Add(ToggleRow("window", Loc.T(K.Settings.RecordWindowOnly), Loc.T(K.Settings.WhenYouClickAWindow),
            _settings.Current.RecordWindowClean, v => _settings.Mutate(s => s.RecordWindowClean = v)));
        content.Children.Add(ToggleRow("app-capture", Loc.T(K.Settings.CaptureTheAppItself), Loc.T(K.Settings.WhenOnTheEditorTheRecord),
            _settings.Current.CaptureSelf, value =>
            {
                _settings.Mutate(settings => settings.CaptureSelf = value);
                foreach (Window window in Application.Current.Windows) ApplyCaptureAffinity(window);
            }));
        AddSettingsSection(panel, K.Settings.RecordingContent, content);
    }

    private void BuildRecordingFeedback(StackPanel panel)
    {
        panel.Children.Add(ToggleRow("outline", Loc.T(K.Settings.ShowTheRegionBorderWhile), Loc.T(K.Settings.DuringARecordingTheReal),
            _settings.Current.ShowRecordingBorder, v => _settings.Mutate(s => s.ShowRecordingBorder = v)));
        panel.Children.Add(ToggleRow("pointer", Loc.T(K.Settings.IncludeTheMousePointer), Loc.T(K.Settings.TheCursorAppears),
            _settings.Current.RecordIncludeCursor, v => _settings.Mutate(s => s.RecordIncludeCursor = v)));

        Cardify(panel);
    }

    private static void AddSettingsSection(StackPanel page, Str heading, StackPanel rows)
    {
        page.Children.Add(SectionHeader(Loc.T(heading)));
        page.Children.Add(SettingsCard(rows));
    }

    private static Border DependentSettings(FrameworkElement content, bool open)
    {
        var fold = Fluent.Revealable(content, slidePx: 0);
        fold.Padding = new Thickness(24, 0, 0, 0);
        if (open) Fluent.RevealOpen(fold);
        return fold;
    }

    private static void SetDependentSettings(Border fold, bool show)
    {
        if (show) Fluent.Reveal(fold, slidePx: 0);
        else Fluent.Conceal(fold, slidePx: 0);
    }
}
