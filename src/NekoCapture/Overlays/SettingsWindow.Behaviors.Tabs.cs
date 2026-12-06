using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using NekoCapture.Core;

namespace NekoCapture.Overlays;

/// <summary>行为与事件出口的页签导航。</summary>
public sealed partial class SettingsWindow
{
    void UpdateBehaviorTab(TabControl tabs, int index)
    {
        if (tabs.SelectedIndex == index) return;
        _behaviorTabSync = true;
        try { tabs.SelectedIndex = index; }
        finally { _behaviorTabSync = false; }
    }

    (Border Rail, TabControl Tabs) BehaviorTabs(IEnumerable<(string Label, Action Select)> entries, int selected)
    {
        var choices = entries.ToArray();
        var tabs = new TabControl { BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Left, FontSize = 12.5 };
        tabs.Template = (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate TargetType="TabControl"
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Grid>
                <Grid x:Name="selectionLayer" IsHitTestVisible="False"/>
                <ItemsPresenter KeyboardNavigation.DirectionalNavigation="Contained"/>
              </Grid>
            </ControlTemplate>
            """);
        var panel = new FrameworkElementFactory(typeof(WrapPanel));
        tabs.ItemsPanel = new ItemsPanelTemplate(panel);
        tabs.ItemContainerStyle = BehaviorTabStyle();
        foreach (var choice in choices) tabs.Items.Add(new TabItem { Header = choice.Label });
        tabs.SelectedIndex = Math.Clamp(selected, -1, choices.Length - 1);
        int active = tabs.SelectedIndex;
        var indicator = new SelectionHighlight(10) { Fill = new SolidColorBrush(Fluent.TabSelectionColor) };
        tabs.Loaded += (_, _) => MoveBehaviorIndicator(tabs, indicator, animate: false);
        tabs.LayoutUpdated += (_, _) => MoveBehaviorIndicator(tabs, indicator, indicator.IsMoving);
        tabs.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource != tabs || tabs.SelectedIndex < 0) return;
            int next = tabs.SelectedIndex;
            if (next == active) return;
            active = next;
            MoveBehaviorIndicator(tabs, indicator, animate: true);
            if (!_behaviorTabSync) choices[next].Select();
        };
        return (Fluent.TabRailFrame(tabs), tabs);
    }

    static void MoveBehaviorIndicator(TabControl tabs, SelectionHighlight indicator, bool animate)
    {
        if (!tabs.IsLoaded || tabs.SelectedItem is not TabItem selected || selected.ActualWidth <= 0
            || tabs.Template.FindName("selectionLayer", tabs) is not Grid layer) return;
        if (!layer.Children.Contains(indicator)) layer.Children.Add(indicator);
        var at = selected.TranslatePoint(new Point(), layer);
        indicator.MoveTo(new Rect(at, selected.RenderSize), animate);
    }

    static Style BehaviorTabStyle()
    {
        int ms = SystemParameters.ClientAreaAnimation ? Fluent.Motion.HoverMs : 0;
        string duration = TimeSpan.FromMilliseconds(ms).ToString("c", CultureInfo.InvariantCulture);
        Color backing = Theme.NavBg;
        Color selected = Fluent.TabSelectionColor;
        return (Style)XamlReader.Parse($$"""
            <Style TargetType="TabItem" xmlns:motion="{{Fluent.Motion.ElegantXamlNamespace}}"
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Setter Property="Padding" Value="10,0"/>
              <Setter Property="Height" Value="30"/>
              <Setter Property="Margin" Value="1"/>
              <Setter Property="Cursor" Value="Hand"/>
              <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
              <Setter Property="Foreground" Value="{{Fluent.InkOn(backing, Theme.TextDim)}}"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="TabItem">
                    <Grid Background="Transparent">
                      <Border x:Name="hover" CornerRadius="10" Background="{{Fluent.TabHoverColor}}" Opacity="0"/>
                      <ContentPresenter x:Name="label" ContentSource="Header" Margin="{TemplateBinding Padding}"
                          HorizontalAlignment="Center" VerticalAlignment="Center" TextElement.FontWeight="SemiBold"
                          TextElement.Foreground="{TemplateBinding Foreground}"/>
                      <Border x:Name="focus" CornerRadius="9" BorderBrush="{{Theme.Accent}}" BorderThickness="1.5"
                              Margin="1" IsHitTestVisible="False" Opacity="0"/>
                    </Grid>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsMouseOver" Value="True">
                        <Setter TargetName="label" Property="TextElement.Foreground" Value="{{Theme.Text}}"/>
                        <Trigger.EnterActions><BeginStoryboard><Storyboard>
                          <DoubleAnimation Storyboard.TargetName="hover" Storyboard.TargetProperty="Opacity" To="1" Duration="{{duration}}">
                            <DoubleAnimation.EasingFunction><motion:ElegantEase/></DoubleAnimation.EasingFunction>
                          </DoubleAnimation>
                        </Storyboard></BeginStoryboard></Trigger.EnterActions>
                        <Trigger.ExitActions><BeginStoryboard><Storyboard>
                          <DoubleAnimation Storyboard.TargetName="hover" Storyboard.TargetProperty="Opacity" To="0" Duration="{{duration}}">
                            <DoubleAnimation.EasingFunction><motion:ElegantEase/></DoubleAnimation.EasingFunction>
                          </DoubleAnimation>
                        </Storyboard></BeginStoryboard></Trigger.ExitActions>
                      </Trigger>
                      <Trigger Property="IsSelected" Value="True">
                        <Setter TargetName="label" Property="TextElement.Foreground" Value="{{Fluent.AccentTextOn(selected)}}"/>
                      </Trigger>
                      <Trigger Property="IsKeyboardFocused" Value="True">
                        <Setter TargetName="focus" Property="Opacity" Value="1"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """);
    }
}
