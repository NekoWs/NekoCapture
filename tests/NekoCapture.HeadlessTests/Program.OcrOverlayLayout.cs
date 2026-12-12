using System.Windows;
using NekoCapture.Overlays;

namespace NekoCapture.HeadlessTests;

/// <summary>验证 OCR 叠加层在屏幕边缘、跨屏矩形与放大时的布局。</summary>
static partial class Program
{
    static void TestOcrOverlayLayout()
    {
        var screen = new Size(1200, 800);
        var toolbar = new Size(240, 36);
        var target = new Rect(320, 180, 400, 260);
        var normal = OcrOverlayLayout.Arrange(screen, target, toolbar, showText: false);
        Require(normal.Image == target && normal.Toolbar == new Rect(400, 136, 240, 36) && normal.TextPane.IsEmpty,
            "The image must retain its desktop coordinates with the toolbar centered eight DIP above it.");

        var top = OcrOverlayLayout.Arrange(screen, new Rect(0, 0, 200, 100), toolbar, showText: false);
        Require(top.Toolbar == new Rect(6, 6, 240, 36) && top.Image == new Rect(0, 50, 200, 100),
            "The top edge must stay available to the toolbar while the image retains its full size below it.");

        var fullscreen = OcrOverlayLayout.Arrange(screen, new Rect(screen), toolbar, showText: false);
        Require(fullscreen.Toolbar.Top == 6 && fullscreen.Image.Top == 50 && fullscreen.Image.Bottom == 800
            && fullscreen.Image.Width == 1125,
            "A full-screen image must scale proportionally to fit below the toolbar.");

        var spanning = OcrOverlayLayout.Arrange(screen, new Rect(-160, -100, 1360, 640), toolbar, showText: false);
        Require(spanning.Image.Left == 0 && spanning.Image.Top == 50 && spanning.Image.Width == 1200
            && Math.Abs(spanning.Image.Height / spanning.Image.Width - 640.0 / 1360) < 0.00001,
            "A cross-screen target must fit on the chosen screen with its original aspect ratio.");

        var bottomRight = OcrOverlayLayout.Arrange(screen, new Rect(1160, 735, 40, 60), toolbar, showText: false);
        Require(bottomRight.Image.Right == 1200 && bottomRight.Image.Bottom == 795 && bottomRight.Toolbar.Right == 1194,
            "An image already at the edge must retain its placement while the toolbar keeps its screen inset.");

        var withText = OcrOverlayLayout.Arrange(screen, target, toolbar, showText: true);
        Require(withText.Image == target && withText.Toolbar == normal.Toolbar && withText.TextPane.Left == 728
            && withText.TextPane.Width >= 160 && withText.TextPane.Height >= 180,
            "The text pane must use the free space to the right without shifting an image that already fits.");

        var narrowScreen = new Size(430, 300);
        var compact = OcrOverlayLayout.Arrange(narrowScreen, new Rect(400, 230, 30, 30), new Size(410, 36), showText: true);
        Require(compact.Image.Right < compact.TextPane.Left && compact.TextPane.Right <= narrowScreen.Width
            && compact.TextPane.Height >= 180 && compact.TextPane.Bottom <= narrowScreen.Height
            && !compact.Toolbar.IntersectsWith(compact.TextPane),
            "A wide toolbar must stay clear of a readable text pane even when the target is small and low on the screen.");

        var zoom = OcrOverlayLayout.Arrange(screen, target, toolbar, showText: false, zoom: 2);
        Require(zoom.Image == new Rect(120, 50, 800, 520),
            "An uncropped zoom must grow the image viewport around its center.");

        var croppedZoom = OcrOverlayLayout.Arrange(screen, new Rect(screen), toolbar, showText: true, zoom: 4);
        Require(croppedZoom.Image.Left == 0 && croppedZoom.Image.Top == 50 && croppedZoom.Image.Bottom == 800
            && croppedZoom.Image.Right < croppedZoom.TextPane.Left && croppedZoom.TextPane.Right <= screen.Width
            && croppedZoom.Toolbar.Bottom < croppedZoom.Image.Top,
            "The zoomed viewport must be clipped by the screen, toolbar space, and the text pane.");
    }
}
