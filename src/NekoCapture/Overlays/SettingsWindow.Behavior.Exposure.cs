using System.Windows;
using System.Windows.Controls;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>在动作内配置允许各触发单独调整的设置。</summary>
public sealed partial class SettingsWindow
{
    private FrameworkElement SelectionOptions(StackPanel options)
    {
        var fold = Fluent.Revealable(options, slidePx: 0);
        fold.Tag = "behavior-selection-options";
        var label = Loc.T(K.Behaviors.SelectionOptions);
        var toggle = AboutButton(K.Behaviors.SelectionOptions);
        toggle.Tag = "behavior-toggle-options";
        toggle.HorizontalAlignment = HorizontalAlignment.Left;
        toggle.Margin = new Thickness(0, 10, 0, 2);
        var arrow = Fluent.Vector("chevron-down", 14, Theme.TextBrush);
        arrow.Margin = new Thickness(8, 0, 0, 0);
        arrow.VerticalAlignment = VerticalAlignment.Center;
        arrow.RenderTransformOrigin = new Point(0.5, 0.5);
        toggle.Content = new StackPanel { Orientation = Orientation.Horizontal,
            Children = { new TextBlock { Text = label }, arrow } };
        System.Windows.Automation.AutomationProperties.SetName(toggle, label);
        var section = new StackPanel { Children = { toggle, fold } };
        bool expanded = false;
        void RevealOptions(object sender, SizeChangedEventArgs args)
        {
            if (fold.ActualHeight + 1 < options.DesiredSize.Height) return;
            fold.SizeChanged -= RevealOptions;
            section.BringIntoView();
        }
        toggle.Click += (_, _) =>
        {
            expanded = !expanded;
            arrow.RenderTransform = new System.Windows.Media.RotateTransform(expanded ? 180 : 0);
            fold.SizeChanged -= RevealOptions;
            if (expanded) fold.SizeChanged += RevealOptions;
            if (toggle.IsLoaded && SystemParameters.ClientAreaAnimation) SetDependentSettings(fold, expanded);
            else if (expanded) Fluent.RevealOpen(fold);
            else fold.Visibility = Visibility.Collapsed;
        };
        return section;
    }

    private FrameworkElement BehaviorExposureSettings(BehaviorNode node)
    {
        var root = new StackPanel { Margin = new Thickness(0, 8, 0, 8) };
        var parameters = BehaviorParameters.For(node).ToArray();
        if (parameters.Length == 0) { root.Visibility = Visibility.Collapsed; return root; }
        var open = AboutButton(K.Behaviors.ExposeToTriggers);
        open.ToolTip = Loc.T(K.Triggers.ParametersHint);
        open.HorizontalAlignment = HorizontalAlignment.Left; open.Tag = "settings-action-exposure";
        var content = new StackPanel();
        bool expanded = false;
        open.Click += (_, _) =>
        {
            expanded = !expanded;
            TransitionContent(content, () =>
            {
                content.Children.Clear();
                if (!expanded) return;
                content.Children.Add(WorkflowNote(Loc.T(K.Behaviors.ResetWarning)));
                var cfg = _settings.Current.Gestures;
                var exposed = BehaviorParameters.Exposed(node, cfg.Bindings).Select(parameter => parameter.Id).ToHashSet();
                foreach (var parameter in parameters)
                {
                    var check = Fluent.Ui(new CheckBox { Content = Loc.T(parameter.Label), IsChecked = exposed.Contains(parameter.Id),
                        ToolTip = Loc.T(parameter.Hint), Foreground = Theme.TextBrush, FontSize = 15,
                        MinHeight = 36, Margin = new Thickness(0, 3, 0, 3), Tag = "settings-action-expose:" + parameter.Id });
                    void Save(bool enabled)
                    {
                        ChangeBehavior(() => BehaviorParameters.SetExposure(cfg, node, parameter.Id, enabled));
                        RefreshModeOverrides(node);
                    }
                    check.Checked += (_, _) => Save(true); check.Unchecked += (_, _) => Save(false);
                    content.Children.Add(check);
                }
                root.BringIntoView();
            });
        };
        root.Children.Add(open); root.Children.Add(content); return root;
    }
}
