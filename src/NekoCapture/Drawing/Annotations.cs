using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace NekoCapture.Drawing;

/// <summary>
/// 标注按编辑顺序叠加，马赛克完全替换区域内的前序内容。
/// </summary>
public enum AnnKind { Dot, Line, Rect, Ellipse, Arrow, Freehand, Highlight, Text, Mosaic, Number }

/// <summary>
/// 一条标注。坐标按帧宽高归一化，允许越界；渲染时裁掉目标帧外的内容。
/// </summary>
public sealed class Annotation
{
    /// <summary>标注使用的绘图工具。</summary>
    public AnnKind Kind { get; init; }

    /// <summary>每笔独立的图案盐，移动、改样式和输出快照沿用同一份。</summary>
    internal Guid MosaicSalt { get; private init; } = Guid.NewGuid();

    /// <summary>完全遮挡时不采样底图。每笔独立保存模式，选中后可以切换。</summary>
    internal bool HideMosaicSource { get; init; }

    /// <summary>普通绘图工具的前景色。</summary>
    public Color Color { get; init; } = Color.FromArgb(255, 0xE7, 0x48, 0x4C);
    /// <summary>粗细（相对 1080p 的像素数）。</summary>
    public float Thickness { get; init; } = 4f;
    /// <summary>归一化点集：dot=1 点；线/箭头/圆=2 点（圆用包围盒）；手绘=多点；文字=1 点（左上锚点）；马赛克=2 点（对角）。</summary>
    public List<(float X, float Y)> Points { get; } = new();
    /// <summary>文字内容（仅 Kind=Text）。</summary>
    public string Text { get; set; } = "";

    /// <summary>荧光笔的不透明度（0-255）。alpha 是 Highlight 这一「类型」的属性而非颜色的一部分——
    /// 标注颜色仍存不透明色（改色/调色板/最近用色都正常），只在预览与烘焙时统一套此 alpha，两条路径同值保证 WYSIWYG。</summary>
    public const byte HighlightAlpha = 90;

    /// <summary>返回改了颜色/粗细的副本（Kind/几何/文字不变；传 null 表示该项保持原值）。
    /// 供「选中已有标注→改样式」原位替换（可撤销）用。纯函数，供单测。</summary>
    /// <param name="color">新颜色；null = 保持原色。</param>
    /// <param name="thickness">新粗细，按 1080p 像素数计；null = 保持原值。</param>
    /// <returns>新实例，Points 逐项复制；本实例不被修改，调用方可留原实例当撤销依据。</returns>
    public Annotation WithStyle(Color? color, float? thickness)
        => CopyWithPoints(color, thickness, HideMosaicSource);

    /// <summary>切换马赛克是否完全遮挡，保留图案盐与选区。</summary>
    /// <param name="hideSource">是否只生成与原图无关的图案。</param>
    /// <returns>可独立撤销的标注副本。</returns>
    internal Annotation WithMosaicMode(bool hideSource) => CopyWithPoints(null, null, hideSource);

    private Annotation CopyWithPoints(Color? color, float? thickness, bool hideSource)
    {
        var e = CopyAppearance(color, thickness, hideSource);
        e.Points.AddRange(Points);
        return e;
    }

    /// <summary>保留内容、样式和马赛克盐，供移动和裁剪直接写入换算后的点。</summary>
    /// <param name="color">指定新颜色，空值沿用原色。</param>
    /// <param name="thickness">指定新粗细，空值沿用原值。</param>
    /// <param name="hideSource">指定马赛克模式，空值沿用原模式。</param>
    /// <returns>尚未填入坐标的副本。</returns>
    internal Annotation CopyAppearance(Color? color = null, float? thickness = null, bool? hideSource = null) => new()
    {
        Kind = Kind, Color = color ?? Color, Thickness = thickness ?? Thickness, Text = Text, MosaicSalt = MosaicSalt,
        HideMosaicSource = hideSource ?? HideMosaicSource,
    };

