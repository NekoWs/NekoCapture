namespace NekoCapture.Capture;

internal static partial class ControlBorderCrop
{
    private const double ColorBand = 0.8;

    private readonly record struct StraightTones(Tone? Horizontal, Tone? Vertical);

    private static Tone? ReadStraightTone(CapturedFrame frame, RectI bounds, Corner corner, int start, bool transpose)
    {
        if (start + 5 >= (transpose ? bounds.H : bounds.W)) return null;
        var center = AtDepth(start + 3, 0);
        if (Difference(center, AtDepth(start + 1, 0)) > 8 || Difference(center, AtDepth(start + 5, 0)) > 8
            || Difference(center, AtDepth(start + 3, 3)) < 5) return null;
        return center;

        Tone AtDepth(int along, int depth) => transpose
            ? CornerTone(frame, bounds, corner, depth, along) : CornerTone(frame, bounds, corner, along, depth);
    }

    private static Tone? ReadCornerStroke(CapturedFrame frame, RectI bounds, Corner corner, int x, int y,
        double nx, double ny, double distance, Tone backdrop, Tone observed, StraightTones straight)
    {
        if (distance >= ColorBand || Difference(observed, backdrop) <= 2) return null;
        double edgeX = x - distance * nx, edgeY = y - distance * ny;
        (Tone Tone, double Opacity)? best = null, second = null;
        // 沿轮廓取色，避免仅向内取样时错把控件填充色当作细边框。
        for (int along = -3; along <= 3; along++)
        {
            (Tone Tone, double Opacity)? line = null;
            for (int depth = 0; depth <= 3; depth++)
            {
                int sx = (int)Math.Round(edgeX - along * ny + depth * 0.5 * nx);
                int sy = (int)Math.Round(edgeY + along * nx + depth * 0.5 * ny);
                if (sx < 0 || sy < 0 || sx >= bounds.W || sy >= bounds.H) continue;
                var sample = CornerTone(frame, bounds, corner, sx, sy);
                if (StrokeOpacity(observed, backdrop, sample) is not { } opacity || opacity > 1.1
                    || (line != null && opacity >= line.Value.Opacity)) continue;
                line = (sample, opacity);
            }
            if (line == null) continue;
            if (best == null || line.Value.Opacity < best.Value.Opacity)
            {
                second = best;
                best = line;
            }
            else if (second == null || line.Value.Opacity < second.Value.Opacity) second = line;
        }
        if (second is not { } contour) return null;
        var anchor = straight.Horizontal is { } horizontal && straight.Vertical is { } vertical
            ? MixTone(horizontal, vertical, nx / (nx + ny)) : straight.Horizontal ?? straight.Vertical;
        // 直边与轮廓的颜色吻合时使用直边色，颜色有变化时保留轮廓的局部取样。
        if (anchor is { } known && Difference(known, contour.Tone) <= 8
            && StrokeOpacity(observed, backdrop, known) is <= 1.12) return known;
        return contour.Tone;
    }

    private static double? StrokeOpacity(Tone observed, Tone backdrop, Tone foreground)
    {
        if (Difference(foreground, backdrop) < MinArcContrast) return null;
        int b = foreground.Blue - backdrop.Blue, g = foreground.Green - backdrop.Green, r = foreground.Red - backdrop.Red;
        int db = observed.Blue - backdrop.Blue, dg = observed.Green - backdrop.Green, dr = observed.Red - backdrop.Red;
        double opacity = (double)(db * b + dg * g + dr * r) / (b * b + g * g + r * r);
        if (opacity <= 0 || Math.Max(Math.Abs(db - opacity * b),
            Math.Max(Math.Abs(dg - opacity * g), Math.Abs(dr - opacity * r))) > 5) return null;
        return opacity;
    }

    private static Tone MixTone(Tone from, Tone to, double amount) =>
        new((int)Math.Round(from.Blue + (to.Blue - from.Blue) * amount),
            (int)Math.Round(from.Green + (to.Green - from.Green) * amount),
            (int)Math.Round(from.Red + (to.Red - from.Red) * amount));
}
