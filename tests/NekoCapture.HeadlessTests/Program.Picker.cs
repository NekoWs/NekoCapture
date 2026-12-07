using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestPickerBorderDrag()
    {
        var monitor = new MonitorInfo("Synthetic", new RectI(-640, 0, 640, 360), false);
        var outline = new RectI(-520, 70, 240, 160);
        var cases = new (int X, int Y, GrabKind Kind, RectI Resized)[]
        {
            (outline.X - 2, 150, GrabKind.Left, new(-490, 70, 210, 160)),
            (outline.Right + 2, 150, GrabKind.Right, new(-520, 70, 270, 160)),
            (-400, outline.Y - 2, GrabKind.Top, new(-520, 110, 240, 120)),
            (-400, outline.Bottom + 2, GrabKind.Bottom, new(-520, 70, 240, 200)),
            (outline.X, outline.Bottom, GrabKind.BottomLeft, new(-490, 70, 210, 200)),
        };
        foreach (var (x, y, kind, resized) in cases)
        {
            Require(AdjustGeometry.Hit(outline, x, y, 4) == kind, $"Border hit at {x},{y}.");
            Require(AdjustGeometry.Resize(outline, kind, 30, 40, monitor.Bounds).Equals(resized),
                $"{kind} must preserve the opposite edges.");
        }
        var narrow = new RectI(-520, 70, 8, 8);
        Require(AdjustGeometry.Hit(narrow, narrow.Right, narrow.Bottom, 12) == GrabKind.BottomRight,
            "When opposite hit zones overlap, the nearest corner must win.");
        var minimum = AdjustGeometry.Resize(outline, GrabKind.TopLeft, 500, 500, monitor.Bounds);
        Require(minimum.Equals(new RectI(outline.Right - 8, outline.Bottom - 8, 8, 8)),
            "Dragging past the opposite corner must preserve that corner.");
        var clipped = AdjustGeometry.Resize(outline, GrabKind.BottomRight, 500, 500, monitor.Bounds);
        Require(clipped.Right == monitor.Bounds.Right && clipped.Bottom == monitor.Bounds.Bottom,
            "Resizing must stop at the monitor boundary.");

        CheckPicker((picker, toDip) =>
        {
            picker.BeginPointer(toDip(outline.Right, 150));
            Require(picker.Cursor == Cursors.Cross, "A saved edge must start a new selection by default.");
            picker.EndPointer(toDip(outline.Right + 25, 175));
        }, new RectI(outline.Right, 150, 25, 25));

        CheckPicker((picker, toDip) =>
        {
            picker.BeginPointer(toDip(outline.Right, 150));
            Require(picker.Cursor == Cursors.SizeWE, "A visible saved edge must be directly draggable.");
            picker.EndPointer(toDip(outline.Right + 25, 175));
            var confirm = VisualChildren(picker.Content as DependencyObject ?? throw new InvalidOperationException())
                .OfType<Border>()
                .Single(b => b.Visibility == Visibility.Visible && b.Child is TextBlock text && text.Text == Loc.T(K.Common.Confirm));
            picker.BeginPointer(new Point(Canvas.GetLeft(confirm) + 1, Canvas.GetTop(confirm) + 1));
        }, new RectI(outline.X, outline.Y, outline.W + 25, outline.H), dragPreviewBorder: true);

        CheckPicker((picker, toDip) =>
        {
            picker.BeginPointer(toDip(outline.X + 1, 150));
            picker.EndPointer(toDip(outline.X + 1, 150));
        }, outline, dragPreviewBorder: true);

        CheckPicker((picker, toDip) =>
        {
            picker.BeginPointer(toDip(outline.X + 1, 150));
            picker.EndPointer(toDip(outline.X + 1, 150));
        }, outline);

        CheckPicker((picker, toDip) =>
        {
            picker.BeginPointer(toDip(-80, 280));
            picker.EndPointer(toDip(-200, 100));
        }, new RectI(-200, 100, 120, 180));

        void CheckPicker(Action<RegionPickerWindow, Func<int, int, Point>> usePicker,
            RectI expected, bool dragPreviewBorder = false)
        {
            var picker = new RegionPickerWindow(monitor, outline, showModeSwitch: false, warmup: true,
                dragPreviewBorder: dragPreviewBorder);
            try
            {
                picker.PrepareHidden();
                var dpi = VisualTreeHelper.GetDpi(picker);
                Point ToDip(int x, int y) => new((x - monitor.Bounds.X) / dpi.DpiScaleX, y / dpi.DpiScaleY);
                int completed = 0;
                picker.Result += (rect, handle) =>
                {
                    Require(rect is { } selected && selected.Equals(expected) && handle == IntPtr.Zero,
                        $"Expected region {expected}, got {rect} with handle {handle}.");
                    completed++;
                };
                usePicker(picker, ToDip);
                Require(completed == 1, "The selection must complete once.");
            }
            finally { picker.Close(); }
        }
    }
}
