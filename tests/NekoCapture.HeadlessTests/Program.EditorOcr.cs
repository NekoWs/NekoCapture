using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

/// <summary>在未创建窗口句柄的编辑器里验证选字、裁剪与工具切换。</summary>
static partial class Program
{
    static void TestEditorOcr()
    {
        var context = SynchronizationContext.Current;
        var language = Loc.IsEnglish ? Loc.PrefEn : Loc.PrefZh;
        var theme = Theme.ModeName;
        var settings = SettingsService.Shared ?? new SettingsService();
        bool original = settings.Current.OcrShowResult;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            settings.Current.OcrShowResult = true;
            var sample = OcrFixture();
            CheckEditorOcr(settings, sample, false);
            CheckEditorOcr(settings, sample, true);
        }
        finally
        {
            settings.Current.OcrShowResult = original;
            Theme.Apply(theme, "");
            Loc.Apply(language);
            SynchronizationContext.SetSynchronizationContext(context);
        }
    }

    static CapturedFrame OcrFixture()
    {
        var content = new StackPanel { Background = Brushes.White };
        string[] rows = ["NekoCapture", "Design review", "Friday, 10:30 AM", "Meeting room 204"];
        for (int i = 0; i < rows.Length; ++i)
            content.Children.Add(new TextBlock
            {
                Text = rows[i], Margin = new Thickness(46, i == 0 ? 34 : 16, 0, 0),
                FontFamily = new FontFamily("Segoe UI"), FontSize = i == 0 ? 38 : 28,
                FontWeight = i == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = i == 0 ? Brushes.RoyalBlue : Brushes.Black,
            });
        return BgraImage.FromSource(RenderIcons(content, 580, 290))!;
    }

    static void CheckEditorOcr(SettingsService settings, CapturedFrame sample, bool video)
    {
        Loc.Apply(video ? Loc.PrefEn : Loc.PrefZh);
        Theme.Apply(video ? "light" : "dark", "");
        var region = new RectI(0, 0, sample.W, sample.H);
        var sequence = new CapturedSequence
        {
            Frames = video ? [sample, Frame(sample.W, sample.H, 40)] : [sample],
            Region = region, MonitorBounds = region, Fps = 25,
        };
        var editor = new EditorWindow(settings, sequence);
        try
        {
            var root = (Grid)editor.Content;
            root.Background = Theme.WindowBgSolidBrush;
            int width = video ? 720 : 900, height = 660;
            void Layout()
            {
                root.Measure(new Size(width, height));
                root.Arrange(new Rect(0, 0, width, height));
                root.UpdateLayout();
            }
            void Escape() => editor.FeedKeyForTest(ModifierKeys.None, Key.Escape);
            IEnumerable<T> Find<T>() => VisualChildren(root).OfType<T>();
            void Centered(FrameworkElement control)
            {
                var x = control.TranslatePoint(new Point(control.ActualWidth / 2, 0), root).X;
                Require(Math.Abs(width / 2.0 - x) < 2, $"Expected the OCR action at {width / 2}, got {x}.");
            }
            Layout();
            var entry = Find<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "editor-ocr");
            Centered(entry);
            var actions = ((Grid)entry.Parent).Children.OfType<StackPanel>().Last();
            double right = entry.TranslatePoint(new Point(entry.ActualWidth, 0), root).X;
            double left = actions.TranslatePoint(new Point(), root).X;
            Require(right < left, $"The centered button ends at {right}, output buttons start at {left}.");

            Find<Button>().Single(button => button.Content is SvgIcon { Icon: "pan" })
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Find<Button>().Single(button => button.Content is SvgIcon { Icon: "crop" })
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            var b = editor.CropBounds;
            editor.ApplyCropDrag(new Point(b.Left + 12, b.Top + 12), new Point(b.Right - 12, b.Bottom - 12));
            Layout();
            var pending = new TaskCompletionSource<OcrOutcome>();
            bool started = false;
            CancellationToken firstToken = default;
            var first = editor.RecognizeFrameAsync((_, token) => { firstToken = token; started = true; return pending.Task; });
            AwaitFrame(() => started || first.IsCompleted);
            Require(started && !actions.Children[0].IsEnabled, "OCR must suspend incompatible editing actions.");
            Layout();
            var waiting = Find<Viewbox>().Single(v => AutomationProperties.GetAutomationId(v) == "ocr-toolbar");
            Require(Find<OcrImageView>().Single().SelectedLength == 0
                && VisualChildren(waiting).OfType<ProgressBar>().Single().IsIndeterminate
                && !Find<Button>().Single(b => Equals(b.Content, Loc.T(K.Capture.CopyAll))).IsEnabled,
                "Show the image and busy toolbar before the first recognition can finish.");
            if (!video) BgraImage.SavePng(BgraImage.FromSource(RenderIcons(root, width, height))!,
                Path.Combine(_output, "ocr-editor-pending.png"));
            Escape();
            Require(firstToken.IsCancellationRequested, "Escape must cancel the pending recognition.");
            Require(actions.Children[0].IsEnabled, "Cancel must restore the previous actions immediately.");

            CapturedFrame? baked = null;
            var result = new OcrOutcome(OcrStatus.Success, "NekoCapture")
            {
                Lines = [new("NekoCapture", [new("NekoCapture", new Rect(34, 33, 226, 36), 0)], 0, default)],
            };
            var task = editor.RecognizeFrameAsync(async (frame, _) =>
            {
                baked = frame;
                if (!video)
                {
                    var system = await OcrService.RecognizeAsync(frame, false, OcrService.SystemEngine);
                    if (system.Status != OcrStatus.NoEngine) result = system;
                    Console.WriteLine($"System OCR on synthetic image: {system.Status}, {system.Lines.Count} lines.");
                }
                return result;
            });
            AwaitFrame(() => task.IsCompleted, timeoutMs: 20000);
            task.GetAwaiter().GetResult();
            Require(baked != null && Math.Abs(baked.W - (sample.W - 24)) <= 1 && Math.Abs(baked.H - (sample.H - 24)) <= 1,
                $"OCR must use the visible crop. Got {baked?.W} x {baked?.H}.");
            if (!video) CheckScreenOcr(result with { Image = BgraImage.ToSource(baked!) });
            pending.SetResult(new OcrOutcome(OcrStatus.Empty, ""));
            AwaitFrame(() => first.IsCompleted);
            Layout();
            var view = Find<OcrImageView>().Single();
            var toolbar = Find<Viewbox>().Single(v => AutomationProperties.GetAutomationId(v) == "ocr-toolbar");
            Centered(toolbar);
            void Aligned()
            {
                var offset = view.TranslatePoint(new Point(), (Grid)view.Parent);
                var crop = editor.CropBounds;
                Require((offset - crop.TopLeft).Length < 1.5 && Math.Abs(view.ActualWidth - crop.Width) < 1
                    && Math.Abs(view.ActualHeight - crop.Height) < 1, "OCR and the visible crop must stay aligned.");
            }
            Aligned();
            editor.FeedKeyForTest(ModifierKeys.Control, Key.A);
            Require(view.SelectedText == result.Text, "A late result must not interrupt the active OCR preview.");
            string path = Path.Combine(_output, video ? "ocr-editor-en.png" : "ocr-editor-zh.png");
            BgraImage.SavePng(BgraImage.FromSource(RenderIcons(root, width, height))!, path);
            var toggle = Find<Button>().Single(button => Equals(button.Content, Loc.T(K.OcrResult.ToggleText)));
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Aligned();
            var text = Find<TextBox>().Single(box => box.Text == result.Text);
            Require(text.SelectedText == result.Text, "Expanding text must preserve the current selection.");
            if (!video) BgraImage.SavePng(BgraImage.FromSource(RenderIcons(root, width, height))!,
                Path.Combine(_output, "ocr-editor-text.png"));
            double previous = view.Width;
            view.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 60)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            Layout();
            Require(view.Width > previous, "Zoom must resize the OCR layer.");
            Aligned();
            Escape();
            Require(view.SelectedLength == 0 && text.SelectedText.Length == 0, "Escape should clear the shared selection.");
            Escape();
            Escape();
            Layout();
            Require(!Find<OcrImageView>().Any() && actions.Children[0].IsEnabled &&
                new WindowInteropHelper(editor).Handle == IntPtr.Zero, "Closing the overlay must restore the hidden editor.");
            width = 1024;
            Layout();
            Centered(entry);
            Require(((StackPanel)entry.Content).Children.OfType<TextBlock>().Single().Visibility == Visibility.Visible,
                "The full OCR label must return when space permits.");
        }
        finally { editor.Close(); }
    }

    static void CheckScreenOcr(OcrOutcome document)
    {
        const int width = 960, height = 540;
        var dpi = VisualTreeHelper.GetDpi(new Border());
        int w = (int)Math.Round(width * dpi.DpiScaleX), h = (int)Math.Round(height * dpi.DpiScaleY);
        var monitor = new MonitorInfo("test", new RectI(-w, 0, w, h), false);
        int iw = document.Image!.PixelWidth, ih = document.Image.PixelHeight;
        var region = new RectI(-(w + iw) / 2, (h - ih) / 2, iw, ih);
        var overlay = new OcrResultWindow(document, region, monitor);
        try
        {
            var surface = (Canvas)overlay.Content;
            var image = RenderIcons(surface, width, height);
            var bar = surface.Children.OfType<Viewbox>().Single();
            var scroller = surface.Children.OfType<ScrollViewer>().Single();
            var view = (OcrImageView)scroller.Content;
            double x = Canvas.GetLeft(scroller), y = Canvas.GetTop(scroller);
            Require(Math.Abs(x + scroller.Width / 2 - width / 2) <= 1 && Math.Abs(y + scroller.Height / 2 - height / 2) <= 1,
                "The overlay must appear at the captured position on a negative-coordinate monitor.");
            Require(Canvas.GetTop(bar) + bar.ActualHeight < y && Math.Abs(Canvas.GetLeft(bar) + bar.ActualWidth / 2 - width / 2) < 2,
                "The actual toolbar must be centered above the screen capture.");
            BgraImage.SavePng(BgraImage.FromSource(image)!, Path.Combine(_output, "ocr-screen.png"));
            var buttons = VisualChildren(bar).OfType<Button>().ToArray();
            var zoom = buttons.Single(button => button.Content is SvgIcon { Icon: "plus" });
            var fit = buttons.Single(button => Equals(button.Content, Loc.T(K.Editor.FitView)));
            double initial = view.Width;
            view.SelectAll();
            Click(zoom);
            surface.UpdateLayout();
            Require(view.Width > initial && view.SelectedText == document.Text, "A zoom must preserve selected text.");
            Click(fit);
            Click(buttons.Single(button => Equals(button.Content, Loc.T(K.OcrResult.ToggleText))));
            RenderIcons(surface, width, height);
            var pane = surface.Children.OfType<Border>().Single(b => b.Child is DockPanel);
            Require(pane.Visibility == Visibility.Visible && Canvas.GetLeft(pane) > Canvas.GetLeft(scroller) + scroller.Width
                && Canvas.GetLeft(pane) + pane.ActualWidth <= width && new WindowInteropHelper(overlay).Handle == IntPtr.Zero,
                "Opening full text must keep both panes on the simulated screen and never show a native window.");
        }
        finally { overlay.Close(); }
    }
}
