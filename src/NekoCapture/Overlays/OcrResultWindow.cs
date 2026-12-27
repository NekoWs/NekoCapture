using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Native;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>在目标显示器上承载截图或贴图的原位选字层。</summary>
public sealed class OcrResultWindow : Window
{
    // 位图准备在后台执行。同屏新请求在第一次等待前接管预览，迟到的原图不能覆盖它。
    static readonly Dictionary<RectI, CancellationTokenSource> Pending = new();
    readonly OcrSelection _selection;
    readonly ScrollViewer _scroll;
    readonly Border _outline;
    readonly RectI _monitor, _region;
    readonly Button _zoomLabel, _minus, _plus;
    double _zoom = 1;

    /// <summary>没有屏幕坐标时，在光标所在显示器中央选字。</summary>
    /// <param name="result">带原图和文字坐标的识别结果。</param>
    public static void Show(OcrOutcome result)
    {
        if (result.Image == null) { ShowMessage(Loc.T(K.Capture.NoTextRecognized)); return; }
        Win32.GetCursorPos(out var point);
        var screen = Monitors.Nearest(point.X, point.Y).Bounds;
        int w = result.Image.PixelWidth, h = result.Image.PixelHeight;
        ShowAt(result, new RectI(screen.X + (screen.W - w) / 2, screen.Y + (screen.H - h) / 2, w, h));
    }

    /// <summary>在截图位置叠加文字命中框，保留长图的原始宽高比。</summary>
    /// <param name="result">带原图和文字坐标的识别结果。</param>
    /// <param name="region">捕获范围或当前贴图的显示范围，单位为虚拟桌面物理像素。</param>
    /// <param name="owner">提供当前图片的贴图窗口，关闭时一并释放选字层。</param>
    internal static void ShowAt(OcrOutcome result, RectI region, Window? owner = null)
    {
        if (result.Image == null || result.Lines.Count == 0) { ShowMessage(Loc.T(K.Capture.NoTextRecognized)); return; }
        var monitor = Monitors.Nearest(region.X + region.W / 2, region.Y + region.H / 2);
        if (Pending.TryGetValue(monitor.Bounds, out var pending)) pending.Cancel();
        Open(result, region, owner, monitor);
    }

