using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Native;
using NekoCapture.Services;

namespace NekoCapture.Overlays;

/// <summary>
/// 截屏结果浮窗：缩略图、原图识别、标注及复制入口。
/// 不抢焦点、WDA 排除不入镜、悬停暂停自动消失；落点由 Core.ToastPlace 决策（贴刚截完的区域）。
/// </summary>
public sealed class CaptureToast : Window
{
    static CaptureToast? _current;

    readonly DispatcherTimer _dismiss;
    readonly Actions _actions;

    /// <summary>
    /// 弹出截屏成功浮窗：同一时刻只保留一张，再次调用先收起上一张。
    /// 非激活浮窗（ShowActivated=false），不打断用户当前输入；必须在 UI 线程调用。
    /// </summary>
    /// <param name="frame">刚截下的帧（BGRA），只用于生成缩略图；建窗时即拷成冻结位图，之后改帧字节不影响浮窗。</param>
    /// <param name="region">截图区域，物理像素、虚拟桌面绝对坐标，决定落点。</param>
    /// <param name="monitorDevice">区域所在显示器 device name；按设备取不到时按区域坐标就近回退。</param>
    /// <param name="onEdit">收起浮窗后在 UI 线程打开编辑器。</param>
    /// <param name="onCopy">收起浮窗后复制截图。</param>
    public static void Show(CapturedFrame frame, RectI region, string monitorDevice, Action onEdit, Action onCopy)
        => Show(frame, region, monitorDevice, onEdit, onCopy, null);

    /// <summary>显示带原图识别入口的截图卡片。</summary>
    /// <param name="frame">当前截图帧。</param>
    /// <param name="region">截图的物理像素范围。</param>
    /// <param name="monitorDevice">截图所在的显示器名称。</param>
    /// <param name="onEdit">继续标注。</param>
    /// <param name="onCopy">复制截图。</param>
    /// <param name="onRecognize">识别卡片对应的帧，未提供时仅显示截图状态。</param>
    internal static void Show(CapturedFrame frame, RectI region, string monitorDevice, Action onEdit, Action onCopy, Action? onRecognize)
    {
        _current?.Close();
        _current = new CaptureToast(frame, region, monitorDevice, onEdit, onCopy, onRecognize);
        _current.Show(); // ShowActivated=false：不打断用户当前输入
    }

    /// <summary>立即收起当前浮窗（进入选区等全屏交互前调用，避免残留半透明浮窗与选区窗叠在一起闪）。</summary>
    public static void DismissCurrent() => _current?.Dismiss();

    CaptureToast(CapturedFrame frame, RectI region, string monitorDevice, Action onEdit, Action onCopy, Action? onRecognize)
    {
        Title = "NekoCapture Toast";
        Fluent.BorderlessOverlay(this);

        var mon = Monitors.ByDevice(monitorDevice) ?? Monitors.Nearest(region.X, region.Y);
        var (sx, sy) = Monitors.DpiScaleOf(mon);
        var area = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == mon.DeviceName)?.WorkingArea;
        var work = area is { } workingArea
            ? new RectI(workingArea.X, workingArea.Y, workingArea.Width, workingArea.Height)
            : mon.Bounds;

        const double defaultSeconds = 3.2;
        double secs = SettingsService.Shared?.Current.ToastSeconds ?? defaultSeconds;
        if (!double.IsFinite(secs)) secs = defaultSeconds;
        _dismiss = new DispatcherTimer { Interval = TimeSpan.FromSeconds(secs > 0 ? secs : defaultSeconds) };
        _actions = new Actions(() =>
        {
            _dismiss.Stop();
            IsHitTestVisible = false;
            ClearSession();
            Fluent.CloseWithFade(this);
        });
        string copyChord = SettingsService.Shared?.Current.ToastCopyChord ?? "";
        var (shell, card) = CreateCard(Thumbnail(frame, 56, 44), Math.Max(1, (work.W - 8) / sx), copyChord,
            _actions, onEdit, onCopy, onRecognize);
        Content = shell;
        var pos = MeasurePlacement(shell, region, work, sx, sy);
        Left = pos.X / sx; Top = pos.Y / sy;
        ContentRendered += (_, _) => Fluent.PopIn(card);

        SourceInitialized += (_, _) =>
        {
            var h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            Win32.SetRoundedCorners(h);
            uint style = Win32.GetWindowLongW(h, Win32.GWL_EXSTYLE);
            Win32.SetWindowLongW(h, Win32.GWL_EXSTYLE, style | Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TOOLWINDOW);
            Fluent.ExcludeFromCapture(h);
        };

        // 全局钩子代收 标注/复制/关闭（浮窗不抢焦点，只能这样）；生命周期绑定本浮窗，
        // Closed 清零，绝不泄漏成「全局 Enter / Ctrl+C 失灵」。
        Services.HotkeyManager.ToastEnter = () => Dispatcher.BeginInvoke(() => Dismiss(onEdit));
        Services.HotkeyManager.ToastEsc = () => Dispatcher.BeginInvoke(() => Dismiss());
        Services.HotkeyManager.ToastCopy = copyChord.Length == 0
            ? null
            : () => Dispatcher.BeginInvoke(() => Dismiss(onCopy));
        Services.HotkeyManager.ToastActive = true;

