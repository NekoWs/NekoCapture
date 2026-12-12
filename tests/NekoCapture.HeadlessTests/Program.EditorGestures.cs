using System.Windows;
using NekoCapture.Core;
using NekoCapture.Drawing;
using NekoCapture.Overlays;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestEditorGestures()
    {
        var stroke = new Annotation { Kind = AnnKind.Freehand };
        Require(EditorWindow.AppendStrokePoint(stroke, new Point(0.125, 0.25)), "The press starts the stroke.");
        Require(EditorWindow.ResizeAnnotation(stroke, 0, new Vector(0.2, 0.2)) == null,
            "A single dot must be movable without a competing resize gesture.");
        Require(EditorWindow.AppendStrokePoint(stroke, new Point(0.5, 0.75)), "Release supplies the final point without a move event.");
        Require(!EditorWindow.AppendStrokePoint(stroke, new Point(0.5, 0.75)) &&
            stroke.Points.SequenceEqual(new[] { (0.125f, 0.25f), (0.5f, 0.75f) }),
            "A release at the last sampled position must not repeat the point.");

        var source = new Annotation { Kind = AnnKind.Rect, Thickness = 6 };
        source.Points.AddRange(new[] { (0.25f, 0.125f), (0.625f, 0.5f) });
        Require(EditorWindow.ResizeAnnotation(source, 0, default) == null, "A click within the corner handle makes no edit.");
        var resized = EditorWindow.ResizeAnnotation(source, 0, new Vector(-0.125, 0.125));
        Require(resized != null && resized.Points.SequenceEqual(new[] { (0.125f, 0.25f), (0.625f, 0.5f) }) &&
            resized.Thickness == source.Thickness, "A release uses the pointer displacement and keeps the opposite corner anchored.");
        Require(source.Points.SequenceEqual(new[] { (0.25f, 0.125f), (0.625f, 0.5f) }),
            "Producing or dropping a resize preview cannot mutate the committed annotation.");
        var clamped = EditorWindow.ResizeAnnotation(source, 0, new Vector(1, 1));
        Require(clamped != null && clamped.Points[0].X < clamped.Points[1].X &&
            clamped.Points[0].Y < clamped.Points[1].Y && clamped.Points[1] == source.Points[1],
            "Dragging past the opposite corner clamps the size and preserves the anchor.");

        double half = ZoomMath.WheelFactor(60, 1.15);
        Require(half is > 1 and < 1.15 && Math.Abs(half * half - 1.15) < 1e-10 &&
            Math.Abs(ZoomMath.WheelFactor(-120, 1.15) * 1.15 - 1) < 1e-10 &&
            ZoomMath.WheelFactor(0, 1.15) == 1,
            "High-resolution and conventional wheel deltas must scale proportionally in both directions.");
    }
}
