using NekoCapture.Capture;
using NekoCapture.Overlays;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestPickerDragRelease()
    {
        var monitor = new RectI(-640, 0, 640, 360);
        Check((-50, 280), (75, 450), (-50, 280), (75, 450), new(-50, 280, 50, 80), (0, 360));
        Check((-500, 50), (-800, -75), (-500, 50), (-800, -75), new(-640, 0, 140, 50), (-640, 0));
        Check((-524, 81), (-516, 201), (-520, 80), (-520, 201), new(-524, 80, 8, 121), (-516, 201));
        Check((-524, 81), (-490, 101), (-520, 80), (-490, 101), new(-520, 80, 30, 21), (-490, 101));

        void Check((int X, int Y) rawStart, (int X, int Y) rawEnd, (int X, int Y) snappedStart,
            (int X, int Y) snappedEnd, RectI expected, (int X, int Y) expectedCorner)
        {
            var region = RegionPickerWindow.ResolveDragRect(rawStart, rawEnd, snappedStart, snappedEnd,
                monitor, out var corner);
            Require(region.Equals(expected) && corner == expectedCorner,
                $"Expected selection {expected} with corner {expectedCorner}, got {region} with corner {corner}.");
        }
    }
}
