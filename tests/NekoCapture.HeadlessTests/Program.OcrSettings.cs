using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using NekoCapture.Core;
using NekoCapture.Native;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestOcrSettings()
    {
        var settings = SettingsService.Shared ?? new SettingsService();
        string originalEngine = settings.Current.OcrEngine;
        var window = new SettingsWindow(settings, animateEntrance: false);
        using var source = new HwndSource(new HwndSourceParameters("OCR settings layout test", 700, 530)
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
        });
        try
        {
            settings.Mutate(current => current.OcrEngine = OcrService.SmallEngine);
            window.Build("ocr");
            var root = (FrameworkElement)window.Content;
            window.Content = null;
            source.RootVisual = root;
            root.UpdateLayout();
            var page = VisualChildren(root).OfType<StackPanel>().Single(panel => Equals(panel.Tag, "ocr"));
            var content = VisualChildren(page).OfType<StackPanel>().Single(panel => Equals(panel.Tag, "ocr-model-download"));
            var prompt = (Border)content.Parent;
            var statusRow = (Grid)content.Children[0];
            var status = statusRow.Children.OfType<TextBlock>().Single();
            var download = statusRow.Children.OfType<Button>().Single();
            var progress = (Border)content.Children[1];
            var delete = VisualChildren(page).OfType<Grid>().Single(grid => Equals(grid.Tag, "ocr-model-delete-host"));
            var combo = VisualChildren(page).OfType<ComboBox>().Single();

            AssertMissingModel();
            combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, OcrService.MediumEngine));
            AssertMissingModel();
            Require(status.Text.Contains(Loc.T(K.Ocr.MediumEngine))
                && ReferenceEquals(statusRow.Children.OfType<Button>().Single(), download),
                "Switching between missing models must update the prompt and keep the download button.");

            combo.SelectedIndex = 0;
            Require(prompt.HasAnimatedProperties, "Leaving the download prompt must animate its collapse.");
            combo.SelectedIndex = 2;
            Click(Tab(K.SettingsNavigation.Editing));
            AwaitFrame(() => !page.IsVisible);
            Click(Tab(K.SettingsNavigation.Recognition));
            AwaitFrame(() => page.IsVisible);
            root.UpdateLayout();
            AssertMissingModel();

            var model = OcrModelComponent.Medium;
            bool cancelled = false;
            Exception? startError = null;
            void CancelBeforeDownload()
            {
                if (model.CurrentProgress.Phase != OcrComponentPhase.Connecting) return;
                try
                {
                    AwaitFrame(() => progress.ActualHeight > 0 && !progress.HasAnimatedProperties);
                    Require(Equals(download.Content, Loc.T(K.Common.Cancel)), "The active install must expose Cancel.");
                    Click(download);
                    cancelled = true;
                }
                catch (Exception error) { startError = error; }
                finally { model.Cancel(); }
            }

            model.Changed += CancelBeforeDownload;
            try { Click(download); }
            finally { model.Changed -= CancelBeforeDownload; }
            if (startError != null) throw startError;
            Require(cancelled && model.CurrentProgress.Phase == OcrComponentPhase.Cancelled
                && Equals(download.Content, Loc.T(K.Common.DownloadAndInstall))
                && progress.Visibility == Visibility.Visible && progress.HasAnimatedProperties,
                "Cancelling must restore the download action while the progress row animates out.");
            AwaitFrame(() => progress.Visibility == Visibility.Collapsed);
            AssertMissingModel();

            combo.SelectedIndex = 0;
            AwaitFrame(() => prompt.Visibility == Visibility.Collapsed);
            root.UpdateLayout();
            Require(prompt.DesiredSize.Height == 0 && delete.DesiredSize.Width == 0,
                "The system engine must leave no space for download or uninstall controls.");

            void AssertMissingModel()
            {
                Require(download.IsVisible && download.IsEnabled && Equals(download.Content, Loc.T(K.Common.DownloadAndInstall))
                    && prompt.Opacity == 1 && !prompt.HasAnimatedProperties && !statusRow.HasAnimatedProperties,
                    "A missing model must show a settled download button.");
                Require(delete.Visibility == Visibility.Collapsed && progress.Visibility == Visibility.Collapsed,
                    "A missing model must leave no space for uninstall or download progress.");
            }

            Button Tab(Str name) => VisualChildren(root).OfType<Button>().Single(button =>
                Equals(button.Tag, "settings-tab") && AutomationProperties.GetName(button) == Loc.T(name));
        }
        finally
        {
            source.RootVisual = null;
            window.Close();
            settings.Mutate(current => current.OcrEngine = originalEngine);
        }
    }
}
