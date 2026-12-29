using System.IO;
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
    static void TestShortcutInput()
    {
        var settings = SettingsService.Shared ?? new SettingsService();
        var original = settings.Current.Gestures;
        bool paused = HotkeyManager.Paused;
        string language = Loc.IsEnglish ? Loc.PrefEn : Loc.PrefZh;
        try
        {
            HotkeyManager.Paused = false;
            using (var outer = HotkeyManager.PauseForInput())
            using (var inner = HotkeyManager.PauseForInput())
            {
                outer.Dispose();
                outer.Dispose();
                Require(!HotkeyManager.Paused && HotkeyManager.GestureInputPaused
                    && TrayService.PauseMenuCommand(new GestureConfig { Enabled = false }) == (K.Tray.PauseKeys, "pause", false),
                    "A temporary input guard must not change the manual pause or release an overlapping guard.");
                HotkeyManager.Paused = true;
            }
            Require(HotkeyManager.GestureInputPaused && TrayService.PauseMenuCommand(new GestureConfig { Enabled = false })
                == (K.Tray.ResumeKeys, "play", true), "The last input guard must retain a manual pause and allow resuming it.");
            HotkeyManager.Paused = false;
            Require(!HotkeyManager.GestureInputPaused, "Manual resume failed.");
            foreach (var locale in new[] { Loc.PrefZh, Loc.PrefEn })
            {
                Loc.Apply(locale);
                Theme.Apply(locale == Loc.PrefZh ? "light" : "dark", "");
                settings.Mutate(s => s.Gestures = GestureConfig.CreateCurrentDefaults());
                TestShortcutField(settings, locale);
            }
        }
        finally
        {
            settings.Mutate(s => s.Gestures = original);
            HotkeyManager.Paused = paused;
            Loc.Apply(language);
            settings.Current.ApplyPalette();
        }
    }

    private static void TestShortcutField(SettingsService settings, string locale)
    {
        var window = new SettingsWindow(settings, animateEntrance: false);
        using var source = new HwndSource(new HwndSourceParameters("Shortcut input test", 700, 460)
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
        });
        try
        {
            window.Build("hotkeys");
            var root = (FrameworkElement)window.Content;
            window.Content = null;
            source.RootVisual = root;
            RenderIcons(root, 700, 460);
            AwaitFrame(() => root.IsLoaded);
            var config = settings.Current.Gestures;
            var binding = config.Bindings.Single(b => b.Id == "preset.dual.still");
            var entry = VisualChildren(root).OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "trigger:" + binding.Id);
            Click(entry);
            RenderIcons(root, 700, 460);
            var box = VisualChildren(root).OfType<ChordCaptureBox>().Single(b => b.IsVisible);
            var indicator = VisualChildren(root).OfType<StackPanel>().Single(row => Equals(row.Tag, "settings-pause-indicator"));
            Button ByTag(string tag) => VisualChildren(root).OfType<Button>().Single(b => Equals(b.Tag, tag));
            void Preview(Key key)
            {
                var input = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                box.RaiseEvent(input);
                Require(input.Handled, $"The shortcut field must consume {key}.");
            }
            string original = binding.Chord;
            box.BeginCapture();
            Require(HotkeyManager.GestureInputPaused && indicator.Visibility == Visibility.Collapsed &&
                TrayService.PauseMenuCommand(config) == (K.Tray.PauseKeys, "pause", true),
                "Listening for a new chord must not show the manual resume action.");
            HotkeyManager.Paused = true;
            WaitForQuietWindow();
            var image = RenderIcons(root, 700, 460);
            BgraImage.SavePng(BgraImage.FromSource(image)!, Path.Combine(_output, $"ux-chord-{locale}.png"));
            var clear = ByTag("clear-chord");
            Require(indicator.IsVisible && ByTag("settings-resume").IsEnabled && clear.IsVisible
                && clear.TranslatePoint(new Point(clear.ActualWidth, 0), box).X <= box.ActualWidth,
                "The pause banner and explicit clear action must fit the shortcut details.");
            Require(HotkeyManager.CaptureSink!(0x1b, true, GestureCore.ModifierKeys.None, 0), "Escape must be captured.");
            AwaitFrame(() => !box.Capturing);
            Require(binding.Chord == original && box.Chord == original && HotkeyManager.Paused && indicator.IsVisible
                && config.ActivePreset == BehaviorPresets.Dual, "Escape must retain the preset, chord and manual pause.");
            Click(ByTag("settings-resume"));
            Require(indicator.Visibility == Visibility.Collapsed && !HotkeyManager.GestureInputPaused,
                "The title bar must restore global shortcuts and hide the banner.");
            box.BeginCapture();
            HotkeyManager.CaptureSink!(0x45, true, GestureCore.ModifierKeys.None, 1);
            Preview(Key.Escape);
            box.BeginCapture();
            DrainSettingsInput(source.Dispatcher);
            Require(box.Capturing && binding.Chord == original && HotkeyManager.CaptureSink != null,
                "A queued key from a cancelled capture must not overwrite the next capture.");
            Click(ByTag("clear-chord"));
            Require(binding.Chord.Length == 0 && !box.Capturing && !HotkeyManager.GestureInputPaused,
                "The clear button must remove only the key and end input.");
            box.BeginCapture();
            Preview(Key.Delete);
            Require(binding.Chord.Length > 0 && binding.Chord == box.Chord, "Delete must be assignable during recording.");
            Preview(Key.Delete);
            Require(binding.Chord.Length == 0 && config.Bindings.Contains(binding) && config.RunnableFlow(binding)
                && !HotkeyManager.GestureInputPaused && HotkeyManager.CaptureSink == null,
                "Clearing a focused binding must preserve the behavior and release input.");
            Require(new WindowInteropHelper(window).Handle == IntPtr.Zero && !Win32.IsWindowVisible(source.Handle),
                "Shortcut checks must not expose a window.");
        }
        finally
        {
            source.RootVisual = null;
            window.Close();
        }
    }
}
