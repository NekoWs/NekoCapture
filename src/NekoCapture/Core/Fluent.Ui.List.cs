using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace NekoCapture.Core;

/// <summary>使用统一焦点、选中和悬停令牌的虚拟化选择列表。</summary>
public static partial class Fluent
{
    /// <summary>接入可回收的列表项和应用的圆角模板。</summary>
    /// <param name="control">提供数据、条目内容和布局参数的列表。</param>
    /// <returns>支持键盘和滚动的选择列表。</returns>
    internal static ListBox Ui(ListBox control)
    {
        ApplyKeyboardFocus(control);
        control.BorderThickness = new Thickness(0);
        control.Background = System.Windows.Media.Brushes.Transparent;
        ScrollViewer.SetCanContentScroll(control, true);
        ScrollViewer.SetVerticalScrollBarVisibility(control, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(control, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetVirtualizationMode(control, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(control, ScrollUnit.Pixel);
        // 系统模板在禁用期间会盖上一层白底。容器保持主题背景，列表项继续由虚拟化面板生成。
        control.Template = (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate TargetType="ListBox" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                      BorderThickness="{TemplateBinding BorderThickness}" SnapsToDevicePixels="True">
                <ScrollViewer Focusable="False" Padding="{TemplateBinding Padding}"
                              CanContentScroll="{TemplateBinding ScrollViewer.CanContentScroll}"
                              HorizontalScrollBarVisibility="{TemplateBinding ScrollViewer.HorizontalScrollBarVisibility}"
                              VerticalScrollBarVisibility="{TemplateBinding ScrollViewer.VerticalScrollBarVisibility}">
                  <ItemsPresenter/>
                </ScrollViewer>
              </Border>
            </ControlTemplate>
            """);
        control.ItemContainerStyle = (Style)XamlReader.Parse("""
            <Style TargetType="ListBoxItem" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
              <Setter Property="FocusVisualStyle" Value="{x:Null}"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="ListBoxItem">
                    <Border x:Name="Surface" Background="Transparent" CornerRadius="10"
                            BorderThickness="1" BorderBrush="Transparent" Margin="0,1" Padding="11,7">
                      <ContentPresenter/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsMouseOver" Value="True">
                        <Setter TargetName="Surface" Property="Background" Value="{DynamicResource ListHover}"/>
                      </Trigger>
                      <Trigger Property="IsSelected" Value="True">
                        <Setter TargetName="Surface" Property="Background" Value="{DynamicResource ListSelected}"/>
                      </Trigger>
                      <Trigger Property="IsKeyboardFocusWithin" Value="True">
                        <Setter TargetName="Surface" Property="BorderBrush" Value="{DynamicResource ListFocus}"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """);
        WireUiTheme(control, () =>
        {
            control.Resources["ListHover"] = Theme.RowHoverBrush.CloneCurrentValue();
            control.Resources["ListSelected"] = Theme.RowBgBrush.CloneCurrentValue();
            control.Resources["ListFocus"] = Theme.AccentBrush.CloneCurrentValue();
        });
        return control;
    }
}
