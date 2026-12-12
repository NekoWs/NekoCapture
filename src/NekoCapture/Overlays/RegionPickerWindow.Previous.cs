using System.Windows;
using NekoCapture.Capture;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>上次选区的整块复用与拖框边缘吸附。</summary>
public sealed partial class RegionPickerWindow
{
    private (int X, int Y) _dragRawStart;
    private (int X, int Y) _dragStart;

    private RectI DragRectAt((int X, int Y) point, out (int X, int Y) end)
        => ResolveDragRect(_dragRawStart, point, _dragStart, SnapPreviousPoint(point), _monitorPhys, out end);

    /// <summary>以选区窗所在显示器为界，根据原始拖动与吸附位置求选区。</summary>
    /// <param name="rawStart">原始按下位置，单位为物理像素。</param>
    /// <param name="rawEnd">原始拖动位置，单位为物理像素。</param>
    /// <param name="start">吸附后的按下位置。</param>
    /// <param name="end">吸附后的拖动位置。</param>
    /// <param name="monitor">选区窗所在显示器的物理边界。</param>
    /// <param name="corner">选区中与指针对应的角。</param>
    /// <returns>显示器内与当前拖动一致的矩形。</returns>
    internal static RectI ResolveDragRect((int X, int Y) rawStart, (int X, int Y) rawEnd,
        (int X, int Y) start, (int X, int Y) end, RectI monitor, out (int X, int Y) corner)
    {
        // 吸附会压缩细长选区时，保留用户实际拖出的轴向间距。
        if (Math.Abs(end.X - start.X) < AdjustGeometry.MinSide)
        {
            start.X = rawStart.X;
            end.X = rawEnd.X;
        }
        if (Math.Abs(end.Y - start.Y) < AdjustGeometry.MinSide)
        {
            start.Y = rawStart.Y;
            end.Y = rawEnd.Y;
        }
        start = Clip(start);
        corner = Clip(end);
        return RectI.FromCorners(start.X, start.Y, corner.X, corner.Y);

        (int X, int Y) Clip((int X, int Y) p) => (
            Math.Clamp(p.X, monitor.X, monitor.Right),
            Math.Clamp(p.Y, monitor.Y, monitor.Bottom));
    }

    private RectI? PreviousRegionAt((int X, int Y) point)
        => _snapLastRegion && _existing is { } previous && previous.Contains(point.X, point.Y) ? previous : null;

    private bool PreferSnappedControl => _snapContent && _trimControlBorder && !RecordMode
        && _modeCapture?.Visibility == Visibility.Visible;

    private RectI? PreferredPreviousRegionAt((int X, int Y) point)
        => PreferSnappedControl ? null : PreviousRegionAt(point);

    private (int X, int Y) SnapPreviousPoint((int X, int Y) point)
    {
        if (!_snapLastRegion || _existing is not { } previous) return point;
        int tolerance = (int)Math.Ceiling(8 * DpiScale);
        if (point.X < previous.X - tolerance || point.X > previous.X + previous.W + tolerance
            || point.Y < previous.Y - tolerance || point.Y > previous.Y + previous.H + tolerance) return point;
        int x = point.X, y = point.Y;
        if (Math.Abs(x - previous.X) <= tolerance) x = previous.X;
        else if (Math.Abs(x - (previous.X + previous.W)) <= tolerance) x = previous.X + previous.W;
        if (Math.Abs(y - previous.Y) <= tolerance) y = previous.Y;
        else if (Math.Abs(y - (previous.Y + previous.H)) <= tolerance) y = previous.Y + previous.H;
        return (x, y);
    }
}
