using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using NekoCapture.Core;
using NekoCapture.Native;
using NekoCapture.Overlays;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestSettingsInput()
    {
        var settings = SettingsService.Shared ?? new SettingsService();
        int previous = settings.Current.DelayCaptureSeconds;
        var window = new SettingsWindow(settings, animateEntrance: false);
        using var source = new HwndSource(new HwndSourceParameters("Settings input test", 820, 660)
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = (int)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW),
        });
        try
        {
            settings.Mutate(values => values.DelayCaptureSeconds = 1);
            window.Build("selection");
            var root = (FrameworkElement)window.Content;
            window.Content = null;
            source.RootVisual = root;
            RenderIcons(root, 820, 660);
            var delay = VisualChildren(root).OfType<ComboBox>().Single(combo => Equals(combo.Tag, "settings-duration-delay"));
            AwaitFrame(() => delay.IsLoaded);
            Require(delay.Template.FindName("PART_EditableTextBox", delay) is TextBox actualInput
                && InputMethod.GetIsInputMethodEnabled(actualInput), "The actual editable field must allow IME input.");
            // 保留 ComboBox 的输入事件，不创建单独的弹出窗口。
            delay.Template = new ControlTemplate(typeof(ComboBox))
                { VisualTree = new FrameworkElementFactory(typeof(TextBox), "PART_EditableTextBox") };
            delay.ApplyTemplate();
            var editor = (TextBox)delay.Template.FindName("PART_EditableTextBox", delay);

            delay.IsDropDownOpen = true;
            Require(delay.IsDropDownOpen, "The hidden combo must enter its open state.");
            delay.Text = "7";
            Require(PreviewKey(editor, Key.Escape), "Escape must be consumed by the numeric field.");
            DrainSettingsInput(source.Dispatcher);
            Require(!delay.IsDropDownOpen && delay.Text == "1" && settings.Current.DelayCaptureSeconds == 1,
                $"Escape must discard typed text without saving it. Open={delay.IsDropDownOpen}, text={delay.Text}, saved={settings.Current.DelayCaptureSeconds}.");

            delay.IsDropDownOpen = true;
            Require(PreviewKey(editor, Key.Enter) && !delay.IsDropDownOpen,
                "Native ComboBox navigation must receive Enter for the highlighted candidate.");
            delay.SelectedItem = delay.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, 3.0));
            DrainSettingsInput(source.Dispatcher);
            Require(delay.Text == "3" && settings.Current.DelayCaptureSeconds == 3,
                "The candidate selected after closing must be the saved value.");

            delay.IsDropDownOpen = true;
            delay.Text = "7";
            PreviewKey(editor, Key.PageUp);
            Require(PreviewKey(editor, Key.Enter) && !delay.IsDropDownOpen,
                "Browsing the preset list must give Enter to the highlighted candidate even with draft text.");
            DrainSettingsInput(source.Dispatcher);
            Require(delay.Text == "3" && settings.Current.DelayCaptureSeconds == 3,
                "Accepting the already selected candidate must discard the draft even without a SelectionChanged event.");

            delay.SelectedItem = delay.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, 5.0));
            Require(PreviewKey(editor, Key.Escape), "Escape must cancel a candidate queued for numeric synchronization.");
            DrainSettingsInput(source.Dispatcher);
            Require(delay.Text == "3" && settings.Current.DelayCaptureSeconds == 3,
                "A cancelled queued candidate must leave the saved number and text intact.");

            delay.IsDropDownOpen = true;
            delay.Text = "7";
            Require(PreviewKey(editor, Key.Enter), "Enter must accept custom text typed with the list open.");
            DrainSettingsInput(source.Dispatcher);
            Require(!delay.IsDropDownOpen && delay.Text == "7" && settings.Current.DelayCaptureSeconds == 7,
                "Accepting custom text must save it even when a preset list is open.");

            delay.IsDropDownOpen = true;
            var numberComposition = new TextComposition(InputManager.Current, editor, "");
            SendComposition(editor, numberComposition, TextCompositionManager.PreviewTextInputStartEvent);
            editor.Text = "8";
            CheckNumberComposition("8", Key.Enter);
            SendComposition(editor, numberComposition, TextCompositionManager.PreviewTextInputUpdateEvent);
            editor.Text = "9";
            CheckNumberComposition("9", Key.Escape);
            CheckNumberComposition("9", Key.Down);
            SendComposition(editor, numberComposition, TextCompositionManager.PreviewTextInputEvent);
            Require(PreviewKey(editor, Key.Enter), "Enter must accept the text after numeric composition completes.");
            DrainSettingsInput(source.Dispatcher);
            Require(!delay.IsDropDownOpen && delay.Text == "9" && settings.Current.DelayCaptureSeconds == 9,
                "The completed numeric input must be saved by Enter.");

            delay.Text = "１２．０ 秒";
            Require(PreviewKey(editor, Key.Enter), "Full-width numeric input must commit with Enter.");
            DrainSettingsInput(source.Dispatcher);
            Require(delay.Text == "12" && settings.Current.DelayCaptureSeconds == 12,
                "Full-width digits and punctuation must be interpreted after composition without altering the draft.");
            var search = VisualChildren(root).OfType<TextBox>().Single(field =>
                AutomationProperties.GetName(field) == Loc.T(K.SettingsNavigation.Search));
            search.Text = "ＯＣＲ";
            Require(window.SearchTarget(0) is Button && search.Text == "ＯＣＲ",
                "Full-width Latin letters should find OCR settings without rewriting the entered text.");
            search.Text = "OCR";
            var composition = new TextComposition(InputManager.Current, search, "");
            SendComposition(search, composition, TextCompositionManager.PreviewTextInputStartEvent);
            Require(!PreviewKey(search, Key.Enter) && !PreviewKey(search, Key.Escape) && search.Text == "OCR"
                && window.SearchTarget(0) is Button, "Search must leave the composition's Enter and Escape to the input method.");
            SendComposition(search, composition, TextCompositionManager.PreviewTextInputEvent);
            Require(PreviewKey(search, Key.Escape) && search.Text.Length == 0 && window.SearchTarget(0) == null,
                "Search Escape must clear the query once composition ends.");

            string[] actions = ["first", "second"];
            var chain = new SettingsWindow.ChainEditor(() => actions, _ => [], values => actions = values, nodeLabel: name => name);
            RenderIcons(chain.Root, 600, 100);
            var remove = VisualChildren(chain.Root).OfType<Button>().First(button =>
                AutomationProperties.GetName(button) == Loc.T(K.Settings.DeleteAction));
            Require(remove.Focusable && remove.IsTabStop, "Deleting an action must be available from the tab sequence.");
            remove.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(actions.SequenceEqual(new[] { "second" }), "Activating the delete button must remove its action only.");

            void CheckNumberComposition(string draft, Key key)
            {
                Require(!PreviewKey(editor, key), $"Numeric composition must leave {key} to the editor during preview.");
                bool? handledAtEditor = null;
                KeyEventHandler readHandled = (_, e) => handledAtEditor = e.Handled;
                editor.AddHandler(Keyboard.KeyDownEvent, readHandled, handledEventsToo: true);
                try
                {
                    bool handledAfterBubbling = RaiseSettingsKey(editor, key, Keyboard.KeyDownEvent);
                    Require(handledAtEditor == handledAfterBubbling,
                        $"Numeric composition must leave the editor's handling of {key} intact during bubbling.");
                }
                finally { editor.RemoveHandler(Keyboard.KeyDownEvent, readHandled); }
                DrainSettingsInput(source.Dispatcher);
                Require(delay.IsDropDownOpen && editor.Text == draft && settings.Current.DelayCaptureSeconds == 7,
                    $"{key} during composition must preserve the list, draft and saved value.");
            }
        }
        finally
        {
            source.RootVisual = null;
            window.Close();
            settings.Mutate(values => values.DelayCaptureSeconds = previous);
        }

        bool PreviewKey(UIElement element, Key key) => RaiseSettingsKey(element, key, Keyboard.PreviewKeyDownEvent);

        bool RaiseSettingsKey(UIElement element, Key key, RoutedEvent routedEvent)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
                { RoutedEvent = routedEvent };
            element.RaiseEvent(args);
            return args.Handled;
        }

        static void SendComposition(UIElement element, TextComposition composition, RoutedEvent routedEvent)
            => element.RaiseEvent(new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition) { RoutedEvent = routedEvent });
    }

    private static void DrainSettingsInput(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }
}
