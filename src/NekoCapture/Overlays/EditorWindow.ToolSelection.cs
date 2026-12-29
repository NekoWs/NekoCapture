using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>工具轨使用一个共享选中层，与按钮的悬停和按压相互独立。</summary>
public sealed partial class EditorWindow
{
    private SelectionHighlight? _toolSelection;
    private Button? _highlightedTool;

    private void RefreshToolHighlight()
    {
        if (_toolSelection == null) return;
        int index = Array.IndexOf(ToolOrder, _tool);
        var selected = index >= 0 ? _toolBtns[index] : _browseButton;
        if (_highlightedTool != null && _highlightedTool != selected)
            _highlightedTool.Foreground = Theme.TextBrush;

        var fill = Fluent.AccentOn(Theme.PanelBg, Theme.IsDark ? 0.34 : 0.24);
        if (_toolSelection.Fill is not SolidColorBrush brush || brush.Color != fill)
            _toolSelection.Fill = new SolidColorBrush(fill);
        if (selected != null) selected.Foreground = new SolidColorBrush(Fluent.AccentTextOn(fill));
        if (_highlightedTool != selected && selected?.IsLoaded == true) selected.BringIntoView();
        _highlightedTool = selected;
        PlaceToolSelection(animate: true);
    }

    private void PlaceToolSelection(bool animate)
    {
        if (_toolSelection == null || _highlightedTool is not { ActualWidth: > 0, ActualHeight: > 0 } button) return;
        Rect slot = LayoutInformation.GetLayoutSlot(button);
        double width = button.ActualWidth, height = button.ActualHeight;
        double left = slot.X + (slot.Width - width) / 2;
        double top = slot.Y + (slot.Height - height) / 2;
        _toolSelection.MoveTo(new Rect(left, top, width, height), animate);
    }
}
