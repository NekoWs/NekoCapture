using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>按执行层级列出已配置的事件和动作，选择后定位到对应路径。</summary>
public sealed partial class SettingsWindow
{
    private void RefreshBehaviorMap(BehaviorFlow flow)
    {
        if (_flowMap == null || _openMap == null) return;
        _flowMap.Children.Clear();
        _openMap.Visibility = flow.Steps.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        string title = Loc.T(_showBehaviorMap ? K.Behaviors.HideMap : K.Behaviors.ShowMap);
        _openMap.Content = title;
        AutomationProperties.SetName(_openMap, title);
        if (!_showBehaviorMap || flow.Steps.Count == 0) return;
        var config = _settings.Current.Gestures;
        _flowMap.Children.Add(WorkflowNote(Loc.T(K.Behaviors.MapHint)));
        int budget = 100;
        bool more = false;
        void Visit(List<string> ids, string[] parents, string[] ports)
        {
            if (budget == 0) { more = true; return; }
            double inset = Math.Min(8, parents.Length) * 18;
            string condition = "";
            if (ports.Length > 0 && config.Graph.Node(parents[^1]) is { } owner)
            {
                condition = PortTitle(owner, ports[^1]);
                var eventTitle = WorkflowNote(condition);
                eventTitle.FontWeight = FontWeights.SemiBold;
                eventTitle.Margin = new Thickness(inset, 7, 0, 2);
                _flowMap.Children.Add(eventTitle);
            }
            for (int i = 0; i < ids.Count; i++)
            {
                if (budget == 0) { more = true; return; }
                budget--;
                string id = ids[i];
                var node = config.Graph.Node(id);
                string[] path = [.. parents, id];
                bool selected = _behaviorPath.SequenceEqual(path) && parents.Select((parent, index) =>
                    config.Graph.Node(parent) is { } ancestor && SelectedPort(ancestor, GestureActions.PortsOf(ancestor.Action)) == ports[index]).All(match => match);
                var step = Fluent.Ui(new Button
                {
                    Tag = "behavior-jump:" + id,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Background = Theme.RowBgBrush, BorderBrush = selected ? Theme.AccentBrush : Theme.StrokeSoftBrush,
                    Padding = new Thickness(9, 5, 9, 5), BorderThickness = new Thickness(1),
                    Margin = new Thickness(inset, 2, 0, 2),
                    IsEnabled = node != null && !parents.Contains(id),
                });
                string action = StepLabel(config, node);
                var row = new DockPanel();
                row.Children.Add(new TextBlock { Text = (i + 1).ToString(), MinWidth = 23, FontSize = 13, Foreground = Theme.TextDimBrush });
                row.Children.Add(new TextBlock { Text = action, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Theme.TextBrush });
                step.Content = row;
                AutomationProperties.SetName(step, $"{condition} {i + 1} {action}".TrimStart());
                step.Click += (_, _) =>
                {
                    for (int p = 0; p < ports.Length; p++) _behaviorPorts[parents[p]] = ports[p];
                    _behaviorPath.Clear(); _behaviorPath.AddRange(path);
                    _showBehaviorMap = false;
                    RefreshBehaviorMap(flow);
                    RenderBehaviorDetails();
                    _behaviorRootEditor?.Render();
                    RevealActionSettings();
                };
                _flowMap.Children.Add(step);
                if (!step.IsEnabled || node == null || parents.Length >= 32) continue;
                foreach (string port in GestureActions.PortsOf(node.Action))
                    if (node.Branches.TryGetValue(port, out var children) && children.Count != 0)
                        Visit(children, path, [.. ports, port]);
            }
        }
        Visit(flow.Steps, [], []);
        if (more) _flowMap.Children.Add(WorkflowNote(Loc.T(K.Behaviors.More)));
    }

    private void RevealActionSettings()
    {
        var target = _behaviorActionTitle;
        if (target == null) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (target != _behaviorActionTitle || !target.IsVisible || _currentSettingsPage != "flow"
                || _behaviorDetails is not { } details) return;
            // 在小窗保留上一层路径，并尽量同时显示页签、已有步骤和快捷添加。
            double top = Math.Max(0, target.TranslatePoint(new Point(), details).Y - 42);
            double height = Math.Min(details.ActualHeight - top, _settingsScroller.ViewportHeight - 28);
            if (height > 0) details.BringIntoView(new Rect(0, top, details.ActualWidth, height));
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
