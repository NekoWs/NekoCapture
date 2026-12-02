using System.Windows;
using System.Windows.Controls;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>行为路径复用未变化的按钮，标题和换层内容一起过渡。</summary>
public sealed partial class SettingsWindow
{
    private WrapPanel? _behaviorBreadcrumbs;
    private TextBlock? _behaviorActionTitle;
    private readonly List<string> _behaviorCrumbs = new();

    private void RenderBehaviorBreadcrumbs(BehaviorNode node)
    {
        if (_behaviorBreadcrumbs is not { } breadcrumbs || _behaviorActionTitle is not { } title) return;
        var graph = _settings.Current.Gestures.Graph;
        title.Text = GestureActions.LabelOf(node.Action);
        int ancestorCount = _behaviorPath.Count - 1;
        breadcrumbs.Visibility = ancestorCount == 0 ? Visibility.Collapsed : Visibility.Visible;
        int common = 0;
        while (common < _behaviorCrumbs.Count && common < ancestorCount && _behaviorCrumbs[common] == _behaviorPath[common])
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
            string label = GestureActions.LabelOf(graph.Node(id)?.Action);
            int depth = i + 1;
            breadcrumbs.Children.Add(BehaviorButton(label, () => NavigateBehaviorPath(depth)));
            _behaviorCrumbs.Add(id);
        }
    }
}
