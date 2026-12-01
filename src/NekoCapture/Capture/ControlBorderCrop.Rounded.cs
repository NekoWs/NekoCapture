using NekoCapture.Services;

namespace NekoCapture.Capture;

internal static partial class ControlBorderCrop
{
    private const int MinArcContrast = 8;
    private const int MaxArcOffset = 2;
    private const double MaxProfileError = 1.25;

    private readonly record struct Corner(bool Right, bool Bottom)
    {
        /// <summary>把从角点向内的横纵偏移换算为像素坐标。</summary>
        /// <param name="bounds">控件的矩形范围。</param>
        /// <param name="x">距角点的水平像素数。</param>
        /// <param name="y">距角点的垂直像素数。</param>
        /// <returns>对应的横纵坐标。</returns>
        public (int X, int Y) Position(RectI bounds, int x, int y) =>
            (Right ? bounds.Right - 1 - x : bounds.X + x, Bottom ? bounds.Bottom - 1 - y : bounds.Y + y);
    }

    private readonly record struct Arc(int Radius, int HorizontalOffset, int VerticalOffset)
    {
        /// <summary>圆心距角点的水平位置。</summary>
        public int CenterX => Radius - HorizontalOffset;
        /// <summary>圆心距角点的垂直位置。</summary>
        public int CenterY => Radius - VerticalOffset;

        /// <summary>给出某一高度处圆角外轮廓的水平位置。</summary>
        /// <param name="height">距角点的高度，支持亚像素。</param>
        /// <returns>距角点的水平边界，负数表示边界在帧外。</returns>
        public double Edge(double height)
        {
            double dy = Math.Max(0, CenterY - height);
            return CenterX - Math.Sqrt(Radius * Radius - dy * dy);
        }
    }

    private readonly record struct CornerProfile(int[] Rows, int[] Columns);

    private static (CapturedFrame Frame, RectI Bounds, bool Transparent)? TryCropRounded(CapturedFrame source, RectI bounds)
    {
        int limit = Math.Min(MaxCorner, Math.Min(bounds.W, bounds.H) / 2);
        if (limit < 8) return null;

        var topLeft = new Corner(false, false);
        var topRight = new Corner(true, false);
        var bottomLeft = new Corner(false, true);
        var bottomRight = new Corner(true, true);
        // 每对相邻圆角共享半径，并在两个方向上有足够的可见过渡。
        var top = FitPair(topLeft, topRight);
        if (top == null || FitPair(bottomLeft, bottomRight) is not { } bottom) return null;

        var result = BgraImage.Crop(source, bounds.X, bounds.Y, bounds.W, bounds.H)!;
        SetOpaque(result);
        MaskArc(source, bounds, result, topLeft, top.Value.Left);
        MaskArc(source, bounds, result, topRight, top.Value.Right);
        MaskArc(source, bounds, result, bottomLeft, bottom.Left);
        MaskArc(source, bounds, result, bottomRight, bottom.Right);
        return (result, bounds, true);

        (Arc Left, Arc Right)? FitPair(Corner left, Corner right) =>
            FindMatchingArcs(TraceCorner(source, bounds, left, limit), TraceCorner(source, bounds, right, limit), limit);
    }

    private static CornerProfile TraceCorner(CapturedFrame frame, RectI bounds, Corner corner, int limit)
    {
        var rows = new int[limit];
        var columns = new int[limit];
        for (int i = 0; i < limit; i++)
        {
            rows[i] = Transition(i, transpose: false);
            columns[i] = Transition(i, transpose: true);
        }
        return new(rows, columns);

        int Transition(int line, bool transpose)
        {
            Tone backdrop = transpose ? CornerTone(frame, bounds, corner, line, 0) : CornerTone(frame, bounds, corner, 0, line);
            for (int depth = 1; depth < limit; depth++)
            {
                Tone sample = transpose ? CornerTone(frame, bounds, corner, line, depth) : CornerTone(frame, bounds, corner, depth, line);
                if (Difference(sample, backdrop) >= MinArcContrast) return depth;
            }
            return -1;
        }
    }

    private static (Arc Left, Arc Right)? FindMatchingArcs(CornerProfile left, CornerProfile right, int limit)
    {
        if (left.Rows[0] < 4 || left.Columns[0] < 4 || right.Rows[0] < 4 || right.Columns[0] < 4) return null;
        (Arc, Arc)? best = null;
        double leastError = double.PositiveInfinity;
        for (int radius = 8; radius <= limit; radius++)
            for (int yOffset = 0; yOffset <= MaxArcOffset; yOffset++)
            {
                double leftError = FitCorner(left, radius, yOffset, out var leftArc);
                if (leftError >= leastError) continue;
                double error = leftError + FitCorner(right, radius, yOffset, out var rightArc);
                if (error >= leastError) continue;
                leastError = error;
                best = (leftArc, rightArc);
            }
        return best;
    }

