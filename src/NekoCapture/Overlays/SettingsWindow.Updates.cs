using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NekoCapture.Core;
using NekoCapture.Services;
using NekoCapture.Updates;

namespace NekoCapture.Overlays;

/// <summary>连接软件更新页与更新服务的状态通知。</summary>
public sealed partial class SettingsWindow
{
    private FrameworkElement AutoUpdateOption() => ToggleRow("update", Loc.T(K.Updates.AutoCheck), Loc.T(K.Updates.AutoCheckHint),
        _settings.Current.AutoCheckUpdates, async enabled => await _settings.MutateAsync(s => s.AutoCheckUpdates = enabled));

    private FrameworkElement AboutUpdateOptions()
    {
        var service = AppHost.Current.Updates;
        var view = new UpdateCardView(AboutButton, service);
        if (service == null) return view;

        bool attached = false;
        void Render() => view.Render(service.Stage, service.Release, service.Downloaded, service.Busy, animate: true, service.DownloadTotal);
        void SyncAttachment()
        {
            bool visible = view.IsVisible && view.IsLoaded;
            if (visible == attached) return;
            attached = visible;
            if (visible)
            {
                service.AttachInlineView();
                view.Render(service.Stage, service.Release, service.Downloaded, service.Busy, animate: false, service.DownloadTotal);
                service.Changed += Render;
            }
            else
                Detach();
        }
        void Detach()
        {
            attached = false;
            service.Changed -= Render;
            service.DetachInlineView();
        }
        view.Loaded += (_, _) => SyncAttachment();
        view.IsVisibleChanged += (_, _) => SyncAttachment();
        view.Unloaded += (_, _) => { if (attached) Detach(); };
        return view;
    }

    /// <summary>用同一次布局替换显示检查状态、进度与操作。</summary>
    internal sealed class UpdateCardView : StackPanel
    {
        private readonly UpdateService? _service;
        private readonly Button _check;
        private readonly StackPanel _details = new() { Tag = "settings-update-result", ClipToBounds = true };
        private readonly TextBlock _result = new()
        {
            Foreground = Theme.TextBrush, FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 14, 2, 0),
        };
        private readonly ProgressBar _progress;
        private readonly TextBlock _amount = new()
        {
            Foreground = Theme.TextDimBrush, FontSize = 11.5, Margin = new Thickness(2, 6, 2, 0),
        };
        private readonly Grid _footer = new() { Margin = new Thickness(2, 14, 2, 0) };
        private readonly CheckBox _skip;
        private readonly Button _cancel;
        private readonly Button _update;
        private string? _offer;
        private UpdateStage? _stage;

