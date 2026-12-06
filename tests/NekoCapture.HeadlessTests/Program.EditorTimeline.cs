using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestEditorTimeline()
    {
        var region = new RectI(0, 0, 32, 24);
        var sequence = new CapturedSequence
        {
            Frames = Enumerable.Range(0, 10).Select(index => Frame(region.W, region.H, index * 40)).ToArray(),
            Region = region,
            MonitorBounds = region,
            Fps = 25,
        };
        var window = new EditorWindow(SettingsService.Shared ?? new SettingsService(), sequence);
        try
        {
            var root = (FrameworkElement)window.Content;
            var bounds = new Size(window.Width, window.Height);
            root.Measure(bounds);
            root.Arrange(new Rect(bounds));
            root.UpdateLayout();

            window.SeekTimeline(6, extendSelection: false);
            window.SeekTimeline(3, extendSelection: false);
            Require(window.TrimRange == (0, 9), "Seeking while dragging must leave the full range intact.");
            window.SeekTimeline(1, extendSelection: true);
            Require(window.TrimRange == (1, 3), "Shift-click must select from the playhead to the target in either direction.");
            window.SeekTimeline(8, extendSelection: true);
            Require(window.TrimRange == (3, 8), "Repeated Shift-clicks must retain the same anchor.");
            window.SeekTimeline(3, extendSelection: false);
            window.SeekTimeline(4, extendSelection: false);
            Require(window.TrimRange == (3, 8), "Seeking across a selected endpoint must keep the chosen range.");
            window.SeekTimeline(7, extendSelection: true);
            Require(window.TrimRange == (4, 7), "A subsequent seek must establish a new anchor.");

            var menu = window.BuildTimelineMenu();
            var clear = (MenuItem)menu.Items[0];
            var copy = (MenuItem)menu.Items[1];
            Require(clear.IsEnabled && (string)clear.Header == Loc.T(K.Editor.ClearTimelineSelection)
                && (string)copy.Header == Loc.T(K.Common.Copy), "The timeline menu must offer clearing and copying.");
            Require(copy.Items.OfType<MenuItem>().Select(item => (string)item.Header)
                .SequenceEqual(new[] { "GIF", "MP4", "WebM", Loc.F(K.Editor.CurrentFrameFormat, "PNG") }),
                "All copy formats must be children of the copy menu.");
            clear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(window.TrimRange == (0, 9) && !((MenuItem)window.BuildTimelineMenu().Items[0]).IsEnabled,
                "Clear must restore the full range and disable itself.");

            var image = VisualChildren(root).OfType<Image>().Single(view => view.Source is System.Windows.Media.Imaging.BitmapSource bitmap
                && bitmap.PixelWidth == region.W && bitmap.PixelHeight == region.H);
            var preview = (FrameworkElement)image.Parent;
            double width = image.Width;
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            preview.RaiseEvent(wheel);
            Require(wheel.Handled && image.Width > width, "A plain wheel event over the preview must zoom in.");
        }
        finally { window.Close(); }
    }
}
