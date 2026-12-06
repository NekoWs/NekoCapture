using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using NekoCapture.Core;
using NekoCapture.Native;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestColorFormatMotion()
    {
        var settings = SettingsService.Shared ?? new SettingsService();
        string originalFormat = settings.Current.ColorCopyFormat;
        var window = new SettingsWindow(settings, animateEntrance: false);
        using var source = new HwndSource(new HwndSourceParameters("Color format motion test", 700, 530)
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
        });
        try
        {
            settings.Mutate(current => current.ColorCopyFormat = "hex");
            window.Build("selection");
            var root = (FrameworkElement)window.Content;
            window.Content = null;
            source.RootVisual = root;
            root.UpdateLayout();
            var page = VisualChildren(root).OfType<StackPanel>().Single(panel => Equals(panel.Tag, "selection"));
            var selection = VisualChildren(page).OfType<SelectionHighlight>().Single();
            var hex = FindFormat("HEX");
            var rgb = FindFormat("RGB");
            var hsl = FindFormat("HSL");

            AwaitFrame(() => selection.IsLoaded && !selection.Bounds.IsEmpty);
            Rect initial = selection.Bounds;
            Require(SameSelectionBounds(initial, BoundsOf(hex)), "HEX must be highlighted at first layout.");
            Click(rgb);
            Require(settings.Current.ColorCopyFormat == "rgb" && selection.IsMoving && selection.Bounds == initial,
                "Switching to RGB must move the existing highlight from HEX.");
            // Select again before yielding to the dispatcher so a delayed frame cannot finish the first transition.
            Rect interrupted = selection.Bounds;
            Click(hsl);
            Require(selection.IsMoving && selection.Bounds == interrupted,
                "Switching to HSL mid-animation must continue from the displayed bounds.");
            AwaitFrame(() => !selection.IsMoving);
            Require(settings.Current.ColorCopyFormat == "hsl" && SameSelectionBounds(selection.Bounds, BoundsOf(hsl))
                && ReferenceEquals(hsl, FindFormat("HSL")),
                "HSL must be persisted and highlighted without rebuilding its button.");
            settings.Mutate(current => current.ColorCopyFormat = "rgb");
            AwaitFrame(() => !selection.IsMoving && SameSelectionBounds(selection.Bounds, BoundsOf(rgb)));
            Require(!Win32.IsWindowVisible(source.Handle), "The color format check must remain off the desktop.");

            Rect BoundsOf(Button target) => new(target.TranslatePoint(new Point(), (Grid)selection.Parent), target.RenderSize);
            Button FindFormat(string label) => VisualChildren(page).OfType<Button>().Single(button => Equals(button.Content, label));
        }
        finally
        {
            source.RootVisual = null;
            window.Close();
            settings.Mutate(current => current.ColorCopyFormat = originalFormat);
        }
    }
}
