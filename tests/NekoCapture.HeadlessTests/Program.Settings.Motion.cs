using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Native;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestSettingsPageMotion()
    {
        var settings = SettingsService.Shared ?? new SettingsService();
        foreach (string language in new[] { Loc.PrefZh, Loc.PrefEn })
        {
            Loc.Apply(language);
            var window = new SettingsWindow(settings, animateEntrance: false);
            using var source = new HwndSource(new HwndSourceParameters("Settings motion test", 700, 530)
            {
                WindowStyle = unchecked((int)0x80000000),
                ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
            });
            try
            {
                window.Build("overview");
                var root = (FrameworkElement)window.Content;
                window.Content = null;
                source.RootVisual = root;
                Arrange();
                var label = VisualChildren(root).OfType<TextBlock>().Single(text =>
                    AutomationProperties.GetHeadingLevel(text) == AutomationHeadingLevel.Level1);
                var titleLayer = (Grid)label.Parent;
                var titleDrawing = VisualChildren(titleLayer).OfType<DrawingVisual>().Single();
                var headingHost = (Border)((FrameworkElement)((FrameworkElement)titleLayer.Parent).Parent).Parent;
                var scroller = VisualChildren(root).OfType<ScrollViewer>()
                    .Single(viewer => AutomationProperties.GetAutomationId(viewer) == "SettingsContent");
                double BodyTop() => scroller.TranslatePoint(new Point(), root).Y;

                var overview = Body("overview");
                Click(Nav("about"));
                Require(overview.RenderTransform.Value.IsIdentity, "Leaving a page must keep its body in place.");
                AwaitFrame(() => label.Text == Loc.T(K.About.Title) && label.Opacity == 0);
                Arrange();
                var body = Body("about");
                var product = (FrameworkElement)body.Children[0];
                var description = VisualChildren(product).OfType<TextBlock>()
                    .Single(text => text.Text == Loc.T(K.About.Description));
                Require(product.HasAnimatedProperties && !description.HasAnimatedProperties && ReferenceEquals(description.Parent, product),
                    "The product name, subtitle and version must enter as a single layout unit.");
                var layers = GlyphLayers();
                Require(layers.Length >= 2, "The title should expose distinct fading glyphs.");
                var glyphs = layers.Skip(layers.Length - Loc.T(K.About.Title).Length).ToArray();
                AwaitFrame(() => glyphs[0].Opacity > 0.1 && glyphs[0].Opacity > glyphs[^1].Opacity + 0.05);
                Require(layers.All(glyph => glyph.Transform?.Value.IsIdentity != false) && product.RenderTransform.Value.IsIdentity,
                    "The title and content must fade in place.");
                CaptureSettingsMotionFrame(root, scroller, language);
                AwaitFrame(() => label.Opacity == 1 && !headingHost.HasAnimatedProperties);
                Arrange();
                double startHeight = headingHost.ActualHeight;
                double startBody = BodyTop();
                var tabIndicator = VisualChildren(root).OfType<SelectionHighlight>().Single();
                AwaitFrame(() => !tabIndicator.Bounds.IsEmpty);
                var initialTab = tabIndicator.Bounds;

                Click(Tab(K.SettingsNavigation.Project));
                Require(tabIndicator.IsMoving && tabIndicator.Bounds == initialTab,
                    $"Moving between settings tabs must start at {initialTab}, got {tabIndicator.Bounds}, moving={tabIndicator.IsMoving}.");
                AwaitFrame(() => label.Text == Loc.T(K.SettingsNavigation.Project) && headingHost.HasAnimatedProperties);
                Arrange();
                double animatedBody = BodyTop();
                AwaitFrame(() => !headingHost.HasAnimatedProperties);
                Arrange();
                Require(headingHost.ActualHeight > startHeight + 4 && BodyTop() > startBody + 4 && animatedBody < BodyTop(),
                    "A revealed settings subtitle must move the page viewport through intermediate positions.");

                Click(Tab(K.About.Title));
                AwaitFrame(() => label.Text == Loc.T(K.About.Title) && label.Opacity == 0);
                Click(Tab(K.SettingsNavigation.Project));
                AwaitFrame(() => label.Text == Loc.T(K.SettingsNavigation.Project) && label.Opacity == 0);
                AwaitFrame(() => label.Opacity == 1 && !headingHost.HasAnimatedProperties);
                AwaitFrame(() => !tabIndicator.IsMoving);
                Rect projectTab = tabIndicator.Bounds;
                Require(!projectTab.IsEmpty && projectTab != initialTab,
                    "An interrupted tab transition must settle at the selected page.");

                Click(Nav("overview"));
                Require(Body("project").RenderTransform.Value.IsIdentity, "Returning upward must keep the body in place.");
                AwaitFrame(() => label.Text == Loc.T(K.SettingsNavigation.Overview) && label.Opacity == 0);
                Require(GlyphLayers().All(glyph => glyph.Transform?.Value.IsIdentity != false),
                    "Returning upward must keep the title in place.");
                AwaitFrame(() => label.Opacity == 1 && !headingHost.HasAnimatedProperties);

                Click(Nav("capture"));
                AwaitFrame(() => label.Text == Loc.T(K.SettingsNavigation.Selection) && label.Opacity == 1);
                var selection = Body("selection");
                Click(Nav("about"));
                Click(Nav("overview"));
                Require(selection.RenderTransform.Value.IsIdentity, "Changing the pending target must keep the current page in place.");
                AwaitFrame(() => label.Text == Loc.T(K.SettingsNavigation.Overview) && label.Opacity == 1);
                Require(new WindowInteropHelper(window).Handle == IntPtr.Zero && !window.IsVisible
                    && !Win32.IsWindowVisible(source.Handle), "Settings motion checks must stay off the desktop.");

                Button Nav(string id) => VisualChildren(root).OfType<Button>().Single(button => Equals(button.Tag, id));

                Button Tab(Str name) => VisualChildren(root).OfType<Button>().Single(button =>
                    Equals(button.Tag, "settings-tab") && AutomationProperties.GetName(button) == Loc.T(name));

                StackPanel Body(string id) => VisualChildren(root).OfType<StackPanel>().Single(panel => Equals(panel.Tag, id));

                DrawingGroup[] GlyphLayers() => titleDrawing.Drawing.Children.OfType<DrawingGroup>().ToArray();

                void Arrange()
                {
                    var size = new Size(700, 530);
                    root.Measure(size);
                    root.Arrange(new Rect(size));
                    root.UpdateLayout();
                }
            }
            finally
            {
                source.RootVisual = null;
                window.Close();
            }
        }
    }

    static void TestChainDragLayout()
    {
        foreach (int width in new[] { 190, 470 })
        {
            string[] cards = ["Select a region", "Take a screenshot", "Show the notification"];
            var editor = new SettingsWindow.ChainEditor(() => cards, _ => [], _ => { }, nodeLabel: name => name);
            var host = new AdornerDecorator { Child = editor.Root, UseLayoutRounding = true };
            using var source = new HwndSource(new HwndSourceParameters("Action drag layout test", width, 260)
            {
                WindowStyle = unchecked((int)0x80000000),
                ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
            });
            try
            {
                source.RootVisual = host;
                Arrange();
                var row = (WrapPanel)editor.Root.Children[0];
                var chip = (Border)row.Children[1];
                var neighbor = (Border)row.Children[2];
                var dpi = VisualTreeHelper.GetDpi(chip);
                var size = chip.RenderSize;
                var at = chip.TranslatePoint(new Point(), host);
                var nextAt = neighbor.TranslatePoint(new Point(), host);

                Require(editor.BeginDrag(chip), "The measured card must lift into the adorner layer.");
                Arrange();
                var highlight = (Border)row.Children[1];
                Require(SizeInPixels(chip.RenderSize) == SizeInPixels(size) && SizeInPixels(highlight.RenderSize) == SizeInPixels(size)
                    && chip.RenderTransform.Value.IsIdentity,
                    $"Expected {size} at {width} DIP, got card {chip.RenderSize} with {chip.RenderTransform.Value} and highlight {highlight.RenderSize}.");
                Require(highlight.Margin == chip.Margin && highlight.CornerRadius == chip.CornerRadius
                    && PointInPixels(highlight.TranslatePoint(new Point(), host)) == PointInPixels(at)
                    && PointInPixels(neighbor.TranslatePoint(new Point(), host)) == PointInPixels(nextAt),
                    "The drag highlight must replace the exact layout footprint, including in wrapped rows.");
                Require(!Win32.IsWindowVisible(source.Handle), "The drag layout check must stay off the desktop.");

                Size SizeInPixels(Size value) => new(Math.Round(value.Width * dpi.DpiScaleX), Math.Round(value.Height * dpi.DpiScaleY));
                Point PointInPixels(Point value) => new(Math.Round(value.X * dpi.DpiScaleX), Math.Round(value.Y * dpi.DpiScaleY));
            }
            finally { source.RootVisual = null; }

            void Arrange()
            {
                var size = new Size(width, 260);
                host.Measure(size);
                host.Arrange(new Rect(size));
                host.UpdateLayout();
            }
        }
    }

    static void TestEditorWorkspaceMotion()
    {
        var settings = SettingsService.Shared ?? new SettingsService();
        var region = new RectI(0, 0, 320, 180);
        var sequence = new CapturedSequence
        {
            Frames = new[] { Frame(region.W, region.H, 0) },
            Region = region,
            MonitorBounds = region,
        };
        var window = new EditorWindow(settings, sequence);
        try
        {
            var root = (FrameworkElement)window.Content;
            using var source = new HwndSource(new HwndSourceParameters("Editor motion test", (int)window.Width, (int)window.Height)
            {
                WindowStyle = unchecked((int)0x80000000),
                ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
            });
            window.Content = null;
            source.RootVisual = root;
            var export = VisualChildren(root).OfType<ProgressBar>().Single();
            DependencyObject? exportPanel = export.Parent;
            while (exportPanel is FrameworkElement { Parent: { } parent } && exportPanel is not Border)
                exportPanel = parent;
            var panel = (Border)exportPanel!;
            var image = VisualChildren(root).OfType<Image>().Single(view => view.Source is BitmapSource bitmap
                && bitmap.PixelWidth == region.W && bitmap.PixelHeight == region.H);
            var canvas = (FrameworkElement)image.Parent;
            var available = new Size(window.Width, window.Height);
            var normalBounds = LayoutCanvas();
            Require(normalBounds.Width > 0 && normalBounds.Height > 0 && panel.Visibility == Visibility.Collapsed,
                "The export panel must start collapsed over a measured canvas.");
            window.SetWorkspaceBusy(true);
            Require(LayoutCanvas() == normalBounds && panel.Visibility == Visibility.Visible
                && export.IsIndeterminate, "Starting an export must keep the editor canvas sized and positioned.");
            window.SetWorkspaceBusy(false);
            Require(LayoutCanvas() == normalBounds && panel.Visibility == Visibility.Collapsed && !export.IsIndeterminate,
                "Finishing an export must keep the editor canvas sized and positioned.");

            var toolIndicator = VisualChildren(root).OfType<SelectionHighlight>().Single();
            var rail = (Grid)toolIndicator.Parent;
            var toolButtons = VisualChildren(rail).OfType<Button>().ToArray();
            AwaitFrame(() => toolIndicator.IsLoaded && !toolIndicator.Bounds.IsEmpty);
            Rect browse = toolIndicator.Bounds;
            toolButtons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(toolIndicator.IsMoving && toolIndicator.Bounds == browse,
                $"An editor tool must start at {browse}, got {toolIndicator.Bounds}, moving={toolIndicator.IsMoving}.");
            AwaitFrame(() => toolIndicator.IsMoving && toolIndicator.Bounds.Y > browse.Y + 1
                && toolIndicator.Bounds.Height > browse.Height + 1);
            Rect during = toolIndicator.Bounds;
            toolButtons[^1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(toolIndicator.IsMoving && toolIndicator.Bounds == during,
                "Changing tools mid-transition must continue from the current drawn bounds.");
            AwaitFrame(() => !toolIndicator.IsMoving);
            Require(toolIndicator.Bounds.Y > browse.Y && toolIndicator.Bounds.Height == browse.Height,
                "The tool indicator must return to the target button's resting size.");
            Require(new WindowInteropHelper(window).Handle == IntPtr.Zero && !window.IsVisible && !Win32.IsWindowVisible(source.Handle),
                "The editor layout check must stay off the desktop.");
            source.RootVisual = null;

            Rect LayoutCanvas()
            {
                root.Measure(available);
                root.Arrange(new Rect(available));
                root.UpdateLayout();
                return new Rect(canvas.TranslatePoint(new Point(), root), canvas.RenderSize);
            }
        }
        finally { window.Close(); }
    }

    private static void CaptureSettingsMotionFrame(FrameworkElement root, ScrollViewer scroller, string language)
    {
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        int x = Math.Max(0, (int)scroller.TranslatePoint(new Point(), root).X);
        var header = new CroppedBitmap(bitmap, new Int32Rect(x, 42, bitmap.PixelWidth - x, 245));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(header));
        using var stream = System.IO.File.Create(System.IO.Path.Combine(_output, $"settings-title-fade-{language}.png"));
        encoder.Save(stream);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void AwaitFrame(Func<bool> predicate)
    {
        if (predicate()) return;
        bool reached = false;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(4) };
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        timer.Tick += (_, _) =>
        {
            reached = predicate();
            if (reached || timeout.Elapsed > TimeSpan.FromSeconds(3)) frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Require(reached, "The offscreen animation did not reach the expected frame.");
    }
}
