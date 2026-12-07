using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestEditorCrop()
    {
        var region = new RectI(0, 0, 200, 160);
        var sequence = new CapturedSequence
        {
            Frames = [Frame(region.W, region.H, 0), Frame(region.W, region.H, 40)],
            Region = region, MonitorBounds = region, Fps = 25,
        };
        var window = new EditorWindow(SettingsService.Shared ?? new SettingsService(), sequence);
        try
        {
            var root = (FrameworkElement)window.Content;
            var size = new Size(window.Width, window.Height);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            var image = VisualChildren(root).OfType<Image>().Single(view => view.Source is BitmapSource bitmap
                && bitmap.PixelWidth == region.W && bitmap.PixelHeight == region.H);
            var view = (Grid)image.Parent;
            var buttons = VisualChildren(root).OfType<Button>().ToArray();
            Click("pan");
            Click("crop");
            var outlines = view.Children.OfType<Canvas>().Where(canvas => !canvas.IsHitTestVisible)
                .SelectMany(canvas => canvas.Children.OfType<Path>()).ToArray();
            Require(outlines.Length == 2 && outlines.All(path => path.Visibility == Visibility.Visible)
                && outlines.Single(path => path.Data is RectangleGeometry).Data.Bounds == window.CropBounds,
                "The crop tool must show the current crop outline and its grips without intercepting hits.");

            var b = window.CropBounds;
            Drag(new Point(b.Left - 4, b.Top + 70), new Vector(24, 20), new Rect(24, 0, 176, 160));
            b = window.CropBounds;
            Drag(new Point(b.Left + 80, b.Top - 2), new Vector(17, 20), new Rect(24, 20, 176, 140));
            b = window.CropBounds;
            Drag(new Point(b.Right + 3, b.Top + 60), new Vector(-26, -10), new Rect(24, 20, 150, 140));
            b = window.CropBounds;
            Drag(new Point(b.Left + 70, b.Bottom + 2), new Vector(-20, -24), new Rect(24, 20, 150, 116));

            b = window.CropBounds;
            var bottom = new Point(b.Left + 70, b.Bottom);
            window.ApplyCropDrag(bottom, bottom);
            window.ApplyCropDrag(bottom, bottom + new Vector(0, 80));
            CheckBounds(new Rect(24, 20, 150, 116));
            Click("undo");
            CheckBounds(new Rect(24, 20, 150, 140));
            Click("redo");
            CheckBounds(new Rect(24, 20, 150, 116));

            double width = image.Width;
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            view.RaiseEvent(wheel);
            Require(wheel.Handled && image.Width > width, "The crop view must remain zoomable.");
            b = window.CropBounds;
            double scale = image.Width / region.W;
            Drag(new Point(b.Left + 2, b.Top + b.Height / 2), new Vector(16 * scale, 20), new Rect(40, 20, 134, 116));

            b = window.CropBounds;
            Drag(new Point(b.Left + 20, b.Top + 15), new Vector(100, 83), new Rect(60, 35, 100, 83));
            b = window.CropBounds;
            Drag(new Point(b.Right, b.Top + b.Height / 2), new Vector(-b.Width - 100, 0), new Rect(60, 35, 48, 83));

            Click("pan");
            Require(outlines.All(path => path.Visibility == Visibility.Collapsed), "Crop guides must hide in browse mode.");

            void Click(string icon) => buttons.Single(button => button.Content is SvgIcon svg && svg.Icon == icon)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            void Drag(Point press, Vector delta, Rect expected)
            {
                var preview = window.CropDragBounds(press, press + delta);
                Require(!preview.IsEmpty && window.CropBounds.Contains(preview),
                    "The crop preview must stay within the current image bounds.");
                window.ApplyCropDrag(press, press + delta);
                CheckBounds(expected);
            }

            void CheckBounds(Rect expected)
            {
                var bounds = image.Clip.Bounds;
                double factor = region.W / image.Width;
                var actual = new Rect(bounds.X * factor, bounds.Y * factor, bounds.Width * factor, bounds.Height * factor);
                Require(Math.Abs(actual.X - expected.X) < 0.001 && Math.Abs(actual.Y - expected.Y) < 0.001
                    && Math.Abs(actual.Width - expected.Width) < 0.001 && Math.Abs(actual.Height - expected.Height) < 0.001,
                    $"Expected crop {expected}; found {actual}.");
            }
        }
        finally { window.Close(); }
    }
}