    /// <summary>
    /// 把本条标注画到给定画布上：归一化坐标乘 w/h 还原成像素，粗细按 min(w,h)/1080 缩放，
    /// 独立画布无法读取底图，马赛克使用完全遮挡。需要保留局部色调时由 Bake 合成帧。
    /// </summary>
    /// <param name="g">目标画布。<b>本方法会改写它的 SmoothingMode / TextRenderingHint 且不还原</b>，
    /// 调用方须自行隔离画布状态。</param>
    /// <param name="w">目标位图宽（像素），归一化 X 乘它。</param>
    /// <param name="h">目标位图高（像素），归一化 Y 乘它，并参与粗细缩放。</param>
    public void Render(Graphics g, int w, int h)
    {
        if (Kind == AnnKind.Mosaic)
        {
            MosaicMask.From(this, w, h).Render(g);
            return;
        }
        float scale = Math.Min(w, h) / 1080f;
        float pen = Math.Max(1.5f, Thickness * scale);
        using var brush = new SolidBrush(Color);
        // 帽型/接头在 using 声明之外赋：初始化器抛异常时对象尚未进入 using 作用域，GDI+ 句柄就漏了
        using var p = new Pen(Color, pen);
        p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
        PointF[] P = Points.Select(pt => new PointF(pt.X * w, pt.Y * h)).ToArray();
        switch (Kind)
        {
            case AnnKind.Dot:
                if (P.Length > 0)
                {
                    float r = pen * 2.2f;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillEllipse(brush, P[0].X - r, P[0].Y - r, r * 2, r * 2);
                }
                break;
            case AnnKind.Line:
                if (P.Length >= 2) { g.SmoothingMode = SmoothingMode.AntiAlias; g.DrawLine(p, P[0], P[1]); }
                break;
            case AnnKind.Rect:
                if (P.Length >= 2)
                {
                    var r = RectangleF.FromLTRB(
                        Math.Min(P[0].X, P[1].X), Math.Min(P[0].Y, P[1].Y),
                        Math.Max(P[0].X, P[1].X), Math.Max(P[0].Y, P[1].Y));
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height);
                }
                break;
            case AnnKind.Ellipse:
                if (P.Length >= 2)
                {
                    var r = RectangleF.FromLTRB(
                        Math.Min(P[0].X, P[1].X), Math.Min(P[0].Y, P[1].Y),
                        Math.Max(P[0].X, P[1].X), Math.Max(P[0].Y, P[1].Y));
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.DrawEllipse(p, r);
                }
                break;
            case AnnKind.Arrow:
                if (P.Length >= 2) DrawArrow(g, p, P[0], P[1], pen);
                break;
            case AnnKind.Freehand:
                if (P.Length >= 2) { g.SmoothingMode = SmoothingMode.AntiAlias; g.DrawCurve(p, P); }
                else if (P.Length == 1) g.FillEllipse(brush, P[0].X - pen, P[0].Y - pen, pen * 2, pen * 2);
                break;
            case AnnKind.Highlight:
                // 马克笔：半透明 + 平头帽（斜头笔触感），曲线同手绘；alpha 由类型统一施加
                if (P.Length >= 2)
                {
                    using var hp = new Pen(Color.FromArgb(HighlightAlpha, Color.R, Color.G, Color.B), pen);
                    hp.StartCap = LineCap.Flat; hp.EndCap = LineCap.Flat; hp.LineJoin = LineJoin.Round;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.DrawCurve(hp, P);
                }
                else if (P.Length == 1)
                    using (var hb = new SolidBrush(Color.FromArgb(HighlightAlpha, Color.R, Color.G, Color.B)))
                        g.FillEllipse(hb, P[0].X - pen, P[0].Y - pen, pen * 2, pen * 2);
                break;
            case AnnKind.Text:
                if (P.Length > 0 && !string.IsNullOrEmpty(Text))
                {
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    float fontPx = (float)Core.AnnFont.BakePx(Thickness, w, h);
                    using var fnt = new Font("Microsoft YaHei UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel);
                    g.DrawString(Text, fnt, brush, P[0].X, P[0].Y);
                }
                break;
            case AnnKind.Number:
                if (P.Length > 0 && !string.IsNullOrEmpty(Text))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    float fontPx = (float)Core.AnnFont.BakePx(Thickness, w, h);
                    float d = (float)Core.NumberBadge.Diameter(fontPx);
                    float cx = P[0].X, cy = P[0].Y;
                    g.FillEllipse(brush, cx - d / 2, cy - d / 2, d, d);
                    using var fnt = new Font("Microsoft YaHei UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel);
                    using var sf = new StringFormat();
                    sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                    using var numFg = new SolidBrush(NekoCapture.Core.NumberBadge.NumberOnLightCircle(Color.R, Color.G, Color.B) ? Color.Black : Color.White);
                    g.DrawString(Text, fnt, numFg, new RectangleF(cx - d / 2, cy - d / 2, d, d), sf);
                }
                break;
        }
    }

    static void DrawArrow(Graphics g, Pen p, PointF a, PointF b, float pen)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float len = Math.Max(10f, pen * 6f);
        double ang = Math.Atan2(b.Y - a.Y, b.X - a.X);
        double spread = Math.PI / 7;
        var tip = b;
        var c1 = new PointF(
            (float)(tip.X - len * Math.Cos(ang - spread)),
            (float)(tip.Y - len * Math.Sin(ang - spread)));
        var c2 = new PointF(
            (float)(tip.X - len * Math.Cos(ang + spread)),
            (float)(tip.Y - len * Math.Sin(ang + spread)));
        // 杆画到箭头根部，避免伸出
        float back = len * 0.75f;
        var basePt = new PointF(
            tip.X - back * (float)Math.Cos(ang),
            tip.Y - back * (float)Math.Sin(ang));
        g.DrawLine(p, a, basePt);
        using var br = new SolidBrush(p.Color);
        g.FillPolygon(br, new[] { tip, c1, c2 });
    }
}

