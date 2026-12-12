using System.Windows;

namespace NekoCapture.Overlays;

/// <summary>计算 OCR 屏幕叠加层的布局。</summary>
internal static class OcrOverlayLayout
{
    private const double Edge = 6;
    private const double Gap = 8;
    private const double TextMinHeight = 180;

    /// <summary>在当前屏幕的本地 DIP 坐标中排列原图、工具栏和全文区。</summary>
    /// <param name="screen">当前屏幕的尺寸。</param>
    /// <param name="target">截图按桌面位置换算后的矩形，可跨出屏幕。</param>
    /// <param name="toolbar">工具栏测量尺寸。</param>
    /// <param name="showText">是否显示全文区。</param>
    /// <param name="zoom">在原图适合屏幕后的布局基础上使用的放大倍率。</param>
    /// <returns>原图可见视口、工具栏和全文区的位置；隐藏的区域为 <see cref="Rect.Empty"/>。</returns>
    internal static (Rect Image, Rect Toolbar, Rect TextPane) Arrange(
        Size screen, Rect target, Size toolbar, bool showText, double zoom = 1)
    {
        if (screen.IsEmpty || screen.Width <= 0 || screen.Height <= 0 || target.IsEmpty
            || target.Width <= 0 || target.Height <= 0 || toolbar.IsEmpty)
            return (Rect.Empty, Rect.Empty, Rect.Empty);

        double edgeX = Math.Min(Edge, screen.Width / 2);
        double edgeY = Math.Min(Edge, screen.Height / 2);
        double toolbarWidth = Math.Min(toolbar.Width, screen.Width - 2 * edgeX);
        double toolbarHeight = Math.Min(toolbar.Height, screen.Height - 2 * edgeY);
        double imageTop = Math.Min(screen.Height, edgeY + toolbarHeight + Gap);
        double textWidth = showText
            ? Math.Min(Math.Clamp(screen.Width * 0.28, 160, 320), (screen.Width - edgeX) * 0.45)
            : 0;
        double textGap = showText ? Math.Min(Gap, (screen.Width - edgeX) * 0.1) : 0;
        double imageRight = showText ? screen.Width - edgeX - textWidth - textGap : screen.Width;
        double scale = Math.Min(1, Math.Min(imageRight / target.Width, (screen.Height - imageTop) / target.Height));
        double imageWidth = Math.Min(imageRight, target.Width * scale);
        double imageHeight = Math.Min(screen.Height - imageTop, target.Height * scale);
        var image = new Rect(
            Math.Clamp(target.Left + (target.Width - imageWidth) / 2, 0, imageRight - imageWidth),
            Math.Clamp(target.Top + (target.Height - imageHeight) / 2, imageTop, Math.Max(imageTop, screen.Height - imageHeight)),
            imageWidth, imageHeight);

        if (zoom > 1 && double.IsFinite(zoom) && scale > 0)
        {
            double horizontalGrowth = image.Width * ((zoom - 1) / 2);
            double verticalGrowth = image.Height * ((zoom - 1) / 2);
            double left = Math.Max(0, image.Left - horizontalGrowth);
            double top = Math.Max(imageTop, image.Top - verticalGrowth);
            double right = Math.Min(imageRight, image.Right + horizontalGrowth);
            double bottom = Math.Min(screen.Height, image.Bottom + verticalGrowth);
            image = new Rect(left, top, right - left, bottom - top);
        }

        var bar = new Rect(
            Math.Clamp(image.Left + (image.Width - toolbarWidth) / 2, edgeX,
                Math.Max(edgeX, screen.Width - edgeX - toolbarWidth)),
            Math.Max(edgeY, image.Top - Gap - toolbarHeight),
            toolbarWidth, toolbarHeight);

        var textPane = Rect.Empty;
        if (showText)
        {
            double textLeft = image.Right + textGap;
            double minTop = edgeY;
            double maxBottom = screen.Height;
            if (bar.Right > textLeft)
            {
                double readableHeight = Math.Min(TextMinHeight, screen.Height - imageTop);
                minTop = Math.Min(screen.Height, bar.Bottom + Gap);
                if (screen.Height - minTop < readableHeight)
                {
                    if (bar.Top - Gap - edgeY >= readableHeight)
                    {
                        minTop = edgeY;
                        maxBottom = bar.Top - Gap;
                    }
                    else
                    {
                        bar.Y = edgeY;
                        minTop = imageTop;
                    }
                }
            }
            double height = Math.Min(Math.Max(TextMinHeight, image.Height), maxBottom - minTop);
            double top = Math.Clamp(image.Top, minTop, Math.Max(minTop, maxBottom - height));
            textPane = new Rect(textLeft, top, textWidth, height);
        }

        return (scale > 0 ? image : Rect.Empty, bar, textPane);
    }
}
