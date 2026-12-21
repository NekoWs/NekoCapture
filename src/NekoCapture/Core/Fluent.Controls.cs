// Fluent partial：控件工厂——图标按钮、自绘标题栏、滑杆、开关、工具按钮选中态、芯片/小按钮。
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NekoCapture.Core;

/// <summary>Fluent 工厂的控件 partial：图标按钮、自绘标题栏、滑杆、开关、悬停反馈。
/// 产出的控件不带任何 x:Name，调用方自行挂事件；全部成员须在 UI 线程调用。</summary>
public static partial class Fluent
{
    #region 图标按钮：悬停淡入圆角高亮 + 按下回缩

    /// <summary>图标按钮：字形即内容，悬停淡入圆角高亮、按下回缩、松手弹性弹回。</summary>
    /// <param name="glyph">Segoe Fluent Icons 的 PUA 字形（选型须经 GlyphProbe 实测，不可心算）。</param>
    /// <param name="tip">悬停提示文案。</param>
    /// <param name="size">宽高（逻辑像素），按钮为正方形。</param>
    /// <param name="fontSize">字形字号。</param>
    /// <param name="fg">字形颜色；null = 主题正文色。</param>
    /// <returns>不可聚焦（Focusable=false）的按钮，不会抢走画布焦点。</returns>
    public static Button IconButton(string glyph, string tip, double size, double fontSize = 15, Brush? fg = null)
    {
        var button = CreateIconButton(glyph, tip, size, fg);
        button.FontFamily = IconFont;
        button.FontSize = fontSize;
        return button;
    }

    /// <summary>创建带悬停和按压动画的 SVG 图标按钮。</summary>
    /// <param name="icon">SVG 符号标识。</param>
    /// <param name="tip">按钮说明。</param>
    /// <param name="size">按钮边长，单位为 DIP。</param>
    /// <param name="iconSize">图标画布边长，单位为 DIP。</param>
    /// <param name="foreground">指定笔色，空值使用主题正文色。</param>
    /// <returns>可直接用于工具条的图标按钮。</returns>
    internal static Button VectorButton(string icon, string tip, double size, double iconSize = 15, Brush? foreground = null)
    {
        var button = CreateIconButton(Vector(icon, iconSize), tip, size, foreground);
        System.Windows.Automation.AutomationProperties.SetName(button, tip);
        return button;
    }

    private static Button CreateIconButton(object content, string tip, double size, Brush? foreground)
    {
        var b = new Button
        {
            Content = content,
            Focusable = false,
            ToolTip = tip,
            Width = size,
            Height = size,
            Margin = new Thickness(2),
            Foreground = foreground ?? Theme.TextBrush,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            Template = IconButtonTemplate(),
            RenderTransformOrigin = new Point(0.5, 0.5),
        };
        b.RenderTransform = new ScaleTransform(1, 1);
        // 悬停轻微放大，按下回缩，松手平滑回到悬停尺寸。
        b.MouseEnter += (_, _) => AnimateScale(b, 1.08, Motion.HoverMs);
        b.PreviewMouseLeftButtonDown += (_, _) => AnimateScale(b, 0.9, Motion.PressMs);
        b.MouseUp += (_, _) => AnimateScale(b, 1.08, Motion.SpringMs);
        b.MouseLeave += (_, _) => AnimateScale(b, 1, Motion.QuickMs);
        ApplyKeyboardFocus(b);
        return b;
    }


