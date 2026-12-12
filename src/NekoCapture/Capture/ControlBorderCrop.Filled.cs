using System.Numerics;
using NekoCapture.Services;

namespace NekoCapture.Capture;

/// <summary>用贴边的填充色核对短圆弧，在合成像素中分离背景与控件覆盖率。</summary>
internal static partial class ControlBorderCrop
{
    private const double DiagonalInset = 1 - 0.7071067811865476;
    private const int MaxFillRadius = 256;

    private enum PaintKind { Flat, Stroke, Horizontal, Vertical }
    private readonly record struct Gaps(double Left, double Top, double Right, double Bottom);
    private readonly record struct Paint(PaintKind Kind, Tone Edge, Tone Body, Gaps Gaps = default, int StrokeWidth = 1)
    {
        /// <summary>从与角点同行或同列的直边取渐变色。</summary>
        /// <param name="source">控件合成帧。</param>
        /// <param name="bounds">控件外框。</param>
        /// <param name="corner">当前圆角。</param>
        /// <param name="x">距该角的水平位置。</param>
        /// <param name="y">距该角的垂直位置。</param>
        /// <returns>当前位置的前景色。</returns>
        public Tone AtPixel(CapturedFrame source, RectI bounds, Corner corner, int x, int y) => Kind switch
        {
            PaintKind.Vertical => CornerTone(source, bounds, corner, bounds.W / 2, y),
            PaintKind.Horizontal => CornerTone(source, bounds, corner, x, bounds.H / 2),
            _ => Edge,
        };
    }

    private static Paint? ReadPaint(CapturedFrame source, RectI bounds)
    {
        int cx = bounds.X + bounds.W / 2, cy = bounds.Y + bounds.H / 2;
        Tone Top(int i) => At(source, cx, bounds.Y + i);
        Tone Bottom(int i) => At(source, cx, bounds.Bottom - 1 - i);
        Tone Left(int i) => At(source, bounds.X + i, cy);
        Tone Right(int i) => At(source, bounds.Right - 1 - i, cy);
        var fill = Top(1);
        if (Difference(fill, Bottom(1)) <= 2 && Difference(fill, Left(1)) <= 2 && Difference(fill, Right(1)) <= 2)
        {
            var edge = Top(0);
            if (Difference(fill, Top(2)) > 2)
            {
                var inner = Top(2);
                if (Difference(edge, fill) > 2 || Difference(Bottom(2), inner) > 2 || Difference(Left(2), inner) > 2
                    || Difference(Right(2), inner) > 2 || Difference(Bottom(0), edge) > 2 || Difference(Left(0), edge) > 2
                    || Difference(Right(0), edge) > 2) return null;
                // 硬边像素交给逐行轮廓生成覆盖率，软边直接利用原帧的抗锯齿。
                var outside = At(source, bounds.X, bounds.Y);
                for (int i = 1; i < Math.Min(bounds.W / 2, MaxFillRadius); i++)
                    if (StrokeOpacity(At(source, bounds.X + i, bounds.Y), outside, edge) is > 0.1 and < 0.9)
                        return new(PaintKind.Stroke, edge, inner, StrokeWidth: 2);
                return null;
            }
            if (Difference(edge, fill) > 2 && Difference(edge, Bottom(0)) <= 2
                && Difference(edge, Left(0)) <= 2 && Difference(edge, Right(0)) <= 2)
                return new(PaintKind.Stroke, edge, fill);
            if (FractionalEdges(source, bounds, fill) is { } gaps)
                return new(PaintKind.Flat, fill, fill, gaps);
            // 胶囊或圆形的切点可能只有部分覆盖，直边中点必须与内部同色。
            int verticalLimit = bounds.H <= bounds.W ? 64 : 2;
            int horizontalLimit = bounds.W <= bounds.H ? 64 : 2;
            if (Difference(Left(0), fill) <= verticalLimit && Difference(Right(0), fill) <= verticalLimit
                && Difference(edge, fill) <= horizontalLimit && Difference(Bottom(0), fill) <= horizontalLimit)
                return new(PaintKind.Flat, fill, fill);
            return null;
        }
        if (Difference(Left(0), Right(0)) <= 2 && Difference(Left(0), Left(1)) <= 2
            && Continuous(Top(0), Top(1), Top(2)) && Continuous(Bottom(0), Bottom(1), Bottom(2)))
            return new(PaintKind.Vertical, default, default);
        if (Difference(Top(0), Bottom(0)) <= 2 && Difference(Top(0), Top(1)) <= 2
            && Continuous(Left(0), Left(1), Left(2)) && Continuous(Right(0), Right(1), Right(2)))
            return new(PaintKind.Horizontal, default, default);
        return null;

        static bool Continuous(Tone a, Tone b, Tone c) => Difference(a, c) >= 3 && Difference(MixTone(a, c, 0.5), b) <= 2;
    }