    private static double FitCorner(CornerProfile profile, int radius, int yOffset, out Arc best)
    {
        best = default;
        double leastError = double.PositiveInfinity;
        for (int xOffset = 0; xOffset <= MaxArcOffset; xOffset++)
        {
            var arc = new Arc(radius, xOffset, yOffset);
            var across = FitProfile(profile.Rows, arc);
            if (across > MaxProfileError) continue;
            var down = FitProfile(profile.Columns, new Arc(radius, yOffset, xOffset));
            if (down > MaxProfileError || across + down >= leastError) continue;
            leastError = across + down;
            best = arc;
        }
        return leastError;
    }

    private static double FitProfile(int[] transitions, Arc arc)
    {
        double first = arc.Edge(0.5);
        if (first > transitions.Length - 2 || Math.Abs(transitions[0] + 0.5 - first) > 1.75)
            return double.PositiveInfinity;
        int tested = 0, matched = 0;
        double error = 0;
        for (int line = 0; line < transitions.Length; line++)
        {
            var edge = arc.Edge(line + 0.5);
            if (edge < 2.75) break;
            tested++;
            int observed = transitions[line];
            double distance = Math.Abs(observed + 0.5 - edge);
            if (observed < 0 || distance > 1.75) continue;
            matched++;
            error += distance;
        }
        if (tested < 7 || matched * 5 < tested * 4) return double.PositiveInfinity;
        // 圆弧由角点向直边收束，斜切边的过渡位移近似恒定。
        int late = Math.Min(tested - 4, 7);
        if (transitions[3] < 0 || transitions[late] < 0 || transitions[late + 3] < 0
            || transitions[0] - transitions[3] < transitions[late] - transitions[late + 3] + 2)
            return double.PositiveInfinity;
        return error / matched + 3.0 * (tested - matched) / tested;
    }

    private static void MaskArc(CapturedFrame source, RectI bounds, CapturedFrame result, Corner corner, Arc arc)
    {
        var roundBounds = new RectI(0, 0, result.W, result.H);
        var transpose = new Arc(arc.Radius, arc.VerticalOffset, arc.HorizontalOffset);
        for (int y = 0; y < arc.CenterY; y++)
            for (int x = 0; x < arc.CenterX; x++)
            {
                double dx = arc.CenterX - x - 0.5, dy = arc.CenterY - y - 0.5;
                double distance = arc.Radius - Math.Sqrt(dx * dx + dy * dy);
                if (distance >= 0.71) continue;
                var (px, py) = corner.Position(roundBounds, x, y);
                var pixel = result.Bgra.AsSpan((py * result.W + px) * 4, 4);
                int coverage = distance <= -0.71 ? 0 : ArcCoverage(arc, x, y);
                if (coverage == 0) { pixel.Clear(); continue; }
                if (coverage == 16) continue;
                Tone? backdrop = arc.Edge(y + 1.0) >= 1 ? CornerTone(source, bounds, corner, 0, y)
                    : transpose.Edge(x + 1.0) >= 1 ? CornerTone(source, bounds, corner, x, 0) : null;
                if (backdrop is { } ground)
                {
                    if (Difference(new Tone(pixel[0], pixel[1], pixel[2]), ground) <= 3)
                    { pixel.Clear(); continue; }
                    // 桌面边缘已与底色混合，还原前景色后再写入直通 alpha。
                    pixel[0] = RemoveBackdrop(pixel[0], ground.Blue, coverage);
                    pixel[1] = RemoveBackdrop(pixel[1], ground.Green, coverage);
                    pixel[2] = RemoveBackdrop(pixel[2], ground.Red, coverage);
                }
                pixel[3] = (byte)((255 * coverage + 8) / 16);
            }
    }

    private static int ArcCoverage(Arc arc, int x, int y)
    {
        int covered = 0;
        for (int row = 0; row < 4; row++)
        {
            double edge = arc.Edge(y + (row + 0.5) / 4);
            for (int column = 0; column < 4; column++)
                if (x + (column + 0.5) / 4 >= edge) covered++;
        }
        return covered;
    }

    private static byte RemoveBackdrop(byte channel, int backdrop, int coverage) =>
        (byte)Math.Clamp(backdrop + (channel - backdrop) * 16 / coverage, 0, 255);

    private static Tone CornerTone(CapturedFrame frame, RectI bounds, Corner corner, int x, int y)
    {
        var (px, py) = corner.Position(bounds, x, y);
        return At(frame, px, py);
    }
}
