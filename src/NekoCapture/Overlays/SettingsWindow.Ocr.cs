using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>OCR 引擎选择与所选模型的按需下载提示。</summary>
public sealed partial class SettingsWindow
{
    void BuildOcrSettings(StackPanel panel)
    {
        var row = ChipRow("recognize-text", Loc.T(K.Ocr.EngineDescription), Loc.T(K.Ocr.Engine));
        var combo = Fluent.Ui(new ComboBox { HorizontalAlignment = HorizontalAlignment.Right });
        combo.Items.Add(new ComboBoxItem { Content = Loc.T(K.Ocr.SystemEngine), Tag = OcrService.SystemEngine });
        foreach (var model in OcrModelComponent.All)
            combo.Items.Add(new ComboBoxItem { Content = Loc.T(model.Label), Tag = model.Engine });
        combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == _settings.Current.OcrEngine)
            ?? combo.Items[0];
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var uninstall = Fluent.VectorButton("trash", Loc.T(K.Ocr.Uninstall), 28);
        uninstall.Tag = "ocr-model-uninstall";
        uninstall.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetShowOnDisabled(uninstall, true);
        var deleteMotion = new OcrDeleteMotion(uninstall);
        controls.Children.Add(deleteMotion.Host);
        controls.Children.Add(combo);
        Grid.SetColumn(controls, 2);
        row.Children.Add(controls);
        panel.Children.Add(row);

