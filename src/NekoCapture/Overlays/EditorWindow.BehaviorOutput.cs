using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>行为编辑结果的显式交接和关窗后首个动作的预告。</summary>
public sealed partial class EditorWindow
{
    private StackPanel? _behaviorOutput;
    private TextBlock? _behaviorNext;
    private Button? _acceptEdits;
    private string _behaviorNextLabel = "";

    private FrameworkElement BehaviorOutputRow()
    {
        _behaviorOutput = new StackPanel { Visibility = Visibility.Collapsed, Orientation = Orientation.Horizontal,
            Margin = new Thickness(6, 0, 8, 0) };
        _acceptEdits = TextButton(K.Editor.AcceptEdits, ApplyEditsToBehavior);
        _acceptEdits.Height = 26;
        _acceptEdits.Padding = new Thickness(9, 0, 9, 0);
        AutomationProperties.SetAutomationId(_acceptEdits, "editor-behavior-output");
        _behaviorOutput.Children.Add(_acceptEdits);
        _behaviorNext = WorkspaceLabel("");
        _behaviorNext.MaxWidth = 170;
        _behaviorNext.Margin = new Thickness(6, 0, 0, 0);
        _behaviorNext.Tag = "editor-follow-up";
        _behaviorOutput.Children.Add(_behaviorNext);
        return _behaviorOutput;
    }

    /// <summary>显示本次运行快照在保存出口的首个动作，显式交接不关闭编辑器。</summary>
    /// <param name="label">本地化的动作名称。</param>
    internal void ShowBehaviorFollowUp(string label)
    {
        if (!ManagedOutput || _behaviorOutput == null || _behaviorNext == null || _acceptEdits == null) return;
        _behaviorNextLabel = label;
        _behaviorNext.Text = Loc.F(K.Editor.NextStep, label);
        var hint = Loc.F(K.Editor.HandoffHint, label);
        _acceptEdits.ToolTip = _behaviorNext.ToolTip = hint;
        AutomationProperties.SetHelpText(_acceptEdits, hint);
        _behaviorOutput.Visibility = Visibility.Visible;
    }

    private void MarkBehaviorOutput()
    {
        if (_behaviorNext != null && _behaviorNextLabel.Length > 0)
            _behaviorNext.Text = Loc.F(K.Editor.AfterClose, _behaviorNextLabel);
    }
}
