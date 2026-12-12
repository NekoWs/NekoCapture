using NekoCapture.Services;

namespace NekoCapture.Capture;

/// <summary>从吸附控件的屏幕像素识别边框，裁切外部并透明化可辨识的圆角。</summary>
internal static partial class ControlBorderCrop
{
    private const int Samples = 15;
    private const int MinAgreement = 13;
    private const int ToneTolerance = 16;
    private const int MaxCornerTolerance = 36;
    private const int MinContrast = 24;
    private const int MaxInset = 32;
    private const int MaxCorner = 64;

    private enum Side { Top, Bottom, Left, Right }
    private readonly record struct Tone(int Blue, int Green, int Red);
    private readonly record struct Edge(int Inset, Tone Tone, bool OuterContrast, bool InnerContrast)
    {
        /// <summary>有内外对比的线优先于只在一侧有对比的线。</summary>
        public int Score => (OuterContrast ? 2 : 0) + (InnerContrast ? 1 : 0);
    }

    /// <summary>依据四条边或相邻圆角确认形状，保留边框及内侧像素。</summary>
    /// <param name="source">未裁切的桌面合成帧，输入像素保持只读。</param>
    /// <param name="frozen">同次定格的显示器画面，只供小圆角取样相邻底色。</param>
    /// <param name="originX">选区左边界在定格帧内的物理横坐标。</param>
    /// <param name="originY">选区上边界在定格帧内的物理纵坐标。</param>
    /// <returns>新帧、相对原帧的裁切框及是否含透明角；边界不确定或无需裁切时为空。</returns>
    internal static (CapturedFrame Frame, RectI Bounds, bool Transparent)? TryCrop(
        CapturedFrame source, CapturedFrame? frozen = null, int originX = 0, int originY = 0)
    {
        int minSide = Math.Min(source.W, source.H);
        if (minSide < 8 || (long)source.W * source.H * 4 != source.Bgra.Length) return null;

        var fullBounds = new RectI(0, 0, source.W, source.H);
        if (TryCropFilled(source, fullBounds, frozen, originX, originY) is { } filled) return filled;
        if (minSide < 12) return null;
        int inset = Math.Min(MaxInset, minSide / 5);
        var top = Scan(source, Side.Top, inset);
        if (top.Count == 0) return TryCropRoundedWithMargin(source, fullBounds, inset);
        var bottom = Scan(source, Side.Bottom, inset);
        var left = Scan(source, Side.Left, inset);
        var right = Scan(source, Side.Right, inset);
        RectI bounds = default;
        Tone outline = default;
        int bestScore = 0;
        foreach (var first in top)
        {
            if (Matching(bottom, first.Tone) is not { } last ||
                Matching(left, first.Tone) is not { } start ||
                Matching(right, first.Tone) is not { } end) continue;
            int strokeSides = (first.InnerContrast ? 1 : 0) + (last.InnerContrast ? 1 : 0)
                + (start.InnerContrast ? 1 : 0) + (end.InnerContrast ? 1 : 0);
            if (strokeSides < 3) continue;
            int score = first.Score + last.Score + start.Score + end.Score;
            if (score <= bestScore) continue;
            bestScore = score;
            outline = first.Tone;
            bounds = new RectI(start.Inset, first.Inset,
                source.W - start.Inset - end.Inset, source.H - first.Inset - last.Inset);
        }
        if (bestScore == 0) return TryCropRoundedWithMargin(source, fullBounds, inset);

        if (!bounds.Equals(fullBounds) && TryCropFilled(source, bounds) is { } outlined) return outlined;
        var topLeft = CornerCuts(source, bounds, outline, right: false, bottom: false);
        var topRight = CornerCuts(source, bounds, outline, right: true, bottom: false);
        var bottomLeft = CornerCuts(source, bounds, outline, right: false, bottom: true);
        var bottomRight = CornerCuts(source, bounds, outline, right: true, bottom: true);
        if ((topLeft.Length == 0 || topRight.Length == 0 || bottomLeft.Length == 0 || bottomRight.Length == 0)
            && TryCropRounded(source, bounds) is { } rounded) return rounded;
        bool transparent = topLeft.Length + topRight.Length + bottomLeft.Length + bottomRight.Length > 0;
        if (!transparent && bounds.W == source.W && bounds.H == source.H) return null;

        var frame = BgraImage.Crop(source, bounds.X, bounds.Y, bounds.W, bounds.H)!;
        SetOpaque(frame);
        if (transparent)
        {
            MaskTracedCorner(source, bounds, frame, topLeft, new Corner(false, false));
            MaskTracedCorner(source, bounds, frame, topRight, new Corner(true, false));
            MaskTracedCorner(source, bounds, frame, bottomLeft, new Corner(false, true));
            MaskTracedCorner(source, bounds, frame, bottomRight, new Corner(true, true));
        }
        return (frame, bounds, transparent);
    }