        var content = new StackPanel { Tag = "ocr-model-download" };
        var prompt = Fluent.Revealable(content, slidePx: 0);
        prompt.Tag = SettingsManagedEntranceTag;
        prompt.Margin = new Thickness(32, 0, 0, 0);
        panel.Children.Add(prompt);
        var line = new Grid { Margin = new Thickness(0, 2, 0, 6) };
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var status = new TextBlock { FontSize = 12, Foreground = Theme.TextDimBrush, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) };
        var download = Fluent.RoundButton(Loc.T(K.Common.DownloadAndInstall), Theme.Accent, Fluent.OnAccentColor(Theme.Accent), 12, true);
        Grid.SetColumn(download, 1);
        line.Children.Add(status);
        line.Children.Add(download);
        content.Children.Add(line);
        var scale = new ScaleTransform(0, 1);
        var fill = new Border { CornerRadius = new CornerRadius(10), Background = Theme.AccentBrush,
            RenderTransform = scale, RenderTransformOrigin = new Point(0, 0.5) };
        var track = new Border { Height = 4, Background = Theme.TrackBgBrush, Child = fill,
            CornerRadius = new CornerRadius(10), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 8) };
        var progress = Fluent.Revealable(track, slidePx: 0);
        content.Children.Add(progress);

        OcrModelComponent? shown = null;
        bool promptOpen = false, progressOpen = false;
        double displayedProgress = 0;

        void UpdateStatus(OcrModelComponent model, OcrComponentProgress snapshot, double fraction)
        {
            status.Text = snapshot.Phase switch
            {
                OcrComponentPhase.Connecting => Loc.T(K.Settings.ComponentConnecting),
                OcrComponentPhase.Downloading => Loc.F(K.Settings.ComponentDownloading, (int)(fraction * 100),
                    (snapshot.Bytes / 1048576d).ToString("0.0"), (model.DownloadBytes / 1048576d).ToString("0.0"),
                    snapshot.Speed >= 1048576 ? $"{snapshot.Speed / 1048576:0.0} MiB/s" : $"{snapshot.Speed / 1024:0} KiB/s"),
                OcrComponentPhase.Verifying => Loc.T(K.Ocr.Verifying),
                OcrComponentPhase.Installing => Loc.T(K.Ocr.Installing),
                OcrComponentPhase.Cancelled => Loc.T(K.Common.ComponentCancelled),
                OcrComponentPhase.Failed => Loc.T(K.Ocr.InstallFailed),
                OcrComponentPhase.Uninstalling => Loc.T(K.Ocr.Uninstalling),
                OcrComponentPhase.UninstallFailed => Loc.T(K.Ocr.UninstallFailed),
                _ => Loc.F(K.Ocr.NeedsDownload, Loc.T(model.Label), (model.DownloadBytes / 1048576d).ToString("0")),
            };
        }

        void Refresh(bool animate)
        {
            var selected = OcrModelComponent.For(_settings.Current.OcrEngine);
            var snapshot = selected?.CurrentProgress;
            bool hasFiles = selected?.HasFiles == true;
            bool busy = selected?.Busy == true;
            bool inUse = selected?.InUse == true;
            bool removing = snapshot?.Phase == OcrComponentPhase.Uninstalling;
            deleteMotion.SetVisible(hasFiles || removing, animate);
            uninstall.IsEnabled = hasFiles && !busy && !inUse;
            uninstall.Opacity = uninstall.IsEnabled ? 1 : 0.45;
            uninstall.ToolTip = Loc.T(inUse ? K.Ocr.ModelInUse : removing ? K.Ocr.Uninstalling : K.Ocr.Uninstall);

            bool available = selected?.Available == true;
            bool downloading = busy && !removing;
            bool showPrompt = selected != null && (!available || downloading || snapshot?.Phase == OcrComponentPhase.UninstallFailed);
            if (showPrompt && selected != null && snapshot != null)
            {
                download.Visibility = !removing && (!available || downloading) ? Visibility.Visible : Visibility.Collapsed;
                download.Content = Loc.T(downloading ? K.Common.Cancel : K.Common.DownloadAndInstall);
                double fraction = Math.Clamp(snapshot.Bytes / (double)selected.DownloadBytes, 0, 1);
                if (downloading && (!animate || !ReferenceEquals(selected, shown) || fraction != displayedProgress))
                {
                    double from = scale.ScaleX;
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    scale.ScaleX = fraction;
                    if (animate && progressOpen && ReferenceEquals(selected, shown) && from != fraction)
                        scale.BeginAnimation(ScaleTransform.ScaleXProperty,
                            new DoubleAnimation(from, fraction, TimeSpan.FromMilliseconds(Fluent.Motion.StateMs)) { FillBehavior = FillBehavior.Stop });
                    displayedProgress = fraction;
                }
                UpdateStatus(selected, snapshot, fraction);
            }

            if (showPrompt || !animate)
                SetOcrSectionVisible(progress, ref progressOpen, downloading, animate && promptOpen);
            SetOcrSectionVisible(prompt, ref promptOpen, showPrompt, animate);
            shown = selected;
        }

        void Changed()
        {
            if (Dispatcher.HasShutdownStarted) return;
            if (Dispatcher.CheckAccess()) RefreshVisibleModel();
            else Dispatcher.BeginInvoke(new Action(RefreshVisibleModel));
        }

        void RefreshVisibleModel()
        {
            if (panel.IsLoaded && panel.IsVisible) Refresh(animate: true);
        }

        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is not ComboBoxItem { Tag: string engine } || engine == _settings.Current.OcrEngine) return;
            _settings.Mutate(s => s.OcrEngine = engine);
            Refresh(animate: panel.IsVisible);
        };
        download.Click += async (_, _) =>
        {
            if (OcrModelComponent.For(_settings.Current.OcrEngine) is not { } model) return;
            if (model.Busy) model.Cancel();
            else await model.InstallAsync();
        };
        uninstall.Click += async (_, _) =>
        {
            if (OcrModelComponent.For(_settings.Current.OcrEngine) is { } model) await model.UninstallAsync();
        };
        panel.Loaded += (_, _) =>
        {
            foreach (var model in OcrModelComponent.All) model.Changed += Changed;
            Refresh(animate: false);
        };
        panel.Unloaded += (_, _) => { foreach (var model in OcrModelComponent.All) model.Changed -= Changed; };
        panel.IsVisibleChanged += (_, _) => Refresh(animate: false);
        Refresh(animate: false);
    }

    static void SetOcrSectionVisible(Border section, ref bool open, bool visible, bool animate)
    {
        var target = visible ? Visibility.Visible : Visibility.Collapsed;
        if (open == visible && (animate || (section.Visibility == target && !section.HasAnimatedProperties))) return;
        open = visible;
        if (animate)
        {
            if (visible) Fluent.Reveal(section, slidePx: 0);
            else Fluent.Conceal(section, slidePx: 0);
        }
        else
        {
            Fluent.RevealOpen(section);
            if (!visible)
            {
                section.Opacity = 0;
                section.Visibility = Visibility.Collapsed;
            }
        }
        section.IsHitTestVisible = visible;
        section.IsEnabled = visible;
    }
}
