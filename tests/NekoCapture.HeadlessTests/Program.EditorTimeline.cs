using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

            var timeline = VisualChildren(root).OfType<FrameworkElement>()
                .Single(view => Equals(view.ToolTip, Loc.T(K.Editor.TimelineHint)));
            Require(System.Windows.Automation.AutomationProperties.GetHelpText(timeline) == Loc.T(K.Editor.TimelineHint)
                && !VisualChildren(root).OfType<TextBlock>().Any(label => label.Text == Loc.T(K.Editor.TimelineHint)),
                "Timeline instructions must remain accessible without a permanent footer.");
            double timelineWidth = timeline.ActualWidth;
            Require(window.TimelineHandleAt(new Point(2, 18), timelineWidth) == true &&
                window.TimelineHandleAt(new Point(timelineWidth - 2, 18), timelineWidth) == false &&
                window.TimelineHandleAt(new Point(timelineWidth / 2, 18), timelineWidth) == null,
                "The full range must have draggable handles at both ends and a seekable track between them.");
            CheckTimelineHandleDrawing(timeline, trimmed: false);

            window.DragTimelineHandle(start: true, 3);
            Require(window.TrimRange == (3, 9), "Dragging the start handle must keep the last frame as the end.");
            window.DragTimelineHandle(start: false, 7);
            Require(window.TrimRange == (3, 7), "Dragging the end handle must keep the selected start.");
            CheckTimelineHandleDrawing(timeline, trimmed: true);
            window.DragTimelineHandle(start: true, 9);
            Require(window.TrimRange == (6, 7), "Dragging the start past the end must leave two frames.");
            window.DragTimelineHandle(start: false, 0);
            Require(window.TrimRange == (6, 7), "Dragging the end past the start must leave two frames.");
            Require(window.TimelineHandleAt(new Point(24 * 6 / 9.0, 18), 24) == true &&
                window.TimelineHandleAt(new Point(24 * 7 / 9.0, 18), 24) == false,
                "Adjacent handles with overlapping hit areas must both remain draggable.");
            window.DragTimelineHandle(start: true, 0);
            window.DragTimelineHandle(start: false, 9);
            Require(window.TrimRange == (0, 9), "Dragging both handles outward must restore the full range.");
            CheckTimelineHandleDrawing(timeline, trimmed: false);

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

            var image = VisualChildren(root).OfType<Image>().Single(view => view.Source is BitmapSource bitmap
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

    static void CheckTimelineHandleDrawing(FrameworkElement timeline, bool trimmed)
    {
        timeline.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(timeline.ActualWidth), (int)timeline.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(timeline);
        var shapes = VisualTreeHelper.GetDrawing(timeline).Children.OfType<GeometryDrawing>()
            .Where(drawing => drawing.Geometry is RectangleGeometry && drawing.Brush is SolidColorBrush).ToArray();
        var handles = shapes.Where(drawing => drawing.Geometry.Bounds.Height == 24).ToArray();
        var neutral = Color.FromArgb(0x80, Theme.Text.R, Theme.Text.G, Theme.Text.B);
        Require(handles.Length == 2 && handles.All(handle => ((SolidColorBrush)handle.Brush).Color == (trimmed ? Theme.Accent : neutral)),
            "The track must always draw two handles and use accent color only for a proper subrange.");
        Require(shapes.Any(drawing => drawing.Geometry.Bounds.Height == 20) == trimmed,
            "The highlighted band must only appear for a proper subrange.");
    }
}
