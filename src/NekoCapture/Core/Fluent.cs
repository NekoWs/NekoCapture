// Fluent 交互细节：悬停淡入、按下回缩、滑杆/开关动画、窗口淡入、全局样式。
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NekoCapture.Core;

/// <summary>Fluent 视觉与交互工厂的窗口级 partial：入场/退场动效、无框窗口、投影层次与弹性反馈。
/// 全部成员必须在 UI 线程调用——它们订阅窗口事件并启动 Storyboard。</summary>
public static partial class Fluent
{
    /// <summary>图标字形回退链：Segoe Fluent Icons 优先，缺字形时逐级回退到 MDL2 / Symbol。</summary>
    public const string IconFontChain = "Segoe Fluent Icons, Segoe MDL2 Assets, Segoe UI Symbol";

    static string Hex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    static readonly FontFamily IconFont = new(IconFontChain);

    #region 窗口淡入

    /// <summary>界面动效时长与统一缓动。入场逐渐减速，退场以镜像曲线收束。</summary>
    public static class Motion
    {
        /// <summary>数字滚轮完成一次减速滚动的时长。</summary>
        public const int NumberRollMs = 500;
        /// <summary>相邻数位开始滚动的间隔。</summary>
        public const int NumberStaggerMs = 28;
        /// <summary>页签底色移动的时长。</summary>
        public const int TabSelectionMs = 250;
        /// <summary>换组时旧页签为下一组让出轨道的时长。</summary>
        internal const int TabGroupExitMs = 110;
        /// <summary>页面单个内容层的入场时长。</summary>
        public const int PageEntranceMs = 300;
        /// <summary>卡片内部单行的入场时长。</summary>
        public const int PageRowEntranceMs = 235;
        /// <summary>标题接续入场前为退场留出的时间。</summary>
        internal const int TitleEntranceDelayMs = 52;
        /// <summary>单个标题字形滚过一行高度的时长。</summary>
        internal const int TitleRollMs = 340;
        /// <summary>同一行标题首末字形开始滚动的最大间隔。</summary>
        internal const int TitleStaggerMs = 240;
        /// <summary>页面内容在标题之后开始入场的时间。</summary>
        internal const int PageEntranceDelayMs = 96;
        /// <summary>逐项入场时相邻元素的最大起播间隔。</summary>
        public const int CascadeIntervalMs = 42;
        /// <summary>默认逐项入场的首末起播间隔上限。</summary>
        public const int CascadeSpreadMs = CascadeIntervalMs * 5;
        /// <summary>弹出层与浮层的入场时长。</summary>
        public const int EnterMs = 270;
        /// <summary>编辑器等大型表面的入场时长。</summary>
        public const int EditorEnterMs = 335;
        /// <summary>窗口及内容的退场时长。</summary>
        public const int ExitMs = 205;
        /// <summary>分层内容的入场间隔。</summary>
        public const int StaggerMs = 140;
        /// <summary>悬停反馈时长。</summary>
        public const int HoverMs = 145;
        /// <summary>开关与选中控件的状态切换时长。</summary>
        public const int StateMs = 215;
        /// <summary>主题交叉淡入时长。</summary>
        public const int ThemeMs = 335;
        /// <summary>松手后的回位时长。</summary>
        public const int SpringMs = 330;
        /// <summary>按压反馈时长。</summary>
        public const int PressMs = 85;
        /// <summary>交互中短程回位或淡入的时长。</summary>
        public const int QuickMs = 165;
        /// <summary>编辑器成功标识保持可见的时长。</summary>
        internal const int OutputFeedbackHoldMs = 1600;
        /// <summary>短时提示的淡出时长。</summary>
        public const int DissolveMs = 390;
        /// <summary>捕获反馈描边回到常态色的时长。</summary>
        public const int FlashMs = 500;

        /// <summary>随程序实际程序集解析模板使用的缓动类型。</summary>
        internal static string ElegantXamlNamespace { get; } =
            $"clr-namespace:NekoCapture.Core;assembly={typeof(ElegantEase).Assembly.GetName().Name}";

        /// <summary>创建优雅缓动，可用于视觉入场、退场及双向过渡。</summary>
        /// <param name="mode">入场用 EaseOut，出场用 EaseIn，双向位置调整用 EaseInOut。</param>
        /// <returns>可供 WPF 动画使用的缓动实例。</returns>
        public static EasingFunctionBase ElegantEase(EasingMode mode = EasingMode.EaseOut) =>
            new ElegantEase { EasingMode = mode };

