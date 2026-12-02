using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
                var rolling = VisualChildren(titleLayer).OfType<DrawingVisual>().Single();
                var headingHost = (Border)((FrameworkElement)((FrameworkElement)titleLayer.Parent).Parent).Parent;
                var scroller = VisualChildren(root).OfType<ScrollViewer>()
                    .Single(viewer => AutomationProperties.GetAutomationId(viewer) == "SettingsContent");
                double BodyTop() => scroller.TranslatePoint(new Point(), root).Y;

                var overview = Body("overview");
                Click(Nav("about"));
                Require(ExitTarget(overview) < 0, "Moving to a lower sidebar item must take the current page upwards.");
                AwaitFrame(() => label.Text == Loc.T(K.About.Title) && label.Opacity == 0);
                Arrange();
                var body = Body("about");
                var product = (FrameworkElement)body.Children[0];
                var description = VisualChildren(product).OfType<TextBlock>()
                    .Single(text => text.Text == Loc.T(K.About.Description));
                Require(product.HasAnimatedProperties && !description.HasAnimatedProperties && ReferenceEquals(description.Parent, product),
                    "The product name, subtitle and version must enter as a single layout unit.");
                var layers = GlyphLayers();
                Require(layers.Length >= 2, "The title should expose distinct rolling glyphs.");
                var glyphs = layers.Skip(layers.Length - Loc.T(K.About.Title).Length).ToArray();
                AwaitFrame(() => GlyphY(layers[0]) < -0.1 && GlyphY(glyphs[0]) > 0.1 && glyphs[0].Opacity > 0.1
                    && GlyphY(glyphs[0]) + 0.1 < GlyphY(glyphs[^1]));
                Require(product.RenderTransform is TranslateTransform { Y: > 0 },
                    "Moving to a lower sidebar item must bring the new content in from below.");
                CaptureSettingsMotionFrame(root, scroller, language);
                AwaitFrame(() => label.Opacity == 1 && !headingHost.HasAnimatedProperties);
                Arrange();
                double startHeight = headingHost.ActualHeight;
                double startBody = BodyTop();

                Click(Tab(K.SettingsNavigation.Project));
                AwaitFrame(() => label.Text == Loc.T(K.SettingsNavigation.Project) && headingHost.HasAnimatedProperties);
                Arrange();
                double animatedBody = BodyTop();
                AwaitFrame(() => !headingHost.HasAnimatedProperties);
                Arrange();
                Require(headingHost.ActualHeight > startHeight + 4 && BodyTop() > startBody + 4 && animatedBody < BodyTop(),
                    "A revealed settings subtitle must move the page viewport through intermediate positions.");

                Click(Tab(K.About.Title));
                AwaitFrame(() => label.Text == Loc.T(K.About.Title) && label.Opacity == 0);
                var reversing = GlyphLayers();
                AwaitFrame(() => GlyphY(reversing[0]) > 0.1 && GlyphY(reversing[^1]) < -0.1);
                Click(Tab(K.SettingsNavigation.Project));
                AwaitFrame(() => label.Text == Loc.T(K.SettingsNavigation.Project) && label.Opacity == 0);
                var continued = GlyphLayers();
                AwaitFrame(() => GlyphY(continued[^1]) > 0.1);
                AwaitFrame(() => label.Opacity == 1 && !headingHost.HasAnimatedProperties);

                Click(Nav("overview"));
                Require(ExitTarget(Body("project")) > 0, "Moving to a higher sidebar item must take the current page downwards.");
                AwaitFrame(() => label.Text == Loc.T(K.SettingsNavigation.Overview) && label.Opacity == 0);
                var back = GlyphLayers();
                AwaitFrame(() => GlyphY(back[0]) > 0.1 && GlyphY(back[^1]) < -0.1);
                AwaitFrame(() => label.Opacity == 1 && !headingHost.HasAnimatedProperties);

                Click(Nav("capture"));
                AwaitFrame(() => label.Text == Loc.T(K.SettingsNavigation.Selection) && label.Opacity == 1);
                var selection = Body("selection");
                Click(Nav("about"));
                Require(ExitTarget(selection) < 0, "The first request should slide the current page upwards.");
                Click(Nav("overview"));
                Require(ExitTarget(selection) > 0, "A queued reversal must retarget the visible page downwards.");
                AwaitFrame(() => label.Text == Loc.T(K.SettingsNavigation.Overview) && label.Opacity == 1);
                Require(new WindowInteropHelper(window).Handle == IntPtr.Zero && !window.IsVisible
                    && !Win32.IsWindowVisible(source.Handle), "Settings motion checks must stay off the desktop.");

                Button Nav(string id) => VisualChildren(root).OfType<Button>().Single(button => Equals(button.Tag, id));

                Button Tab(Str name) => VisualChildren(root).OfType<Button>().Single(button =>
                    Equals(button.Tag, "settings-tab") && AutomationProperties.GetName(button) == Loc.T(name));

                StackPanel Body(string id) => VisualChildren(root).OfType<StackPanel>().Single(panel => Equals(panel.Tag, id));

                DrawingGroup[] GlyphLayers() => rolling.Drawing.Children.OfType<DrawingGroup>().ToArray();

                static double GlyphY(DrawingGroup glyph) => ((TranslateTransform)glyph.Transform).Y;

                static double ExitTarget(StackPanel body) => body.RenderTransform is TranslateTransform shift
                    ? (double)shift.GetAnimationBaseValue(TranslateTransform.YProperty) : 0;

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
            Require(new WindowInteropHelper(window).Handle == IntPtr.Zero && !window.IsVisible,
                "The editor layout check must stay off the desktop.");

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
        using var stream = System.IO.File.Create(System.IO.Path.Combine(_output, $"settings-title-roll-{language}.png"));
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
