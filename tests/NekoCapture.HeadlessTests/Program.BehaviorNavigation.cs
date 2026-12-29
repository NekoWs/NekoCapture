using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using NekoCapture.Core;
using NekoCapture.Native;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestBehaviorNavigation()
    {
        var settings = SettingsService.Shared ?? new SettingsService();
        var saved = settings.Current.Gestures;
        var config = GestureConfig.CreateCurrentDefaults();
        var first = config.Graph.Flow("preset.dual.capture")!;
        var select = config.Graph.Node(first.Steps.Single())!;
        var still = config.Graph.Node(select.Branches[BehaviorPorts.Still].First())!;
        var record = config.Graph.Node(select.Branches[BehaviorPorts.Record].First())!;
        // 同一节点沿两个事件到达，路径按钮需要随所在事件重建。
        select.Branches[BehaviorPorts.Failed].Add(still.Id);
        settings.Mutate(value => value.Gestures = config);
        var window = new SettingsWindow(settings, animateEntrance: false);
        using var source = new HwndSource(new HwndSourceParameters("Behavior editor test", 700, 460)
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
        });
        try
        {
            window.Build("behaviors");
            var root = (FrameworkElement)window.Content;
            window.Content = null;
            source.RootVisual = root;
            void Arrange()
            {
                root.Measure(new Size(700, 460));
                root.Arrange(new Rect(0, 0, 700, 460));
                root.UpdateLayout();
            }
            Arrange();
            AwaitFrame(() => root.IsLoaded);
            T Find<T>(string tag) where T : FrameworkElement =>
                VisualChildren(root).OfType<T>().Single(control => control.IsVisible && Equals(control.Tag, tag));
            void ClickTagged(string tag)
            {
                var button = Find<Button>(tag);
                Require(button.IsEnabled, $"Expected to be able to click {tag}.");
                Click(button);
                Arrange();
            }
            void WaitForContent()
            {
                AwaitFrame(() => VisualChildren(Find<StackPanel>("flow")).OfType<StackPanel>()
                    .Where(p => p.IsVisible && p.Children.Count > 0).All(p => p.Opacity > 0.99));
                Arrange();
            }
            var entry = VisualChildren(root).OfType<Button>().Single(b => b.IsVisible &&
                AutomationProperties.GetAutomationId(b) == "behavior:" + first.Id);
            Click(entry);
            Arrange();
            WaitForContent();
            var ports = Find<TabControl>("behavior-ports");
            ClickTagged("behavior-toggle-options");
            var options = Find<Border>("behavior-selection-options");
            AwaitFrame(() => options.Opacity == 1 && options.ActualHeight > 0 &&
                options.TranslatePoint(new Point(0, options.ActualHeight), root).Y <= root.ActualHeight);
            ClickTagged("behavior-toggle-options");
            AwaitFrame(() => options.Visibility == Visibility.Collapsed);
            void Select(string port)
            {
                ports.SelectedItem = ports.Items.OfType<TabItem>().Single(tab => Equals(tab.Tag, port));
                Arrange();
            }
            Select(BehaviorPorts.Record);
            Select(BehaviorPorts.Failed);
            Select(BehaviorPorts.Still);
            WaitForContent();
            ClickTagged("behavior-quick:" + GestureActions.CopyLast);
            Require(select.Branches[BehaviorPorts.Still].Count == 3 && select.Branches[BehaviorPorts.Record].Count == 1
                && select.Branches[BehaviorPorts.Failed].Count == 1, "Quick edits must only modify the active event.");
            ClickTagged("behavior-undo");
            WaitForContent();
            ClickTagged("behavior-map");
            void JumpShared(int at, Str expected)
            {
                var targets = VisualChildren(root).OfType<Button>().Where(b => b.IsVisible && Equals(b.Tag, "behavior-jump:" + still.Id)).ToArray();
                Require(targets.Length == 2, "The sequence view must include both uses of a shared step.");
                Click(targets[at]);
                Arrange();
                WaitForContent();
                var notes = VisualChildren(Find<StackPanel>("flow")).OfType<TextBlock>().Where(text => text.IsVisible).ToArray();
                Require(notes.Any(n => n.Text == Loc.T(K.Behaviors.SharedAction)) &&
                    notes.Any(n => n.Text.Contains(Loc.T(expected))), "A shared step needs both a warning and the correct event label.");
            }
            JumpShared(0, K.Triggers.AfterStillChoice);
            ClickTagged("behavior-map");
            JumpShared(1, K.Hotkeys.OnFailure);
            ClickTagged("behavior-map");
            ClickTagged("behavior-jump:" + record.Id);
            WaitForContent();
            var current = Find<TabControl>("behavior-ports");
            var scroller = VisualChildren(root).OfType<ScrollViewer>().Single(s => AutomationProperties.GetAutomationId(s) == "SettingsContent");
            AwaitFrame(() => scroller.VerticalOffset > 0 && current.TranslatePoint(new Point(), scroller).Y < scroller.ActualHeight);
            Require(((TabItem)current.SelectedItem).Tag as string == BehaviorPorts.Done, "Recording should open its stop actions.");
            var nested = Find<StackPanel>("behavior-steps:" + record.Id);
            var editor = VisualChildren(nested).OfType<Border>().Single(b => Equals(b.Tag, "behavior-step:0"));
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent };
            editor.RaiseEvent(key);
            Arrange();
            WaitForContent();
            Require(key.Handled && ((TabItem)Find<TabControl>("behavior-ports").SelectedItem).Tag as string == BehaviorPorts.Saved,
                "Enter on a focused step must open its own event list.");
            TextBox search = VisualChildren(root).OfType<TextBox>().Single(field =>
                AutomationProperties.GetName(field) == Loc.T(K.SettingsNavigation.Search));
            void JumpFromSearch(string query, string id, string tag)
            {
                search.Text = query;
                Arrange();
                ClickTagged("search:flow:" + id);
                WaitForContent();
                var button = Find<Button>(tag);
                bool Visible() => button.TranslatePoint(new Point(), scroller).Y >= 0
                    && button.TranslatePoint(new Point(0, button.ActualHeight), scroller).Y <= scroller.ViewportHeight;
                WaitForQuietWindow();
                Arrange();
                var image = RenderIcons(root, 700, 460);
                BgraImage.SavePng(BgraImage.FromSource(image)!, System.IO.Path.Combine(_output, $"ux-narrow-{id}.png"));
                Require(Visible(), $"A search jump must reveal {tag} after the title finishes animating.");
            }
            JumpFromSearch("截图后自动复制", "preset.dual.still", "behavior-quick:" + GestureActions.CopyLast);
            var editId = record.Branches[BehaviorPorts.Done].Single();
            JumpFromSearch("录制后自动保存", "preset.dual.record", "behavior-follow:" + editId);
            Require(new WindowInteropHelper(window).Handle == IntPtr.Zero && !Win32.IsWindowVisible(source.Handle),
                "Behavior navigation must stay on the isolated test desktop.");
        }
        finally
        {
            source.RootVisual = null;
            window.Close();
            settings.Mutate(value => value.Gestures = saved);
        }
    }
}
