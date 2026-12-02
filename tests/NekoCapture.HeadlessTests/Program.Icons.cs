using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Overlays;

namespace NekoCapture.HeadlessTests;

/// <summary>验证内嵌 SVG 在小尺寸下的实际绘制及公共模板接线。</summary>
static partial class Program
{
    static void TestSvgIcons()
    {
        using var source = typeof(SvgIcon).Assembly.GetManifestResourceStream("NekoCapture.interface-icons.svg")
            ?? throw new InvalidOperationException("The SVG sprite is not embedded.");
        XNamespace svg = "http://www.w3.org/2000/svg";
        var ids = XDocument.Load(source).Descendants(svg + "symbol").Select(symbol => (string)symbol.Attribute("id")!).ToArray();
        Require(ids.Length == ids.Distinct().Count(), "Each SVG symbol must have its own stable ID.");
        foreach (string id in ids)
        {
            var icon = new SvgIcon { Icon = id, Size = 16, Foreground = Brushes.White };
            var image = RenderIcons(icon, 16, 16);
            var pixels = new byte[16 * 16 * 4];
            image.CopyPixels(pixels, 16 * 4, 0);
            Require(Enumerable.Range(0, 16 * 16).Count(i => pixels[i * 4 + 3] > 24) >= 3,
                $"SVG icon '{id}' should remain visible at 16 DIP.");
        }

        var combo = Fluent.Ui(new ComboBox());
        combo.ApplyTemplate();
        var toggle = (ToggleButton)combo.Template.FindName("dropToggle", combo);
        toggle.ApplyTemplate();
        Require(VisualChildren(toggle).OfType<SvgIcon>().Any(icon => icon.Icon == "chevron-down"),
            "The combo box template must draw the SVG chevron.");
        var check = Fluent.Ui(new CheckBox());
        check.ApplyTemplate();
        Require(check.Template.FindName("mark", check) is SvgIcon { Icon: "check" },
            "The check box template must draw the SVG check mark.");
        var menu = new MenuItem { Style = (Style)Fluent.MenuResources()[typeof(MenuItem)] };
        menu.ApplyTemplate();
        Require(menu.Template.FindName("chk", menu) is SvgIcon { Icon: "check" }
            && menu.Template.FindName("arrow", menu) is SvgIcon { Icon: "chevron-right" },
            "Menu checks and submenu arrows must be SVG symbols.");

        TestEditorIconStates();
        WriteIconPreview(ids, dark: false);
        WriteIconPreview(ids, dark: true);
    }

    static void TestEditorIconStates()
    {
        var bounds = new RectI(0, 0, 320, 180);
        var sequence = new CapturedSequence
        {
            Region = bounds, MonitorBounds = bounds, Fps = 25,
            Frames = new[] { Frame(320, 180, 0), Frame(320, 180, 40) },
        };
        var editor = new EditorWindow(SettingsService.Shared ?? new SettingsService(), sequence);
        try
        {
            var root = (FrameworkElement)editor.Content;
            RenderIcons(root, 1000, 660);
            var drawn = VisualChildren(root).OfType<SvgIcon>().Select(icon => icon.Icon).ToHashSet();
            Require(ToolCatalog.Tools.All(tool => drawn.Contains(tool.Icon)), "The editor must use the tool catalog SVGs.");
            Require(new[] { "rewind-second", "previous-frame", "play", "next-frame", "forward-second" }.All(drawn.Contains),
                "Timeline buttons must have distinct transport SVGs.");
            var play = VisualChildren(root).OfType<Button>().Single(button => button.Content is SvgIcon { Icon: "play" });
            var symbol = (SvgIcon)play.Content;
            play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, play));
            Require(ReferenceEquals(play.Content, symbol) && symbol.Icon == "pause", "Playback must reuse the icon when showing Pause.");
            play.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, play));
            Require(symbol.Icon == "play", "Pausing must restore the Play icon.");
        }
        finally { editor.Close(); }
    }

    static RenderTargetBitmap RenderIcons(FrameworkElement visual, int width, int height)
    {
        var size = new Size(width, height);
        visual.Measure(size);
        visual.Arrange(new Rect(size));
        visual.UpdateLayout();
        var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        return image;
    }

    static void WriteIconPreview(string[] ids, bool dark)
    {
        var ink = dark ? Brushes.WhiteSmoke : Brushes.Black;
        var grid = new UniformGrid { Columns = 7,
            Background = dark ? new SolidColorBrush(Color.FromRgb(36, 39, 44)) : Brushes.WhiteSmoke };
        foreach (string id in ids)
        {
            var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var icons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            icons.Children.Add(new SvgIcon { Icon = id, Size = 16, Foreground = ink, VerticalAlignment = VerticalAlignment.Center });
            icons.Children.Add(new SvgIcon { Icon = id, Size = 24, Foreground = ink, Margin = new Thickness(10, 0, 0, 0) });
            panel.Children.Add(icons);
            panel.Children.Add(new TextBlock { Text = id, Foreground = ink, TextAlignment = TextAlignment.Center,
                FontSize = 11, Margin = new Thickness(0, 6, 0, 0) });
            grid.Children.Add(panel);
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(RenderIcons(grid, 840, 60 * ((ids.Length + 6) / 7))));
        using var file = File.Create(Path.Combine(_output, dark ? "svg-icons-dark.png" : "svg-icons-light.png"));
        encoder.Save(file);
    }
}
