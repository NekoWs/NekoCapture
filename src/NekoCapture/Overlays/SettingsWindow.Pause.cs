using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shell;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>全局快捷键暂停期间，在所有设置页提供同一个恢复入口。</summary>
public sealed partial class SettingsWindow
{
    private FrameworkElement BuildPausedShortcuts()
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 44, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            Tag = "settings-pause-indicator",
        };
        var status = WorkflowNote(Loc.T(K.Tray.PauseStatus));
        status.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(status);
        var resume = AboutButton(K.Tray.Resume);
        resume.Tag = "settings-resume";
        resume.Margin = new Thickness(9, 0, 0, 0);
        resume.Padding = new Thickness(10, 4, 10, 4);
        resume.ToolTip = Loc.T(K.Tray.ResumeKeys);
        AutomationProperties.SetName(resume, Loc.T(K.Tray.ResumeKeys));
        WindowChrome.SetIsHitTestVisibleInChrome(resume, true);
        resume.Click += (_, e) => { e.Handled = true; HotkeyManager.Paused = false; };
        row.Children.Add(resume);
        void Update() => row.Visibility = HotkeyManager.Paused ? Visibility.Visible : Visibility.Collapsed;
        HotkeyManager.PauseChanged += Update;
        Closed += (_, _) => HotkeyManager.PauseChanged -= Update;
        Update();
        return row;
    }
}
