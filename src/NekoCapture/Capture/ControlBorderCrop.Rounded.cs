using NekoCapture.Services;

namespace NekoCapture.Capture;

internal static partial class ControlBorderCrop
{
    private const int MinArcContrast = 8;
    private const int MaxArcOffset = 2;
    private const double MaxProfileError = 1.25;
    private const double MatteBand = 1.25;
    private const int CoverageSamples = 16;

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
        var straight = new StraightTones(
            arc.VerticalOffset == 0 ? ReadStraightTone(source, bounds, corner, arc.CenterX, transpose: false) : null,
            arc.HorizontalOffset == 0 ? ReadStraightTone(source, bounds, corner, arc.CenterY, transpose: true) : null);
        for (int y = arc.CenterY - 1; y >= 0; y--)
            for (int x = arc.CenterX - 1; x >= 0; x--)
            {
                double dx = arc.CenterX - x - 0.5, dy = arc.CenterY - y - 0.5;
                double length = Math.Sqrt(dx * dx + dy * dy);
                double distance = arc.Radius - length;
                if (distance >= MatteBand) continue;
                var (px, py) = corner.Position(roundBounds, x, y);
                int offset = (py * result.W + px) * 4;
                var pixel = result.Bgra.AsSpan(offset, 4);
                if (distance <= -MatteBand) { pixel.Clear(); ApplyHdrMatte(result, offset, source); continue; }
                double coverage = ArcCoverage(arc, x, y);
                double maximum = InwardOpacity(result, corner, px, py);
                var outside = OutsidePosition(bounds, corner, x, y, arc.Edge(y + 1), transpose.Edge(x + 1));
                if (outside is not { } background)
                {
                    WriteMatte(pixel, Math.Min(coverage, maximum));
                    ApplyHdrMatte(result, offset, source);
                    continue;
                }
                var backdrop = At(source, background.X, background.Y);
                int stepX = dx >= dy ? 1 : 0, stepY = 1 - stepX;
                var near = CornerTone(source, bounds, corner, x + stepX, y + stepY);
                var far = CornerTone(source, bounds, corner, x + 2 * stepX, y + 2 * stepY);
                double nx = dx / length, ny = dy / length;
                var stroke = ReadCornerStroke(source, bounds, corner, x, y, nx, ny,
                    distance, backdrop, CornerTone(source, bounds, corner, x, y), straight);
                ApplyEdgeMatte(pixel, coverage, distance, maximum, backdrop, near, far, stroke, JunctionWeight(nx, ny));
                ApplyHdrMatte(result, offset, source, background, corner.Position(bounds, x + 2 * stepX, y + 2 * stepY));
            }
    }

    private static double ArcCoverage(Arc arc, int x, int y)
    {
        // 每条亚像素扫描线积分横向覆盖，避免透明度受横向采样格量化。
        double covered = 0;
        for (int row = 0; row < CoverageSamples; row++)
        {
            double edge = arc.Edge(y + (row + 0.5) / CoverageSamples);
            covered += Math.Clamp(x + 1 - edge, 0, 1);
        }
        return covered / CoverageSamples;
    }

    private static void MaskTracedCorner(CapturedFrame source, RectI bounds, CapturedFrame result, int[] cuts, Corner corner)
    {
        if (cuts.Length == 0) return;
        var local = new RectI(0, 0, result.W, result.H);
        var straight = new StraightTones(ReadStraightTone(source, bounds, corner, cuts[0] + 1, transpose: false),
            ReadStraightTone(source, bounds, corner, cuts.Length, transpose: true));
        for (int y = cuts.Length - 1; y >= 0; y--)
        {
            double start = Edge(y), middle = Edge(y + 0.5), end = Edge(y + 1);
            double slope = Math.Abs(end - start);
            double normal = Math.Sqrt(1 + slope * slope);
            int last = Math.Min(result.W / 2 - 1, (int)Math.Ceiling(Math.Max(start, end)) + 1);
            for (int x = last; x >= 0; x--)
            {
                double distance = (x + 0.5 - middle) / normal;
                if (distance >= MatteBand) continue;
                var (px, py) = corner.Position(local, x, y);
                int offset = (py * result.W + px) * 4;
                var pixel = result.Bgra.AsSpan(offset, 4);
                if (distance <= -MatteBand) { pixel.Clear(); ApplyHdrMatte(result, offset, source); continue; }
                double coverage = 0;
                for (int row = 0; row < CoverageSamples; row++)
                    coverage += Math.Clamp(x + 1 - Edge(y + (row + 0.5) / CoverageSamples), 0, 1);
                coverage /= CoverageSamples;

                double maximum = InwardOpacity(result, corner, px, py);
                int columnEdge = 0;
                while (columnEdge < y && Edge(columnEdge + 1) >= x + 1) columnEdge++;
                var outside = OutsidePosition(bounds, corner, x, y, end, columnEdge);
                if (outside is not { } background)
                {
                    WriteMatte(pixel, Math.Min(coverage, maximum));
                    ApplyHdrMatte(result, offset, source);
                    continue;
                }
                var backdrop = At(source, background.X, background.Y);
                int stepX = slope <= 1 ? 1 : 0, stepY = 1 - stepX;
                var near = CornerTone(source, bounds, corner, x + stepX, y + stepY);
                var far = CornerTone(source, bounds, corner, x + 2 * stepX, y + 2 * stepY);
                double nx = 1 / normal, ny = slope / normal;
                var stroke = ReadCornerStroke(source, bounds, corner, x, y, nx, ny,
                    distance, backdrop, CornerTone(source, bounds, corner, x, y), straight);
                ApplyEdgeMatte(pixel, coverage, distance, maximum, backdrop, near, far, stroke, JunctionWeight(nx, ny));
                ApplyHdrMatte(result, offset, source, background, corner.Position(bounds, x + 2 * stepX, y + 2 * stepY));
            }
        }

        double Edge(double height)
        {
            // 轮廓样点来自首个明显的边框像素，外侧仍可能留有部分覆盖。
            double line = height - 0.5;
            int row = Math.Max(0, (int)Math.Floor(line));
            int next = row + 1 < cuts.Length ? cuts[row + 1] : 0;
            return Math.Max(0, cuts[row] + (line - row) * (next - cuts[row]) - 0.35);
        }
    }

    private static (int X, int Y)? OutsidePosition(RectI bounds, Corner corner, int x, int y, double rowEdge, double columnEdge)
    {
        // 避开抗锯齿过渡，选同一行或列最近的完整外侧像素。
        int outsideX = (int)Math.Floor(rowEdge - 0.5) - 1;
        int outsideY = (int)Math.Floor(columnEdge - 0.5) - 1;
        if (outsideX >= 0 && (outsideY < 0 || x - outsideX <= y - outsideY))
            return corner.Position(bounds, outsideX, y);
        return outsideY >= 0 ? corner.Position(bounds, x, outsideY) : null;
    }

    private static void ApplyHdrMatte(CapturedFrame result, int offset, CapturedFrame source,
        (int X, int Y)? backdrop = null, (int X, int Y) inward = default)
    {
        if (result.Hdr is not { } hdr) return;
        var pixel = hdr.Rgba.AsSpan(offset, 4);
        float alpha = result.Bgra[offset + 3] / 255f;
        if (alpha == 0) { pixel.Clear(); return; }
        if (alpha == 1) return;
        pixel[3] = BitConverter.HalfToInt16Bits((Half)alpha);
        if (source.Hdr is not { } input || backdrop is not { } background) return;
        int b = (background.Y * source.W + background.X) * 4, f = (inward.Y * source.W + inward.X) * 4;
        for (int c = 0; c < 3; c++)
        {
            float observed = (float)BitConverter.Int16BitsToHalf(pixel[c]);
            float bg = (float)BitConverter.Int16BitsToHalf(input.Rgba[b + c]);
            float reference = (float)BitConverter.Int16BitsToHalf(input.Rgba[f + c]);
            // 使用相同轮廓覆盖率在线性光中分离底色，并限制低覆盖率的噪声。
            float corrected = Math.Clamp(bg + (observed - bg) / alpha,
                Math.Min(observed, reference), Math.Max(observed, reference));
            pixel[c] = BitConverter.HalfToInt16Bits((Half)corrected);
        }
    }

    private static double InwardOpacity(CapturedFrame result, Corner corner, int x, int y)
    {
        int column = x + (corner.Right ? -1 : 1), row = y + (corner.Bottom ? -1 : 1);
        return Math.Min(result.Bgra[(y * result.W + column) * 4 + 3], result.Bgra[(row * result.W + x) * 4 + 3]) / 255.0;
    }

    private static double JunctionWeight(double nx, double ny)
    {
        // 圆弧接近直边时逐渐增加原帧过渡的权重，远离接缝后继续使用轮廓覆盖率。
        double towardStraight = Math.Clamp((0.6 - Math.Min(nx, ny)) / 0.38, 0, 1);
        return towardStraight * towardStraight * (3 - 2 * towardStraight);
    }

    private static void ApplyEdgeMatte(Span<byte> pixel, double coverage, double distance, double maximum,
        Tone backdrop, Tone near, Tone far, Tone? stroke, double junctionWeight)
    {
        var observed = new Tone(pixel[0], pixel[1], pixel[2]);
        if (distance < 0.5 && Difference(observed, backdrop) <= 2)
        {
            pixel.Clear();
            return;
        }

        var reference = observed;
        double observedOpacity = 1;
        Consider(near);
        Consider(far);
        if (observedOpacity < 1)
        {
            // 用原帧中的抗锯齿过渡校正轮廓拟合的误差，修正仅限边缘带。
            coverage += Math.Clamp((observedOpacity - coverage) * 0.8, -0.23, 0.23);
            coverage = Math.Min(coverage, Math.Clamp(distance + MatteBand, 0, 1));
        }
        // 从角点往控件内部覆盖率只增不减，避免局部颜色造成断裂。
        coverage = Math.Min(coverage, maximum);
        if (coverage > 0 && coverage < 1)
        {
            var color = new Tone(RemoveBackdrop(observed.Blue, backdrop.Blue, reference.Blue, coverage),
                RemoveBackdrop(observed.Green, backdrop.Green, reference.Green, coverage),
                RemoveBackdrop(observed.Red, backdrop.Red, reference.Red, coverage));
            if (stroke is { } border)
            {
                color = MixTone(color, border, Math.Clamp((ColorBand - distance) / 0.45, 0, 1));
                // 让校正后的边框色重新叠回原底色时接近原像素，避免交接处突然加深或变亮。
                if (junctionWeight > 0 && StrokeOpacity(observed, backdrop, color) is { } opacity && opacity < 1)
                    coverage = Math.Min(maximum, coverage + (opacity - coverage) * junctionWeight);
            }
            pixel[0] = (byte)color.Blue; pixel[1] = (byte)color.Green; pixel[2] = (byte)color.Red;
        }
        WriteMatte(pixel, coverage);

        void Consider(Tone candidate)
        {
            if (StrokeOpacity(observed, backdrop, candidate) is not { } opacity || opacity >= observedOpacity) return;
            observedOpacity = opacity;
            reference = candidate;
        }
    }

    private static void WriteMatte(Span<byte> pixel, double coverage)
    {
        byte alpha = (byte)Math.Round(255 * coverage);
        if (alpha == 0) pixel.Clear();
        else pixel[3] = alpha;
    }

    private static byte RemoveBackdrop(int observed, int backdrop, int reference, double coverage)
    {
        // 底色分离受邻近前景色约束，避免低覆盖率放大像素噪声。
        return (byte)Math.Clamp(Math.Round(backdrop + (observed - backdrop) / coverage),
            Math.Min(observed, reference), Math.Max(observed, reference));
    }

    private static Tone CornerTone(CapturedFrame frame, RectI bounds, Corner corner, int x, int y)
    {
        var (px, py) = corner.Position(bounds, x, y);
        return At(frame, px, py);
    }
}
