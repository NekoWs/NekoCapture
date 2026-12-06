using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>触发卡片的紧凑启用开关。</summary>
public sealed partial class SettingsWindow : Window
{
    /// <summary>切换单条绑定是否参与触发。</summary>
    /// <param name="b">这条绑定。</param>
    /// <param name="onChanged">配置提交后的界面更新。</param>
    /// <returns>开关轨道。</returns>
    FrameworkElement EnableSwitch(GestureBindingDto b, Action onChanged)
    {
        var track = new Border
        {
            Width = 32,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(b.Enabled ? Theme.Accent : Theme.TrackBg),
            BorderBrush = new SolidColorBrush(b.Enabled ? Theme.Accent : Theme.Stroke),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
            Cursor = Cursors.Hand,
            Focusable = true,   // 键盘可达——Tab 聚焦、空格/Enter 切换
            ToolTip = Loc.T(K.Settings.OffKeepsTheSetupBut),
        };
        Fluent.ApplyKeyboardFocus(track);
        var knob = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = new SolidColorBrush(b.Enabled ? Fluent.OnAccentColor(Theme.Accent) : Colors.White),
            Stroke = new SolidColorBrush(Color.FromArgb(0x26, 0, 0, 0)),
            StrokeThickness = 1,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(3, 0, 3, 0),
            RenderTransform = new TranslateTransform(b.Enabled ? 14 : 0, 0),
        };
        track.Child = knob;
        AutomationProperties.SetName(track, Loc.T(K.Hotkeys.TriggerEnabled));
        OwnSettingsPointerPress(track);
        bool on = b.Enabled;
        void Flip()
        {
            on = !on;
            b.Enabled = on;
            Fluent.SlideToggle(knob, track, on, 14);
            CommitHotkeys();
            onChanged();
        }
        // 卡片开关自己处理鼠标与键盘。
        track.MouseLeftButtonUp += (_, e) => { Flip(); e.Handled = true; };
        track.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Space or Key.Enter) { Flip(); e.Handled = true; }
        };
        return track;
    }
}