    static void AnimateScale(UIElement el, double to, int ms)
    {
        if (el.RenderTransform is not ScaleTransform st) return;
        var dur = new Duration(TimeSpan.FromMilliseconds(ms));
        var ef = Motion.ElegantEase();
        foreach (var p in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
        {
            var a = new DoubleAnimation(to, dur) { EasingFunction = ef };
            a.Freeze();
            st.BeginAnimation(p, a);
        }
    }

    /// <summary>图标按钮的模板：底色由 TemplateBinding 透传，悬停高亮平滑淡入，按下时使用按压底色。</summary>
    /// <returns>已 Seal 的可复用 ControlTemplate；每次调用重新解析 XAML 得到新实例。</returns>
    public static ControlTemplate IconButtonTemplate()
    {
        string hover = TimeSpan.FromMilliseconds(Motion.HoverMs).ToString("c");
        string exit = TimeSpan.FromMilliseconds(Motion.QuickMs).ToString("c");
        string xaml = $"""
            <ControlTemplate TargetType="Button"
                             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                             xmlns:motion="{Motion.ElegantXamlNamespace}">
              <Grid>
                <Border x:Name="bd" CornerRadius="7" Background="TBD"/>
                <Border x:Name="ho" CornerRadius="7" Background="{Hex(Theme.Hover)}" Opacity="0"/>
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
              </Grid>
              <ControlTemplate.Triggers>
                <EventTrigger RoutedEvent="UIElement.MouseEnter">
                  <BeginStoryboard><Storyboard>
                    <DoubleAnimation Storyboard.TargetName="ho" Storyboard.TargetProperty="Opacity"
                                     To="1" Duration="{hover}"><DoubleAnimation.EasingFunction><motion:ElegantEase/></DoubleAnimation.EasingFunction></DoubleAnimation>
                  </Storyboard></BeginStoryboard>
                </EventTrigger>
                <EventTrigger RoutedEvent="UIElement.MouseLeave">
                  <BeginStoryboard><Storyboard>
                    <DoubleAnimation Storyboard.TargetName="ho" Storyboard.TargetProperty="Opacity"
                                     To="0" Duration="{exit}"><DoubleAnimation.EasingFunction><motion:ElegantEase EasingMode="EaseInOut"/></DoubleAnimation.EasingFunction></DoubleAnimation>
                  </Storyboard></BeginStoryboard>
                </EventTrigger>
                <Trigger Property="IsPressed" Value="True">
                  <Setter TargetName="ho" Property="Background" Value="PRESSCLR"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """;
        xaml = xaml.Replace("PRESSCLR", Hex(Theme.Press)).Replace("TBD", "{TemplateBinding Background}");
        var tpl = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        tpl.Seal();
        return tpl;
    }
    #endregion

    #region 自绘标题栏：CardBg 条带 + 原生拖窗区

    /// <summary>标题栏高度（逻辑像素）：既是条带高度，也是 <see cref="InstallCaptionDrag"/> 默认的可拖条带。</summary>
    public const double TitleBarHeight = 36;

    /// <summary>构建自绘标题栏：ChromeBg 条带 + 图标 + 标题 + 关闭按钮。
    /// 设置窗与帮助窗共用同一件——全盘 UI 对齐同一套密度与视觉语言。
    /// 标题栏用 ChromeBg 而不是卡片底：它是窗口的檐口，比正文区暗一档，正文卡片才浮得起来。</summary>
    /// <param name="glyph">左侧图标的 PUA 字形，取 Accent 色。</param>
    /// <param name="title">标题文字。</param>
    /// <param name="closeTip">关闭按钮的悬停提示，由调用方取好词再传进来——本文件与安装器共用，不认识语言。</param>
    /// <returns>条带 Border 与关闭按钮；条带须再经 <see cref="InstallCaptionDrag"/> 才成为原生拖窗区。</returns>
    public static (Border bar, Button close) TitleBar(string glyph, string title, string closeTip)
    {
        var icon = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 15, Foreground = Theme.AccentBrush };
        return BuildTitleBar(icon, title, IconButton("\uE711", closeTip, 32, 14), out _);
    }

    /// <summary>创建带 SVG 标题图标和关闭按钮的窗口标题栏。</summary>
    /// <param name="icon">标题图标的 SVG 标识。</param>
    /// <param name="title">窗口标题。</param>
    /// <param name="closeTip">关闭按钮说明。</param>
    /// <returns>标题栏与关闭按钮。</returns>
    internal static (Border bar, Button close) VectorTitleBar(string icon, string title, string closeTip) =>
        VectorTitleBar(icon, title, closeTip, out _, out _);

    /// <summary>创建标题栏并提供可单独着色的图标和文字，供配色预览使用。</summary>
    /// <param name="icon">标题图标的 SVG 标识。</param>
    /// <param name="title">窗口标题。</param>
    /// <param name="closeTip">关闭按钮说明。</param>
    /// <param name="titleIcon">标题图标控件。</param>
    /// <param name="titleLabel">与入场动画共享的标题文字控件。</param>
    /// <returns>标题栏与关闭按钮。</returns>
    internal static (Border bar, Button close) VectorTitleBar(string icon, string title, string closeTip,
        out SvgIcon titleIcon, out TextBlock titleLabel)
    {
        titleIcon = Vector(icon, 16, Theme.AccentBrush);
        return BuildTitleBar(titleIcon, title, VectorButton("close", closeTip, 32, 15), out titleLabel);
    }