    private static Gaps? FractionalEdges(CapturedFrame frame, RectI bounds, Tone fill)
    {
        // 只有外底色一致、四边均能还原成相同填充色且覆盖率不同时，才分离亚像素直边。
        var background = At(frame, bounds.X, bounds.Y);
        if (Difference(fill, background) < MinContrast
            || Difference(At(frame, bounds.Right - 1, bounds.Y), background) > 2
            || Difference(At(frame, bounds.X, bounds.Bottom - 1), background) > 2
            || Difference(At(frame, bounds.Right - 1, bounds.Bottom - 1), background) > 2) return null;
        int cx = bounds.X + bounds.W / 2, cy = bounds.Y + bounds.H / 2;
        if (Gap(bounds.X, cy, 0, 1) is not { } left || Gap(bounds.Right - 1, cy, 0, 1) is not { } right
            || Gap(cx, bounds.Y, 1, 0) is not { } top || Gap(cx, bounds.Bottom - 1, 1, 0) is not { } bottom)
            return null;
        double spread = Math.Max(Math.Max(top, bottom), Math.Max(left, right))
            - Math.Min(Math.Min(top, bottom), Math.Min(left, right));
        return spread > 0.05 ? new Gaps(left, top, right, bottom) : null;

        double? Gap(int x, int y, int dx, int dy)
        {
            var sample = At(frame, x, y);
            if (Difference(At(frame, x + dx, y + dy), sample) > 2 || Difference(At(frame, x - dx, y - dy), sample) > 2
                || StrokeOpacity(sample, background, fill) is not { } opacity || opacity is < 0.05 or > 1.01) return null;
            return opacity >= 0.99 ? 0 : 1 - opacity;
        }
    }

