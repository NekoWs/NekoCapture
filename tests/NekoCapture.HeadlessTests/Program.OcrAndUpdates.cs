using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NekoCapture.Core;
using NekoCapture.Overlays;
using NekoCapture.Services;
using NekoCapture.Updates;

namespace NekoCapture.HeadlessTests;

/// <summary>用合成文字框与更新状态验证交互和布局。</summary>
static partial class Program
{
    static void TestOcrSelection()
    {
        OcrLineInfo[] lines =
        [
            new("AB CD", [new("AB", new Rect(20, 20, 20, 14), 0), new("CD", new Rect(75, 20, 20, 14), 3)], 0, new Point()),
            new("XYZ", [new("XYZ", new Rect(20, 60, 30, 14), 0)], 0, new Point()),
        ];
        var image = BgraImage.ToSource(Frame(160, 110, 0));
        var view = new OcrImageView(new OcrOutcome(OcrStatus.Success, "AB CD\nXYZ") { Image = image, Lines = lines });

        Require(view.BeginPointerSelection(new Point(5, 25), false, 1), "Leading image whitespace must start selection.");
        view.EndPointerSelection(new Point(120, 25));
        Require(view.SelectedText == "AB CD", "A drag across the line must select it from both outside edges.");

        view.BeginPointerSelection(new Point(47, 25), false, 1);
        view.MovePointerSelection(new Point(120, 25));
        view.EndPointerSelection(new Point(120, 25));
        Require(view.SelectedText == " CD", "A drag from the gap must start at the adjacent word boundary.");

        view.BeginPointerSelection(new Point(140, 65), false, 1);
        view.EndPointerSelection(new Point(1, 25));
        Require(view.SelectedText == "AB CD\nXYZ", "A reverse drag spanning lines must retain reading order.");

        view.BeginPointerSelection(new Point(5, 25), false, 1);
        view.EndPointerSelection(new Point(5, 25));
        Require(view.SelectedLength == 0, "Clicking empty image space must not select a nearby word.");

        view.BeginPointerSelection(new Point(28, 25), false, 1);
        view.EndPointerSelection(new Point(28, 25));
        Require(view.SelectedText == "AB", "Clicking recognized text must still select the word.");

        view.BeginPointerSelection(new Point(41, 25), false, 1);
        view.EndPointerSelection(new Point(41, 25));
        Require(view.SelectedLength == 0, "Whitespace immediately beside a word must still act as an endpoint.");

        view.BeginPointerSelection(new Point(28, 25), false, 2);
        view.BeginPointerSelection(new Point(120, 25), true, 1);
        view.EndPointerSelection(new Point(120, 25));
        Require(view.SelectedText == "AB CD", "Shift with a blank endpoint must extend the existing selection.");

        var center = new Point(45, 35);
        var rotate = new System.Windows.Media.RotateTransform(25, center.X, center.Y);
        var tilted = new OcrImageView(new OcrOutcome(OcrStatus.Success, "AB CD")
        {
            Image = image,
            Lines = [lines[0] with { Angle = 25, Center = center }],
        });
        tilted.BeginPointerSelection(rotate.Transform(new Point(5, 25)), false, 1);
        tilted.EndPointerSelection(rotate.Transform(new Point(120, 25)));
        Require(tilted.SelectedText == "AB CD", "Blank endpoints must follow the orientation of a rotated text line.");

        var unicode = new OcrSelection(new OcrOutcome(OcrStatus.Success, "界🐱a\u0301") { Image = image }, () => { });
        unicode.View.SelectAll();
        unicode.HandleKey(ModifierKeys.Shift, Key.Left);
        Require(unicode.View.SelectedText == "界🐱", "A combining character must be removed in one step.");
        unicode.HandleKey(ModifierKeys.Shift, Key.Left);
        Require(unicode.View.SelectedText == "界", "A surrogate pair must not be split.");
        unicode.HandleKey(ModifierKeys.Shift, Key.Right);
        Require(unicode.View.SelectedText == "界🐱", "Extending a selection must include the entire character.");

        TestOcrFullText(new OcrOutcome(OcrStatus.Success, "AB CD\nXYZ") { Image = image, Lines = lines });
    }

