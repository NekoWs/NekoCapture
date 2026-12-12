using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>在发起操作的按钮内显示成功反馈，保持按钮文字与布局稳定。</summary>
public sealed partial class EditorWindow
{
    readonly record struct OutputIcon(Grid Slot, SvgIcon Normal, SvgIcon Check, DispatcherTimer Hold);

    OutputIcon? _saveFeedback, _copyFeedback;

    (Button Button, TextBlock Label) OutputButton(Str label, string icon, Action<Button> click, string command, bool copy = false)
    {
        var button = TextButton(label, null, command, primary: !copy);
        button.Click += (_, _) => click(button);
        var normal = Fluent.Vector(icon, 16);
        var check = Fluent.Vector("check", 16, copy ? Theme.SuccessBrush : null);
        var slot = new Grid { Width = 16, Height = 16, Children = { normal, check }, VerticalAlignment = VerticalAlignment.Center };
        foreach (var visual in new[] { normal, check })
        {
            visual.RenderTransformOrigin = new Point(0.5, 0.5);
            visual.RenderTransform = new ScaleTransform(1, 1);
        }
        check.Opacity = 0;
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(slot);
        var caption = new TextBlock { Text = Loc.T(label), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0) };
        content.Children.Add(caption);
        if (copy && MultiFrame)
        {
            var arrow = Fluent.Vector("chevron-down", 10);
            arrow.Margin = new Thickness(5, 0, 0, 0);
            content.Children.Add(arrow);
        }
        button.Content = content;
        AutomationProperties.SetAutomationId(button, copy ? "editor-copy" : "editor-export");
        var hold = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Fluent.Motion.OutputFeedbackHoldMs) };
        var feedback = new OutputIcon(slot, normal, check, hold);
        hold.Tick += (_, _) => ClearOutputFeedback(feedback);
        if (copy) _copyFeedback = feedback;
        else _saveFeedback = feedback;
        return (button, caption);
    }

    void ShowOutputSuccess(bool copy, string message)
    {
        if (_userClosed) return;
        if ((copy ? _copyFeedback : _saveFeedback) is { } feedback)
        {
            SetOutputFeedback(feedback, success: true);
            feedback.Hold.Stop();
            feedback.Hold.Start();
        }
        ShowSnack(message);
        if (_snackText is { } text && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    void ClearOutputFeedback(bool copy)
    {
        if ((copy ? _copyFeedback : _saveFeedback) is { } feedback) ClearOutputFeedback(feedback);
    }

    static void ClearOutputFeedback(OutputIcon feedback)
    {
        feedback.Hold.Stop();
        SetOutputFeedback(feedback, success: false);
    }

    static void SetOutputFeedback(OutputIcon feedback, bool success)
    {
        bool animate = feedback.Slot.IsLoaded && SystemParameters.ClientAreaAnimation;
        TransitionIcon(feedback.Normal, !success, animate);
        TransitionIcon(feedback.Check, success, animate);
    }

    static void TransitionIcon(SvgIcon icon, bool visible, bool animate)
    {
        var scale = (ScaleTransform)icon.RenderTransform;
        double opacity = visible ? 1 : 0;
        double size = visible ? 1 : 0.75;
        double fromOpacity = icon.Opacity;
        double fromSize = fromOpacity <= 0 && visible ? 0.75 : scale.ScaleX;
        icon.Opacity = opacity;
        scale.ScaleX = scale.ScaleY = size;
        icon.BeginAnimation(OpacityProperty, Motion(fromOpacity, opacity));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Motion(fromSize, size));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Motion(fromSize, size));

        AnimationTimeline? Motion(double from, double to) => animate && Math.Abs(from - to) > 0.001
            ? Fluent.NavigationMotion(from, to, Fluent.Motion.StateMs) : null;
    }
}