    private static (CapturedFrame Frame, RectI Bounds, bool Transparent)? TryCropFilled(CapturedFrame source, RectI bounds,
        CapturedFrame? frozen = null, int originX = 0, int originY = 0)
    {
        if (Math.Min(bounds.W, bounds.H) < 8) return null;
        if (ReadPaint(source, bounds) is not { } fill) return null;
        if (fill.Kind == PaintKind.Flat && fill.Gaps == default
            && ExtractTinyCorners(source, bounds, fill, frozen, originX, originY) is { } tiny)
            return (tiny, bounds, true);

        var tl = new Corner(false, false);
        var tr = new Corner(true, false);
        var bl = new Corner(false, true);
        var br = new Corner(true, true);
        if (FitPair(tl, tr) is not { } top || FitPair(bl, br) is not { } bottom || top + bottom == 0) return null;

        var result = BgraImage.Crop(source, bounds.X, bounds.Y, bounds.W, bounds.H)!;
        SetOpaque(result);
        if (fill.Gaps != default) ExtractStraightEdges(source, bounds, result, fill);
        ExtractFill(source, bounds, result, tl, fill, top);
        ExtractFill(source, bounds, result, tr, fill, top);
        ExtractFill(source, bounds, result, bl, fill, bottom);
        ExtractFill(source, bounds, result, br, fill, bottom);
        return (result, bounds, true);

        double? FitPair(Corner left, Corner right)
        {
            int limit = Math.Min(MaxFillRadius, Math.Min(bounds.W, bounds.H) / 2);
            int diagonal = FirstSolid(left), other = FirstSolid(right);
            if (diagonal < 0 || other < 0 || Math.Abs(other - diagonal) > 1 || (diagonal == 0) != (other == 0)) return null;
            if (diagonal == 0) return 0;
            // 四分之一圆与对角线相交于 r * (1 - 1/√2)。只在混合像素的误差范围内搜索。
            double leastError = double.PositiveInfinity;
            double? best = null;
            double start = Math.Max(3, Math.Floor((Math.Min(diagonal, other) - 1.25) / DiagonalInset * 2) / 2);
            double end = Math.Min(limit, (Math.Max(diagonal, other) + 0.5) / DiagonalInset);
            for (double radius = start; radius <= end; radius += 0.5)
            {
                double error = FillFitError(source, bounds, left, fill, radius);
                if (error >= leastError) continue;
                error += FillFitError(source, bounds, right, fill, radius);
                if (error >= leastError) continue;
                leastError = error;
                best = radius;
            }
            return best;

            int FirstSolid(Corner corner)
            {
                var outside = CornerTone(source, bounds, corner, 0, 0);
                for (int i = 0; i <= Math.Ceiling(limit * DiagonalInset) + 1; i++)
                {
                    var actual = CornerTone(source, bounds, corner, i, i);
                    var edge = fill.AtPixel(source, bounds, corner, i, i);
                    if (Difference(actual, edge) <= 2 || (fill.Kind == PaintKind.Stroke
                        && FillOpacity(actual, outside, edge, fill) >= 0.6)) return i;
                }
                return -1;
            }
        }
    }

    private static CapturedFrame? ExtractTinyCorners(CapturedFrame source, RectI bounds, Paint paint,
        CapturedFrame? frozen, int originX, int originY)
    {
        // 半径不足三个像素时，角点本身也可能混有前景。只读同帧紧邻的外侧像素，四角共同确认。
        var context = frozen ?? source;
        var region = frozen == null ? bounds : new RectI(originX, originY, bounds.W, bounds.H);
        if (region.X < 1 || region.Y < 1 || region.X >= context.W - region.W || region.Y >= context.H - region.H
            || (long)context.W * context.H * 4 != context.Bgra.Length) return null;
        ReadOnlySpan<Corner> corners = [new(false, false), new(true, false), new(false, true), new(true, true)];
        Span<double> coverage = stackalloc double[12];
        for (int i = 0; i < corners.Length; i++)
        {
            var corner = corners[i];
            var background = CornerTone(context, region, corner, -1, -1);
            if (Difference(background, CornerTone(context, region, corner, -1, 0)) > 2
                || Difference(background, CornerTone(context, region, corner, 0, -1)) > 2
                || Difference(background, paint.Edge) < MinContrast
                || Difference(Sample(2, 0), paint.Edge) > 2 || Difference(Sample(0, 2), paint.Edge) > 2
                || Difference(Sample(1, 1), paint.Edge) > 2
                || StrokeOpacity(Sample(0, 0), background, paint.Edge) is not { } center || center is < 0.04 or > 0.98
                || StrokeOpacity(Sample(1, 0), background, paint.Edge) is not { } x
                || StrokeOpacity(Sample(0, 1), background, paint.Edge) is not { } y
                || Math.Min(x, y) < Math.Max(0.5, center) || Math.Max(x, y) > 1.02 || Math.Abs(x - y) > 0.2)
                return null;
            coverage[i * 3] = center;
            coverage[i * 3 + 1] = Math.Min(1, x);
            coverage[i * 3 + 2] = Math.Min(1, y);

            Tone Sample(int x, int y) => CornerTone(source, bounds, corner, x, y);
        }
        var result = BgraImage.Crop(source, bounds.X, bounds.Y, bounds.W, bounds.H)!;
        SetOpaque(result);
        var local = new RectI(0, 0, result.W, result.H);
        for (int i = 0; i < coverage.Length; i++)
        {
            var (x, y) = corners[i / 3].Position(local, i % 3 == 1 ? 1 : 0, i % 3 == 2 ? 1 : 0);
            if (coverage[i] < 1) WritePaint(result, (y * result.W + x) * 4, source, bounds, paint, paint.Edge, coverage[i]);
        }
        return result;
    }

