using System.Windows;
using System.Windows.Controls;
using NekoCapture.Core;
using NekoCapture.Encoding;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>各视频格式的按需下载与安装进度。</summary>
public sealed partial class SettingsWindow
{
    private FrameworkElement VideoComponentsCard()
    {
        var content = new StackPanel();
        var heading = new StackPanel { Margin = new Thickness(4, 7, 4, 9) };
        heading.Children.Add(new TextBlock
        {
            Text = Loc.T(K.Common.VideoComponent), FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = Theme.TextBrush, TextWrapping = TextWrapping.Wrap,
        });
        heading.Children.Add(new TextBlock
        {
            Text = Loc.T(K.Common.VideoComponentDescription), FontSize = 12,
            Foreground = Theme.TextDimBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0),
        });
        content.Children.Add(heading);
        foreach (var format in new[] { VideoFormat.Mp4, VideoFormat.WebM })
        {
            content.Children.Add(new Border { Height = 1, Background = Theme.StrokeBrush, Margin = new Thickness(4, 0, 4, 0) });
            content.Children.Add(VideoComponentRow(VideoComponentInstall.For(format)));
        }
        return SettingsCard(content);
    }

    /// <summary>构建绑定到现有安装会话的组件行。</summary>
    /// <param name="session">对应格式的安装会话。</param>
    /// <returns>显示状态与操作的组件行。</returns>
    internal static FrameworkElement VideoComponentRow(VideoComponentInstall session)
    {
        var package = session.Package;
        var row = new Grid { MinHeight = 40 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var labels = new StackPanel { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock
        {
            Text = package.Label, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.TextBrush,
        });
        var detail = new TextBlock
        {
            FontSize = 12, Foreground = Theme.TextDimBrush, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0), Tag = "video-component-status",
        };
        labels.Children.Add(detail);
        row.Children.Add(labels);
        var button = Fluent.Ui(new Button
        {
            FontSize = 12, MinHeight = 30, Padding = new Thickness(12, 4, 12, 4),
            VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1),
            Background = Theme.ChipBgBrush,
        });
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        var track = Fluent.Ui(new ProgressBar
        {
            Height = 4, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 8, 0, 1),
            Tag = "video-component-progress",
        });
        var outer = new StackPanel { Margin = new Thickness(4, 8, 4, 8), Tag = "video-component-" + package.Id };
        outer.Children.Add(row);
        outer.Children.Add(track);

        void Refresh()
        {
            var state = session.State;
            bool available = state == VideoComponentInstall.InstallState.Available;
            bool busy = session.Busy;
            var progress = session.Progress;
            button.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
            button.Content = Loc.T(busy ? K.Common.Cancel : state == VideoComponentInstall.InstallState.Failed
                ? K.VideoComponent.Retry : K.Common.DownloadAndInstall);
            detail.Foreground = available ? Theme.SuccessBrush : Theme.TextDimBrush;
            detail.Text = state switch
            {
                VideoComponentInstall.InstallState.Available => Loc.T(K.VideoComponent.Ready),
                VideoComponentInstall.InstallState.Verifying => Loc.T(K.Common.ComponentVerifying),
                VideoComponentInstall.InstallState.Failed => Loc.T(K.VideoComponent.InstallFailed),
                VideoComponentInstall.InstallState.Cancelled => Loc.T(K.Common.ComponentCancelled),
                VideoComponentInstall.InstallState.Downloading when progress.Bytes == 0 => Loc.T(K.Settings.ComponentConnecting),
                VideoComponentInstall.InstallState.Downloading => Loc.F(K.Settings.ComponentDownloading,
                    (int)progress.Percent, (progress.Bytes / 1048576d).ToString("0.0"),
                    (package.DownloadBytes / 1048576d).ToString("0.0"),
                    progress.Speed < 1048576 ? $"{progress.Speed / 1024:0} KiB/s" : $"{progress.Speed / 1048576:0.0} MiB/s"),
                _ => Loc.F(K.VideoComponent.NeedsDownload, (package.DownloadBytes / 1048576d).ToString("0.0")),
            };
            track.IsIndeterminate = busy && (progress.Verifying || progress.Bytes == 0);
            track.Value = progress.Percent;
            track.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }
        button.Click += async (_, _) => { if (session.Busy) session.Cancel(); else await session.StartAsync(); };
        outer.Loaded += (_, _) =>
        {
            session.Changed += Refresh;
            if (session.Busy) Refresh();
            else session.Refresh();
        };
        outer.Unloaded += (_, _) => session.Changed -= Refresh;
        Refresh();
        return outer;
    }
}