    /// <summary>先显示原图，再在同一窗口启用选字。关闭、替换或宿主失效时丢弃结果。</summary>
    /// <param name="frame">本次识别持有的只读帧。</param>
    /// <param name="region">原图在虚拟桌面的物理像素范围。</param>
    /// <param name="current">检查宿主和帧是否仍有效。</param>
    /// <param name="owner">持有原图的贴图窗口。</param>
    /// <param name="image">贴图已显示的位图，截图入口在后台生成。</param>
    /// <returns>已展示的文字或失败状态，取消时返回空值。</returns>
    internal static async Task<OcrOutcome?> RecognizeAtAsync(CapturedFrame frame, RectI region, Func<bool> current,
        Window? owner = null, BitmapSource? image = null)
    {
        var monitor = Monitors.Nearest(region.X + region.W / 2, region.Y + region.H / 2);
        using var cancellation = new CancellationTokenSource();
        if (Pending.TryGetValue(monitor.Bounds, out var previous)) previous.Cancel();
        Pending[monitor.Bounds] = cancellation;
        void Cancel(object? sender, EventArgs e) => cancellation.Cancel();
        OcrResultWindow? window = null;
        bool completed = false;
        try
        {
            image ??= await BackgroundWork.Run(() => BgraImage.ToSource(frame), cancellation.Token);
            if (cancellation.IsCancellationRequested || !current()) return null;
            var recognition = OcrService.RecognizeAsync(frame, false, null, cancellation.Token);
            window = Open(new OcrOutcome(OcrStatus.Empty, "") { Image = image }, region, owner, monitor);
            window.Closed += Cancel;
            if (!window.IsVisible) cancellation.Cancel();
            var result = await recognition;
            if (cancellation.IsCancellationRequested || !current()) return null;
            if (result.Status != OcrStatus.Success) return result;
            if (result.Lines.Count == 0) return new OcrOutcome(OcrStatus.Empty, "");
            window._selection.Complete(result);
            completed = true;
            return result;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
        finally
        {
            if (Pending.GetValueOrDefault(monitor.Bounds) == cancellation) Pending.Remove(monitor.Bounds);
            if (window != null) window.Closed -= Cancel;
            if (!completed)
            {
                cancellation.Cancel();
                if (window?.IsVisible == true) window.Close();
            }
        }
    }

    static OcrResultWindow Open(OcrOutcome result, RectI region, Window? owner, MonitorInfo monitor)
    {
        if (owner == null) region = new RectI(region.X, region.Y, result.Image!.PixelWidth, result.Image.PixelHeight);
        var window = new OcrResultWindow(result, region, monitor);
        if (owner != null) window.Owner = owner;
        CaptureToast.DismissCurrent();
        if (Application.Current is { } app)
            foreach (var previous in app.Windows.OfType<OcrResultWindow>()
                .Where(other => other.IsVisible && other._monitor.Equals(monitor.Bounds)).ToArray())
                previous.Close();
        window.Show();
        window.Activate();
        window._selection.View.Focus();
        return window;
    }

    /// <summary>以自动消失且不抢焦点的提示反馈识别状态。</summary>
    /// <param name="message">识别或复制结果。</param>
    public static void ShowMessage(string message) => NoticeToast.Show(message);

    /// <summary>构建覆盖目标显示器的选字界面，在调用方显示前不创建句柄。</summary>
    /// <param name="result">含原图与识别坐标的结果。</param>
    /// <param name="region">原图显示范围，单位为物理像素。</param>
    /// <param name="monitor">承载原图与工具栏的显示器。</param>
    internal OcrResultWindow(OcrOutcome result, RectI region, MonitorInfo monitor)
    {
        _monitor = monitor.Bounds;
        _region = region;
        WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        ShowInTaskbar = false;
        Topmost = true;
        Title = "NekoCapture OCR";
        Background = Brushes.Transparent;
        var (sx, sy) = Monitors.DpiScaleOf(monitor);
        Left = _monitor.X / sx; Top = _monitor.Y / sy;
        Width = _monitor.W / sx; Height = _monitor.H / sy;
        InputMethod.SetIsInputMethodEnabled(this, false);
        var canvas = new Canvas { Background = new SolidColorBrush(Color.FromArgb(104, 0, 0, 0)), ClipToBounds = true };
        Content = canvas;
        _minus = Fluent.VectorButton("minus", Loc.T(K.Commands.ZoomOutName), 36, 17);
        _plus = Fluent.VectorButton("plus", Loc.T(K.Commands.ZoomInName), 36, 17);
        _zoomLabel = Fluent.Ui(new Button
        {
            Width = 58, Height = 36, BorderThickness = new Thickness(0), Background = Theme.PanelBgSolidBrush,
            FontSize = 13, ToolTip = Loc.T(K.Capture.FitImage), Content = Loc.T(K.Editor.FitView),
        });
        _minus.Click += (_, _) => ZoomTo(_zoom / 1.5);
        _plus.Click += (_, _) => ZoomTo(_zoom * 1.5);
        _zoomLabel.Click += (_, _) => ZoomTo(1);
        var zoom = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children = { _minus, _zoomLabel, _plus } };
        _selection = new OcrSelection(result, Close, zoom: zoom);
        Loaded += (_, _) => Theme.Changed += _selection.RefreshTheme;
        Unloaded += (_, _) => Theme.Changed -= _selection.RefreshTheme;
        _selection.TextPaneChanged += ArrangeOverlay;
        _scroll = new ScrollViewer
        {
            Content = _selection.View, CanContentScroll = false, Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _outline = new Border
        {
            IsHitTestVisible = false, BorderBrush = Theme.AccentBrush, BorderThickness = new Thickness(1),
        };
        canvas.Children.Add(_scroll);
        canvas.Children.Add(_outline);
        canvas.Children.Add(_selection.TextPane);
        canvas.Children.Add(_selection.Toolbar);
        canvas.SizeChanged += (_, _) => ArrangeOverlay();
        canvas.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource == canvas) { e.Handled = true; Close(); }
        };
        _scroll.PreviewMouseWheel += (_, e) =>
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
            e.Handled = true;
            ZoomTo(_zoom * ZoomMath.WheelFactor(e.Delta, 1.25), e.GetPosition(_selection.View));
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.IsRepeat && e.Key == Key.Escape || _selection.HandleKey(e.KeyboardDevice.Modifiers, e.Key, e.IsRepeat))
                e.Handled = true;
        };
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Win32.SetWindowTextW(handle, Title);
            Fluent.ExcludeFromCapture(handle);
            Win32.SetWindowPos(handle, Win32.HWND_TOPMOST, _monitor.X, _monitor.Y, _monitor.W, _monitor.H,
                Win32.SWP_NOACTIVATE);
        };
    }

    void ArrangeOverlay()
    {
        var screen = ((Canvas)Content).RenderSize;
        if (screen.Width < 16 || screen.Height < 64) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var target = new Rect((_region.X - _monitor.X) / dpi.DpiScaleX, (_region.Y - _monitor.Y) / dpi.DpiScaleY,
            _region.W / dpi.DpiScaleX, _region.H / dpi.DpiScaleY);
        var toolbar = _selection.Toolbar;
        toolbar.MaxWidth = screen.Width - 12;
        toolbar.Measure(new Size(screen.Width - 12, double.PositiveInfinity));
        var size = toolbar.DesiredSize;
        bool text = _selection.TextPane.Visibility == Visibility.Visible;
        var layout = OcrOverlayLayout.Arrange(screen, target, size, text, _zoom);
        if (layout.Image.IsEmpty) return;
        var fit = _zoom == 1 ? layout.Image : OcrOverlayLayout.Arrange(screen, target, size, text).Image;
        _selection.View.SetDisplaySize(new Size(fit.Width * _zoom, fit.Height * _zoom));
        Place(_scroll, layout.Image);
        Place(_outline, Rect.Inflate(layout.Image, 1, 1));
        if (text) Place(_selection.TextPane, layout.TextPane);
        Canvas.SetLeft(toolbar, layout.Toolbar.Left);
        Canvas.SetTop(toolbar, layout.Toolbar.Top);
        _minus.IsEnabled = _zoom > 1;
        _plus.IsEnabled = _zoom < ZoomMath.MaxZoom;
        _zoomLabel.Content = _zoom == 1 ? Loc.T(K.Editor.FitView) : $"{_zoom * 100:0}%";

        static void Place(FrameworkElement element, Rect rect)
        {
            Canvas.SetLeft(element, rect.Left); Canvas.SetTop(element, rect.Top);
            element.Width = rect.Width; element.Height = rect.Height;
        }
    }

    void ZoomTo(double value, Point? pointer = null)
    {
        double next = ZoomMath.ClampZoom(value);
        if (_zoom == next) return;
        double ratio = next / _zoom;
        var anchor = pointer ?? new Point(_scroll.HorizontalOffset + _scroll.ViewportWidth / 2,
            _scroll.VerticalOffset + _scroll.ViewportHeight / 2);
        var location = _selection.View.TranslatePoint(anchor, (Canvas)Content);
        _zoom = next;
        ArrangeOverlay();
        _scroll.ScrollToHorizontalOffset(anchor.X * ratio - (location.X - Canvas.GetLeft(_scroll)));
        _scroll.ScrollToVerticalOffset(anchor.Y * ratio - (location.Y - Canvas.GetTop(_scroll)));
    }
}