    private static (CapturedFrame Frame, RectI Bounds, bool Transparent)? TryCropRoundedWithMargin(
        CapturedFrame source, RectI fullBounds, int maxInset)
    {
        int left = ExteriorInset(source, Side.Left, maxInset), right = ExteriorInset(source, Side.Right, maxInset);
        int top = ExteriorInset(source, Side.Top, maxInset), bottom = ExteriorInset(source, Side.Bottom, maxInset);
        if (left + right + top + bottom > 0)
        {
            // 外侧条带只能提供候选范围，裁切仍需核对内缩后的完整轮廓。
            var bounds = new RectI(left, top, fullBounds.W - left - right, fullBounds.H - top - bottom);
            if ((TryCropFilled(source, bounds) ?? TryCropRounded(source, bounds)) is { } inset) return inset;
            if (left > 0 && right > 0 && top > 0 && bottom > 0 && ClosedRectangle(source, bounds))
            {
                var frame = BgraImage.Crop(source, left, top, bounds.W, bounds.H)!;
                SetOpaque(frame);
                return (frame, bounds, false);
            }
        }
        return TryCropRounded(source, fullBounds);
    }

    private static bool ClosedRectangle(CapturedFrame source, RectI bounds)
    {
        // 无描边的直角控件需要四边闭合，连角点也要有从外侧到填充色的过渡。
        if (ReadPaint(source, bounds) is not { Kind: PaintKind.Flat } paint) return false;
        for (int x = bounds.X; x < bounds.Right; x++)
            if (!Matches(x, bounds.Y, 0, -1) || !Matches(x, bounds.Bottom - 1, 0, 1)) return false;
        for (int y = bounds.Y; y < bounds.Bottom; y++)
            if (!Matches(bounds.X, y, -1, 0) || !Matches(bounds.Right - 1, y, 1, 0)) return false;
        return true;

        bool Matches(int x, int y, int dx, int dy) => Difference(At(source, x, y), paint.Edge) <= 2
            && Difference(At(source, x + dx, y + dy), paint.Edge) >= MinArcContrast;
    }

    private static int ExteriorInset(CapturedFrame frame, Side side, int maxInset)
    {
        int length = side is Side.Top or Side.Bottom ? frame.W : frame.H;
        int center = length / 2;
        var middle = AtSide(frame, side, center, 0);
        var ends = MixTone(AtSide(frame, side, 0, 0), AtSide(frame, side, length - 1, 0), 0.5);
        // 贴边描边与外侧底色之间的过渡位于选区之外，此时内侧过渡不能用来内缩。
        if (Difference(middle, ends) > ToneTolerance) return 0;
        // 比较同一条法线上的相邻像素，允许外侧沿切线渐变、沿法线缓慢加深。
        int spread = Math.Clamp(length / 14, 2, 6);
        for (int depth = 1; depth <= maxInset; depth++)
        {
            int transitions = 0;
            for (int along = center - spread; along <= center + spread; along++)
            {
                var prior = AtSide(frame, side, along, depth - 1);
                var current = AtSide(frame, side, along, depth);
                if (Difference(current, prior) >= MinArcContrast) transitions++;
            }
            if (transitions >= 2 * spread) return depth;
        }
        return 0;
    }

