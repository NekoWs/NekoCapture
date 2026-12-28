using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Native;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestRecordExport()
    {
        TestVideoRateControl();
        var settings = SettingsService.Shared ?? new SettingsService();
        var originalFormat = settings.Current.RecordFormat;
        var originalRate = settings.Current.TargetVideoBitrateMbps;
        int originalManual = settings.Current.VideoBitrateMbps;
        string originalLanguage = Loc.IsEnglish ? Loc.PrefEn : Loc.PrefZh;
        try
        {
            foreach (string language in new[] { Loc.PrefZh, Loc.PrefEn })
            {
                Loc.Apply(language);
                settings.Mutate(current =>
                {
                    current.RecordFormat = RecordFormat.Gif;
                    current.TargetVideoBitrateMbps = null;
                });
                var window = new SettingsWindow(settings, animateEntrance: false);
                using var source = new HwndSource(new HwndSourceParameters("Recording export test", 700, 530)
                {
                    WindowStyle = unchecked((int)0x80000000),
                    ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
                });
                try
                {
                    window.Build("record-export");
                    var root = (FrameworkElement)window.Content;
                    window.Content = null;
                    // HwndSource 的尺寸是物理像素，设置窗口的最小宽度使用 WPF 逻辑单位。
                    root.Width = window.MinWidth;
                    root.Height = 530;
                    source.RootVisual = root;
                    root.UpdateLayout();
                    var page = VisualChildren(root).OfType<StackPanel>().Single(panel => Equals(panel.Tag, "record-export"));
                    var selection = VisualChildren(page).OfType<SelectionHighlight>().Single();
                    var gif = FindFormat("GIF");
                    var mp4 = FindFormat("MP4");
                    var webm = FindFormat("WebM");
                    var matteLabel = VisualChildren(page).OfType<TextBlock>()
                        .Single(text => text.Text == Loc.T(K.Settings.BorderFillColor));

                    AwaitFrame(() => selection.IsLoaded && !selection.Bounds.IsEmpty);
                    var bitrate = VisualChildren(page).OfType<ComboBox>().Single(combo => Equals(combo.Tag, "video-bitrate"));
                    string auto = Loc.T(K.Settings.VideoBitrateAuto);
                    Require(bitrate.Text == auto, "The localized automatic bitrate must be shown for a new profile.");
                    bitrate.SelectedItem = "40";
                    AwaitFrame(() => settings.Current.TargetVideoBitrateMbps == 40 && bitrate.Text == "40");
                    bitrate.SelectedItem = auto;
                    AwaitFrame(() => settings.Current.TargetVideoBitrateMbps == null && bitrate.Text == auto);
                    Require(bitrate.IsLoaded && VisualChildren(page).Contains(bitrate),
                        "Selecting a different bitrate must keep the editable control in the page.");
                    Rect initial = selection.Bounds;
                    Click(mp4);
                    Require(settings.Current.RecordFormat == RecordFormat.Mp4 && selection.IsMoving && selection.Bounds == initial,
                        $"The format indicator must start from {initial} when selecting MP4. " +
                        $"Actual bounds {selection.Bounds}; moving {selection.IsMoving}; format {settings.Current.RecordFormat}.");
                    AwaitFrame(() => !selection.IsMoving && matteLabel.IsVisible);
                    Rect mp4Bounds = selection.Bounds;
                    Click(gif);
                    Require(selection.IsMoving && selection.Bounds == mp4Bounds,
                        "The format change must keep the previous indicator position as its starting frame.");
                    Rect interrupted = selection.Bounds;
                    Click(webm);
                    Require(selection.IsMoving && selection.Bounds == interrupted,
                        "Selecting a different format during animation must resume from the rendered bounds.");
                    AwaitFrame(() => !selection.IsMoving && !matteLabel.IsVisible);
                    var destination = new Rect(webm.TranslatePoint(new Point(), (Grid)selection.Parent), webm.RenderSize);
                    Require(SameSelectionBounds(selection.Bounds, destination) && settings.Current.RecordFormat == RecordFormat.WebM,
                        "The selection must settle at WebM and the MP4 fill color must close.");

                    AssertComponentLayout(page);
                    TestVideoComponentStates(source, page.ActualWidth);
                    Require(!Win32.IsWindowVisible(source.Handle), "Recording export checks must remain off the desktop.");

                    Button FindFormat(string label) => VisualChildren(page).OfType<Button>()
                        .Single(button => Equals(button.Content, label));
                }
                finally
                {
                    source.RootVisual = null;
                    window.Close();
                }
            }
        }
        finally
        {
            settings.Mutate(current =>
            {
                current.RecordFormat = originalFormat;
                current.VideoBitrateMbps = originalManual;
                current.TargetVideoBitrateMbps = originalRate;
            });
            Loc.Apply(originalLanguage);
        }
    }

    private static void TestVideoRateControl()
    {
        string mp4 = VideoEncoder.BuildArgs(1920, 1080, 60, VideoFormat.Mp4, "target");
        string vp9 = VideoEncoder.BuildArgs(1920, 1080, 60, VideoFormat.WebM, "target", alpha: true);
        Require(mp4.Contains(" -crf ") && mp4.Contains(" -maxrate 8000000 ") && mp4.Contains(" -bufsize ")
            && !mp4.Contains(" -b:v "), "Automatic H.264 must use capped quality control.");
        Require(vp9.Contains(" -crf ") && vp9.Contains(" -b:v 8000000 ") && vp9.Contains(" -tune-content screen ")
            && vp9.Contains(" -pix_fmt yuva420p -auto-alt-ref 0 "), "Automatic VP9 must keep transparency and screen tuning.");
        foreach (bool mf in new[] { false, true })
        {
            string hardware = VideoEncoder.BuildArgs(1920, 1080, 60, mf ? VideoFormat.Mp4 : VideoFormat.WebM,
                "target", false, mf, null, hardware: true);
            Require(hardware.Contains(" -b:v 8000000 ") && !hardware.Contains(" -crf ") && !hardware.Contains(" -tune-content "),
                "Hardware encoders must receive a bitrate without software quality options.");
        }
        int Rate(int width, int height, double fps) => int.Parse(VideoEncoder.BuildArgs(width, height, fps,
            VideoFormat.WebM, "target").Split(" -b:v ")[1].Split(' ')[0]);
        Require(Rate(640, 360, 30) < Rate(1920, 1080, 30) && Rate(1920, 1080, 30) < Rate(1920, 1080, 60)
            && Rate(1920, 1080, 60) < Rate(3840, 2160, 60) && Rate(3840, 2160, 240) <= 32000000,
            "Automatic bitrate must scale with resolution and frame rate within a bounded budget.");
    }

    private static void AssertComponentLayout(FrameworkElement root)
    {
        var rows = VisualChildren(root).OfType<StackPanel>().Where(panel =>
            panel.Tag is "video-component-mp4" or "video-component-webm").ToArray();
        Require(rows.Length == 2, "The settings card must display separate MP4 and WebM rows.");
        foreach (var row in rows)
            AssertComponentRowLayout(row);
    }

    private static void AssertComponentRowLayout(FrameworkElement row)
    {
        row.UpdateLayout();
        var status = VisualChildren(row).OfType<TextBlock>().Single(text => Equals(text.Tag, "video-component-status"));
        var button = VisualChildren(row).OfType<Button>().Single();
        var statusBounds = new Rect(status.TranslatePoint(new Point(), row), status.RenderSize);
        Require(statusBounds.Width > 0 && statusBounds.Right <= row.ActualWidth + 0.5 && statusBounds.Bottom <= row.ActualHeight + 0.5,
            $"Component {row.Tag} status {statusBounds} must fit inside its row {row.RenderSize}.");
        if (button.IsVisible)
        {
            var buttonBounds = new Rect(button.TranslatePoint(new Point(), row), button.RenderSize);
            Require(statusBounds.Right < buttonBounds.Left && buttonBounds.Right <= row.ActualWidth + 0.5,
                "The component action must fit beside the full status column.");
        }
    }

    private static void TestVideoComponentStates(HwndSource source, double availableWidth)
    {
        bool installed = false;
        TaskCompletionSource completion = new();
        IProgress<ComponentProgress>? progress = null;
        var session = new VideoComponentInstall(() => installed ? "ffmpeg.exe" : null, (reports, token) =>
        {
            progress = reports;
            return completion.Task.WaitAsync(token);
        });
        var row = SettingsWindow.VideoComponentRow(session);
        row.Width = availableWidth - 34;
        source.RootVisual = row;
        row.UpdateLayout();
        AwaitFrame(() => row.IsLoaded);
        var status = VisualChildren(row).OfType<TextBlock>().Single(text => Equals(text.Tag, "video-component-status"));
        var button = VisualChildren(row).OfType<Button>().Single();
        var track = VisualChildren(row).OfType<ProgressBar>().Single();
        Check(K.VideoComponent.NeedsDownload, K.Common.DownloadAndInstall, false, size: true);

        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            Click(button);
            Check(K.Settings.ComponentConnecting, K.Common.Cancel, true);
            progress!.Report(new ComponentProgress(1_000_000, 125_000));
            AwaitFrame(() => track.Value > 0);
            Require(!track.IsIndeterminate && track.Value < 100, "A reported download must show determinate progress.");
            AssertComponentRowLayout(row);

            source.RootVisual = null;
            AwaitFrame(() => !row.IsLoaded);
            progress.Report(new ComponentProgress(FfmpegComponentInfo.DownloadBytes, 0, verifying: true));
            AwaitFrame(() => session.State == VideoComponentInstall.InstallState.Verifying);
            source.RootVisual = row;
            AwaitFrame(() => status.Text == Loc.T(K.Common.ComponentVerifying));
            Check(K.Common.ComponentVerifying, K.Common.Cancel, true);
            Click(button);
            AwaitFrame(() => session.State == VideoComponentInstall.InstallState.Cancelled);
            Check(K.Common.ComponentCancelled, K.Common.DownloadAndInstall, false);

            completion = new TaskCompletionSource();
            Click(button);
            completion.SetException(new InvalidOperationException("Simulated component failure"));
            AwaitFrame(() => session.State == VideoComponentInstall.InstallState.Failed);
            Check(K.VideoComponent.InstallFailed, K.VideoComponent.Retry, false);

            completion = new TaskCompletionSource();
            Click(button);
            installed = true;
            completion.SetResult();
            AwaitFrame(() => session.State == VideoComponentInstall.InstallState.Available);
            Check(K.VideoComponent.Ready, null, false);
        }
        finally
        {
            session.Cancel();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }

        void Check(Str statusText, Str? action, bool showingProgress, bool size = false)
        {
            string expected = size ? Loc.F(statusText, (session.Package.DownloadBytes / 1048576d).ToString("0.0")) : Loc.T(statusText);
            Require(expected == status.Text && (action is { } label
                    ? button.Visibility == Visibility.Visible && Equals(button.Content, Loc.T(label))
                    : button.Visibility == Visibility.Collapsed)
                && (track.Visibility == Visibility.Visible) == showingProgress,
                $"Expected status {expected}; got {status.Text}, action {button.Content}, progress {track.Visibility}.");
            AssertComponentRowLayout(row);
        }
    }
}