    private static void ExtractStraightEdges(CapturedFrame source, RectI bounds, CapturedFrame result, Paint paint)
    {
        var background = At(source, bounds.X, bounds.Y);
        for (int x = 0; x < bounds.W; x++)
        {
            Correct(x, 0, paint.Gaps.Top);
            Correct(x, bounds.H - 1, paint.Gaps.Bottom);
        }
        for (int y = 0; y < bounds.H; y++)
        {
            Correct(0, y, paint.Gaps.Left);
            Correct(bounds.W - 1, y, paint.Gaps.Right);
        }

        void Correct(int x, int y, double gap)
        {
            if (gap == 0) return;
            var observed = At(source, bounds.X + x, bounds.Y + y);
            if (Difference(observed, MixTone(paint.Edge, background, gap)) > 2) return;
            int offset = (y * result.W + x) * 4;
            WritePaint(result, offset, source, bounds, paint, paint.Edge, 1 - gap);
        }
    }

    private static double FillFitError(CapturedFrame source, RectI bounds, Corner corner, Paint fill, double radius)
    {
        double error = 0;
        int count = 0;
        var drift = BackdropDrift(source, bounds, corner, radius);
        double gx = corner.Right ? fill.Gaps.Right : fill.Gaps.Left;
        double gy = corner.Bottom ? fill.Gaps.Bottom : fill.Gaps.Top;
        // 两轴分别检查弧线收束位置，角点的色差本身不足以证明控件是圆角。
        int end = Math.Max(1, (int)Math.Round(radius * DiagonalInset));
        for (int line = 0; line < end; line++)
        {
            double across = Offset(line, gx, gy, false), down = Offset(line, gy, gx, true);
            if (Math.Max(across, down) > 0.95) return double.PositiveInfinity;
            error += across + down;
            count += 2;
        }
        return error / count <= 0.44 ? error / count : double.PositiveInfinity;

        double Offset(int line, double inset, double gap, bool transpose)
        {
            double depth = line == 0 ? (1 - gap) / 2 : line + 0.5 - gap;
            double edge = inset + radius - Math.Sqrt(depth * (2 * radius - depth));
            var background = Read(0);
            if (Difference(Foreground((int)edge), background) < MinArcContrast) return double.PositiveInfinity;
            int start = Math.Max(0, (int)edge - 2);
            double observed = start;
            for (int i = start; i <= (int)edge + 2; i++)
                observed += 1 - Math.Min(1, FillOpacity(Read(i), background, Foreground(i), fill, drift)
                    / (line == 0 ? 1 - gap : 1));
            return Math.Abs(observed - edge);

            Tone Read(int i) => transpose ? CornerTone(source, bounds, corner, line, i)
                : CornerTone(source, bounds, corner, i, line);
            Tone Foreground(int i) => transpose ? fill.AtPixel(source, bounds, corner, line, i)
                : fill.AtPixel(source, bounds, corner, i, line);
        }
    }

    private static int OutsideReach(double radius) => Math.Max(0, (int)(radius - Math.Sqrt(2 * radius - 1)) - 1);

