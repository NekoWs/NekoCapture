using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NekoCapture.Core;

/// <summary>使用可移动选中层的分段选择控件。</summary>
public static partial class Fluent
{
    /// <summary>构建共用选中层的水平分段，重绘时保持按钮实例。</summary>
    /// <typeparam name="T">选项标识类型。</typeparam>
    /// <param name="choices">有序的选项标识、内容和提示。</param>
    /// <param name="selected">读取当前选项。</param>
    /// <param name="select">提交新选项。</param>
    /// <param name="minWidth">单个分段的最小宽度。</param>
    /// <returns>可加入布局的轨道与同步选中状态及配色的回调。</returns>
    internal static (Border Rail, Action Refresh) Segments<T>(IEnumerable<(T Id, object Content, string? Tip)> choices,
        Func<T> selected, Action<T> select, double minWidth = 52) where T : notnull
    {
        var options = new StackPanel { Orientation = Orientation.Horizontal };
        var selection = new SelectionHighlight(10);
        var switcher = new Grid { Children = { selection, options } };
        var rail = TabRailFrame(switcher);
        rail.HorizontalAlignment = HorizontalAlignment.Right;
        rail.VerticalAlignment = VerticalAlignment.Center;
        var buttons = new Dictionary<T, Button>();
        var comparison = EqualityComparer<T>.Default;
        T current = selected();
        foreach (var (id, content, tip) in choices)
        {
            var button = TabRailButton(content, tip);
            button.MinWidth = minWidth;
            if (content is SvgIcon)
                System.Windows.Automation.AutomationProperties.SetName(button, tip);
            button.Click += (_, _) =>
            {
                if (comparison.Equals(selected(), id)) return;
                select(id);
                Refresh();
            };
            buttons.Add(id, button);
            options.Children.Add(button);
        }

        void PlaceSelection(bool animate)
        {
            if (!switcher.IsVisible || !buttons.TryGetValue(current, out var target)
                || target.ActualWidth <= 0 || target.ActualHeight <= 0) return;
            var origin = target.TranslatePoint(new Point(), switcher);
            selection.MoveTo(new Rect(origin, target.RenderSize), animate);
        }

        void Refresh()
        {
            T next = selected();
            bool changed = !comparison.Equals(next, current);
            current = next;
            Color fill = TabSelectionColor;
            selection.Fill = new SolidColorBrush(fill);
            var selectedText = new SolidColorBrush(AccentTextOn(fill));
            foreach (var (id, button) in buttons)
            {
                button.Foreground = comparison.Equals(id, current) ? selectedText : Theme.TextDimBrush;
                if (button.Content is SvgIcon icon) icon.Foreground = button.Foreground;
            }
            PlaceSelection(changed || selection.IsMoving);
        }

        switcher.LayoutUpdated += (_, _) => PlaceSelection(selection.IsMoving);
        switcher.IsVisibleChanged += (_, _) =>
        {
            if (switcher.IsVisible) PlaceSelection(animate: false);
            else selection.MoveTo(Rect.Empty, animate: false);
        };
        Refresh();
        return (rail, Refresh);
    }
}
