using NekoCapture.Capture;

namespace NekoCapture.Core;

/// <summary>调整选区时按住的位置：整块移动、某条边、某个角。</summary>
public enum GrabKind
{
    /// <summary>没抓住任何东西。</summary>
    None,
    /// <summary>框内：整块移动。</summary>
    Move,
    /// <summary>左边。</summary>
    Left,
    /// <summary>右边。</summary>
    Right,
    /// <summary>上边。</summary>
    Top,
    /// <summary>下边。</summary>
    Bottom,
    /// <summary>左上角。</summary>
    TopLeft,
    /// <summary>右上角。</summary>
    TopRight,
    /// <summary>左下角。</summary>
    BottomLeft,
    /// <summary>右下角。</summary>
    BottomRight,
}

/// <summary>选区边缘命中及显示器内的缩放和平移。</summary>
public static class AdjustGeometry
{
    /// <summary>最小选区边长（物理像素）：再小就抓不住边，也没法继续缩。</summary>
    public const int MinSide = 8;

    /// <summary>判断某个点抓住了选区的哪个部位。</summary>
    /// <param name="sel">当前选区（物理像素）。</param>
    /// <param name="x">点横坐标（物理像素）。</param>
    /// <param name="y">点纵坐标（物理像素）。</param>
    /// <param name="tol">边角判定半径（物理像素）。</param>
    /// <returns>抓住的部位；既不在边上也不在框内时为 <see cref="GrabKind.None"/>。</returns>
    public static GrabKind Hit(RectI sel, int x, int y, int tol)
    {
        int t = Math.Max(1, tol);
        if (x < sel.X - t || x > sel.Right + t || y < sel.Y - t || y > sel.Bottom + t)
            return GrabKind.None;
        int left = Math.Abs(x - sel.X), right = Math.Abs(x - sel.Right);
        int top = Math.Abs(y - sel.Y), bottom = Math.Abs(y - sel.Bottom);
        var horizontal = Math.Min(left, right) > t ? GrabKind.None
            : left <= right ? GrabKind.Left : GrabKind.Right;
        var vertical = Math.Min(top, bottom) > t ? GrabKind.None
            : top <= bottom ? GrabKind.Top : GrabKind.Bottom;
        return (horizontal, vertical) switch
        {
            (GrabKind.Left, GrabKind.Top) => GrabKind.TopLeft,
            (GrabKind.Right, GrabKind.Top) => GrabKind.TopRight,
            (GrabKind.Left, GrabKind.Bottom) => GrabKind.BottomLeft,
            (GrabKind.Right, GrabKind.Bottom) => GrabKind.BottomRight,
            (GrabKind.None, GrabKind.None) => GrabKind.Move,
            (_, GrabKind.None) => horizontal,
            _ => vertical,
        };
    }

    /// <summary>抓取部位对应的光标形状名。</summary>
    /// <param name="kind">抓取部位。</param>
    /// <returns>光标内部名；无法对应时为空串。</returns>
    public static string CursorFor(GrabKind kind) => kind switch
    {
        GrabKind.Left or GrabKind.Right => "SizeWE",
        GrabKind.Top or GrabKind.Bottom => "SizeNS",
        GrabKind.TopLeft or GrabKind.BottomRight => "SizeNWSE",
        GrabKind.TopRight or GrabKind.BottomLeft => "SizeNESW",
        GrabKind.Move => "SizeAll",
        _ => "",
    };

    /// <summary>按位移算出缩放后的选区：被抓的边跟着走、对边不动，整块不出界也不小于最小边长。</summary>
    /// <param name="sel">按下时的选区（物理像素）。</param>
    /// <param name="kind">抓住的部位。</param>
    /// <param name="dx">横向位移。</param>
    /// <param name="dy">纵向位移。</param>
    /// <param name="bounds">允许的范围（通常是显示器矩形）。</param>
    /// <returns>缩放后的矩形；<see cref="GrabKind.None"/> 时原样返回。</returns>
    public static RectI Resize(RectI sel, GrabKind kind, int dx, int dy, RectI bounds)
    {
        if (kind == GrabKind.None) return sel;
        if (kind == GrabKind.Move) return Move(sel, dx, dy, bounds);
        int minW = Math.Min(MinSide, bounds.W), minH = Math.Min(MinSide, bounds.H);
        int l = Math.Clamp(sel.X, bounds.X, bounds.Right - minW);
        int r = Math.Clamp(sel.Right, l + minW, bounds.Right);
        int t = Math.Clamp(sel.Y, bounds.Y, bounds.Bottom - minH);
        int b = Math.Clamp(sel.Bottom, t + minH, bounds.Bottom);
        switch (kind)
        {
            case GrabKind.Left or GrabKind.TopLeft or GrabKind.BottomLeft:
                l = Math.Clamp(l + dx, bounds.X, r - minW);
                break;
            case GrabKind.Right or GrabKind.TopRight or GrabKind.BottomRight:
                r = Math.Clamp(r + dx, l + minW, bounds.Right);
                break;
        }
        switch (kind)
        {
            case GrabKind.Top or GrabKind.TopLeft or GrabKind.TopRight:
                t = Math.Clamp(t + dy, bounds.Y, b - minH);
                break;
            case GrabKind.Bottom or GrabKind.BottomLeft or GrabKind.BottomRight:
                b = Math.Clamp(b + dy, t + minH, bounds.Bottom);
                break;
        }
        return new RectI(l, t, r - l, b - t);
    }

    /// <summary>整块平移，夹在允许范围内。</summary>
    /// <param name="sel">当前选区。</param>
    /// <param name="dx">横向位移。</param>
    /// <param name="dy">纵向位移。</param>
    /// <param name="bounds">允许的范围。</param>
    /// <returns>平移后的矩形。</returns>
    public static RectI Move(RectI sel, int dx, int dy, RectI bounds)
    {
        int w = Math.Min(sel.W, bounds.W), h = Math.Min(sel.H, bounds.H);
        int x = Math.Clamp(sel.X + dx, bounds.X, bounds.X + bounds.W - w);
        int y = Math.Clamp(sel.Y + dy, bounds.Y, bounds.Y + bounds.H - h);
        return new RectI(x, y, w, h);
    }
}
