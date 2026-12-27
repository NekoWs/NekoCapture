using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Native;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestEditorInput()
    {
        var region = new RectI(0, 0, 240, 160);
        var sequence = new CapturedSequence
        {
            Frames = [Frame(region.W, region.H, 0)], Region = region, MonitorBounds = region,
        };
        var window = new EditorWindow(SettingsService.Shared ?? new SettingsService(), sequence);
        using var source = new HwndSource(new HwndSourceParameters("Editor input test", 640, 560)
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
        });
        try
        {
            var root = (FrameworkElement)window.Content;
            window.Content = null;
            source.RootVisual = root;
            Layout(new Size(640, 560));
            var view = (Grid)VisualChildren(root).OfType<Image>().Single(image => image.Source != null).Parent;
            var imageBounds = window.CropBounds;
            var anchor = new Point(imageBounds.Left + imageBounds.Width / 3, imageBounds.Top + imageBounds.Height / 3);
            window.FeedKeyForTest(ModifierKeys.None, Key.T);
            window.BeginTextInputAt(anchor);
            root.UpdateLayout();
            var box = Input();
            Require(InputMethod.GetIsInputMethodEnabled(box), "The annotation input must enable the Windows input method.");
            var composition = new TextComposition(InputManager.Current, box, "", TextCompositionAutoComplete.Off);
            box.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputStartEvent });
            box.Text = "weiqueding";
            Require(!KeyDown(box, Key.Enter) && !KeyDown(box, Key.Escape) && !KeyDown(box, Key.ImeProcessed)
                && ReferenceEquals(Input(), box), "Candidate confirmation and cancellation keys must pass through during composition.");
            box.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                { RoutedEvent = TextCompositionManager.PreviewTextInputEvent });
            box.Text = "确认候选";
            Require(KeyDown(box, Key.Enter), "A separate Enter must commit the completed annotation.");
            root.UpdateLayout();
            var original = Text("确认候选");
            Require(original != null && Inputs().Count() == 0 && SameLocation(original, anchor),
                "The annotation must appear at the point where editing started.");

            window.BeginTextInputAt(anchor + new Vector(2, 2));
            box = Input();
            Require(box.Text == "确认候选" && Text("确认候选") == null,
                "Reopening an annotation must preload it without drawing duplicate text.");
            box.Text = "应当丢弃的草稿";
            window.FeedKeyForTest(ModifierKeys.Control, Key.Z);
            Require(KeyDown(box, Key.Escape), "Escape must cancel only the active edit.");
            root.UpdateLayout();
            Require(Inputs().Count() == 0 && Text("应当丢弃的草稿") == null && Text("确认候选") != null,
                "Cancel, including the resulting focus change, must restore the original and discard the draft.");

            window.BeginTextInputAt(anchor + new Vector(2, 2));
            box = Input();
            box.Text = "修改后的标注";
            box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            AwaitFrame(() => Inputs().Count() == 0);
            Require(Text("修改后的标注") != null && Text("确认候选") == null,
                "Leaving a draft must apply its text exactly once.");
            window.FeedKeyForTest(ModifierKeys.Control, Key.Z);
            Require(Text("确认候选") != null && Text("修改后的标注") == null,
                "The accepted edit must undo in one step.");

            double x = 0.95, y = 0.97;
            var edge = new Point(imageBounds.Left + imageBounds.Width * x, imageBounds.Top + imageBounds.Height * y);
            window.BeginTextInputAt(edge);
            box = Input();
            box.Text = "靠边长文字" + new string('字', 80);
            var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 720)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent };
            view.RaiseEvent(wheel);
            Layout(new Size(318, 400));
            Require(wheel.Handled && ReferenceEquals(Input(), box),
                "Zooming and narrowing the viewport must keep the same text editor and draft.");
            double left = Canvas.GetLeft(box), top = Canvas.GetTop(box);
            Require(left >= 0 && top >= 0 && left + box.ActualWidth <= view.ActualWidth + 0.5
                && top + box.ActualHeight <= view.ActualHeight + 0.5 && box.ActualWidth >= 100,
                "The whole text field must stay usable inside the narrowed viewport.");
            string longText = box.Text;
            Require(KeyDown(box, Key.Enter), "The clamped field must still accept Enter.");
            root.UpdateLayout();
            var zoomed = window.CropBounds;
            Require(Text(longText) is { } mark && SameLocation(mark,
                new Point(zoomed.Left + zoomed.Width * x, zoomed.Top + zoomed.Height * y)),
                "Viewport clamping must not move the annotation's anchor in image coordinates.");

            window.FeedKeyForTest(ModifierKeys.None, Key.Home);
            window.FeedKeyForTest(ModifierKeys.None, Key.C);
            var uncropped = window.CropBounds;
            var start = new Point(uncropped.Left + uncropped.Width * 0.2, uncropped.Top + uncropped.Height * 0.2);
            var end = new Point(uncropped.Right - uncropped.Width * 0.2, uncropped.Bottom - uncropped.Height * 0.2);
            window.ApplyCropDrag(start, end);
            var cropped = window.CropBounds;
            Require(!cropped.Equals(uncropped), "The crop must change the visible image bounds.");
            window.FeedKeyForTest(ModifierKeys.None, Key.T);
            window.BeginTextInputAt(new Point(cropped.Left - 2, cropped.Top - 2));
            Require(Inputs().Count() == 0, "The area outside the crop must not create hidden annotations.");
            var croppedAnchor = new Point(cropped.Left + cropped.Width * 0.6, cropped.Top + cropped.Height * 0.4);
            window.BeginTextInputAt(croppedAnchor);
            box = Input();
            box.Text = "裁剪后标注";
            Require(KeyDown(box, Key.Enter), "Enter must commit while the image is cropped.");
            root.UpdateLayout();
            Require(Text("裁剪后标注") is { } croppedMark && SameLocation(croppedMark, croppedAnchor),
                "Text in a cropped view must anchor to the point selected on the visible image.");

            void Layout(Size size)
            {
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();
            }

            IEnumerable<TextBox> Inputs() => VisualChildren(root).OfType<TextBox>();
            TextBox Input() => Inputs().Single();
            TextBlock? Text(string text) => VisualChildren(root).OfType<TextBlock>().SingleOrDefault(block => block.Text == text);
            bool KeyDown(TextBox target, Key key)
            {
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                target.RaiseEvent(args);
                return args.Handled;
            }
        }
        finally
        {
            source.RootVisual = null;
            window.Close();
        }

        static bool SameLocation(TextBlock block, Point point) =>
            Math.Abs(Canvas.GetLeft(block) - point.X) < 0.01 && Math.Abs(Canvas.GetTop(block) - point.Y) < 0.01;
    }
}
