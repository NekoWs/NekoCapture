using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;

namespace NekoCapture.HeadlessTests;

/// <summary>检查离屏捕获反馈的动作、尺寸和会话状态。</summary>
static partial class Program
{
    static void TestCaptureFeedback()
    {
        TestToastControlsAndPlacement();
        TestRecordingPanelCommands();
    }

    static void TestPinInteractions()
    {
        var region = new RectI(-500, 80, 260, 160);
        var opaque = Frame(region.W, region.H, 0);
        var pin = new PinWindow(opaque, region, activateOnShow: false);
        try
        {
            pin.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            double width = pin.Width - 2;
            var altGr = ModifierKeys.Control | ModifierKeys.Alt;
            Require(!pin.HandlePinKey(Key.R, altGr, false) && !pin.HandlePinKey(Key.S, altGr, true)
                && !pin.HandlePinKey(Key.C, altGr, true) && !pin.HandlePinKey(Key.O, altGr, true)
                && !pin.HandlePinKey(Key.ImeProcessed, ModifierKeys.None, false)
                && pin.HandlePinKey(Key.R, ModifierKeys.None, true) && pin.Width == width + 2,
                "AltGr and IME input must pass through, and holding R must not repeatedly rotate the pin.");
            double left = pin.Left;
            Require(pin.HandlePinKey(Key.Right, ModifierKeys.None, true) && pin.Left == left + 1
                && pin.HandlePinKey(Key.Left, ModifierKeys.None, true) && pin.Left == left,
                "Repeated unmodified arrow keys must still nudge the pin.");
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(pin);
            Require(Math.Abs(width - region.W / dpi.DpiScaleX) < 0.0001
                && Math.Abs(pin.Height - region.H / dpi.DpiScaleY - 2) < 0.0001,
                "An opaque pin keeps its one-DIP outline.");
            var center = new Point(pin.Left + pin.Width / 2, pin.Top + pin.Height / 2);
            void Scroll(int delta)
            {
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                    { RoutedEvent = UIElement.MouseWheelEvent };
                pin.RaiseEvent(wheel);
                var position = new Point(pin.Left + pin.Width / 2, pin.Top + pin.Height / 2);
                Require(wheel.Handled && (center - position).Length < 0.01, "Pin zoom must stay centered.");
            }
            Scroll(30);
            double partial = (pin.Width - 2) / width;
            Require(partial is > 1 and < PinZoom.Step, "A fine wheel increment must move less than a full notch.");
            Scroll(90);
            Require(Math.Abs((pin.Width - 2) / width - PinZoom.Step) < 0.0001, "Substeps must add up to a whole notch.");
            Scroll(-120);
            Require(Math.Abs(pin.Width - 2 - width) < 0.0001 && new WindowInteropHelper(pin).Handle == IntPtr.Zero,
                "Reverse wheel motion must return to the original size without showing a window.");

            var rounded = Frame(region.W, region.H, 0);
            rounded.Bgra[3] = 0;
            rounded.Bgra[7] = 128;
            pin.UpdateFrame(rounded, Services.BgraImage.ToSource(rounded));
            CheckRoundedPin(pin, region.W, region.H, 0, 0, 1, 0);
            Require((center - new Point(pin.Left + pin.Width / 2, pin.Top + pin.Height / 2)).Length < 0.01,
                "Replacing an opaque frame with a rounded frame must keep the pin centered.");

            var rotate = pin.BuildMenu().Items.OfType<MenuItem>().Single(item => item.InputGestureText == "R");
            rotate.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            CheckRoundedPin(pin, region.H, region.W, region.H - 1, 0, region.H - 1, 1);

            var rotatedOpaque = PinRotate.Rotate90Cw(opaque);
            pin.UpdateFrame(rotatedOpaque, Services.BgraImage.ToSource(rotatedOpaque));
            Require(Math.Abs(pin.Width - region.H / dpi.DpiScaleX - 2) < 0.0001
                && Math.Abs(pin.Height - region.W / dpi.DpiScaleY - 2) < 0.0001,
                "Replacing a rounded frame with an opaque frame must restore its outline and inset.");

            var initialRounded = new PinWindow(rounded, region, activateOnShow: false);
            try
            {
                initialRounded.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                CheckRoundedPin(initialRounded, region.W, region.H, 0, 0, 1, 0);
            }
            finally { initialRounded.Close(); }
        }
        finally { pin.Close(); }

        static void CheckRoundedPin(PinWindow window, int width, int height, int clearX, int clearY, int edgeX, int edgeY)
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
            var size = new Size(width / dpi.DpiScaleX, height / dpi.DpiScaleY);
            Require(Math.Abs(window.Width - size.Width) < 0.0001 && Math.Abs(window.Height - size.Height) < 0.0001,
                "A rounded pin must use exactly its image dimensions.");
            var content = (FrameworkElement)window.Content;
            content.Measure(size);
            content.Arrange(new Rect(size));
            content.UpdateLayout();
            var view = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height,
                96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, System.Windows.Media.PixelFormats.Pbgra32);
            view.Render(content);
            var pixels = Services.BgraImage.FromSource(view)!.Bgra;
            Require(pixels[(clearY * width + clearX) * 4 + 3] == 0
                && pixels[(edgeY * width + edgeX) * 4 + 3] == 128
                && pixels[(width / 2) * 4 + 3] == 255,
                "The transparent corner and partial edge must be retained at their original pixel positions.");
            Require(new WindowInteropHelper(window).Handle == IntPtr.Zero, "Pin rendering must stay offscreen.");
        }
    }

    static void TestToastControlsAndPlacement()
    {
        int dismissed = 0, edits = 0, copies = 0;
        var order = new List<string>();
        var actions = new CaptureToast.Actions(() => { dismissed++; order.Add("dismiss"); });
        const string longChord = "Ctrl+Alt+Shift+Win+Backspace";
        var work = new RectI(-432, 28, 432, 500);
        var region = new RectI(-36, 490, 30, 38);
        const double scale = 1.5;
        var (shell, _) = CaptureToast.CreateCard(null, (work.W - 8) / scale, longChord, actions, () => edits++,
            () => { copies++; order.Add("copy"); });
        var (wide, _) = CaptureToast.CreateCard(null, 900, longChord, actions, () => edits++, () => copies++);
        var pos = CaptureToast.MeasurePlacement(shell, region, work, scale, scale);
        var widePos = CaptureToast.MeasurePlacement(wide, region, new RectI(-1380, 28, 1380, 500), scale, scale);
        Require(pos.X >= work.X + 4 && pos.Right <= work.Right - 4 && pos.Y >= work.Y + 4
            && pos.Bottom == region.Y - ToastPlace.Gap,
            "The measured narrow toast must fit inside the work area above a capture at its bottom edge.");
        Require(pos.H > widePos.H && pos.W < widePos.W,
            "A long copy chord must place the remaining actions on another row without extending the narrow toast.");

        var buttons = CaptureFeedbackChildren<Button>(shell).ToArray();
        var copy = buttons.Single(button => AutomationProperties.GetName(button) == Loc.T(K.Common.Copy));
        var annotate = buttons.First(button => AutomationProperties.GetName(button) == Loc.T(K.Editor.Annotate));
        ReleaseOnly(copy);
        ReleaseOnly(annotate);
        Require(!actions.IsFinished && copies == 0 && edits == 0,
            "Releasing the pointer over a toast action without pressing it must leave the toast open.");
        InvokeClick(copy);
        InvokeClick(copy);
        InvokeClick(annotate);
        Require(actions.IsFinished && dismissed == 1 && copies == 1 && edits == 0
            && order.SequenceEqual(new[] { "dismiss", "copy" }),
            "Completing copy must dismiss once before publishing and ignore later clicks from the same toast.");

        var replaced = new CaptureToast.Actions(() => dismissed++);
        replaced.Retire();
        replaced.Finish(() => edits++);
        Require(dismissed == 1 && edits == 0, "A queued command belonging to a replaced toast must be discarded.");

        int directCopies = 0;
        var (withoutKey, _) = CaptureToast.CreateCard(null, 430, "", new CaptureToast.Actions(() => { }),
            () => edits++, () => directCopies++);
        RenderIcons(withoutKey, 430, 180);
        var direct = CaptureFeedbackChildren<Button>(withoutKey).Single(button =>
            AutomationProperties.GetName(button) == Loc.T(K.Common.Copy));
        InvokeClick(direct);
        Require(directCopies == 1 && ((StackPanel)direct.Content).Children.Count == 1,
            "Removing the shortcut must keep a clickable copy action without empty keycaps.");

        int read = 0;
        var fresh = new CaptureToast.Actions(() => dismissed++);
        var thumbnail = Services.BgraImage.ToSource(Services.BgraImage.Preview(OcrFixture(), 56, 44));
        var (preview, _) = CaptureToast.CreateCard(thumbnail, 600, "Ctrl+C",
            fresh, () => edits++, () => copies++, () => read++);
        preview.Measure(new Size(600, 400));
        var size = preview.DesiredSize;
        var render = RenderIcons(preview, (int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height));
        var recognize = CaptureFeedbackChildren<Button>(preview).Single(button =>
            AutomationProperties.GetName(button) == Loc.T(K.Common.RecognizeText));
        var center = recognize.TranslatePoint(new Point(recognize.ActualWidth / 2, recognize.ActualHeight / 2), preview);
        Services.BgraImage.SavePng(Services.BgraImage.FromSource(render)!, System.IO.Path.Combine(_output, "ocr-toast.png"));
        Require(Math.Abs(center.X - size.Width / 2) < 1.5 && center.Y < size.Height / 2,
            $"The OCR action should be centered above the other actions. Center {center}, card {size}.");
        ReleaseOnly(recognize);
        Require(read == 0 && !fresh.IsFinished, "Releasing over OCR must not start a recognition.");
        InvokeClick(recognize);
        InvokeClick(recognize);
        Require(read == 1 && copies == 1 && edits == 0 && dismissed == 2, "OCR must run only once on the chosen capture.");
    }

    static void TestRecordingPanelCommands()
    {
        int starts = 0, stops = 0;
        var work = new RectI(-800, 40, 800, 600);
        var region = new RectI(-120, 515, 110, 120);
        var panel = new RecordPanelWindow(region, work, (1.25, 1.25), null, null, () => stops++);
        bool closed = false;
        panel.Closed += (_, _) => closed = true;
        try
        {
            panel.SetArmed(() => starts++);
            var content = (FrameworkElement)panel.Content;
            var buttons = CaptureFeedbackChildren<Button>(content).ToArray();
            Require(buttons.Length == 2, "The recording panel must expose distinct start and stop buttons.");
            var start = buttons[0];
            var stop = buttons[1];
            var time = CaptureFeedbackChildren<TextBlock>(content).Single(text => text.Text == "0:00.0");
            var dot = CaptureFeedbackChildren<System.Windows.Shapes.Ellipse>(content).Single();
            ReleaseOnly(start);
            ReleaseOnly(stop);
            Require(starts == 0 && stops == 0 && !closed, "Releasing without a press must neither start nor cancel recording.");

            InvokeClick(start);
            InvokeClick(start);
            Require(starts == 1 && start.Visibility == Visibility.Collapsed && stops == 0
                && time.Visibility == Visibility.Collapsed && dot.Visibility == Visibility.Collapsed,
                "Repeated clicks must issue one start request and keep the timer and recording dot hidden pending confirmation.");
            Require(CaptureFeedbackChildren<TextBlock>(content).Any(text =>
                text.Visibility == Visibility.Visible && text.Text == Loc.T(K.Capture.RecordStarting)),
                "A pending start must have its own visible status.");

            panel.SwitchToRecording();
            Require(time.Visibility == Visibility.Visible && dot.Visibility == Visibility.Visible
                && CaptureFeedbackChildren<TextBlock>(content).Any(text => text.Text == Loc.T(K.Capture.RecordActive)),
                "Backend confirmation must display the recording status, timer and dot.");
            time.Text = "0:03.4";
            panel.SwitchToRecording();
            Require(time.Text == "0:03.4", "A second recording transition must preserve the displayed timer.");

            InvokeClick(stop);
            InvokeClick(stop);
            Require(stops == 1 && closed && new WindowInteropHelper(panel).Handle == IntPtr.Zero,
                "Stop must close the unshown panel and invoke its callback exactly once.");
        }
        finally
        {
            if (!closed) panel.Close();
        }

        var pending = new RecordPanelWindow(region, work, (1.25, 1.25), null, null, () => stops++);
        bool pendingClosed = false;
        pending.Closed += (_, _) => pendingClosed = true;
        try
        {
            pending.SetArmed(() => starts++);
            var content = (FrameworkElement)pending.Content;
            var buttons = CaptureFeedbackChildren<Button>(content).ToArray();
            InvokeClick(buttons[0]);
            InvokeClick(buttons[1]);
            pending.SwitchToRecording();
            Require(starts == 2 && stops == 2 && pendingClosed
                && CaptureFeedbackChildren<TextBlock>(content).Single(text => text.Text == "0:00.0").Visibility == Visibility.Collapsed,
                "Stopping during startup must close the panel and ignore a late backend confirmation.");
        }
        finally
        {
            if (!pendingClosed) pending.Close();
        }
    }

    static void InvokeClick(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    static void ReleaseOnly(Button button) => button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
    {
        RoutedEvent = UIElement.MouseLeftButtonUpEvent,
    });

    static IEnumerable<T> CaptureFeedbackChildren<T>(FrameworkElement parent) where T : FrameworkElement
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
        {
            if (child is T match) yield return match;
            foreach (var descendant in CaptureFeedbackChildren<T>(child)) yield return descendant;
        }
    }
}
