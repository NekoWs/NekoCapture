using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void CheckHistoryRemoval(SettingsService settings)
    {
        string lang = Loc.IsEnglish ? "en" : "zh";
        string directory = Path.Combine(_output, "remove-history-" + lang);
        var history = new CaptureHistory(directory, 3, 2);
        history.AddStill(HistoryFrame(160, 0), true).GetAwaiter().GetResult();
        var target = history.Entries.Single();
        string descriptor = Path.Combine(directory, target.Id.ToString("N") + ".json");
        string media = Path.Combine(directory, target.Id.ToString("N") + ".png");
        using (var locked = new FileStream(descriptor, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Require(!history.RemoveAsync(target).GetAwaiter().GetResult() && File.Exists(media) && history.Entries.Single() == target,
                "A locked history entry must remain intact.");
        }
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var window = new CaptureHistoryWindow(history, settings, _ => Task.FromResult(true));
        try
        {
            var root = (DockPanel)window.Content;
            root.Background = Theme.WindowBgSolidBrush;
            var before = RenderIcons(root, 590, 360);
            var list = HistoryVisual<ListBox>(root)!;
            Button Action(Str text) => VisualChildren(root).OfType<Button>()
                .Single(button => Equals(button.Content, Loc.T(text)) && button.Visibility == Visibility.Visible);
            var remove = Action(K.History.Remove);
            var prompt = VisualChildren(root).OfType<StackPanel>().Single(p => Equals(p.Tag, "history-removal"));
            Click(remove);
            Require(prompt.Visibility == Visibility.Visible && !list.IsEnabled && File.Exists(descriptor),
                "Removal must wait for confirmation before touching the selected item.");
            var picture = RenderIcons(root, 590, 360);
            BgraImage.SavePng(BgraImage.FromSource(picture)!, Path.Combine(_output, $"ux-history-confirm-{lang}.png"));
            var sample = new Int32Rect(50, 204, 1, 1);
            byte[] active = new byte[4], inactive = new byte[4];
            before.CopyPixels(sample, active, 4, 0);
            picture.CopyPixels(sample, inactive, 4, 0);
            Require(active.SequenceEqual(inactive), "Disabling the history list must preserve the theme background.");
            Click(Action(K.Common.Cancel));
            Require(prompt.Visibility == Visibility.Collapsed && list.IsEnabled && history.Entries.Single() == target,
                "Cancelling must keep both the history entry and selection.");
            Click(remove);
            history.AddStill(HistoryFrame(200, 0), true).GetAwaiter().GetResult();
            AwaitFrame(() => list.Items.Count == 2);
            var other = history.Entries.Single(item => item != target);
            Require(prompt.Visibility == Visibility.Visible && !list.IsEnabled, "A concurrent capture must not redirect the removal.");
            Click(Action(K.History.Confirm));
            AwaitFrame(() => list.Items.Count == 1 && list.IsEnabled && remove.IsEnabled);
            Require(!File.Exists(descriptor) && !File.Exists(media) && history.Entries.Single() == other
                && history.ReadStill(other).Bgra[3] == 200 && !history.RemoveAsync(target).GetAwaiter().GetResult(),
                "Only the confirmed history item may be removed, even after reordering or a repeated request.");
            Click(remove);
            Click(Action(K.History.Confirm));
            AwaitFrame(() => list.Items.Count == 0 && list.IsEnabled);
            Require(remove.Visibility == Visibility.Collapsed && !Directory.EnumerateFiles(directory).Any(),
                "Removing the last item must restore the empty view.");
        }
        finally
        {
            window.CloseImmediately();
            SynchronizationContext.SetSynchronizationContext(context);
        }
        var frames = new[] { HistoryFrame(130, 0), HistoryFrame(210, 40) };
        history.AddVideo(HistorySequence(frames)).GetAwaiter().GetResult();
        var recording = history.Entries.Single();
        var session = history.ReadVideo(recording, CancellationToken.None);
        using var lease = (IDisposable)session.Frames;
        Require(history.RemoveAsync(recording).GetAwaiter().GetResult() && history.Entries.Count == 0
            && session.Frames[1].Bgra.SequenceEqual(frames[1].Bgra),
            "Removing a recording must preserve an editor's existing frame lease.");
    }
}