    static void TestOcrFullText(OcrOutcome document)
    {
        string? copiedText = null;
        int copies = 0;
        TaskCompletionSource<bool>? pending = null;
        bool exit = false, accept = true;
        var selection = new OcrSelection(new OcrOutcome(OcrStatus.Empty, "") { Image = document.Image },
            () => exit = true, copyText: text =>
        {
            copies++;
            copiedText = text;
            return pending?.Task ?? Task.FromResult(accept);
        });
        var toolbar = selection.Toolbar;
        toolbar.Measure(new Size(720, 48));
        toolbar.Arrange(new Rect(toolbar.DesiredSize));
        Button ButtonFor(Str name) => VisualChildren(toolbar).OfType<Button>().Single(b => AutomationProperties.GetName(b) == Loc.T(name));
        void Click(Str name) => ButtonFor(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Status(Str name) => VisualChildren(toolbar).OfType<TextBlock>().Any(t => t.Text == Loc.T(name));
        var copyAll = ButtonFor(K.Capture.CopyAll);
        var busy = VisualChildren(toolbar).OfType<ProgressBar>().Single();
        var view = selection.View;
        view.SetDisplaySize(new Size(320, 220));
        selection.HandleKey(ModifierKeys.Control, Key.A);
        selection.HandleKey(ModifierKeys.Control, Key.C);
        Require(copiedText == null && busy.IsIndeterminate && !copyAll.IsEnabled && !ButtonFor(K.Common.SelectAll).IsEnabled
            && !ButtonFor(K.OcrResult.ToggleText).IsEnabled && Status(K.OcrResult.Recognizing) && view.ContextMenu == null,
            "The busy toolbar must prevent selection and clipboard access until the words are ready.");
        selection.Complete(document with { Image = null });
        Require(ReferenceEquals(view, selection.View) && view.Width == 320 && view.Height == 220
            && !busy.IsIndeterminate && busy.Visibility == Visibility.Collapsed && view.ContextMenu != null
            && copyAll.IsEnabled && copyAll.Height >= 36 && Status(K.OcrResult.DragToSelect),
            "Completing recognition must keep the zoomed view and enable the existing toolbar.");
        Require(selection.TextPane.Visibility == Visibility.Collapsed && !ButtonFor(K.Capture.CopySelection).IsEnabled,
            "The initial overlay must leave the whole image available and disable copying an empty selection.");
        Click(K.Capture.CopyAll);
        Require(copiedText == document.Text && Status(K.Common.Copied) && copyAll.Background == Theme.SuccessBrush
            && copyAll.Content is Grid done && done.Children.OfType<SvgIcon>().Single().Icon == "check",
            "Copy all must confirm the complete OCR text on the triggering button.");
        Click(K.OcrResult.ToggleText);
        var textPane = VisualChildren(selection.TextPane).OfType<TextBox>().Single();
        Require(textPane.Text == document.Text && textPane.IsReadOnly && textPane.TextWrapping == TextWrapping.Wrap
            && textPane.VerticalScrollBarVisibility == ScrollBarVisibility.Auto,
            "The text pane must display all recognized lines in a read-only, scrolling field.");
        Require(!ApplicationCommands.Copy.CanExecute(null, textPane), "Copy must be disabled before selecting text.");
        textPane.Select(3, 2);
        Require(ApplicationCommands.Copy.CanExecute(null, textPane) && selection.View.SelectedText == "CD",
            "The text box must select the same characters on the image.");
        // 产品的预览处理缺失时，在原生文本框执行复制前终止路由。
        CommandManager.AddPreviewExecutedHandler(textPane, (_, e) => e.Handled = true);
        ApplicationCommands.Copy.Execute(null, textPane);
        Require(copiedText == "CD", "The text pane copy command must pass only the selected text to the clipboard writer.");
        var menuItems = textPane.ContextMenu.Items.OfType<MenuItem>().ToArray();
        Require(menuItems.Any(item => item.Command == ApplicationCommands.Copy && item.CommandTarget == textPane)
            && menuItems.Any(item => item.Command == ApplicationCommands.SelectAll && item.CommandTarget == textPane),
            "The mouse menu must route Copy and Select All to the text pane.");
        selection.View.SelectRange(9, 6);
        Require(textPane.SelectedText == "XYZ", "A reverse selection on the second line must mirror into the text pane.");
        accept = false;
        Click(K.Capture.CopySelection);
        Require(copiedText == "XYZ" && Status(K.OcrResult.CopyFailed) && !Status(K.Common.Copied)
            && ButtonFor(K.Capture.CopySelection).Background == Theme.DangerBrush
            && Equals(copyAll.Content, Loc.T(K.Capture.CopyAll)),
            "A rejected copy must report the failure without showing a success indicator.");
        accept = true;
        Click(K.Common.SelectAll);
        Require(selection.HandleKey(ModifierKeys.Control, Key.C) && copiedText == document.Text, "Ctrl+C must copy selected text.");
        int completeCount = copies;
        Require(selection.HandleKey(ModifierKeys.Control, Key.C, repeat: true) && copies == completeCount,
            "A held Ctrl+C must not start another copy after the first one has completed.");
        var previousContext = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(toolbar.Dispatcher));
            int initial = copies;
            var slow = pending = new TaskCompletionSource<bool>();
            for (int i = 0; i < 20; i++) selection.HandleKey(ModifierKeys.Control, Key.C);
            Click(K.Capture.CopyAll);
            AwaitFrame(() => Status(K.OcrResult.Copying));
            Require(copies == initial + 1, "Repeated shortcut and button input must share the pending OCR copy.");
            selection.View.SelectRange(0, 2);
            pending = null;
            Click(K.Capture.CopySelection);
            Require(copiedText == "AB" && copies == initial + 2 && Status(K.Common.Copied),
                "A new OCR selection must allow a new copy while the previous request is pending.");
            slow.SetResult(false);
            toolbar.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Require(Status(K.Common.Copied) && !Status(K.OcrResult.CopyFailed),
                "A late copy failure must not replace feedback on a new selection.");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
        selection.HandleKey(ModifierKeys.None, Key.Escape);
        Require(!exit && !ButtonFor(K.Capture.CopySelection).IsEnabled && textPane.SelectionLength == 0,
            "Escape must clear both selections first.");
        selection.HandleKey(ModifierKeys.None, Key.Escape);
        Require(!exit && selection.TextPane.Visibility == Visibility.Collapsed, "Escape must collapse full text next.");
        selection.HandleKey(ModifierKeys.None, Key.Escape);
        Require(exit, "Escape without a selection or pane must dismiss the overlay.");
    }

