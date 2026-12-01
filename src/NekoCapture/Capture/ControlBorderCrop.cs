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
    /// <returns>新帧、相对原帧的裁切框及是否含透明角；边界不确定或无需裁切时为空。</returns>
    internal static (CapturedFrame Frame, RectI Bounds, bool Transparent)? TryCrop(CapturedFrame source)
    {
        int minSide = Math.Min(source.W, source.H);
        if (minSide < 12 || (long)source.W * source.H * 4 != source.Bgra.Length) return null;

        var fullBounds = new RectI(0, 0, source.W, source.H);
        int inset = Math.Min(MaxInset, minSide / 5);
        var top = Scan(source, Side.Top, inset);
        if (top.Count == 0) return TryCropRounded(source, fullBounds);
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
        if (bestScore == 0) return TryCropRounded(source, fullBounds);

        var topLeft = CornerCuts(source, bounds, outline, right: false, bottom: false);
        var topRight = CornerCuts(source, bounds, outline, right: true, bottom: false);
        var bottomLeft = CornerCuts(source, bounds, outline, right: false, bottom: true);
        var bottomRight = CornerCuts(source, bounds, outline, right: true, bottom: true);
        if ((topLeft.Length == 0 || topRight.Length == 0 || bottomLeft.Length == 0 || bottomRight.Length == 0)
            && TryCropRounded(source, bounds) is { } rounded) return rounded;
        bool transparent = topLeft.Length + topRight.Length + bottomLeft.Length + bottomRight.Length > 0;
        if (!transparent && bounds.W == source.W && bounds.H == source.H) return null;

        var frame = BgraImage.Crop(source, bounds.X, bounds.Y, bounds.W, bounds.H)!;
        if (transparent)
        {
            SetOpaque(frame);
            ClearCorner(frame, topLeft, right: false, bottom: false);
            ClearCorner(frame, topRight, right: true, bottom: false);
            ClearCorner(frame, bottomLeft, right: false, bottom: true);
            ClearCorner(frame, bottomRight, right: true, bottom: true);
        }
        return (frame, bounds, transparent);
    }

    private static void SetOpaque(CapturedFrame frame)
    {
        // 桌面合成帧的 alpha 不表示控件遮罩。
        for (int i = 3; i < frame.Bgra.Length; i += 4) frame.Bgra[i] = 255;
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

    private static void ClearCorner(CapturedFrame frame, int[] cuts, bool right, bool bottom)
    {
        for (int row = 0; row < cuts.Length; row++)
        {
            int y = bottom ? frame.H - 1 - row : row;
            int x = right ? frame.W - cuts[row] : 0;
            frame.Bgra.AsSpan((y * frame.W + x) * 4, cuts[row] * 4).Clear();
        }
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