    private static void SetOpaque(CapturedFrame frame)
    {
        // 桌面合成帧的 alpha 不表示控件遮罩。
        for (int i = 3; i < frame.Bgra.Length; i += 4) frame.Bgra[i] = 255;
        if (frame.Hdr is { } hdr)
            for (int i = 3; i < hdr.Rgba.Length; i += 4) hdr.Rgba[i] = BitConverter.HalfToInt16Bits((Half)1);
    }

    private static List<Edge> Scan(CapturedFrame frame, Side side, int maxInset)
    {
        int sideLength = side is Side.Top or Side.Bottom ? frame.W : frame.H;
        int start = sideLength / 4, end = sideLength - start - 1;
        var candidates = new List<Edge>();
        for (int inset = 0; inset <= maxInset; inset++)
        {
            var tone = AtSide(frame, side, sideLength / 2, inset);
            if (!Agrees(inset, tone, contrasting: false)) continue;
            bool outer = inset > 0 && Agrees(inset - 1, tone, contrasting: true);
            if (inset > 0 && !outer) continue;
            bool inner = false;
            for (int distance = 1; distance <= 6 && !inner; distance++)
                inner = Agrees(inset + distance, tone, contrasting: true);
            if (outer || inner) candidates.Add(new(inset, tone, outer, inner));
        }
        return candidates;

        bool Agrees(int depth, Tone tone, bool contrasting)
        {
            int agreements = 0;
            for (int sample = 0; sample < Samples; sample++)
            {
                int along = start + (int)((long)(end - start) * sample / (Samples - 1));
                int distance = Difference(AtSide(frame, side, along, depth), tone);
                bool match = contrasting ? distance >= MinContrast : distance <= ToneTolerance;
                if (match && ++agreements == MinAgreement) return true;
                if (agreements + Samples - sample - 1 < MinAgreement) return false;
            }
            return false;
        }
    }

    private static Edge? Matching(List<Edge> candidates, Tone tone)
    {
        Edge? selected = null;
        foreach (var candidate in candidates)
            if (Difference(candidate.Tone, tone) <= ToneTolerance &&
                (selected == null || candidate.Score > selected.Value.Score)) selected = candidate;
        return selected;
    }

    private static int[] CornerCuts(CapturedFrame frame, RectI bounds, Tone tone, bool right, bool bottom)
    {
        int limit = Math.Min(MaxCorner, Math.Min(bounds.W, bounds.H) / 2);
        // 抗锯齿会让直边与圆角的像素颜色略有不同，容差受外侧反差约束。
        int tolerance = Math.Clamp(Difference(AtCorner(0, 0), tone) / 2, ToneTolerance, MaxCornerTolerance);
        var cuts = new int[limit + 1];
        int previous = limit;
        for (int y = 0; y <= limit; y++)
        {
            int x = 0;
            while (x <= limit && !OnBorder(x, y)) x++;
            if (x > limit || x > previous + 1 || (y == 0 && x < 2)) return [];
            if (x == 0)
            {
                // 可确认的圆角会逐行收束，并接上该侧的直边。
                return y >= 2 && OnBorder(0, y + 1) ? cuts[..y] : [];
            }
            cuts[y] = x;
            previous = x;
        }
        return [];

        bool OnBorder(int x, int y) => Difference(AtCorner(x, y), tone) <= tolerance;
        Tone AtCorner(int x, int y) => At(frame, right ? bounds.Right - 1 - x : bounds.X + x,
            bottom ? bounds.Bottom - 1 - y : bounds.Y + y);
    }

    private static Tone AtSide(CapturedFrame frame, Side side, int along, int inset) => side switch
    {
        Side.Top => At(frame, along, inset),
        Side.Bottom => At(frame, along, frame.H - 1 - inset),
        Side.Left => At(frame, inset, along),
        _ => At(frame, frame.W - 1 - inset, along),
    };

    private static Tone At(CapturedFrame frame, int x, int y)
    {
        int offset = (y * frame.W + x) * 4;
        return new(frame.Bgra[offset], frame.Bgra[offset + 1], frame.Bgra[offset + 2]);
    }

    private static int Difference(Tone a, Tone b) =>
        Math.Max(Math.Abs(a.Blue - b.Blue), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Red - b.Red)));
}