        /// <summary>创建与优雅入场缓动相同的关键帧曲线。</summary>
        /// <returns>新的 WPF 贝塞尔曲线。</returns>
        internal static KeySpline ElegantSpline() => new(0.28, 0.50, 0.37, 1);
    }

    /// <summary>建立首帧即生效、可延迟起步的优雅入场动画。</summary>
    /// <param name="from">初始值。</param>
    /// <param name="to">目标值。</param>
    /// <param name="durationMs">数值变化时长，单位为毫秒。</param>
    /// <param name="delayMs">开始变化前保留初值的时长，单位为毫秒。</param>
    /// <returns>带非线性缓动的数值动画。</returns>
    internal static DoubleAnimationUsingKeyFrames NavigationMotion(double from, double to, int durationMs, double delayMs = 0)
    {
        var motion = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delayMs > 0)
            motion.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs))));
        motion.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs + durationMs)),
            Motion.ElegantSpline()));
        return motion;
    }

    /// <summary>提供本次启动的可控动画时钟，供离屏渲染按时间点采样。</summary>
    internal static event Action<AnimationClock>? MotionClockStarted;

    /// <summary>立即应用首帧，并在下一次时钟更新时从零起播。</summary>
    /// <param name="clock">已应用到目标属性的可控动画时钟。</param>
    internal static void StartMotionClock(AnimationClock clock)
    {
        if (clock.Controller is not { } controller) return;
        controller.SeekAlignedToLastTick(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
        // 同步定位使用最近一次渲染的时间，空闲间隔须在下一次时钟更新时剔除。
        controller.Seek(TimeSpan.Zero, TimeSeekOrigin.BeginTime);
        MotionClockStarted?.Invoke(clock);
    }

    /// <summary>真无框窗口：WindowStyle=None 的 WPF 窗口仍保留 DWM 非客户区（顶部白条）。
    /// WindowChrome（WPF 官方方案，内部处理 WM_NCCALCSIZE）让客户区覆盖整窗，白条不绘制，
    /// 且保留 WS_THICKFRAME → 原生阴影与 Win11 圆角、原生边缘调整大小，硬件加速不受影响
    /// （勿用 AllowsTransparency，软件渲染代价大）。CaptionHeight=0：拖拽由 DragMove 自理。</summary>
    /// <param name="w">目标窗口；各调用点一律在构造期（Show 前）设置 Chrome。</param>
    /// <param name="resizeBorder">边缘可拖拽调整大小的宽度（逻辑像素），过窄会难点中。</param>
    public static void BorderlessNative(Window w, double resizeBorder = 5)
    {
        System.Windows.Shell.WindowChrome.SetWindowChrome(w, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(resizeBorder),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });
        w.SourceInitialized += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) =>
            {
                if (msg == 0x00A3 && wp.ToInt64() == 2) handled = true;
                return IntPtr.Zero;
            });
            int round = Native.Win32.DWMWCP_ROUND;
            Native.Win32.DwmSetWindowAttribute(hwnd, Native.Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        };
    }

    /// <summary>当前系统是否可能提供 Mica 背板。Mica 自 Win11 22000 起存在，
    /// 22621 起才有 <c>DWMWA_SYSTEMBACKDROP_TYPE</c> 可按材质指定。
    /// 版本号取 <see cref="Native.OsVersion.BuildNumber"/>：本文件同时被 net48 引导器编译，
    /// 那边 <see cref="Environment.OSVersion"/> 谎报 6.2.9200，用它做门控会让背板在引导器里整体消失。</summary>
    public static bool MicaSupported { get; } = Native.OsVersion.BuildNumber >= 22000;

    /// <summary>Win11 的 Mica 背板：桌面壁纸的模糊色调渗进窗口，替代平涂半透明底。
    /// 分层窗（<c>AllowsTransparency</c>）背后没有 DWM 背板，直接跳过；
    /// 系统不支持时属性返回非 0，窗口按自身底色显示，与不设背板一致。</summary>
    /// <param name="w">目标窗口；须先由 <see cref="BorderlessNative"/> 挂上 WindowChrome。
    /// 底色只在 <see cref="MicaSupported"/> 为真时才该透明——背板缺席时非分层窗会把透明画成纯黑。</param>
    /// <returns>true = 当前系统具备背板，调用方应把窗口与内容根底色设为透明；
    /// false = 保持自身底色，否则会黑窗。</returns>
    public static bool MicaBackdrop(Window w)
    {
        if (w.AllowsTransparency || !MicaSupported) return false;
        // 玻璃框铺满客户区：WPF 只在玻璃框覆盖的区域内把像素让给 DWM 背板，Thickness(0) 等于整窗自绘不透明
        var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(w);
        if (chrome != null) chrome.GlassFrameThickness = new Thickness(-1);
        void ApplyTint()
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            // 背板色调跟应用主题走：应用选浅色就出浅色 Mica，与系统主题设置无关
            int dark = Theme.IsDark ? 1 : 0;
            Native.Win32.DwmSetWindowAttribute(hwnd, Native.Win32.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
        }
        w.SourceInitialized += (_, _) =>
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            int mica = Native.Win32.DWMSBT_MAINWINDOW;
            if (Native.Win32.DwmSetWindowAttribute(hwnd, Native.Win32.DWMWA_SYSTEMBACKDROP_TYPE, ref mica, 4) != 0)
            {
                int on = 1;   // 22000 的等价开关，只有开与关
                Native.Win32.DwmSetWindowAttribute(hwnd, Native.Win32.DWMWA_MICA_EFFECT, ref on, 4);
            }
            ApplyTint();
        };
        Theme.Changed += ApplyTint;
        w.Closed += (_, _) => Theme.Changed -= ApplyTint;
        return true;
    }

    static void SetAlphaZero(IntPtr hwnd)
    {
        Native.Win32.SetWindowLongW(hwnd, Native.Win32.GWL_EXSTYLE,
            Native.Win32.GetWindowLongW(hwnd, Native.Win32.GWL_EXSTYLE) | (uint)Native.Win32.WS_EX_LAYERED);
        Native.Win32.SetLayeredWindowAttributes(hwnd, IntPtr.Zero, 0, Native.Win32.LWA_ALPHA);
    }

    /// <summary>消除入场黑闪：WPF 的 Opacity=0 要等首帧渲染才应用到 HWND，未应用的那几帧 DWM 显示不透明黑面
    /// （或类背景白闪）。SourceInitialized（HWND 已建、未渲染）置 Win32 分层 alpha=0；WPF 首帧准备会冲掉手工样式，
    /// 故每次布局再补一次。默认 ContentRendered 放行；holdPastRender=true 时由返回的 release 决定放行时机
    /// （离屏首帧方案需要回屏后继续压住 alpha）。</summary>
    /// <param name="w">待压住首帧的窗口。</param>
    /// <param name="holdPastRender">true 表示渲染完成后仍压住 alpha，直到调用返回的 release。</param>
    /// <returns>放行函数：调用后停止补写 alpha=0，入场淡入才可生效。幂等，重复调用无副作用。</returns>
    public static Action PreTransparent(Window w, bool holdPastRender = false)
    {
        bool released = false;
        void Apply(object? sender, EventArgs args)
        {
            if (released) return;
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            SetAlphaZero(hwnd);
        }
        void Release(object? sender, EventArgs args)
        {
            released = true;
            w.SourceInitialized -= Apply;
            w.LayoutUpdated -= Apply;
            w.ContentRendered -= Release;
            w.Closed -= Release;
        }
        w.SourceInitialized += Apply;
        w.LayoutUpdated += Apply;
        w.Closed += Release;
        if (!holdPastRender) w.ContentRendered += Release;
        return () => Release(w, EventArgs.Empty);
    }

    /// <summary>紧凑弹窗（设置/帮助）入场：淡入 + 0.96→1 内容放大（WinUI Dialog 范式）。</summary>
    /// <param name="w">待入场的窗口；内容须是 <see cref="FrameworkElement"/> 才有放大动画，否则只淡入。</param>
    public static void PopupEnter(Window w) => PrepareEntrance(w, Motion.EnterMs, 0, false, 0, scaleContent: true);

    /// <summary>元素当前是否还没有自己的有效变换。
    /// <c>UIElement.RenderTransform</c> 的默认值是单位 <c>MatrixTransform</c> 而不是 null，
    /// 只判 null 会让「空闲才挂入场缩放」这类判断永远不成立。</summary>
    /// <param name="el">待判元素。</param>
    /// <returns>true = 尚无有效变换，可以直接挂新变换。</returns>
    public static bool HasNoTransform(FrameworkElement el)
        => el.RenderTransform is null or MatrixTransform { Value: { IsIdentity: true } };

    static readonly HashSet<Window> _fadingOut = new();
    static readonly ConditionalWeakTable<Window, Action> PendingEntrances = new();

    static void CancelPendingEntrance(Window w)
    {
        if (!PendingEntrances.TryGetValue(w, out var cancel)) return;
        PendingEntrances.Remove(w);
        cancel();
    }

    /// <summary>退场：淡出 + 与入场对称的位移/缩放，再真正 Close（主题切换的交叉淡入不走此路径）。
    /// 大窗（截图编辑器）上纯 150ms 透明度淡出几乎看不出来，故按入场留下的变换类型反向补一点动效：
    /// 缩放窗（设置/帮助 PopupEnter）缩到 0.97，位移窗（编辑器 FadeIn rise）下沉 12。
    /// 只改 Opacity 与 RenderTransform，不碰 Left/Top——避免多窗关闭时闪出桌面。</summary>
    /// <param name="w">待关闭的窗口。淡出期间任何 Close（含按键重复）都被取消，重复调用只生效一次。</param>
    public static void CloseWithFade(Window w)
    {
        if (!_fadingOut.Add(w)) return; // 动画已在进行中（含按键重复触发的重入）
        CancelPendingEntrance(w);
        w.Closing += (_, e) => { if (_fadingOut.Contains(w)) e.Cancel = true; }; // 动画期间任何 Close 一律拦下
        var cur = w.Opacity; // 先取当前有效值（PopupEnter 把基础值设成了 0，清动画后会闪没）
        var dur = new Duration(TimeSpan.FromMilliseconds(Motion.ExitMs));
        var ease = Motion.ElegantEase(EasingMode.EaseIn);
        var a = new DoubleAnimation(cur, 0.0, dur) { EasingFunction = ease };
        a.Completed += (_, _) => { _fadingOut.Remove(w); w.Close(); };
        w.BeginAnimation(UIElement.OpacityProperty, null);
        w.Opacity = cur;
        w.BeginAnimation(UIElement.OpacityProperty, a);
        if (w.Content is FrameworkElement fe)
        {
            if (fe.RenderTransform is ScaleTransform st)
            {
                st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, dur) { EasingFunction = ease });
                st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, dur) { EasingFunction = ease });
            }
            else if (fe.RenderTransform is TranslateTransform tt)
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, dur) { EasingFunction = ease });
        }
    }

    /// <summary>窗口淡入：Opacity 0→1，可选自下方 risePx 抬起。
    /// 分层窗（AllowsTransparency）走独立分支：它自创建即 per-pixel alpha，首帧没有黑/白闪，
    /// 且 DWM 合成下 WPF 不调 UpdateLayeredWindow——手工 SetLayeredWindowAttributes(alpha=0)
    /// 永远不会被 WPF 清掉，用了就是整窗永久隐形。该分支只淡入，risePx 与 offscreenFirstFrame 不生效。
    /// 非分层窗由 <see cref="PreTransparent"/> 压住首帧，黑面/白闪不会先于淡入露出。</summary>
    /// <param name="w">待入场的窗口。</param>
    /// <param name="ms">淡入时长（ms）。</param>
    /// <param name="risePx">入场位移（逻辑像素），内容从下方 risePx 抬回 0；0 = 只淡入。
    /// 内容已挂 TransformGroup 时跳过，不覆盖调用方自己的变换。</param>
    /// <param name="offscreenFirstFrame">true = 先把窗口挪到 -32000 渲染首帧再回位，黑相永远发生在屏幕外；
    /// 代价是回位瞬间要再压一次 alpha 并等下一渲染帧放行。</param>
    /// <param name="leadMs">淡入起跳前的等待（ms）。多个浮层同刻 Show 时用它排出先后，
    /// 等待期内窗口停在 <c>Opacity = 0</c>，屏幕上什么都看不见。0 = 立即起跳。</param>
    public static void FadeIn(Window w, int ms = 160, double risePx = 0, bool offscreenFirstFrame = false, int leadMs = 0)
        => PrepareEntrance(w, ms, risePx, offscreenFirstFrame, leadMs, scaleContent: false);

    static void PrepareEntrance(Window w, int ms, double risePx, bool offscreenFirstFrame, int leadMs, bool scaleContent)
    {
        if (_fadingOut.Contains(w)) return;
        CancelPendingEntrance(w);
        w.Opacity = 0;
        var lead = TimeSpan.FromMilliseconds(Math.Max(0, leadMs));
        bool layered = w.AllowsTransparency;
        bool park = offscreenFirstFrame && !layered && !w.IsLoaded;
        Action? releasePre = !layered && !w.IsLoaded ? PreTransparent(w, holdPastRender: park) : null;
        double homeLeft = double.NaN, homeTop = double.NaN;
        bool pending = true, waitingFrame = false;
        void Detach()
        {
            pending = false;
            w.SourceInitialized -= Park;
            w.ContentRendered -= AfterRender;
            w.Closed -= Closed;
            if (waitingFrame) CompositionTarget.Rendering -= NextFrame;
            releasePre?.Invoke();
        }
        void Closed(object? sender, EventArgs args) => CancelPendingEntrance(w);
        void NextFrame(object? sender, EventArgs args) => Start();

        void Start()
        {
            if (!pending) return;
            CancelPendingEntrance(w);
            var dur = new Duration(TimeSpan.FromMilliseconds(ms));
            var ease = Motion.ElegantEase();
            w.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, dur) { EasingFunction = ease, BeginTime = lead });
            if (layered || w.Content is not FrameworkElement fe) return;
            if (scaleContent && HasNoTransform(fe))
            {
                fe.RenderTransformOrigin = new Point(0.5, 0.5);
                var transform = new ScaleTransform(0.96, 0.96);
                fe.RenderTransform = transform;
                transform.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, dur) { EasingFunction = ease });
                transform.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, dur) { EasingFunction = ease });
            }
            else if (risePx > 0 && fe.RenderTransform is not TransformGroup)
            {
                var tt = new TranslateTransform(0, risePx);
                fe.RenderTransform = tt;
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, dur) { EasingFunction = ease, BeginTime = lead });
            }
        }

        void Park(object? sender, EventArgs args)
        {
            if (!pending) return;
            homeLeft = w.Left; homeTop = w.Top;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -32000; w.Top = -32000;
        }

        void AfterRender(object? sender, EventArgs args)
        {
            if (!pending) return;
            if (!park) { Start(); return; }
            w.ContentRendered -= AfterRender;
            w.Left = homeLeft; w.Top = homeTop;
            // 回到屏内后保持透明，等下一渲染帧接管窗口的不透明度。
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (hwnd != IntPtr.Zero) SetAlphaZero(hwnd);
            waitingFrame = true;
            CompositionTarget.Rendering += NextFrame;
        }

        PendingEntrances.Add(w, Detach);
        if (w.IsLoaded) { Start(); return; }
        w.ContentRendered += AfterRender;
        w.Closed += Closed;
        if (!park) return;
        if (new System.Windows.Interop.WindowInteropHelper(w).Handle == IntPtr.Zero) w.SourceInitialized += Park;
        else Park(w, EventArgs.Empty);
    }
    #endregion


    #region 层次与弹性：卡片浮起 + 交互回弹

    /// <summary>给卡片/浮层加柔和投影，使其从背景「浮起」。主题感知：暗底用较浓黑投影、亮底较淡。
    /// 仅用于卡片/弹层等少量容器，勿逐行加（DropShadowEffect 有渲染成本）。</summary>
    /// <param name="b">承载投影的卡片；Effect 会被整体替换。</param>
    /// <param name="blur">模糊半径（逻辑像素），越大越柔。</param>
    /// <param name="depth">投影偏移（逻辑像素），0 = 正下方贴边。</param>
    /// <param name="opacity">投影不透明度 0–1；负数（默认）表示按主题取档：暗底 0.5、亮底 0.13。</param>
    public static void Elevate(Border b, double blur = 22, double depth = 5, double opacity = -1)
    {
        // 亮底只需极淡投影提示层次，再深一点在白底上就成了脏灰块
        double op = opacity >= 0 ? opacity : (Theme.IsDark ? 0.5 : 0.13);
        var sh = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = blur,
            ShadowDepth = depth,
            Direction = 270,          // 向下投影
            Opacity = op,
        };
        sh.Freeze();
        b.Effect = sh;
    }

    /// <summary>弹层（Popup.Child）卡片：内层 PanelBg 圆角卡 + 柔和投影，外层透明留白给投影腾出渲染空间。
    /// Popup 按子元素 DesiredSize 开分层窗、而 Effect 不参与布局，故投影若直接挂内层会被窗缘裁掉——
    /// 外层 Padding 把 DesiredSize 撑大，投影才有地方画。外层不设 Background（null）→ 留白处点击穿透，
    /// StaysOpen=false 时点卡片外即正常关闭。取色/粗细/强调色等浮层由此从画布「浮起」。</summary>
    /// <param name="content">卡片内容。</param>
    /// <param name="innerPadding">内层留白；null = 12,10,12,10。</param>
    /// <returns>可直接赋给 <c>Popup.Child</c> 的外层 Border（四周留 18 给投影）。</returns>
    public static Border PopupCard(FrameworkElement content, Thickness? innerPadding = null)
    {
        var inner = new Border
        {
            Background = Theme.PanelBgSolidBrush,
            BorderBrush = Theme.StrokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = innerPadding ?? new Thickness(12, 10, 12, 10),
            Child = content,
        };
        var sh = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 16,
            ShadowDepth = 4,
            Direction = 270,
            Opacity = Theme.IsDark ? 0.45 : 0.12,   // 亮底投影与 Elevate 同档，极淡
        };
        sh.Freeze();
        inner.Effect = sh;
        return new Border { Padding = new Thickness(18), Child = inner };
    }

    /// <summary>小按钮的悬停反馈：与普通按钮一致，只改底色带过渡，不缩放——缩放会让一排小按钮互相挤动。</summary>
    /// <param name="el">目标元素。</param>
    public static void Springy(FrameworkElement el) => BgHover(el);

    /// <summary>元素从 from 缩放到 1，用于浮层和提示的入场。
    /// 只缩放元素自身（在其窗口边界内），不位移故不会越出宿主窗口。</summary>
    /// <param name="el">登场元素；RenderTransform 被替换为 ScaleTransform。</param>
    /// <param name="from">起始缩放倍率，小于 1 才有「放大进场」感。</param>
    /// <param name="ms">时长（ms）；≤0 表示用 <c>Motion.EnterMs + 70</c>。</param>
    public static void PopIn(FrameworkElement el, double from = 0.85, int ms = -1)
    {
        ms = ms > 0 ? ms : Motion.EnterMs + 70;
        el.RenderTransformOrigin = new Point(0.5, 0.5);
        var st = new ScaleTransform(from, from);
        el.RenderTransform = st;
        var a = new DoubleAnimation(1, new Duration(TimeSpan.FromMilliseconds(ms))) { EasingFunction = Motion.ElegantEase() };
        a.Freeze();
        st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    /// <summary>逐项错位入场：每项淡入 + 自下方 risePx 抬起，第 i 项延后 i*step 起，用于列表/设置项的载入。
    /// step 取 <c>Motion.CascadeIntervalMs</c> 与整段预算算出的间隔中较小者：项数少时错位明显，
    /// 项数多时自动收窄，整段压在 budgetMs 内——几十行的列表不会拖成秒级。</summary>
    /// <param name="items">按期望出现顺序排列的元素，null 项跳过且不占时序；
    /// 每项的 Opacity 与 RenderTransform 被接管，已有变换的项被包进 TransformGroup 只加位移子变换，
    /// 收束后原变换归位。</param>
    /// <param name="risePx">单项入场的纵向位移（逻辑像素），≤0 表示不纵向抬升。</param>
    /// <param name="riseX">单项入场的横向位移（逻辑像素），给翻页这类有方向的切换留方向感；
    /// 与 <paramref name="risePx"/> 同时为 0 表示只淡入。</param>
    /// <param name="itemMs">单项时长（ms）；≤0 表示用 <c>Motion.EnterMs</c>。</param>
    /// <param name="budgetMs">整段入场预算（ms）；≤0 时在单项时长上加 <see cref="Motion.CascadeSpreadMs"/>。</param>
    /// <param name="leadMs">整段起跳前的等待（ms）。用于让逐项入场排在窗口入场之后：
    /// 元素在等待期内即被动画顶住为全透明，不会出现「先整块可见再瞬间清空」的帧。</param>
    public static void CascadeIn(IReadOnlyList<FrameworkElement?> items, double risePx = 8, double riseX = 0,
        int itemMs = -1, int budgetMs = -1, int leadMs = 0)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        int n = 0;
        for (int i = 0; i < items.Count; i++) if (items[i]?.Visibility == Visibility.Visible) n++;
        if (n == 0) return;
        itemMs = itemMs > 0 ? itemMs : Motion.EnterMs;
        budgetMs = budgetMs > 0 ? budgetMs : itemMs + Motion.CascadeSpreadMs;
        // 预算比单项还短时无空间错位：退化成整段同时淡入，不产生负延迟
        double step = CascadeStepMs(n, itemMs, budgetMs);
        var dur = new Duration(TimeSpan.FromMilliseconds(itemMs));
        int lead = Math.Max(0, leadMs);
        int k = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var el = items[i];
            if (el is null || el.Visibility != Visibility.Visible) continue;
            var begin = TimeSpan.FromMilliseconds(lead + step * k);
            k++;
            ResetCascadeOpacity(el);
            double opacity = (double)el.GetAnimationBaseValue(UIElement.OpacityProperty);
            var fade = NavigationMotion(0, opacity, itemMs, begin.TotalMilliseconds).CreateClock();
            CascadeFades.Add(el, fade);
            el.ApplyAnimationClock(UIElement.OpacityProperty, fade);
            StartMotionClock(fade);
            if (risePx <= 0 && riseX == 0) continue;
            // 已有 RenderTransform 的元素不能覆盖：图标按钮自带 ScaleTransform 供 hover 缩放，
            // 缩放动画遇到非 ScaleTransform 会静默 return，覆盖期间悬停没反应，收束置 null 则永久没反应。
            // 套一层 TransformGroup 只驱动位移子变换，收束时摘掉自己、把原对象放回原位。
            var prior = el.RenderTransform;
            var tt = new TranslateTransform(riseX, risePx);
            CascadeShifts.Add(tt, new object());   // 登记为本类所造，清零时只摘它
            TransformGroup? group = null;
            if (prior is null) el.RenderTransform = tt;
            else
            {
                group = new TransformGroup();
                group.Children.Add(prior);
                group.Children.Add(tt);
                el.RenderTransform = group;
            }
            // 位移归零后撤掉变换：留着 TranslateTransform 会让后续挂缩放的代码以为已有变换而跳过。
            // 清理挂在真正启动的那条动画上——只挂纵向会让纯横向位移的调用永远撤不掉变换。
            void ClearTransform()
            {
                if (ReferenceEquals(el.RenderTransform, tt)) { el.RenderTransform = null; return; }
                if (group is not null && ReferenceEquals(el.RenderTransform, group))
                {
                    group.Children.Remove(tt);
                    el.RenderTransform = group.Children.Count == 1 ? group.Children[0] : group;
                }
            }
            if (risePx > 0)
            {
                var rise = new DoubleAnimation(0, dur)
                { EasingFunction = Motion.ElegantEase(), BeginTime = begin };
                rise.Completed += (_, __) => ClearTransform();
                rise.Freeze();   // 回调必须赶在冻结前挂上：冻结后挂事件按「修改」处理
                tt.BeginAnimation(TranslateTransform.YProperty, rise);
            }
            if (riseX != 0)
            {
                var side = new DoubleAnimation(0, dur)
                { EasingFunction = Motion.ElegantEase(), BeginTime = begin };
                side.Completed += (_, __) => ClearTransform();
                side.Freeze();
                tt.BeginAnimation(TranslateTransform.XProperty, side);
            }
        }
    }

    /// <summary>面板直接子元素的逐项错位入场：列表、设置项、教程步骤的载入。</summary>
    /// <param name="body">承载行的面板，只取其直接子元素。</param>
    /// <param name="risePx">每项纵向位移（逻辑像素）。</param>
    /// <param name="riseX">每项横向位移（逻辑像素）。</param>
    /// <param name="itemMs">单项时长，&lt;=0 取 <see cref="Motion.EnterMs"/>。</param>
    /// <param name="budgetMs">整段错位预算，&lt;=0 时在单项时长上加 <see cref="Motion.CascadeSpreadMs"/>。</param>
    /// <param name="leadMs">整段起跳前的等待，见 <see cref="CascadeIn"/>。</param>
    public static void CascadeRows(Panel body, double risePx = 8, double riseX = 0,
        int itemMs = -1, int budgetMs = -1, int leadMs = 0)
    {
        var rows = new List<FrameworkElement?>(body.Children.Count);
        foreach (var c in body.Children) rows.Add(c as FrameworkElement);
        CascadeIn(rows, risePx, riseX, itemMs, budgetMs, leadMs);
    }

    /// <summary>逐项入场里相邻两项的起跳间隔（ms）：第 k 项比第一项晚 <c>step × k</c> 起跳，
    /// 左端先动右端后动这件事完全由这个数决定。</summary>
    /// <param name="n">参与入场的元素数（null 项不算）。</param>
    /// <param name="itemMs">单项时长（ms）。</param>
    /// <param name="budgetMs">整段入场预算（ms）。</param>
    /// <returns>间隔；只有一项、或预算装不下「单项 + 错位」时给 0，即整段同时淡入，绝不给负数。</returns>
    public static double CascadeStepMs(int n, int itemMs, int budgetMs)
        => n > 1 ? Math.Max(0, Math.Min(Motion.CascadeIntervalMs, (double)(budgetMs - itemMs) / (n - 1))) : 0;

    static readonly ConditionalWeakTable<FrameworkElement, AnimationClock> CascadeFades = new();

    static void ResetCascadeOpacity(FrameworkElement element)
    {
        if (!CascadeFades.TryGetValue(element, out var clock)) return;
        clock.Controller?.Remove();
        CascadeFades.Remove(element);
    }

    /// <summary>本类创建的位移动画对象登记表。清零时只摘自己造的那个，
    /// 不动调用方挂在行上的合法位移；随对象回收自动失效，不构成引用泄漏。</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TranslateTransform, object> CascadeShifts = new();

    /// <summary>逐项入场的清零出口：撤掉 <see cref="CascadeIn"/> 挂上的动画与位移，恢复常态透明度。
    /// 不走动画的重建路径（主题重建、翻页不带动画）必须调它，否则可能在飞的行会停在半透明。
    /// 包在 <see cref="TransformGroup"/> 里的位移也会被摘掉，原变换放回原位——
    /// 残留的 TransformGroup 会让只认 ScaleTransform 的缩放动画永久失效。</summary>
    /// <param name="body">承载行的面板。</param>
    public static void ResetCascade(Panel body)
    {
        foreach (var c in body.Children)
        {
            if (c is not FrameworkElement fe) continue;
            ResetCascadeOpacity(fe);
            if (fe.RenderTransform is TranslateTransform bare)
            {
                if (CascadeShifts.TryGetValue(bare, out _)) fe.RenderTransform = null;
            }
            else if (fe.RenderTransform is TransformGroup g)
            {
                for (int i = g.Children.Count - 1; i >= 0; i--)
                    if (g.Children[i] is TranslateTransform ct && CascadeShifts.TryGetValue(ct, out _))
                        g.Children.RemoveAt(i);
                if (g.Children.Count == 1) fe.RenderTransform = g.Children[0];
            }
        }
    }
    #endregion

    #region 路径显示

    /// <summary>
    /// 路径中段省略。结尾省略会留下盘符、丢掉真正用来认目录的那一级——
    /// 「保存到哪了」这个问题恰好答在末尾。保留根与末尾若干字符，中间一个省略号，
    /// 断点只落在分隔符之后，不切断目录名。认不出根（不是路径的短语）原样返回。
    /// </summary>
    /// <param name="path">完整路径。</param>
    /// <param name="keepTail">末尾至少保留的字符数。</param>
    /// <returns>短到放得下时原样返回，否则为「根…尾部」。</returns>
    public static string TrimPathMiddle(string path, int keepTail = 26)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= keepTail + 6) return path;
        var root = PathRoot(path);
        // 认不出盘符或 UNC 根就不是路径，别拿它当路径裁
        if (root.Length == 0 || path.Length - root.Length <= keepTail) return path;
        var tail = path.Substring(path.Length - keepTail);
        var cut = tail.IndexOfAny(new[] { '\\', '/' });
        // 断点抬到下一个分隔符之后：宁可少显示一点，也不显示半个目录名
        if (cut > 0 && cut < tail.Length - 2) tail = tail.Substring(cut + 1);
        return root + "…" + tail;
    }

    /// <summary>路径的根：<c>D:\</c> 或 UNC 的 <c>\\\\server\\share\\</c>。多盘符时它是唯一线索，省略时要留。</summary>
    /// <param name="path">完整路径。</param>
    /// <returns>根那一段；认不出则空串。</returns>
    static string PathRoot(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var third = path.IndexOf('\\', 2);
            if (third < 0) return path;
            var fourth = path.IndexOf('\\', third + 1);
            return fourth > 0 ? path.Substring(0, fourth + 1) : path;
        }
        // 共享给 net48 的安装器工程编译，这里不能用 .. 范围语法
        return path.Length >= 3 && path[1] == ':' && (path[2] == '\\' || path[2] == '/') ? path.Substring(0, 3) : "";
    }

    #endregion

}

/// <summary>供 WPF 模板使用的优雅缓动，默认使用入场减速。</summary>
public sealed class ElegantEase : EasingFunctionBase
{
    // EaseOut 由 WPF 镜像 EaseInCore；控制点与 Motion.ElegantSpline 的入场曲线镜像对应。
    private readonly KeySpline _entryMirror = new(0.63, 0, 0.72, 0.50);

    /// <summary>建立单调减速的入场缓动。</summary>
    public ElegantEase() => EasingMode = EasingMode.EaseOut;

    /// <inheritdoc/>
    protected override Freezable CreateInstanceCore() => new ElegantEase();

    /// <inheritdoc/>
    protected override double EaseInCore(double normalizedTime) => _entryMirror.GetSplineProgress(normalizedTime);
}