        /// <summary>创建更新卡片并连接可用的更新服务。</summary>
        /// <param name="button">创建与设置页一致的按钮。</param>
        /// <param name="service">实时更新服务；离屏测量可传空。</param>
        internal UpdateCardView(Func<Str, bool, Button> button, UpdateService? service = null)
        {
            _service = service;
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock
            {
                Text = Loc.T(K.Updates.Software), FontSize = 13, FontWeight = FontWeights.SemiBold,
                Foreground = Theme.TextBrush, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 12, 0), TextWrapping = TextWrapping.Wrap,
            });
            _check = button(K.Updates.Check, true);
            Grid.SetColumn(_check, 1);
            header.Children.Add(_check);
            Children.Add(header);

            AutomationProperties.SetLiveSetting(_result, AutomationLiveSetting.Polite);
            _progress = Fluent.Ui(new ProgressBar
            {
                Minimum = 0, Maximum = 100, Height = 4, BorderThickness = new Thickness(0),
                Foreground = Theme.AccentBrush, Background = Theme.TrackBgBrush, Margin = new Thickness(2, 10, 2, 0),
            });
            _footer.ColumnDefinitions.Add(new ColumnDefinition());
            _footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _skip = Fluent.Ui(new CheckBox
            {
                Content = new TextBlock { Text = Loc.T(K.Updates.Skip), TextWrapping = TextWrapping.Wrap },
                Foreground = Theme.TextBrush, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
            });
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            _cancel = button(K.Common.Cancel, false);
            _cancel.Margin = new Thickness(0, 0, 8, 0);
            _update = button(K.Updates.Update, true);
            actions.Children.Add(_cancel);
            actions.Children.Add(_update);
            Grid.SetColumn(actions, 1);
            _footer.Children.Add(_skip);
            _footer.Children.Add(actions);
            _details.Children.Add(_result);
            _details.Children.Add(_progress);
            _details.Children.Add(_amount);
            _details.Children.Add(_footer);
            Children.Add(_details);

            _check.Click += async (_, _) => { if (_service != null) await _service.CheckAsync(); };
            _cancel.Click += (_, _) => _service?.DismissUpdate(_skip.IsChecked == true);
            _update.Click += (_, _) => _service?.InstallUpdate();
            Render(UpdateStage.Idle, null, 0, false, animate: false);
        }

        /// <summary>呈现一次完整的更新状态；同一状态下的下载进度只更新数值。</summary>
        /// <param name="stage">当前检查或安装阶段。</param>
        /// <param name="release">可更新版本或正在传输的版本。</param>
        /// <param name="downloaded">已下载字节数。</param>
        /// <param name="busy">服务是否仍在执行事务。</param>
        /// <param name="animate">是否过渡到目标布局。</param>
        /// <param name="downloadTotal">当前下载附件的总字节数。</param>
        internal void Render(UpdateStage stage, UpdateRelease? release, long downloaded, bool busy, bool animate, long downloadTotal = 0)
        {
            _check.IsEnabled = _service != null && !busy;
            bool changed = _stage != stage || _offer != release?.Version;
            if (_offer != release?.Version) { _offer = release?.Version; _skip.IsChecked = false; }
            _stage = stage;
            if (changed && animate) TransitionContent(_details, ApplyStage, direction: 0);
            else if (changed || !animate)
            {
                CancelContentTransitions(_details);
                ApplyStage();
            }
            else RefreshProgress();

            void RefreshProgress()
            {
                if (stage != UpdateStage.Downloading || release is not { Length: > 0 }) return;
                long total = downloadTotal > 0 ? downloadTotal : release.Length;
                _progress.Value = Math.Clamp(100.0 * downloaded / total, 0, 100);
                _amount.Text = Loc.F(K.Updates.Progress, downloaded / 1048576.0, total / 1048576.0);
            }

            void ApplyStage()
            {
                bool transferring = stage is UpdateStage.Downloading or UpdateStage.Waiting or UpdateStage.Installing or UpdateStage.Cancelling;
                bool available = release != null && stage is UpdateStage.Available or UpdateStage.Failed;
                _result.Text = stage switch
                {
                    UpdateStage.Checking => Loc.T(K.Updates.Checking),
                    UpdateStage.Current => Loc.T(K.Updates.Current),
                    UpdateStage.Available when release != null => Loc.F(K.Updates.Available, release.Version),
                    UpdateStage.CheckFailed => Loc.T(K.Updates.CheckFailed),
                    UpdateStage.Downloading => Loc.T(K.Updates.Downloading),
                    UpdateStage.Waiting => Loc.T(K.Updates.Waiting),
                    UpdateStage.Installing => Loc.T(K.Updates.Installing),
                    UpdateStage.Cancelling => Loc.T(K.Updates.Cancelling),
                    UpdateStage.Cancelled => Loc.T(K.Updates.Cancelled),
                    UpdateStage.Skipped => Loc.T(K.Updates.Skipped),
                    UpdateStage.Failed => Loc.T(K.Updates.Failed),
                    _ => "",
                };
                _result.Visibility = _result.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                _progress.Visibility = transferring || stage == UpdateStage.Checking ? Visibility.Visible
                    : stage == UpdateStage.Idle ? Visibility.Collapsed : Visibility.Hidden;
                _progress.IsIndeterminate = stage != UpdateStage.Downloading;
                _amount.Text = "";
                _progress.Value = 0;
                RefreshProgress();
                _amount.Visibility = _amount.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                _skip.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
                _footer.Visibility = available || transferring ? Visibility.Visible : Visibility.Collapsed;
                _update.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
                _update.Content = Loc.T(stage == UpdateStage.Failed ? K.Updates.Retry : K.Updates.Update);
                _cancel.IsEnabled = stage is not (UpdateStage.Installing or UpdateStage.Cancelling);
            }
        }
    }
}