/// <summary>把标注烘焙进 BGRA 帧序列：逐帧克隆缓冲后在副本上绘制，入参帧不被修改。</summary>
public static class Bake
{
    /// <summary>
    /// 把一组标注烧进每一帧，返回全新帧列表。标注对所有帧一视同仁——帧间不做位移跟踪。
    /// </summary>
    /// <param name="frames">源帧序列，本身不被修改。</param>
    /// <param name="anns">按编辑顺序排列的标注，马赛克会覆盖前序内容。</param>
    /// <returns>与 frames 等长的新列表。有标注时每项都是新分配的帧缓冲，TimeMs 沿用源帧；
    /// <b>anns 为空时返回的是原帧实例组成的新列表</b>，此时调用方不得就地改像素。</returns>
    public static List<Capture.CapturedFrame> Apply(IReadOnlyList<Capture.CapturedFrame> frames, IReadOnlyList<Annotation> anns)
    {
        return frames.Select(f => ApplyFrame(f, anns)).ToList();
    }

    /// <summary>只烘焙一帧；无标注时直接复用源帧。</summary>
    /// <param name="f">只读源帧。</param>
    /// <param name="anns">已固定的标注快照。</param>
    /// <param name="ct">在每项标注之间检查的取消令牌。</param>
    /// <returns>包含全部标注的只读帧。</returns>
    internal static Capture.CapturedFrame ApplyFrame(Capture.CapturedFrame f, IReadOnlyList<Annotation> anns, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (anns.Count == 0) return f;
        byte[] copy = (byte[])f.Bgra.Clone();
        var gch = System.Runtime.InteropServices.GCHandle.Alloc(copy, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            using var bmp = new Bitmap(f.W, f.H, 4 * f.W, PixelFormat.Format32bppArgb, gch.AddrOfPinnedObject());
            Graphics? graphics = null;
            try
            {
                foreach (var a in anns)
                {
                    ct.ThrowIfCancellationRequested();
                    if (a.Kind != AnnKind.Mosaic)
                    {
                        graphics ??= Graphics.FromImage(bmp);
                        a.Render(graphics, f.W, f.H);
                        continue;
                    }
                    graphics?.Dispose(); graphics = null;
                    MosaicMask.From(a, f.W, f.H).Fill(copy, f.W);
                }
            }
            finally { graphics?.Dispose(); }
        }
        finally { gch.Free(); }
        return new Capture.CapturedFrame { Bgra = copy, W = f.W, H = f.H, TimeMs = f.TimeMs };
    }

    /// <summary>对每一帧套用同一个裁剪框。</summary>
    /// <param name="frames">源帧序列，每一帧都必须容纳该框。</param>
    /// <param name="x">裁剪框左上角 X，帧内像素坐标，须非负。</param>
    /// <param name="y">裁剪框左上角 Y，帧内像素坐标，须非负。</param>
    /// <param name="w">裁剪宽（像素），至少 8。</param>
    /// <param name="h">裁剪高（像素），至少 8。</param>
    /// <returns>逐帧 <see cref="CropFrame"/> 的结果，长度与 frames 相同；任一帧越界即整批抛异常。</returns>
    public static List<Capture.CapturedFrame> Crop(IReadOnlyList<Capture.CapturedFrame> frames, int x, int y, int w, int h)
    {
        var outFrames = new List<Capture.CapturedFrame>(frames.Count);
        foreach (var f in frames)
            outFrames.Add(CropFrame(f, x, y, w, h));
        return outFrames;
    }

    /// <summary>裁剪单帧（帧内像素坐标）。残影等稀疏采样场景用它做惰性投影，避免整段物化。</summary>
    /// <param name="f">源帧，不被修改。</param>
    /// <param name="x">裁剪框左上角 X，帧内像素坐标，须非负。</param>
    /// <param name="y">裁剪框左上角 Y，帧内像素坐标，须非负。</param>
    /// <param name="w">裁剪宽（像素），小于 8 视为无效。</param>
    /// <param name="h">裁剪高（像素），小于 8 视为无效。</param>
    /// <returns>新帧：top-down、无 padding 的 w*h*4 字节，TimeMs 沿用源帧。</returns>
    /// <exception cref="ArgumentException">裁剪框越出源帧边界，或宽高不足 8 像素。</exception>
    public static Capture.CapturedFrame CropFrame(Capture.CapturedFrame f, int x, int y, int w, int h)
    {
        if (x < 0 || y < 0 || w < 8 || h < 8 || x + w > f.W || y + h > f.H)
            throw new ArgumentException("crop out of bounds");
        var crop = Services.BgraImage.Crop(f, x, y, w, h)!;
        crop.TimeMs = f.TimeMs;
        return crop;
    }
}
