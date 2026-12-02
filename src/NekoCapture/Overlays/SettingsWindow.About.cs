using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NekoCapture.Core;
using NekoCapture.Services;
using NekoCapture.Updates;
using Trace = NekoCapture.Core.Trace;

namespace NekoCapture.Overlays;

/// <summary>关于页面展示产品版本、许可与项目链接。</summary>
public sealed partial class SettingsWindow
{
    private Button AboutButton(Str text, bool accent = false)
    {
        var button = Fluent.RoundButton(Loc.T(text), accent ? Theme.Accent : Theme.RowBg, Theme.Text, 12, false);
        button.Background = accent ? Theme.AccentBrush : Theme.RowBgBrush;
        button.Foreground = accent ? new SolidColorBrush(Fluent.OnAccentColor(Theme.Accent)) : Theme.TextBrush;
        if (accent) _repaint.Add(() => button.Foreground = new SolidColorBrush(Fluent.OnAccentColor(Theme.Accent)));
        Fluent.ChipHover(button);
        return button;
    }

    private void BuildAbout(StackPanel panel)
    {
        var product = new Grid { Margin = new Thickness(8, 12, 8, 22) };
        product.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        product.ColumnDefinitions.Add(new ColumnDefinition());
        for (int row = 0; row < 3; row++) product.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var mark = Fluent.Vector("product-mark", 28, new SolidColorBrush(Color.FromRgb(0x49, 0xC0, 0xF2)));
        mark.Margin = new Thickness(0, 0, 10, 0);
        mark.VerticalAlignment = VerticalAlignment.Center;
        product.Children.Add(mark);
        AddProductText(new TextBlock { Text = Loc.T(K.About.Product), FontSize = 25,
            FontWeight = FontWeights.SemiBold, Foreground = Theme.TextBrush }, 0);
        AddProductText(new TextBlock { Text = Loc.T(K.About.Description), Foreground = Theme.TextBrush,
            FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) }, 1);
        AddProductText(new TextBlock { Text = Loc.F(K.About.Version, UpdateService.CurrentVersion),
            Foreground = Theme.TextDimBrush, FontSize = 12, Margin = new Thickness(0, 5, 0, 0) }, 2);
        panel.Children.Add(product);
        panel.Children.Add(SettingsPageEntry("updates"));
        panel.Children.Add(SettingsPageEntry("project"));

        void AddProductText(TextBlock text, int row)
        {
            Grid.SetColumn(text, 1);
            Grid.SetRow(text, row);
            product.Children.Add(text);
        }
    }

    private void BuildAboutProject(StackPanel panel)
    {
        var links = new StackPanel();
        links.Children.Add(new TextBlock
        {
            Text = Loc.T(K.About.Project), FontSize = 13, FontWeight = FontWeights.SemiBold,
            Foreground = Theme.TextBrush, Margin = new Thickness(2, 0, 2, 8),
        });
        var status = UiNote(""); status.Margin = new Thickness(2, 8, 2, 0); status.Visibility = Visibility.Collapsed;
        void Link(Str text, string detail, string suffix)
        {
            var button = AboutButton(text);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Padding = new Thickness(12, 10, 12, 10);
            button.Margin = new Thickness(0, 3, 0, 3);
            var template = Fluent.RoundedButtonTemplate(false);
            template.VisualTree.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            template.VisualTree.FirstChild.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            button.Template = template;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = Loc.T(text), Foreground = Theme.TextBrush, FontSize = 13 });
            label.Children.Add(new TextBlock { Text = detail, Foreground = Theme.TextDimBrush, FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(label);
            var arrow = Fluent.Vector("external-link", 14, Theme.TextDimBrush);
            arrow.VerticalAlignment = VerticalAlignment.Center; arrow.Margin = new Thickness(14, 0, 0, 0);
            Grid.SetColumn(arrow, 1); row.Children.Add(arrow);
            button.Content = row;
            System.Windows.Automation.AutomationProperties.SetName(button, Loc.T(text));
            button.Click += async (_, _) =>
            {
                try
                {
                    await BackgroundWork.Run(() =>
                    {
                        using var process = Process.Start(new ProcessStartInfo("https://github.com/" + UpdateRelease.Repository + suffix) { UseShellExecute = true });
                        return true;
                    });
                    status.Visibility = Visibility.Collapsed;
                }
                catch (Exception ex) { Trace.Log("about link: " + ex.Message); status.Text = Loc.T(K.About.LinkFailed); status.Visibility = Visibility.Visible; }
            };
            links.Children.Add(button);
        }
        Link(K.About.Source, UpdateRelease.Repository, "");
        Link(K.About.OpenSourceLicense, Loc.T(K.About.License), "/blob/main/LICENSE");
        links.Children.Add(status);
        panel.Children.Add(AboutCard(links));
    }

    private static Border AboutCard(FrameworkElement content)
    {
        var card = new Border
        {
            Background = Theme.CardBgBrush, BorderBrush = Theme.StrokeBrush, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(16), Child = content,
        };
        StyleSettingsCard(card); return card;
    }
}