    private static (Border bar, Button close) BuildTitleBar(FrameworkElement icon, string title, Button close,
        out TextBlock titleLabel)
    {
        var bar = new Border
        {
            Height = TitleBarHeight,
            Background = Theme.ChromeBgBrush,
            CornerRadius = new CornerRadius(11, 11, 0, 0),
            Padding = new Thickness(14, 0, 6, 0),
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 9, 0);
        grid.Children.Add(icon);
        titleLabel = new TextBlock
        {
            Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold,
            Foreground = Theme.TextBrush, VerticalAlignment = VerticalAlignment.Center,
        };
        var titleHost = RollingTitle.WithEntrance(titleLabel);
        titleHost.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(titleHost, 1);
        grid.Children.Add(titleHost);
        // 关闭按钮上下各留一档：32 方的按钮加 2px 外边距正好等于 36 的条带高，悬停高亮会顶到条带上下沿。
        // 收窄到 28 并居中，高亮块四周留出空隙，与 Windows 标题栏按钮的留白一致。
        close.Height = 28;
        close.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(close, 2);
        grid.Children.Add(close);
        bar.Child = grid;
        return (bar, close);
    }

    /// <summary>把窗口顶部 barHeight 条带设为原生 HTCAPTION 拖窗区（OS 模态移动：位移 1:1、贴边吸附/多屏语义免费）；
    /// 关闭按钮矩形让位给 WPF 命中。内部自挂 SourceInitialized，调用方无需关心时机。</summary>
    /// <param name="w">目标窗口。已加载则立即挂钩，否则等 SourceInitialized。</param>
    /// <param name="closeBtn">要从拖窗区挖掉的按钮；不可见时不挖（整条都可拖）。</param>
    /// <param name="barHeight">可拖条带高度（逻辑像素），内部按 DPI 换算成物理像素比较。</param>
    public static void InstallCaptionDrag(Window w, Button closeBtn, double barHeight = TitleBarHeight)
    {
        void Hook()
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.AddHook((h, msg, wp, lp, ref handled) =>
            {
                const int WM_NCHITTEST = 0x0084, HTCAPTION = 2;
                if (msg != WM_NCHITTEST) return IntPtr.Zero;
                int px = (short)((long)lp & 0xFFFF), py = (short)((long)lp >> 16);
                if (!Native.Win32.GetWindowRect(h, out var rc)) return IntPtr.Zero;
                if (px < rc.Left || px >= rc.Right || py < rc.Top || py >= rc.Bottom) return IntPtr.Zero;
                var src = PresentationSource.FromVisual(w)?.CompositionTarget;
                double scale = src == null ? 1.0 : src.TransformToDevice.M11;
                if ((py - rc.Top) >= barHeight * scale) return IntPtr.Zero; // 标题栏以下交回 WPF
                if (closeBtn.IsVisible)
                {
                    var o = closeBtn.PointToScreen(new Point(0, 0)); // 设备像素
                    var size = new Size(closeBtn.ActualWidth * scale, closeBtn.ActualHeight * scale);
                    if (px >= o.X && px < o.X + size.Width && py >= o.Y && py < o.Y + size.Height) return IntPtr.Zero;
                }
                handled = true;
                return new IntPtr(HTCAPTION);
            });
        }
        if (w.IsLoaded) Hook(); else w.SourceInitialized += (_, _) => Hook();
    }
    #endregion

    #region 无边框浮窗外壳：不抢焦点 + 置顶 + 按内容自适应

    /// <summary>无边框浮窗的公共外壳：原生无边框 + 不抢焦点 + 不占任务栏 + 置顶 + 不可调尺寸 + 按内容自适应 + 透明底。
    /// 不抢焦点是刻意的——浮窗出现时目标窗口必须继续接收键盘与滚轮，否则用户正在操作的界面会断。</summary>
    /// <param name="w">待配置的浮窗；属性按固定顺序赋值，<c>BorderlessNative</c> 必须最先。</param>
    public static void BorderlessOverlay(Window w)
    {
        BorderlessNative(w, resizeBorder: 0);
        w.ShowActivated = false;
        w.ShowInTaskbar = false;
        w.Topmost = true;
        w.WindowStyle = WindowStyle.None;
        w.ResizeMode = ResizeMode.NoResize;
        w.SizeToContent = SizeToContent.WidthAndHeight;
        w.Background = Brushes.Transparent;
    }
    #endregion

    #region 滑杆：细轨道 + 圆形滑块（悬停放大、光晕）

    /// <summary>细轨道 + 圆形滑块的滑杆样式，配色取主题默认（TrackBg / Accent）。</summary>
    /// <param name="sl">待美化的滑杆；Template 被整体替换。</param>
    public static void StyleSlider(Slider sl) => StyleSlider(sl, Theme.TrackBg, Theme.Accent);

    /// <summary>打开弹层且「本次按压的抬起不关板」：
    /// StaysOpen=false 会把打开后第一次全局抬起当"点了外面"，按下即开板 → 抬手秒关，永远点不进弹层。
    /// 先 StaysOpen=true 开板，下一次抬起再武装自动关闭。
    /// 双钩子（handledEventsToo）：开板按压必在宿主窗；抬起落点要么宿主窗（窗钩子命中→解除，
    /// 之后点外面即关）要么弹层（弹层独立 HWND，其子树钩子命中→解除，抬手进板即常驻可操作）。
    /// 一次性、谁先命中谁摘双钩。</summary>
    /// <param name="pop">要打开的弹层；Child 不能为空。</param>
    /// <param name="hostEl">开板按压所在的宿主元素，钩子挂在它及其子树上。</param>
    public static void OpenPopSticky(Popup pop, UIElement hostEl)
    {
        pop.StaysOpen = true;
        OpenPopup(pop);
        var popEl = (UIElement)pop.Child;
        System.Windows.Input.MouseButtonEventHandler up = null!;
        up = (_, _) =>
        {
            hostEl.RemoveHandler(System.Windows.Input.Mouse.PreviewMouseUpEvent, up);
            popEl.RemoveHandler(System.Windows.Input.Mouse.PreviewMouseUpEvent, up);
            pop.StaysOpen = false;
        };
        hostEl.AddHandler(System.Windows.Input.Mouse.PreviewMouseUpEvent, up, true);
        popEl.AddHandler(System.Windows.Input.Mouse.PreviewMouseUpEvent, up, true);
    }

    /// <summary>打开弹层，使用主题统一的内容淡入。</summary>
    /// <param name="pop">具有现成内容的弹层。</param>
    internal static void OpenPopup(Popup pop)
    {
        if (pop.IsOpen) return;
        pop.PopupAnimation = PopupAnimation.None;
        if (pop.Child is { } content)
        {
            content.BeginAnimation(UIElement.OpacityProperty, null);
            if (SystemParameters.ClientAreaAnimation)
            {
                var clock = new DoubleAnimation(0, content.Opacity, TimeSpan.FromMilliseconds(Motion.EnterMs))
                { EasingFunction = Motion.ElegantEase(), FillBehavior = FillBehavior.Stop }.CreateClock();
                content.ApplyAnimationClock(UIElement.OpacityProperty, clock);
                StartMotionClock(clock);
            }
        }
        pop.IsOpen = true;
    }

    /// <summary>细轨道 + 圆形滑块的滑杆样式，配色由调用方指定（如滑杆底色与强调色不同于主题默认时）。</summary>
    /// <param name="sl">待美化的滑杆；Template 被整体替换，Focusable 置 false 以免抢焦点。</param>
    /// <param name="trackColor">未填充段（轨道）底色。</param>
    /// <param name="accentColor">已填充段与滑块颜色。</param>
    public static void StyleSlider(Slider sl, Color trackColor, Color accentColor)
    {
        string track = Hex(trackColor), acc = Hex(accentColor);
        string enter = TimeSpan.FromMilliseconds(Motion.StateMs).ToString("c");
        string exit = TimeSpan.FromMilliseconds(Motion.HoverMs).ToString("c");
        string xaml = $"""
            <ControlTemplate TargetType="Slider"
                             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                             xmlns:motion="{Motion.ElegantXamlNamespace}">
              <Grid VerticalAlignment="Center" Height="26">
                <Border Height="3" CornerRadius="2" Background="{track}"/>
                <Track x:Name="PART_Track">
                  <Track.DecreaseRepeatButton>
                    <RepeatButton Focusable="False">
                      <RepeatButton.Template>
                        <ControlTemplate TargetType="RepeatButton">
                          <!-- 填充线延伸到宽 22 的滑块中心，与圆柄保持衔接。 -->
                          <Border Height="3" CornerRadius="2" Background="{acc}" Opacity="0.9" Margin="0,0,-11,0"/>
                        </ControlTemplate>
                      </RepeatButton.Template>
                    </RepeatButton>
                  </Track.DecreaseRepeatButton>
                  <Track.IncreaseRepeatButton>
                    <RepeatButton Focusable="False">
                      <RepeatButton.Template>
                        <ControlTemplate TargetType="RepeatButton">
                          <Border Background="Transparent"/>
                        </ControlTemplate>
                      </RepeatButton.Template>
                    </RepeatButton>
                  </Track.IncreaseRepeatButton>
                  <Track.Thumb>
                    <Thumb x:Name="th" Focusable="False">
                      <Thumb.Template>
                        <ControlTemplate TargetType="Thumb">
                          <Grid Width="22" Height="26">
                            <Ellipse x:Name="halo" Width="22" Height="22" HorizontalAlignment="Center" VerticalAlignment="Center" Fill="{acc}" Opacity="0"/>
                            <Ellipse x:Name="dot" Width="13" Height="13" HorizontalAlignment="Center" VerticalAlignment="Center" Fill="{acc}" Stroke="{track}" StrokeThickness="1"/>
                          </Grid>
                          <ControlTemplate.Triggers>
                            <Trigger Property="IsMouseOver" Value="True">
                              <Trigger.EnterActions>
                                <BeginStoryboard><Storyboard>
                                  <DoubleAnimation Storyboard.TargetName="dot" Storyboard.TargetProperty="Width" To="16" Duration="{enter}"><DoubleAnimation.EasingFunction><motion:ElegantEase/></DoubleAnimation.EasingFunction></DoubleAnimation>
                                  <DoubleAnimation Storyboard.TargetName="dot" Storyboard.TargetProperty="Height" To="16" Duration="{enter}"><DoubleAnimation.EasingFunction><motion:ElegantEase/></DoubleAnimation.EasingFunction></DoubleAnimation>
                                  <DoubleAnimation Storyboard.TargetName="halo" Storyboard.TargetProperty="Opacity" To="0.25" Duration="{enter}"><DoubleAnimation.EasingFunction><motion:ElegantEase/></DoubleAnimation.EasingFunction></DoubleAnimation>
                                </Storyboard></BeginStoryboard>
                              </Trigger.EnterActions>
                              <Trigger.ExitActions>
                                <BeginStoryboard><Storyboard>
                                  <DoubleAnimation Storyboard.TargetName="dot" Storyboard.TargetProperty="Width" To="13" Duration="{exit}"><DoubleAnimation.EasingFunction><motion:ElegantEase/></DoubleAnimation.EasingFunction></DoubleAnimation>
                                  <DoubleAnimation Storyboard.TargetName="dot" Storyboard.TargetProperty="Height" To="13" Duration="{exit}"><DoubleAnimation.EasingFunction><motion:ElegantEase/></DoubleAnimation.EasingFunction></DoubleAnimation>
                                  <DoubleAnimation Storyboard.TargetName="halo" Storyboard.TargetProperty="Opacity" To="0" Duration="{exit}"><DoubleAnimation.EasingFunction><motion:ElegantEase/></DoubleAnimation.EasingFunction></DoubleAnimation>
                                </Storyboard></BeginStoryboard>
                              </Trigger.ExitActions>
                            </Trigger>
                          </ControlTemplate.Triggers>
                        </ControlTemplate>
                      </Thumb.Template>
                    </Thumb>
                  </Track.Thumb>
                </Track>
              </Grid>
            </ControlTemplate>
            """;
        var tpl = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        tpl.Seal();
        sl.Template = tpl;
        sl.Height = 26;
    }
    #endregion

    #region 开关：滑钮平滑滑动 + 轨道渐变色

    /// <summary>开关的一次状态切换：滑钮平滑滑到目标位，轨道底色与描边同步淡变，
    /// 滑钮在开态的 accent 实底上反白、关态回到白色。</summary>
    /// <param name="knob">滑钮；无 RenderTransform 时本方法补一个 TranslateTransform。
    /// 底色是 <see cref="System.Windows.Shapes.Shape"/> 时本方法一并动画它的 Fill。</param>
    /// <param name="track">轨道；底色与描边必须是 SolidColorBrush 才会做颜色动画。</param>
    /// <param name="on">目标状态。</param>
    /// <param name="travel">滑钮行程（逻辑像素），由调用方按轨道宽与钮宽算出。</param>
    public static void SlideToggle(FrameworkElement knob, Border track, bool on, double travel)
    {
        if (knob.RenderTransform is not TranslateTransform)
            knob.RenderTransform = new TranslateTransform();
        var tt = (TranslateTransform)knob.RenderTransform;
        // 起点必须显式给：清掉动画后属性回落到基值，To-only 动画拿「当前值」当起点，而基值此刻
        // 已是目标位 → 起点即终点，滑钮瞬移。先取动画下的实时值，中途连点也从当下位置接着走。
        double from = tt.X, to = on ? travel : 0;
        tt.BeginAnimation(TranslateTransform.XProperty, null);
        tt.X = from;
        var anim = new DoubleAnimation(from, to, new Duration(TimeSpan.FromMilliseconds(Motion.StateMs)))
        {
            EasingFunction = Motion.ElegantEase(EasingMode.EaseInOut),
        };
        tt.BeginAnimation(TranslateTransform.XProperty, anim);
        if (track.Background is SolidColorBrush bgOld)
        {
            var bg = new SolidColorBrush(bgOld.Color);
            track.Background = bg;
            bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? Theme.Accent : Theme.TrackBg, TimeSpan.FromMilliseconds(Motion.StateMs))
            { EasingFunction = Motion.ElegantEase() });
        }
        if (track.BorderBrush is SolidColorBrush bbOld)
        {
            var bb = new SolidColorBrush(bbOld.Color);
            track.BorderBrush = bb;
            bb.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? Theme.Accent : Theme.Stroke, TimeSpan.FromMilliseconds(Motion.StateMs))
            { EasingFunction = Motion.ElegantEase() });
        }
        // 滑钮落在哪块底色上就反着走：开态轨道是 accent 实心，恒白滑钮压在浅色 accent 上只有 1.3:1，
        // 看着像没开；关态轨道是 TrackBg，滑钮保持白色。状态本身仍只靠轨道底色表达。
        if (knob is System.Windows.Shapes.Shape sh && sh.Fill is SolidColorBrush fillOld)
        {
            var fill = new SolidColorBrush(fillOld.Color);
            sh.Fill = fill;
            fill.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(on ? OnAccentColor(Theme.Accent) : Colors.White, TimeSpan.FromMilliseconds(Motion.StateMs))
                { EasingFunction = Motion.ElegantEase() });
        }
    }
    #endregion

    #region 工具按钮选中态：accent 实心 + 反白图标（与 ✓ 主按钮同一语言）


    /// <summary>工具按钮选中态：accent 实心 + 反白图标（与 ✓ 主按钮同一语言）。底色与图标同步淡变。</summary>
    /// <param name="b">目标按钮；Background / Foreground 被换成本方法持有的可动画画刷。</param>
    /// <param name="on">选中与否；反白色由 <see cref="OnAccentColor"/> 按 accent 亮度决定。</param>
    public static void HighlightBtn(Button b, bool on)
    {
        Color to = on ? Theme.Accent : Colors.Transparent;
        var holder = b.Background is SolidColorBrush cur ? new SolidColorBrush(cur.Color) : new SolidColorBrush(Colors.Transparent);
        b.Background = holder;
        holder.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(Motion.StateMs))
        { EasingFunction = Motion.ElegantEase() });
        // 反白图标与底色同步淡变（StateMs：这是状态切换，不是 hover）
        var fgFrom = b.Foreground is SolidColorBrush curFg ? curFg.Color : Theme.Text;
        var fg = new SolidColorBrush(fgFrom);
        b.Foreground = fg;
        fg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(on ? OnAccentColor(Theme.Accent) : Theme.Text, TimeSpan.FromMilliseconds(Motion.StateMs))
        { EasingFunction = Motion.ElegantEase() });
    }
    #endregion

    #region 芯片/小按钮：悬停/按下只改底色带过渡（与普通按钮一致）

    /// <summary>小按钮悬停反馈：与普通按钮一致，只改底色带过渡，不缩放——放大动画会盖住相邻控件、显廉价。
    /// 基色只在「画刷实例不是我们这份」时重取（外部换底 = 选中态切换），动画目标永远从固定基色起算，
    /// 因此反复悬停不会把没走完的中途色累积成基色。</summary>
    /// <param name="el">目标芯片或小按钮：Border 或 Control，其余类型没有底色可动。</param>
    public static void ChipHover(FrameworkElement el) => BgHover(el);

    static void BgHover(FrameworkElement el)
    {
        Color baseColor = Colors.Transparent;
        bool hasBase = false;
        SolidColorBrush? ours = null;   // 我们持有并驱动动画的那份画刷（实例身份=「底色还是我们的」）
        SolidColorBrush? paletteBase = null;
        // Background 分别定义在 Border / Control 上（FrameworkElement 没有）——只读取当前画刷做颜色动画
        SolidColorBrush? Bg() => el is Border bd ? bd.Background as SolidColorBrush
                            : el is Control cc ? cc.Background as SolidColorBrush : null;
        void SetBg(SolidColorBrush b) { if (el is Border bd) bd.Background = b; else if (el is Control cc) cc.Background = b; }
        void AnimateBg(Color to, int ms)
        {
            var cur = Bg();
            Color from = cur?.Color ?? baseColor;
            // 调色板共享画刷被全窗共用，就地动画会带着别的元素一起动；冻结的画刷根本动不了。
            // 两种情况都先换成当前色的私有副本，动画只归这个元素。
            if (cur == null || cur.IsFrozen || Theme.IsPaletteBrush(cur))
            {
                paletteBase = cur != null && Theme.IsPaletteBrush(cur) ? cur : null;
                var nb = new SolidColorBrush(from);
                SetBg(nb);
                cur = nb;
            }
            ours = cur;
            cur.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(ms))
            { EasingFunction = Motion.ElegantEase() });
        }
        void RefreshTheme()
        {
            if (paletteBase != null && ours != null && ReferenceEquals(Bg(), ours))
            {
                baseColor = paletteBase.Color;
                ours.BeginAnimation(SolidColorBrush.ColorProperty, null);
                ours.Color = el.IsMouseOver ? Mix(baseColor, Theme.Hover) : baseColor;
            }
        }
        el.Loaded += (_, _) => { Theme.Changed -= RefreshTheme; Theme.Changed += RefreshTheme; RefreshTheme(); };
        el.Unloaded += (_, _) => Theme.Changed -= RefreshTheme;
        el.MouseEnter += (_, _) =>
        {
            var sb = Bg();
            if (sb == null) return;
            if (!hasBase || !ReferenceEquals(sb, ours)) { baseColor = sb.Color; hasBase = true; }   // 外部换底（选中态等）→ 重取基色
            AnimateBg(Mix(baseColor, Theme.Hover), Motion.HoverMs);
        };
        el.MouseLeave += (_, _) =>
        {
            var sb = Bg();
            if (sb == null) return;
            if (hasBase && ReferenceEquals(sb, ours)) AnimateBg(baseColor, Motion.ExitMs);
            else { baseColor = sb.Color; hasBase = true; ours = null; }   // 外部已换底：以新色为基色，别覆盖它
        };
        el.PreviewMouseLeftButtonDown += (_, _) => { if (hasBase) AnimateBg(Mix(baseColor, Theme.Press), Motion.PressMs); };
        // 只认左键抬起：按压色来自左键按下，右键抬起不该把悬停色盖回去。
        // 挂 MouseLeftButtonUp 而不是复合的 MouseUp——复合事件只有真实输入管线才产出，测试抬不起来。
        el.MouseLeftButtonUp += (_, _) =>
        {
            // 按下到抬起之间外部换了底色（点选芯片时选中态刷新就是这种）：
            // 那份画刷不归我们动，硬把按压前的基色混着悬停色盖回去，选中态当场就没了。
            var sb = Bg();
            if (sb == null || !ReferenceEquals(sb, ours)) return;
            AnimateBg(Mix(baseColor, Theme.Hover), Motion.QuickMs);
        };
    }
    /// <summary>浮起卡片的描边：一条上缘提亮、下缘压暗的竖向渐变。
    /// 暗色主题下投影几乎看不见，卡片只剩一条等宽灰边，看不出它是浮着的还是贴上去的。
    /// 光从上方来，上缘就比下缘亮——这条边把「谁压着谁」说清楚；
    /// 比加深投影克制，也不像整圈白边那样在浅色主题里发脏。</summary>
    /// <returns>可直接赋给 <c>Border.BorderBrush</c> 的竖向渐变画刷。</returns>
    public static LinearGradientBrush CardEdge()
    {
        var s = Theme.Stroke;
        static Color Tint(Color c, Color over, double a) => Color.FromArgb(c.A,
            (byte)(c.R * (1 - a) + over.R * a),
            (byte)(c.G * (1 - a) + over.G * a),
            (byte)(c.B * (1 - a) + over.B * a));
        var top = Tint(s, Colors.White, Theme.IsDark ? 0.42 : 0.62);
        var bottom = Tint(s, Colors.Black, Theme.IsDark ? 0.34 : 0.2);
        return new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Color.FromArgb(0x99, top.R, top.G, top.B), 0),
            new GradientStop(Color.FromArgb(0x66, s.R, s.G, s.B), 0.42),
            new GradientStop(Color.FromArgb(0x55, bottom.R, bottom.G, bottom.B), 1),
        }, new Point(0.5, 0), new Point(0.5, 1));
    }

    /// <summary>把一层带 alpha 的颜色压到实色上，得到两者混合后的实色：悬停色与按压色本身就是
    /// 一层半透明白，压在什么底色上都该得到那个底色自己的亮一档/暗一档，而不是一个固定色。</summary>
    /// <param name="src">底色，不透明实色。</param>
    /// <param name="over">压上去的那层，只取它的 alpha 当混合比例。</param>
    /// <returns>混合后的不透明实色。</returns>
    public static Color Mix(Color src, Color over)
    {
        double a = over.A / 255.0;
        return Color.FromArgb(src.A,
            (byte)(src.R * (1 - a) + over.R * a),
            (byte)(src.G * (1 - a) + over.G * a),
            (byte)(src.B * (1 - a) + over.B * a));
    }

    /// <summary>圆角按钮模板：底色/内衬走 TemplateBinding，内容居中，可选悬停淡出。</summary>
    /// <param name="hoverFade">true = 悬停时整钮淡到 0.88；false = 悬停无变化。两种都要保留：
    /// 倒计时钮要淡出反馈，滚动控制条的钮淡出会与其所在浮窗的透明度叠加。</param>
    /// <returns>可直接赋给 <c>Button.Template</c> 的模板。</returns>
    public static ControlTemplate RoundedButtonTemplate(bool hoverFade)
    {
        var t = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(cp);
        t.VisualTree = border;
        if (hoverFade)
        {
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88));
            t.Triggers.Add(hover);
        }
        return t;
    }

    /// <summary>浮窗里的圆角按钮：无边框、手型光标、内容居中，底色与文字色由调用方给。</summary>
    /// <param name="text">按钮文字。</param>
    /// <param name="bg">按钮底色。</param>
    /// <param name="fg">文字色。</param>
    /// <param name="padX">左右内衬（DIP），上下固定 6。</param>
    /// <param name="hoverFade">悬停是否整钮淡出，转交 <see cref="RoundedButtonTemplate"/>。</param>
    /// <returns>可直接上屏的按钮。</returns>
    public static Button RoundButton(string text, Color bg, Color fg, double padX, bool hoverFade) => Ui(new Button
    {
        Content = text,
        FontSize = 12.5,
        Foreground = new SolidColorBrush(fg),
        Background = new SolidColorBrush(bg),
        BorderThickness = new Thickness(0),
        Padding = new Thickness(padX, 6, padX, 6),
        Template = RoundedButtonTemplate(hoverFade),
    });
    #endregion

}
