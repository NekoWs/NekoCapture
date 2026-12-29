using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Native;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestEditorOutputFeedback() => InBothLanguages(() => CheckEditorOutputFeedback(video: false));

    static void CheckEditorOutputFeedback(bool video)
    {
        var settings = SettingsService.Shared ?? new SettingsService();
        var region = new RectI(0, 0, 96, 64);
        var sequence = new CapturedSequence
        {
            Frames = [Frame(region.W, region.H, 0), Frame(region.W, region.H, 70, video ? (byte)128 : (byte)255)],
            Region = region, MonitorBounds = region, Fps = 15,
        };
        var window = new EditorWindow(settings, sequence);
        using var source = new HwndSource(new HwndSourceParameters("Editor output test", 900, 660)
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
        });
        string? oldPath = Environment.GetEnvironmentVariable("NC_TEST_EXPORT");
        string? oldFailure = Environment.GetEnvironmentVariable("NC_TEST_ENCODE_FAIL");
        var oldContext = SynchronizationContext.Current;
        int outputs = 0, failures = 0, closes = 0;
        window.ManagedOutput = true;
        window.ShowBehaviorFollowUp(Loc.T(K.Common.CopyRecording));
        window.OutputReady += output =>
        {
            using var lease = output.Frames as IDisposable;
            Require(output.Frames.Count == 2 && output.Region.Equals(region), "Video output must preserve the selected result.");
            outputs++;
        };
        window.OutputFailed += () => failures++;
        window.ClosedByUser += () => closes++;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
            var root = (FrameworkElement)window.Content;
            root.Resources[typeof(ScrollBar)] = Fluent.ScrollBarStyle();
            ((Grid)root).Background = Theme.WindowBgSolidBrush;
            window.Content = null;
            source.RootVisual = root;
            var size = new Size(900, 660);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            AwaitFrame(() => root.IsLoaded);
            var buttons = VisualChildren(root).OfType<Button>().ToArray();
            var save = buttons.Single(button => AutomationProperties.GetAutomationId(button) == "editor-export");
            var copy = buttons.Single(button => AutomationProperties.GetAutomationId(button) == "editor-copy");
            var saveCheck = VisualChildren(save).OfType<SvgIcon>().Single(icon => icon.Icon == "check");
            var copyCheck = VisualChildren(copy).OfType<SvgIcon>().Single(icon => icon.Icon == "check");
            var handoff = buttons.Single(button => AutomationProperties.GetAutomationId(button) == "editor-behavior-output");
            var next = VisualChildren(root).OfType<TextBlock>().Single(text => Equals(text.Tag, "editor-follow-up"));
            Require(handoff.IsVisible && next.Text == Loc.F(K.Editor.NextStep, Loc.T(K.Common.CopyRecording)),
                "A managed editor must disclose the next action before any result has been submitted.");
            double width = save.ActualWidth;
            Require(buttons.All(button => AutomationProperties.GetName(button) != Loc.T(K.Common.Done))
                && saveCheck.Opacity == 0 && copyCheck.Opacity == 0,
                "Output buttons must start with their operation icons and expose no Done action.");

            string exported = Path.Combine(_output, video || Loc.IsEnglish ? "editor-feedback.gif" : "editor-feedback-zh.gif");
            Environment.SetEnvironmentVariable("NC_TEST_EXPORT", exported);
            Environment.SetEnvironmentVariable("NC_TEST_ENCODE_FAIL", null);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!save.IsEnabled && !copy.IsEnabled && !handoff.IsEnabled, "An output task must disable concurrent export and copy.");
            AwaitFrame(() => saveCheck.Opacity > 0.99 && save.IsEnabled);
            Require(File.Exists(exported) && outputs == 1 && failures == 0 && closes == 0
                && copyCheck.Opacity == 0 && Math.Abs(save.ActualWidth - width) < 0.1,
                "A completed export must only confirm the export button and keep the editor and button layout intact.");
            AwaitFrame(() => saveCheck.Opacity == 0);

            string rejected = Path.Combine(_output, "editor-feedback-failed.gif");
            Environment.SetEnvironmentVariable("NC_TEST_EXPORT", rejected);
            Environment.SetEnvironmentVariable("NC_TEST_ENCODE_FAIL", "1");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            AwaitFrame(() => failures == 1 && save.IsEnabled);
            Require(!File.Exists(rejected) && saveCheck.Opacity == 0 && outputs == 1 && closes == 0,
                "Failed exports must keep the normal icon and leave the editor open for a retry.");

            Require(handoff.IsEnabled && next.Text == Loc.F(K.Editor.AfterClose, Loc.T(K.Common.CopyRecording)),
                "A failed retry must not discard the previous successful edit.");
            Click(handoff);
            Require(outputs == 2 && failures == 1 && closes == 0, "Handing off edits must not close the editor.");
            var picture = RenderIcons(root, 720, 510);
            var rail = VisualChildren(root).OfType<ScrollViewer>().Single(item => Equals(item.Tag, "editor-tool-scroll"));
            var track = VisualChildren(rail).OfType<ScrollBar>().Single(bar => bar.Orientation == Orientation.Vertical);
            var right = VisualChildren(rail).OfType<Button>().Where(button => button.ActualWidth > 0)
                .Max(button => button.TranslatePoint(new Point(button.ActualWidth, 0), rail).X);
            Require(track.IsVisible && track.TranslatePoint(new Point(), rail).X >= right - 0.5,
                "At minimum width the editor scrollbar must not cover the tool buttons.");
            BgraImage.SavePng(BgraImage.FromSource(picture)!, Path.Combine(_output, Loc.IsEnglish ? "ux-editor-en.png" : "ux-editor-zh.png"));
            if (!video) return;
            Environment.SetEnvironmentVariable("NC_TEST_ENCODE_FAIL", null);
            foreach (string extension in new[] { "mp4", "webm" })
            {
                int expected = outputs + 1;
                string path = Path.Combine(_output, $"录制 🎬 测试.{extension}");
                Environment.SetEnvironmentVariable("NC_TEST_EXPORT", path);
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                AwaitFrame(() => save.IsEnabled && (outputs == expected || failures > 1), 30000);
                Require(failures == 1 && closes == 0 && outputs == expected && new FileInfo(path).Length > 64,
                    $"Real editor {extension} export must produce a complete file and report success.");
                byte[] header = File.ReadAllBytes(path);
                Require(extension == "mp4" ? header.AsSpan(4, 4).SequenceEqual("ftyp"u8)
                    : header.AsSpan(0, 4).SequenceEqual(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }),
                    "The exported file must match the chosen container.");
                Console.WriteLine($"PASS {extension} export from the editor button");
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(oldContext);
            Environment.SetEnvironmentVariable("NC_TEST_EXPORT", oldPath);
            Environment.SetEnvironmentVariable("NC_TEST_ENCODE_FAIL", oldFailure);
            source.RootVisual = null;
            window.Close();
        }
    }
}
