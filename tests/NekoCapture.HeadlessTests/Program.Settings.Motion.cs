using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
        var entry = Fluent.Motion.ElegantEase();
        var exit = Fluent.Motion.ElegantEase(EasingMode.EaseIn);
        var spline = Fluent.Motion.ElegantSpline();
        for (int i = 0; i <= 10; i++)
        {
            double time = i / 10.0;
            Require(Math.Abs(entry.Ease(time) - spline.GetSplineProgress(time)) < 0.001
                && Math.Abs(entry.Ease(time) + exit.Ease(1 - time) - 1) < 0.001,
                "Programmatic easing, key frames and exit easing must follow the same curve.");
        }
        var settings = SettingsService.Shared ?? new SettingsService();
        foreach (string language in new[] { Loc.PrefZh, Loc.PrefEn })
        {
            Loc.Apply(language);
            var window = new SettingsWindow(settings);
            using var source = new HwndSource(new HwndSourceParameters("Settings motion test", 700, 530)
            {
                WindowStyle = unchecked((int)0x80000000),
                ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
            });
            var clocks = new List<AnimationClock>();
            int sampleMs = 0;
            Fluent.MotionClockStarted += clocks.Add;
            try
            {
                window.Build("overview");
                var root = (FrameworkElement)window.Content;
                window.Content = null;
                var label = VisualChildren(root).OfType<TextBlock>().Single(text =>
                    AutomationProperties.GetHeadingLevel(text) == AutomationHeadingLevel.Level1);
                var scroller = VisualChildren(root).OfType<ScrollViewer>()
                    .Single(viewer => AutomationProperties.GetAutomationId(viewer) == "SettingsContent");
                var host = (Grid)scroller.Content;
                var overview = host.Children.OfType<StackPanel>().Single(panel => Equals(panel.Tag, "overview"));
                var quickLinks = overview.Children.OfType<UniformGrid>().Single().Children.OfType<Button>().ToArray();
                // 在页面启动入场的同一轮 Loaded 中记录首帧，后台计时器可能晚于第一次渲染。
                bool? entrance = null;
                host.Loaded += ObserveEntrance;
                void ObserveEntrance(object sender, RoutedEventArgs args)
                {
                    host.Loaded -= ObserveEntrance;
                    entrance = label.Text == Loc.T(K.SettingsNavigation.Overview) && label.Opacity == 0
                        && quickLinks.Length > 0 && quickLinks.All(link => link.Opacity == 0);
                }
                source.RootVisual = root;
                Arrange();
                AwaitFrame(() => root.IsLoaded && entrance.HasValue);
                var titleLayer = (Grid)label.Parent;
                var titleDrawing = VisualChildren(titleLayer).OfType<DrawingVisual>().Single();
                var heading = (Grid)titleLayer.Parent;
                double BodyTop() => scroller.TranslatePoint(new Point(), root).Y;

                Require(entrance == true,
                    "The starting page must begin its title and links at their entrance frames before the window fades in.");
                Sample(() => quickLinks[0].Opacity > 0.15 && quickLinks[2].Opacity < 0.02);
                AwaitFrame(() => label.Opacity == 1 && quickLinks.All(link => link.Opacity == 1));
                WaitForQuietWindow();
                Click(Nav("about"));
                Require(overview.Visibility == Visibility.Collapsed && label.Text == Loc.T(K.About.Title),
                    "The destination must replace the previous page without waiting for an exit animation.");
                var body = Body("about");
                var modules = body.Children.OfType<FrameworkElement>().ToArray();
                Require(body.Visibility == Visibility.Visible && body.IsHitTestVisible && body.RenderTransform.Value.OffsetY > 0
                    && modules.All(module => module.Opacity < 0.05),
                    "The new body must start its lift immediately, with each module still at its transparent starting frame.");
                var titles = TitleFrames();
                Require(label.Opacity == 0 && titles.Length == 2, "Both titles must share the viewport during the transition.");
                var incoming = GlyphFrames(titles[1]);
                var outgoing = GlyphFrames(titles[0]);
                Require(incoming.Length >= 2 && outgoing.All(glyph => glyph.Opacity > 0.99 && glyph.Transform.Value.OffsetY == 0)
                    && incoming.All(glyph => glyph.Opacity == 0 && glyph.Transform.Value.OffsetY > 0),
                    "The outgoing title must start from its displayed pose and the incoming title must start below it.");
                double rollHeight = incoming[0].Transform.Value.OffsetY;
                Arrange();
                Sample(() => GlyphPose(titles[0], outgoing[0]).Y < 0 && incoming[0].Opacity > 0.10
                    && incoming[0].Transform.Value.OffsetY < rollHeight - 1
                    && incoming[^1].Transform.Value.OffsetY == rollHeight && incoming[^1].Opacity == 0);
                Sample(() => incoming[0].Transform.Value.OffsetY < rollHeight * 0.5
                    && incoming[^1].Transform.Value.OffsetY > rollHeight * 0.6);
                CaptureSettingsMotionFrame(root, scroller, language, "settings-title-transition");
                Sample(() => modules[0].Opacity > modules[^1].Opacity + 0.08);
                CaptureSettingsMotionFrame(root, scroller, language, "settings-page-entrance");
                Sample(() => incoming[0].Opacity == 1 && incoming[0].Transform.Value.OffsetY == 0
                    && incoming[^1].Transform.Value.OffsetY > 0 && label.Opacity == 0);
                AwaitFrame(() => label.Opacity == 1 && modules.All(module => module.Opacity == 1) && body.RenderTransform.Value.IsIdentity);
                Arrange();
                double startHeight = heading.ActualHeight;
                double startBody = BodyTop();
                var tabIndicator = VisualChildren(TabRail(K.About.Title)).OfType<SelectionHighlight>().Single();
                AwaitFrame(() => tabIndicator.IsLoaded && !tabIndicator.Bounds.IsEmpty);
                var initialTab = tabIndicator.Bounds;

                WaitForQuietWindow();
                Click(Tab(K.SettingsNavigation.Project));
                Require(tabIndicator.IsMoving && tabIndicator.Bounds == initialTab,
                    $"Moving between settings tabs must start at {initialTab}, got {tabIndicator.Bounds}, moving={tabIndicator.IsMoving}.");
                Require(label.Text == Loc.T(K.SettingsNavigation.Project) && Body("project").Visibility == Visibility.Visible,
                    "The tab label and content must switch together.");
                var settledSwitch = TitleFrames();
                var leadingGlyph = GlyphFrames(settledSwitch[1])[0];
                double lift = leadingGlyph.Transform.Value.OffsetY;
                var nextSections = Body("project").Children.OfType<FrameworkElement>().ToArray();
                Require(lift > 1 && nextSections.All(section => section.Opacity < 0.05),
                    "After an idle interval the new title and content must still start from their entrance poses.");
                Sample(() => leadingGlyph.Opacity > 0.60 && leadingGlyph.Transform.Value.OffsetY > lift * 0.25
                    && leadingGlyph.Transform.Value.OffsetY < lift * 0.65 && label.Opacity == 0
                    && nextSections.Any(section => section.Opacity < 0.95));
                CaptureSettingsMotionFrame(root, scroller, language, "settings-title-after-idle");
                Arrange();
                Require(Math.Abs(heading.ActualHeight - startHeight) < 0.5 && Math.Abs(BodyTop() - startBody) < 0.5
                    && VisualChildren(heading).OfType<TextBlock>().Count(text => text.IsVisible) == 1,
                    $"Pages in the same tab group must share a single title row and viewport position ({language}).");
                AwaitFrame(() => label.Opacity == 1);

                WaitForQuietWindow();
                Click(Tab(K.About.Title));
                Require(label.Text == Loc.T(K.About.Title) && Body("about").Visibility == Visibility.Visible,
                    "Returning to a cached tab must update immediately.");
                var reverseTitles = TitleFrames();
                var previousTitle = reverseTitles[0];
                var previousGlyphs = GlyphFrames(previousTitle);
                var nextGlyphs = GlyphFrames(reverseTitles[1]);
                Sample(() => nextGlyphs[0].Opacity is > 0.15 and < 0.75 && GlyphPose(previousTitle, previousGlyphs[0]).Opacity > 0);
                var previousPoses = previousGlyphs.Select(glyph => GlyphPose(previousTitle, glyph)).ToArray();
                Rect current = tabIndicator.Bounds;
                Click(Tab(K.SettingsNavigation.Project));
                Require(tabIndicator.Bounds == current && label.Text == Loc.T(K.SettingsNavigation.Project)
                    && Body("project").Visibility == Visibility.Visible,
                    "A rapid reversal must keep the selection continuous and show the latest page.");
                Require(TitleFrames().Last() == previousTitle && previousGlyphs.Select((glyph, i) =>
                    SamePose(GlyphPose(previousTitle, glyph), previousPoses[i])).All(continuous => continuous),
                    "Reversing the title must preserve the displayed position and opacity of every glyph.");
                Arrange(760);
                Require(previousGlyphs.Select((glyph, i) => SamePose(GlyphPose(previousTitle, glyph), previousPoses[i]))
                    .All(continuous => continuous), "Resizing during the handover must preserve each glyph's progress.");
                AwaitFrame(() => label.Opacity == 1);
                Arrange();
                AwaitFrame(() => !tabIndicator.IsMoving);
                Rect projectTab = tabIndicator.Bounds;
                Require(!projectTab.IsEmpty && projectTab != initialTab,
                    "An interrupted tab transition must settle at the selected page.");

                Click(Nav("overview"));
                Require(label.Text == Loc.T(K.SettingsNavigation.Overview) && overview.Visibility == Visibility.Visible,
                    "Returning through the sidebar must show the current title and body together.");

                Click(Nav("capture"));
                var selection = Body("selection");
                var firstCard = selection.Children.OfType<Border>().First();
                var cardRows = ((StackPanel)firstCard.Child).Children.OfType<FrameworkElement>().Take(3).ToArray();
                Require(cardRows.Length == 3 && firstCard.Opacity < 0.05 && cardRows.All(row => row.Opacity < 0.05),
                    "A card and its rows must start concealed.");
                Arrange();
                Sample(() => firstCard.Opacity > 0.2 && cardRows[0].Opacity > 0.16 && cardRows[2].Opacity < 0.02);
                CaptureSettingsMotionFrame(root, scroller, language, "settings-card-entrance");
                AwaitFrame(() => label.Opacity == 1 && selection.Children.OfType<FrameworkElement>().All(module => module.Opacity == 1)
                    && cardRows.All(row => row.Opacity == 1));
                Arrange();
                Require(VisualChildren(root).OfType<Button>().Where(button => Equals(button.Tag, "settings-tab"))
                    .All(button => button.TranslatePoint(new Point(button.ActualWidth, 0), root).X <= root.ActualWidth),
                    "Wrapped tabs must stay inside a narrow settings window.");
                CaptureSettingsMotionFrame(root, scroller, language);
                var tabTrack = TabRail(K.SettingsNavigation.Selection);
                double wrappedHeight = tabTrack.ActualHeight;
                Arrange(1000);
                Require(tabTrack.ActualHeight < wrappedHeight,
                    "The tab strip must take up fewer rows when settings gets wider.");
                Arrange();
                Require(Math.Abs(tabTrack.ActualHeight - wrappedHeight) < 0.5,
                    "The tab strip must reserve enough room when settings narrows again.");

                var tabLayers = (Grid)tabTrack.Parent;
                var tabHost = (Border)tabLayers.Parent;
                double captureHeight = tabHost.Height;
                Click(Nav("about"));
                var aboutTrack = TabRail(K.SettingsNavigation.Project);
                Require(tabLayers.Children.Contains(tabTrack) && tabLayers.Children.Contains(aboutTrack)
                    && !tabTrack.IsHitTestVisible && aboutTrack.IsHitTestVisible
                    && tabTrack.Opacity > 0.99 && aboutTrack.Opacity == 0
                    && Math.Abs(tabHost.Height - captureHeight) < 0.5,
                    "A group switch must leave the outgoing rail visible and give control to the incoming rail at zero opacity.");
                Sample(() => tabTrack.Opacity is > 0 and < 1 && aboutTrack.Opacity == 0
                    && tabHost.Height < captureHeight - 0.5);
                double captureOpacity = tabTrack.Opacity;
                double switchingHeight = tabHost.Height;
                Click(Nav("capture"));
                Require(ReferenceEquals(TabRail(K.SettingsNavigation.Selection), tabTrack)
                    && tabLayers.Children.Count == 1 && !tabLayers.Children.Contains(aboutTrack)
                    && Math.Abs(tabTrack.Opacity - captureOpacity) < 0.001
                    && Math.Abs(tabHost.Height - switchingHeight) < 0.5,
                    "Reversing during exit must discard the invisible pending rail and restore the old rail from its current opacity and height.");
                AwaitFrame(() => tabLayers.Children.Count == 1 && tabLayers.Children.Contains(tabTrack)
                    && tabTrack.Opacity == 1 && Math.Abs(tabHost.Height - captureHeight) < 0.5);

                Click(Nav("about"));
                aboutTrack = TabRail(K.SettingsNavigation.Project);
                clocks.Clear();
                AwaitFrame(() =>
                {
                    bool outgoingAttached = tabLayers.Children.Contains(tabTrack);
                    Require(!outgoingAttached || aboutTrack.Opacity == 0,
                        "The incoming rail must stay hidden until the outgoing rail detaches.");
                    return !outgoingAttached;
                });
                Sample(() => aboutTrack.Opacity is > 0 and < 1);
                AwaitFrame(() => aboutTrack.Opacity == 1 && tabHost.Height < captureHeight - 0.5);
                double aboutHeight = tabHost.Height;
                Require(tabLayers.Children.Count == 1 && tabLayers.Children.Contains(aboutTrack),
                    "A completed group handoff must leave only the incoming rail attached.");

                Click(Nav("overview"));
                Require(tabLayers.Children.Contains(aboutTrack) && aboutTrack.IsVisible && !aboutTrack.IsHitTestVisible
                    && aboutTrack.Opacity > 0.99 && Math.Abs(tabHost.Height - aboutHeight) < 0.5,
                    "A page without tabs must leave the outgoing rail visible while the strip closes.");
                Sample(() => aboutTrack.Opacity is > 0 and < 1 && tabHost.Height > 0 && tabHost.Height < aboutHeight - 0.5);
                AwaitFrame(() => tabLayers.Children.Count == 0 && tabHost.Visibility == Visibility.Collapsed);

                Click(Nav("capture"));
                Click(Nav("about"));
                Click(Nav("overview"));
                Require(selection.Visibility == Visibility.Collapsed && Body("project").Visibility == Visibility.Collapsed
                    && overview.Visibility == Visibility.Visible && label.Text == Loc.T(K.SettingsNavigation.Overview),
                    "Rapid sidebar clicks must leave only the latest page visible.");
                Click(Nav("hotkeys"));
                Arrange();
                double titleWidth = titleLayer.ActualWidth;
                Click(Tab(K.Behaviors.Title));
                Arrange();
                Require(heading.Children.OfType<Button>().Single().IsVisible && Math.Abs(titleLayer.ActualWidth - titleWidth) < 0.5
                    && Math.Abs(heading.ActualHeight - startHeight) < 0.5,
                    "Showing the add-behavior action must keep the title's viewport stable.");
                Require(new WindowInteropHelper(window).Handle == IntPtr.Zero && !window.IsVisible
                    && !Win32.IsWindowVisible(source.Handle), "Settings motion checks must stay off the desktop.");

                Button Nav(string id) => VisualChildren(root).OfType<Button>().Single(button => Equals(button.Tag, id));

                void Click(Button button)
                {
                    clocks.Clear();
                    sampleMs = 0;
                    Program.Click(button);
                }

                // 隔离桌面可能跳过短暂的过渡帧。只定位本次切页的时钟，最终状态仍由正常播放完成。
                void Sample(Func<bool> matches, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
                {
                    int duration = Fluent.Motion.PageEntranceDelayMs + Fluent.Motion.TitleRollMs + Fluent.Motion.TitleStaggerMs;
                    for (; sampleMs <= duration; sampleMs += 8)
                    {
                        var time = TimeSpan.FromMilliseconds(sampleMs);
                        foreach (var clock in clocks) clock.Controller!.SeekAlignedToLastTick(time, TimeSeekOrigin.BeginTime);
                        if (matches()) return;
                    }
                    throw new InvalidOperationException($"Missing transition frame at line {line} for {language}.");
                }

                Button Tab(Str name) => VisualChildren(root).OfType<Button>().Single(button =>
                    Equals(button.Tag, "settings-tab") && button.IsHitTestVisible && AutomationProperties.GetName(button) == Loc.T(name));
                Border TabRail(Str name) => (Border)((FrameworkElement)((FrameworkElement)Tab(name).Parent).Parent).Parent;

                StackPanel Body(string id) => VisualChildren(root).OfType<StackPanel>().Single(panel => Equals(panel.Tag, id));

                DrawingGroup[] TitleFrames() => titleDrawing.Drawing.Children.OfType<DrawingGroup>().ToArray();

                static DrawingGroup[] GlyphFrames(DrawingGroup layer) => layer.Children.OfType<DrawingGroup>().ToArray();

                static (double Opacity, double Y) GlyphPose(DrawingGroup layer, DrawingGroup glyph) =>
                    (layer.Opacity * glyph.Opacity, layer.Transform.Value.OffsetY + glyph.Transform.Value.OffsetY);

                static bool SamePose((double Opacity, double Y) first, (double Opacity, double Y) second) =>
                    Math.Abs(first.Opacity - second.Opacity) < 0.001 && Math.Abs(first.Y - second.Y) < 0.001;

                void Arrange(double width = 700)
                {
                    var size = new Size(width, 530);
                    root.Measure(size);
                    root.Arrange(new Rect(size));
                    root.UpdateLayout();
                }
            }
            finally
            {
                Fluent.MotionClockStarted -= clocks.Add;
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
            Rect during = toolIndicator.Bounds;
            toolButtons[^1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(toolIndicator.IsMoving && toolIndicator.Bounds == during,
                "Changing tools mid-transition must continue from the current drawn bounds.");
            AwaitFrame(() => !toolIndicator.IsMoving);
            Require(toolIndicator.Bounds.Y > browse.Y && toolIndicator.Bounds.Height == browse.Height,
                "The tool indicator must move to the target with the same resting size.");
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

    private static void CaptureSettingsMotionFrame(FrameworkElement root, ScrollViewer scroller, string language,
        string name = "settings-tabs")
    {
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        int x = Math.Max(0, (int)scroller.TranslatePoint(new Point(), root).X);
        var header = new CroppedBitmap(bitmap, new Int32Rect(x, 42, bitmap.PixelWidth - x, 245));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(header));
        using var stream = System.IO.File.Create(System.IO.Path.Combine(_output, $"{name}-{language}.png"));
        encoder.Save(stream);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static bool SameSelectionBounds(Rect first, Rect second) => !first.IsEmpty && !second.IsEmpty
        && Math.Abs(first.X - second.X) + Math.Abs(first.Y - second.Y) +
        Math.Abs(first.Width - second.Width) + Math.Abs(first.Height - second.Height) < 0.25;

    private static void AwaitFrame(Func<bool> predicate, int timeoutMs = 3000)
    {
        if (predicate()) return;
        bool reached = false;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(4) };
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        timer.Tick += (_, _) =>
        {
            reached = predicate();
            if (reached || timeout.ElapsedMilliseconds >= timeoutMs) frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Require(reached, $"Timed out after {timeoutMs} ms waiting for the offscreen state.");
    }

    private static void WaitForQuietWindow()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