    private static Vector3 BackdropDrift(CapturedFrame source, RectI bounds, Corner corner, double radius)
    {
        // 从可见的外角估计底色的主要变化方向。跨越色块时可用垂直于该方向的色差估计覆盖率。
        int reach = OutsideReach(radius);
        var origin = Vector(CornerTone(source, bounds, corner, 0, 0));
        Vector3 drift = default;
        for (int i = 1; i <= reach; i++)
        {
            if (!Consider(CornerTone(source, bounds, corner, i, 0))
                || !Consider(CornerTone(source, bounds, corner, 0, i))) return default;
        }
        return drift;

        bool Consider(Tone tone)
        {
            var delta = Vector(tone) - origin;
            // 两轴颜色独立变化时分别估算斜率，单一方向无法代表背景。
            if (drift != default && Vector3.Cross(delta, drift).LengthSquared() > 9 * drift.LengthSquared()) return false;
            if (delta.LengthSquared() > Math.Max(64, drift.LengthSquared())) drift = delta;
            return true;
        }
    }

    private static void ExtractFill(CapturedFrame source, RectI bounds, CapturedFrame result, Corner corner,
        Paint fill, double radius)
    {
        if (radius == 0) return;
        var local = new RectI(0, 0, result.W, result.H);
        // 在圆弧外的两条轴线上估计底色斜率，避免渐变背景在接缝处留下窄边。
        int reach = OutsideReach(radius);
        var drift = BackdropDrift(source, bounds, corner, radius);
        var origin = CornerTone(source, bounds, corner, 0, 0);
        var horizontal = CornerTone(source, bounds, corner, reach, 0);
        var vertical = CornerTone(source, bounds, corner, 0, reach);
        double centerX = radius + (corner.Right ? fill.Gaps.Right : fill.Gaps.Left);
        double centerY = radius + (corner.Bottom ? fill.Gaps.Bottom : fill.Gaps.Top);
        int extent = (int)Math.Ceiling(Math.Max(centerX, centerY)) + 1;
        for (int y = Math.Min(extent, bounds.H / 2) - 1; y >= 0; y--)
            for (int x = Math.Min(extent, bounds.W / 2) - 1; x >= 0; x--)
            {
                double dx = Math.Max(0, centerX - x - 0.5), dy = Math.Max(0, centerY - y - 0.5);
                double distance = radius - Math.Sqrt(dx * dx + dy * dy);
                if (distance >= MatteBand) continue;
                var (px, py) = corner.Position(local, x, y);
                int offset = (py * result.W + px) * 4;
                var pixel = result.Bgra.AsSpan(offset, 4);
                if (distance <= -MatteBand)
                {
                    pixel.Clear();
                    ApplyHdrMatte(result, offset, source);
                    continue;
                }
                var observed = CornerTone(source, bounds, corner, x, y);
                var edge = fill.AtPixel(source, bounds, corner, x, y);
                if (observed == edge) continue;
                var backdrop = drift != default && fill.Kind != PaintKind.Stroke ? origin
                    : new Tone(Estimate(origin.Blue, horizontal.Blue, vertical.Blue),
                        Estimate(origin.Green, horizontal.Green, vertical.Green), Estimate(origin.Red, horizontal.Red, vertical.Red));
                double alpha = FillOpacity(observed, backdrop, edge, fill, drift, distance);
                // 忽略阴影拟合和取整在外侧底色中引入的微小残差。
                if (alpha < 4.0 / 255 && Difference(observed, backdrop) <= 2) alpha = 0;
                alpha = Math.Min(alpha, InwardOpacity(result, corner, px, py));
                double bodyWeight = 0;
                if (fill.Kind == PaintKind.Stroke)
                {
                    if (alpha > 0.98 && distance > 0.45) continue;
                    if (alpha > 0.35)
                    {
                        var slope = Vector(fill.Body) - Vector(edge);
                        var color = Vector(backdrop) + (Vector(observed) - Vector(backdrop)) / (float)alpha;
                        bodyWeight = Math.Clamp(Vector3.Dot(color - Vector(edge), slope) / slope.LengthSquared(), 0, 1);
                        edge = MixTone(edge, fill.Body, bodyWeight);
                    }
                }
                WritePaint(result, offset, source, bounds, fill, edge, alpha, bodyWeight);

                int Estimate(int start, int alongX, int alongY) => reach == 0 ? start
                    : Math.Clamp(start + (int)Math.Round(((alongX - start) * x + (alongY - start) * y) / (double)reach), 0, 255);
            }
    }

