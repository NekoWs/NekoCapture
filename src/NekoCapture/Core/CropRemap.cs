using NekoCapture.Drawing;

namespace NekoCapture.Core;

/// <summary>
/// 裁剪 → 标注重映射决策表（纯逻辑）。
/// 马赛克保留与裁剪框相交的部分，避免露出被遮挡的内容。其余标注仅在完全位于框内时重映射。
/// </summary>
public static class CropRemap
{
    const double Eps = 1e-4;

    /// <summary>按裁剪框重映射标注坐标。</summary>
    /// <param name="anns">坐标为全帧归一化（0..1）的标注列表。</param>
    /// <param name="cx0">裁剪框左上角横坐标，全帧归一化。</param>
    /// <param name="cy0">裁剪框左上角纵坐标，全帧归一化。</param>
    /// <param name="cw">裁剪框宽，全帧归一化；≤0 视为无有效裁剪框，返回空列表。</param>
    /// <param name="ch">裁剪框高，全帧归一化。</param>
    /// <returns>新列表使用裁剪框归一化坐标。相交的马赛克允许越界，绘制时裁到帧内。</returns>
    public static List<Annotation> Remap(IReadOnlyList<Annotation> anns, double cx0, double cy0, double cw, double ch)
    {
        var kept = new List<Annotation>();
        if (cw <= 0 || ch <= 0) return kept;
        double x0 = cx0 - Eps, y0 = cy0 - Eps, x1 = cx0 + cw + Eps, y1 = cy0 + ch + Eps;
        foreach (var a in anns)
        {
            if (a.Points.Count == 0) continue;
            if (a.Kind == AnnKind.Mosaic && a.Points.Count >= 2)
            {
                var p = a.Points[0];
                var q = a.Points[1];
                if (Math.Max(p.X, q.X) <= cx0 || Math.Min(p.X, q.X) >= cx0 + cw ||
                    Math.Max(p.Y, q.Y) <= cy0 || Math.Min(p.Y, q.Y) >= cy0 + ch) continue;
            }
            else if (a.Points.Any(p => p.X < x0 || p.X > x1 || p.Y < y0 || p.Y > y1)) continue;
            var na = a.CopyAppearance();
            foreach (var p in a.Points)
                na.Points.Add(((float)((p.X - cx0) / cw), (float)((p.Y - cy0) / ch)));
            kept.Add(na);
        }
        return kept;
    }
}