    static void TestUpdateCardLayout()
    {
        string language = Loc.IsEnglish ? Loc.PrefEn : Loc.PrefZh;
        try
        {
            foreach (string alternate in new[] { Loc.PrefZh, Loc.PrefEn })
            {
                Loc.Apply(alternate);
                var view = new SettingsWindow.UpdateCardView((text, _) =>
                    Fluent.Ui(new Button { Content = Loc.T(text), Padding = new Thickness(12, 6, 12, 6) }));
                var release = new UpdateRelease("9.0.0", "setup.exe", 5 * 1048576, "");
                double Height(UpdateStage stage, UpdateRelease? version = null, long downloaded = 0)
                {
                    view.Render(stage, version, downloaded, busy: stage is UpdateStage.Checking or UpdateStage.Downloading, animate: true);
                    view.UpdateLayout();
                    view.Measure(new Size(430, double.PositiveInfinity));
                    view.Arrange(new Rect(0, 0, 430, view.DesiredSize.Height));
                    view.UpdateLayout();
                    return view.DesiredSize.Height;
                }

                double idle = Height(UpdateStage.Idle);
                double checking = Height(UpdateStage.Checking);
                Require(checking > idle, $"The first check must reveal its status. Idle={idle}, checking={checking}.");
                Require(Math.Abs(Height(UpdateStage.Current) - checking) < 0.5,
                    "Checking and up-to-date states must use the same single-line height.");
                Require(Math.Abs(Height(UpdateStage.Checking) - checking) < 0.5
                    && Math.Abs(Height(UpdateStage.CheckFailed) - checking) < 0.5,
                    "Repeating the check or showing its error must retain the status height.");
                Require(Height(UpdateStage.Available, release) > checking, "An offered update must make room for actions.");
                double downloading = Height(UpdateStage.Downloading, release, 1024);
                Require(Math.Abs(Height(UpdateStage.Downloading, release, 3 * 1048576) - downloading) < 0.5,
                    "Progress updates must preserve the download layout.");
                Require(Math.Abs(Height(UpdateStage.Idle) - idle) < 0.5, "Returning to idle must clear status and actions.");
            }
        }
        finally { Loc.Apply(language); }
    }
}