    private static void WritePaint(CapturedFrame result, int offset, CapturedFrame source, RectI bounds,
        Paint paint, Tone color, double alpha, double bodyWeight = 0)
    {
        var pixel = result.Bgra.AsSpan(offset, 4);
        pixel[0] = (byte)color.Blue;
        pixel[1] = (byte)color.Green;
        pixel[2] = (byte)color.Red;
        WriteMatte(pixel, alpha);
        if (result.Hdr is not { } hdr || source.Hdr is not { } input) return;
        ApplyHdrMatte(result, offset, source);
        if (pixel[3] == 0) return;
        // 直边采样与 SDR 使用同一位置，FP16 颜色保留原始亮度。
        int cx = bounds.X + bounds.W / 2, cy = bounds.Y + bounds.H / 2;
        var (x, y) = paint.Kind switch
        {
            PaintKind.Vertical => (cx, bounds.Y + offset / 4 / bounds.W),
            PaintKind.Horizontal => (bounds.X + offset / 4 % bounds.W, cy),
            PaintKind.Stroke => (cx, bounds.Y),
            _ => (cx, bounds.Y + 1),
        };
        int edge = (y * source.W + x) * 4, inside = ((bounds.Y + paint.StrokeWidth) * source.W + cx) * 4;
        for (int c = 0; c < 3; c++)
        {
            float a = (float)BitConverter.Int16BitsToHalf(input.Rgba[edge + c]);
            float b = (float)BitConverter.Int16BitsToHalf(input.Rgba[inside + c]);
            hdr.Rgba[offset + c] = BitConverter.HalfToInt16Bits((Half)(a + (b - a) * bodyWeight));
        }
    }

    private static Vector3 Vector(Tone color) => new(color.Blue, color.Green, color.Red);

    private static double FillOpacity(Tone observed, Tone background, Tone edge, Paint fill,
        Vector3 drift = default, double distance = double.PositiveInfinity)
    {
        var contrast = Vector(edge) - Vector(background);
        var sample = Vector(observed) - Vector(background);
        if (fill.Kind == PaintKind.Stroke && (fill.StrokeWidth == 1 || distance > 0.7))
        {
            // 消去边框与内侧的混色分量，剩余的色差只由背景覆盖率决定。
            var slope = Vector(fill.Body) - Vector(edge);
            var normal = contrast - slope * (Vector3.Dot(contrast, slope) / slope.LengthSquared());
            if (normal.LengthSquared() > 100) contrast = normal;
            else
            {
                // 三色接近共线时，用边框与填充的混合线段识别内侧像素。
                var delta = Vector(observed) - Vector(edge);
                float mix = Math.Clamp(Vector3.Dot(delta, slope) / slope.LengthSquared(), 0, 1);
                if (distance > 0.5 && (delta - slope * mix).LengthSquared() <= 3 && sample.LengthSquared() > 16) return 1;
                if (distance <= 0.5 && contrast.LengthSquared() > 1)
                {
                    // 一像素描边居中覆盖轮廓，内半段还会叠在控件的填充色上。
                    float alpha = Math.Clamp(Vector3.Dot(sample, contrast) / contrast.LengthSquared(), 0, 1);
                    float overlap = Math.Max(0, alpha - 0.45f) * (1 - alpha);
                    return Math.Clamp(alpha - overlap * Vector3.Dot(slope, contrast) / contrast.LengthSquared(), 0, 1);
                }
            }
        }
        else if (drift != default)
        {
            var normal = contrast - drift * (Vector3.Dot(contrast, drift) / drift.LengthSquared());
            if (normal.LengthSquared() > 100) contrast = normal;
        }
        if (contrast.LengthSquared() < 1) return 1;
        return Math.Clamp(Vector3.Dot(sample, contrast) / contrast.LengthSquared(), 0, 1);
    }
}
