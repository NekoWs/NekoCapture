using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace NekoCapture.Overlays;

/// <summary>文本输入区域保留焦点，点击设置空白处结束输入。</summary>
public sealed partial class SettingsWindow
{
    private static readonly DependencyProperty SettingsCompositionActiveProperty = DependencyProperty.RegisterAttached(
        "SettingsCompositionActive", typeof(bool), typeof(SettingsWindow));

    // 只在搜索匹配或解析数值时折叠全角 ASCII，保留编辑框原文和输入法候选状态。
    private static string FoldFullWidth(string text)
    {
        if (!text.AsSpan().ContainsAnyInRange('\uFF01', '\uFF5E')) return text;
        return string.Create(text.Length, text, (buffer, source) =>
        {
            for (int i = 0; i < source.Length; i++)
                buffer[i] = source[i] is >= '\uFF01' and <= '\uFF5E' ? (char)(source[i] - 0xFEE0) : source[i];
        });
    }

    private static void TrackSettingsComposition(UIElement input)
    {
        var start = new TextCompositionEventHandler((_, _) => input.SetValue(SettingsCompositionActiveProperty, true));
        input.AddHandler(TextCompositionManager.PreviewTextInputStartEvent, start, handledEventsToo: true);
        input.AddHandler(TextCompositionManager.PreviewTextInputUpdateEvent, start, handledEventsToo: true);
        input.AddHandler(TextCompositionManager.PreviewTextInputEvent,
            new TextCompositionEventHandler((_, _) => input.ClearValue(SettingsCompositionActiveProperty)), handledEventsToo: true);
        input.IsKeyboardFocusWithinChanged += (_, _) =>
        {
            if (!input.IsKeyboardFocusWithin) input.ClearValue(SettingsCompositionActiveProperty);
        };
    }

    private static bool SettingsCompositionOwnsKey(KeyEventArgs e)
    {
        if (e.Key is Key.ImeProcessed or Key.DeadCharProcessed) return true;
        for (var node = e.OriginalSource as DependencyObject; node != null; node = SettingsInputParent(node))
            if ((bool)node.GetValue(SettingsCompositionActiveProperty)) return true;
        return false;
    }

    private static bool SettingsInputOwnsEscape(DependencyObject? source)
    {
        for (var node = source; node != null; node = SettingsInputParent(node))
            if (node is TextBoxBase or ComboBox { IsDropDownOpen: true } or ComboBox { IsEditable: true }
                or FrameworkElement { Tag: "settings-action-picker" }) return true;
        return false;
    }

    private void CloseSettingsPopups()
    {
        ClosePalettePickers();
        CloseTrayIconPopup();
        if (_mattePop is { IsOpen: true }) _mattePop.IsOpen = false;
    }

    private bool DismissOpenSettingsPopup()
    {
        var popup = new[] { _trayIconPopup, _mattePop, _palPop, _accentPop }.FirstOrDefault(popup => popup?.IsOpen == true);
        if (popup == null) return false;
        DismissSettingsPopup(popup);
        return true;
    }

    private static void DismissSettingsPopup(Popup popup)
    {
        popup.IsOpen = false;
        if (popup.PlacementTarget is { IsVisible: true }) popup.PlacementTarget.Focus();
    }

    private static void WireSettingsPopupEscape(Popup popup)
    {
        popup.Child.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || SettingsCompositionOwnsKey(e)) return;
            e.Handled = true;
            if (!e.IsRepeat) DismissSettingsPopup(popup);
        };
    }

    private static DependencyObject? SettingsInputParent(DependencyObject node)
    {
        if (node is ComboBoxItem item && ItemsControl.ItemsControlFromItemContainer(item) is ComboBox combo) return combo;
        return node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
    }

    private static bool SettingsInputContains(DependencyObject container, DependencyObject? node)
    {
        for (; node != null; node = SettingsInputParent(node))
            if (ReferenceEquals(container, node)) return true;
        return false;
    }

    private void OnSettingsBackgroundMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Keyboard.FocusedElement is not TextBoxBase editing || e.OriginalSource is not DependencyObject source) return;
        DependencyObject boundary = editing;
        if (ReferenceEquals(editing, _settingsSearchBox))
        {
            for (var node = SettingsInputParent(editing); node != null; node = SettingsInputParent(node))
                if (node is Border { Tag: "settings-search-field" }) { boundary = node; break; }
        }
        else
        {
            for (var node = SettingsInputParent(editing); node != null; node = SettingsInputParent(node))
                if (node is ComboBox) { boundary = node; break; }
        }
        if (SettingsInputContains(boundary, source)) return;
        for (var node = source; node != null; node = SettingsInputParent(node))
            if (node is TextBoxBase or ComboBox or MenuItem || node is ButtonBase { Focusable: true }) return;
        FocusManager.SetFocusedElement(this, this);
        Keyboard.Focus(this);
    }
}
