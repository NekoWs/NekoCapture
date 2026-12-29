using System.Windows;
using System.Windows.Controls;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>行为路径复用未变化的按钮，标题和换层内容一起过渡。</summary>
public sealed partial class SettingsWindow
{
    private WrapPanel? _behaviorBreadcrumbs;
    private TextBlock? _behaviorActionTitle;
    private readonly List<(string Id, string Port)> _behaviorCrumbs = new();

    private void RenderBehaviorBreadcrumbs(BehaviorNode node)
    {
        if (_behaviorBreadcrumbs is not { } breadcrumbs || _behaviorActionTitle is not { } title) return;
        var graph = _settings.Current.Gestures.Graph;
        title.Text = Loc.F(K.Common.LabelWithContext, GestureActions.LabelOf(node.Action), Loc.T(K.Behaviors.Events));
        int ancestorCount = _behaviorPath.Count - 1;
        breadcrumbs.Visibility = ancestorCount == 0 ? Visibility.Collapsed : Visibility.Visible;
        int common = 0;
        while (common < _behaviorCrumbs.Count && common < ancestorCount && graph.Node(_behaviorPath[common]) is { } ancestor
            && _behaviorCrumbs[common] == (ancestor.Id, SelectedPort(ancestor, GestureActions.PortsOf(ancestor.Action))))
            common++;
        int keep = Math.Max(0, common * 2 - 1);
        if (breadcrumbs.Children.Count > keep)
            breadcrumbs.Children.RemoveRange(keep, breadcrumbs.Children.Count - keep);
        if (_behaviorCrumbs.Count > common) _behaviorCrumbs.RemoveRange(common, _behaviorCrumbs.Count - common);
        for (int i = common; i < ancestorCount; i++)
        {
            if (i > 0)
            {
                var separator = Fluent.Vector("chevron-right", 10, Theme.TextDimBrush);
                separator.Margin = new Thickness(4, 0, 4, 0);
                breadcrumbs.Children.Add(separator);
            }
            string id = _behaviorPath[i];
            if (graph.Node(id) is not { } parent) return;
            string port = SelectedPort(parent, GestureActions.PortsOf(parent.Action));
            string label = Loc.F(K.Common.LabelWithContext, GestureActions.LabelOf(parent.Action), PortTitle(parent, port));
            int depth = i + 1;
            breadcrumbs.Children.Add(BehaviorButton(label, () => NavigateBehaviorPath(depth)));
            _behaviorCrumbs.Add((id, port));
        }
    }
}
