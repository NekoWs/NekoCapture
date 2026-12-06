using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

        TestOcrFullText(new OcrOutcome(OcrStatus.Success, "AB CD\nXYZ") { Image = image, Lines = lines });
    }

    static void TestOcrFullText(OcrOutcome document)
    {
        string? copiedText = null;
        var window = new OcrResultWindow(document, null, text =>
        {
            copiedText = text;
            return Task.FromResult(true);
        });
        try
        {
            var root = (FrameworkElement)window.Content;
            var imagePane = VisualChildren(root).OfType<ScrollViewer>().Single(scroll => scroll.Content is OcrImageView);
            var textPane = VisualChildren(root).OfType<TextBox>().Single();
            foreach (var size in new[] { new Size(430, 300), new Size(960, 600) })
            {
                root.Measure(size);
                root.Arrange(new Rect(size));
                var imageBounds = imagePane.TransformToAncestor(root).TransformBounds(new Rect(imagePane.RenderSize));
                var textBounds = textPane.TransformToAncestor(root).TransformBounds(new Rect(textPane.RenderSize));
                Require(imageBounds.Right < textBounds.Left && textBounds.Right <= size.Width
                    && textBounds.Width > 100 && textBounds.Height > 100,
                    $"Both OCR panes must fit side by side at {size.Width}×{size.Height}.");
            }

            Require(textPane.Text == document.Text && textPane.IsReadOnly && textPane.TextWrapping == TextWrapping.Wrap
                && textPane.VerticalScrollBarVisibility == ScrollBarVisibility.Auto,
                "The text pane must display all recognized lines in a read-only, scrolling field.");
            Require(!ApplicationCommands.Copy.CanExecute(null, textPane), "Copy must be disabled before selecting text.");
            textPane.Select(3, 2);
            Require(ApplicationCommands.Copy.CanExecute(null, textPane), "Copy must be available after selecting text.");
            // 产品的预览处理缺失时，在原生文本框执行复制前终止路由。
            CommandManager.AddPreviewExecutedHandler(textPane, (_, e) => e.Handled = true);
            ApplicationCommands.Copy.Execute(null, textPane);
            Require(copiedText == "CD", "The text pane copy command must pass only the selected text to the clipboard writer.");

            var menuItems = textPane.ContextMenu.Items.OfType<MenuItem>().ToArray();
            Require(menuItems.Any(item => item.Command == ApplicationCommands.Copy && item.CommandTarget == textPane)
                && menuItems.Any(item => item.Command == ApplicationCommands.SelectAll && item.CommandTarget == textPane),
                "The mouse menu must route Copy and Select All to the text pane.");
        }
        finally { window.Close(); }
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
