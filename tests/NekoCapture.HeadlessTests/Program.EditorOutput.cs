using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
    static void TestEditorOutputFeedback() => CheckEditorOutputFeedback(video: false);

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
            double width = save.ActualWidth;
            Require(buttons.All(button => AutomationProperties.GetName(button) != Loc.T(K.Common.Done))
                && saveCheck.Opacity == 0 && copyCheck.Opacity == 0,
                "Output buttons must start with their operation icons and expose no Done action.");

            string exported = Path.Combine(_output, "editor-feedback.gif");
            Environment.SetEnvironmentVariable("NC_TEST_EXPORT", exported);
            Environment.SetEnvironmentVariable("NC_TEST_ENCODE_FAIL", null);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!save.IsEnabled && !copy.IsEnabled, "An output task must disable concurrent export and copy.");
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