        // 存在时间可自定义（ToastSeconds，0=常驻不自动消失）。悬停暂停计时、移开重数满时长。
        _dismiss.Tick += (_, _) =>
        {
            _dismiss.Stop();
            if (!IsMouseOver) Dismiss();
        };
        if (secs > 0)
        {
            Loaded += (_, _) => { if (!_actions.IsFinished && !IsMouseOver) _dismiss.Start(); };
            MouseEnter += (_, _) => _dismiss.Stop();
            MouseLeave += (_, _) => { if (!_actions.IsFinished) _dismiss.Start(); };
        }

        Closed += (_, _) =>
        {
            _actions.Retire();
            _dismiss.Stop();
            if (ReferenceEquals(_current, this))
            {
                ClearSession();
                _current = null;
            }
        };

        Trace.Log("toast shown");
        Fluent.FadeIn(this, Fluent.Motion.EnterMs, 8, offscreenFirstFrame: true);
    }

    void Dismiss() => Dismiss(null);

    void Dismiss(Action? action)
    {
        if (ReferenceEquals(_current, this)) _actions.Finish(action);
    }

    /// <summary>测量浮窗最终尺寸，并在显示器工作区内为截图选择落点。</summary>
    /// <param name="content">待显示的浮窗内容。</param>
    /// <param name="region">截图范围，使用物理像素。</param>
    /// <param name="work">工作区，使用物理像素。</param>
    /// <param name="sx">显示器横向缩放。</param>
    /// <param name="sy">显示器纵向缩放。</param>
    /// <returns>按实际布局折算的物理像素边界。</returns>
    internal static RectI MeasurePlacement(FrameworkElement content, RectI region, RectI work, double sx, double sy)
    {
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return ToastPlace.Place(region, work,
            (int)Math.Ceiling(content.DesiredSize.Width * sx), (int)Math.Ceiling(content.DesiredSize.Height * sy));
    }

    /// <summary>创建可独立布局的截图浮窗卡片。</summary>
    /// <param name="thumbnail">截图缩略图。</param>
    /// <param name="maxWidth">卡片的最大逻辑宽度。</param>
    /// <param name="copyChord">复制快捷键的显示文字，空串隐藏复制操作。</param>
    /// <param name="actions">浮窗的一次性操作。</param>
    /// <param name="onEdit">标注操作。</param>
    /// <param name="onCopy">复制操作。</param>
    /// <param name="onRecognize">直接识别截图，未提供时显示截图状态。</param>
    /// <returns>浮窗内容和用于入场动效的卡片。</returns>
    internal static (Grid Shell, Border Card) CreateCard(BitmapSource? thumbnail, double maxWidth, string copyChord,
        Actions actions, Action onEdit, Action onCopy, Action? onRecognize = null)
    {
        var card = new Border
        {
            Background = Theme.CardBgBrush,
            BorderBrush = Core.Fluent.CardEdge(),   // 上缘亮下缘暗：暗色里投影看不见，靠这条边说清卡片是浮着的
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            MaxWidth = maxWidth,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.35, Color = Colors.Black },
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        // 整张卡片可点→进编辑器；悬停时叠一层强调色描边淡入，把「点我标注」的可点性显出来。
        // 静止态是渐变描边，颜色动画接不上两种画刷——悬停因此走叠加层的透明度，不换画刷。
        var hoverEdge = new Border
        {
            BorderBrush = Theme.AccentBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Opacity = 0,
            IsHitTestVisible = false,   // 命中全交给底下那张卡，别在这一层吃掉点击
        };
        var shell = new Grid();
        shell.Children.Add(card);
        shell.Children.Add(hoverEdge);
        card.MouseEnter += (_, _) => hoverEdge.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(Fluent.Motion.HoverMs))
            { EasingFunction = Fluent.Motion.ElegantEase() });
        card.MouseLeave += (_, _) => hoverEdge.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, TimeSpan.FromMilliseconds(Fluent.Motion.StateMs))
            { EasingFunction = Fluent.Motion.ElegantEase(EasingMode.EaseIn) });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var thumb = new Image
        {
            Source = thumbnail,
            Width = 56, Height = 44,
            Stretch = Stretch.Uniform,
        };
        var thumbBox = new Border
        {
            Child = thumb,
            CornerRadius = new CornerRadius(4),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, Theme.Stroke.R, Theme.Stroke.G, Theme.Stroke.B)),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(thumbBox, 0);
        thumbBox.IsHitTestVisible = false;
        grid.Children.Add(thumbBox);

        System.Windows.Automation.AutomationProperties.SetName(card, Loc.T(K.Capture.ScreenshotTaken));
        Button? recognize = null;
        if (onRecognize != null)
        {
            string label = Loc.T(K.Common.RecognizeText);
            recognize = Fluent.Ui(new Button
            {
                Focusable = false, HorizontalAlignment = HorizontalAlignment.Center,
                Height = 34, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(68, 0, 68, 0),
                Background = Theme.RowBgBrush, BorderBrush = Theme.StrokeSoftBrush, BorderThickness = new Thickness(1),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children =
                {
                    Fluent.Vector("recognize-text", 16, Theme.AccentBrush),
                    new TextBlock { Text = label, FontSize = 13, Margin = new Thickness(7, 0, 0, 0) },
                } },
            });
            System.Windows.Automation.AutomationProperties.SetName(recognize, label);
            recognize.Click += (_, _) => actions.Finish(onRecognize);
            Grid.SetColumnSpan(recognize, 3);
            grid.Children.Add(recognize);
        }
        else
        {
            var title = new TextBlock
            {
                Text = Loc.T(K.Capture.ScreenshotTaken), TextWrapping = TextWrapping.Wrap,
                FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.TextBrush,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
            };
            Grid.SetColumn(title, 1);
            grid.Children.Add(title);
        }

        var close = Fluent.IconButton("\uE711", Loc.T(K.Common.Close), 26, 12,
            Theme.TextDimBrush);
        close.Cursor = System.Windows.Input.Cursors.Arrow;
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Click += (_, _) => actions.Finish();
        Grid.SetColumn(close, 2);
        grid.Children.Add(close);

        var acts = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        acts.Children.Add(ActionChip(Loc.T(K.Editor.Annotate), "Enter", () => actions.Finish(onEdit)));
        acts.Children.Add(ActionChip(Loc.T(K.Common.Copy), copyChord, () => actions.Finish(onCopy)));
        acts.Children.Add(ActionChip(Loc.T(K.Common.Close), "Esc", () => actions.Finish()));

        var stack = new StackPanel { Margin = new Thickness(10, 9, 10, 9) };
        stack.Children.Add(grid);
        stack.Children.Add(acts);

        // 卡片空白处与各个操作按钮分别接收完整的一次按下和松开。
        var annotate = Fluent.Ui(new Button
        {
            Focusable = false, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        }, animateHover: false);
        System.Windows.Automation.AutomationProperties.SetName(annotate, Loc.T(K.Editor.Annotate));
        annotate.Click += (_, _) => actions.Finish(onEdit);
        annotate.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!annotate.IsMouseCaptured || (close.InputHitTest(e.GetPosition(close)) == null
                && recognize?.InputHitTest(e.GetPosition(recognize)) == null && acts.InputHitTest(e.GetPosition(acts)) == null))
                return;
            annotate.ReleaseMouseCapture();
            e.Handled = true;
        };
        card.Child = new Grid { Children = { annotate, stack } };
        return (shell, card);
    }

    /// <summary>任一操作结束当前浮窗，关闭期间忽略已经排队的输入。</summary>
    /// <param name="dismiss">收起浮窗的回调。</param>
    internal sealed class Actions(Action dismiss)
    {
        /// <summary>浮窗已经结束或被替换。</summary>
        internal bool IsFinished { get; private set; }

        /// <summary>结束浮窗，再执行本次选择的操作。</summary>
        /// <param name="action">标注或复制操作，空值表示仅关闭。</param>
        internal void Finish(Action? action = null)
        {
            if (IsFinished) return;
            IsFinished = true;
            dismiss();
            action?.Invoke();
        }

        /// <summary>窗口已经关闭，丢弃排队的操作。</summary>
        internal void Retire() => IsFinished = true;
    }

    private void ClearSession()
    {
        if (!ReferenceEquals(_current, this)) return;
        Services.HotkeyManager.ToastEnter = null;
        Services.HotkeyManager.ToastEsc = null;
        Services.HotkeyManager.ToastCopy = null;
        Services.HotkeyManager.ToastActive = false;
    }

    /// <summary>分隔多条按法：本地化逗号与带空格的斜杠，与就绪卡、帮助页同一份判法。</summary>
    static string[] KeySeparators { get; } = { Loc.T(K.Hotkeys.Comma), ", ", " / " };

    /// <summary>一枚操作芯片：操作名 + 它的键帽，整块可点。键位在全应用只有一种写法，读的人不必猜哪个键。</summary>
    /// <param name="label">操作名，如「标注」。</param>
    /// <param name="keys">这条操作的键位串，如 <c>Enter</c>、<c>Ctrl+C</c>。</param>
    /// <param name="act">点下去要跑的动作。</param>
    /// <returns>可点的芯片。</returns>
    static FrameworkElement ActionChip(string label, string keys, Action act)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            Foreground = Theme.TextBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, keys.Length == 0 ? 0 : 6, 0),
        });
        if (keys.Length != 0) row.Children.Add(Keycaps.ChordRow(keys, Fluent.KeycapTheme(11), KeySeparators));
        var chip = Fluent.Ui(new Button
        {
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 3),
            Background = Theme.RowBgBrush,
            BorderThickness = new Thickness(0),
            Focusable = false,
            Content = row,
        });
        System.Windows.Automation.AutomationProperties.SetName(chip, label);
        chip.Click += (_, _) => act();
        return chip;
    }

    static BitmapSource Thumbnail(CapturedFrame f, double maxW, double maxH)
    {
        return BgraImage.ToSource(BgraImage.Preview(f, (int)maxW, (int)maxH));
    }
}
