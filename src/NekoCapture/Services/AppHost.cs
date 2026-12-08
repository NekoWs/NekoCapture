using NekoCapture.Core;

namespace NekoCapture.Services;

/// <summary>
/// 应用宿主：组装快捷键、托盘、捕获控制器。所有 UI 相关启动都在 UI 线程。
/// </summary>
public sealed class AppHost
{
    public static AppHost Current { get; } = new();

    // 不变量：以下服务在 Startup 返回时全部就位；Startup 未跑完就访问会拿到 null（声明成 null! 只为过编译检查）。
    // 生命周期归本类，Shutdown 逐个释放。
    public SettingsService Settings { get; private set; } = null!;
    public HotkeyManager Hotkeys { get; private set; } = null!;
    public GestureService Gestures { get; private set; } = null!;
    public TrayService Tray { get; private set; } = null!;
    public CaptureController Controller { get; private set; } = null!;

    /// <summary>稳定版检查与安装服务。</summary>
    internal Updates.UpdateService Updates { get; private set; } = null!;

    private AppHost() { }

    /// <summary>
    /// 装配并启动全部服务：清残留磁盘暂存帧 → 设置与主题 → 控制器 → 手势与键盘钩子 → 托盘 → settings.json 监听。
    /// </summary>
    /// <remarks>必须在 UI 线程调用：托盘、WPF 全局样式、<c>DispatcherTimer</c> 都挂在 UI 线程。
    /// 启动顺序的硬约束见 <see cref="InstallHotkeys"/>。</remarks>
    public void Startup()
    {
        Trace.Log("Startup begin");
        Settings = new SettingsService();
        Settings.Current.ApplyPalette();
        Loc.Apply(Settings.Current.UiLanguage);
        // 设计审查专用：NC_THEME 覆盖主题（不落盘，不影响用户配置）
        var ft = Environment.GetEnvironmentVariable("NC_THEME");
        if (ft == "light" || ft == "dark") Theme.Apply(ft, Settings.Current.Accent);
        // 设计审查专用：NC_LANG 覆盖界面语言，拍英文界面不必先改用户配置
        var fl = Environment.GetEnvironmentVariable("NC_LANG");
        if (fl == Loc.PrefZh || fl == Loc.PrefEn) Loc.Apply(fl);
        Core.Fluent.ApplyGlobalStyles();
        Controller = new CaptureController(Settings);
        Hotkeys = new HotkeyManager();
        Gestures = new GestureService(this);
        Tray = new TrayService(this);

        Hotkeys.ScrollCancel += () => Dispatch(Controller.ScrollCancel); // 滚动截图中 Esc 全局取消
        InstallHotkeys();

        Controller.Initialize();
        Tray.Show();
        WatchSettingsFile();
        Updates = new Updates.UpdateService(Settings, Controller);
        Updates.Start();
        // 设计审查专用：NC_UIPREVIEW=settings|help 启动后自动打开对应窗口（仅调试，不影响正常流）
        var preview = Environment.GetEnvironmentVariable("NC_UIPREVIEW");
        if (preview is "settings" or "help")
        {
            var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                if (preview == "settings") Overlays.SettingsWindow.ShowOrFocus();
                else Overlays.HelpWindow.ShowOrFocus();
            };
            t.Start();
        }
        Trace.Log("Startup done");
        SweepTempInBackground();
    }

    /// <summary>界面起来后在后台清理过期的自家中间文件：清理量正比于「上次启动距今多久」，
    /// 久未启动的那一次会有整仓过期文件（实测三千个要 2.8 秒），不能压在启动关键路径上。
    /// 用低于普通的独立线程并在批间让出磁盘，避免和首批捕获抢 I/O。</summary>
    static void SweepTempInBackground()
    {
        var thread = new Thread(() =>
        {
            Thread.Sleep(1500); // 先让首帧窗口、托盘与钩子装完
            try
            {
                // 会话读不出来时不清理：保留集合会变成空的，最近一次录制可能被当成过期文件删掉。
                string[] retained = CaptureController.ResidentFiles();
                int removed = Core.TempFiles.SweepStale(retained);
                Capture.FrameSpool.CleanupStale(retained);
                CaptureController.SweepUnreferencedStills(retained);
                Trace.Log($"temp sweep done removed={removed}");
            }
            catch (Exception error)
            {
                Trace.Log("temp sweep: " + error);
                // 会话读不出来时无法判断哪个帧仓还在用：保守起见保留全部帧仓文件，
                // 其余自家中间文件照常清理，别让临时目录在会话持续损坏时只增不减。
                try
                {
                    string dir = Core.TempFiles.Dir;
                    string[] keep = System.IO.Directory.Exists(dir) ? System.IO.Directory.GetFiles(dir, "spool-*.fcf") : [];
                    int removed = Core.TempFiles.SweepStale(keep);
                    Trace.Log($"temp sweep (session unreadable) removed={removed}");
                }
                catch (Exception fallback) { Trace.Log("temp sweep fallback: " + fallback); }
            }
        })
        { IsBackground = true, Name = "Temp sweep", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    /// <summary>按 键盘钩子 → 手势 → 托盘 → 控制器 的顺序释放。每步独立吞异常：一步失败不拖累其余释放。</summary>
    /// <remarks>Startup 只跑了一半时也可调用：未就位的服务是 null，<c>?.</c> 直接跳过。</remarks>
    public void Shutdown()
    {
        try { Updates?.Dispose(); } catch { }
        try { Hotkeys?.Uninstall(); } catch { }
        try { Gestures?.Dispose(); } catch { }
        try { Tray?.Dispose(); } catch { }
        try { Controller?.Dispose(); } catch { }
    }

    /// <summary>
    /// 把手势配置装进引擎并重挂全局钩子。顺序是硬约束：先 <c>Gestures.Apply</c> 置好 KeySink，
    /// 再 <c>Hotkeys.Install</c>——后者按 KeySink 是否为 null 决定装不装键盘钩子。
    /// </summary>
    /// <remarks>启动、settings.json 外部改动热重载、手势配置器保存、设置窗关闭都走这里；可重复调用。</remarks>
    public void InstallHotkeys()
    {
        // 服务还没就位时什么都不做：设置窗的销毁回调、启动中途失败、离屏建窗都会走到这里，
        // 在窗口销毁回调里抛未处理异常等于把整个进程带走。
        if (Settings is null || Gestures is null || Hotkeys is null) return;
        var s = Settings.Current;
        // 浮窗那条复制键随设置走：改完当场生效，不必等下次启动。
        HotkeyManager.ToastCopyChord = s.ToastCopyChord ?? "";
        // 手势是唯一的全局触发路径。先应用手势（填引擎绑定表 + 挂键事件汇/鼠标钩子，置 KeySink），
        // 再装键盘钩子（Install 据 KeySink 决定装不装）。
        Gestures.Apply(s.Gestures);
        Hotkeys.Install();
    }

    System.IO.FileSystemWatcher? _settingsWatcher;
    System.Windows.Threading.DispatcherTimer? _reloadDebounce;

    /// <summary>监听 settings.json 外部改动（用户手动编辑/脚本切换）：热重载设置并重挂热键。</summary>
    void WatchSettingsFile()
    {
        try
        {
            _reloadDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _reloadDebounce.Tick += (_, _) =>
            {
                _reloadDebounce!.Stop();
                if (Settings.RecentlySelfWritten) return; // 忽略本进程自己的落盘
                Settings.Reload();
                var s = Settings.Current;
                s.ApplyPalette();
                Loc.Apply(s.UiLanguage);
                InstallHotkeys();
                Trace.Log($"settings reloaded: gestures={s.Gestures.Enabled}/{s.Gestures.Bindings.Count}");
            };
            _settingsWatcher = new System.IO.FileSystemWatcher(System.IO.Path.GetDirectoryName(SettingsService.FilePath)!, "settings.json")
            { NotifyFilter = System.IO.NotifyFilters.LastWrite, EnableRaisingEvents = true };
            _settingsWatcher.Changed += (_, _) =>
            {
                // 投递而非阻塞：watcher 线程不该等 UI（同 Dispatch 的理由，只是危害小）
                try { _reloadDebounce?.Dispatcher.BeginInvoke(() => { _reloadDebounce!.Stop(); _reloadDebounce.Start(); }); }
                catch { }
            };
        }
        catch { }
    }

    /// <summary>当前是否以管理员权限运行。</summary>
    public static bool IsElevated => StartupService.IsElevated;

    private readonly SemaphoreSlim _startupGate = new(1, 1);

    /// <summary>先登记登录入口，再保存设置；目标权限子进程等待当前实例释放后接管。</summary>
    /// <param name="enable">是否启用登录自启。</param>
    /// <param name="elevated">是否要求管理员权限。</param>
    /// <param name="arguments">交接后的应用参数。</param>
    /// <returns>登记成功、取消或失败的结果。</returns>
    public async Task<StartupResult> ConfigureStartupAsync(bool enable, bool elevated, string? arguments = null)
    {
        using var activity = BackgroundWork.Hold();
        await _startupGate.WaitAsync();
        try
        {
            var change = await Task.Run(() => StartupService.Configure(enable, elevated, elevated != IsElevated, arguments, Settings));
            if (change.Result is StartupResult.Cancelled or StartupResult.Failed) return change.Result;
            Settings.AcceptStartup(enable, elevated);
            if (change.Restarted)
            {
                ResidentBridge.RetireHost();
                Shutdown();
                System.Windows.Application.Current?.Shutdown();
            }
            return change.Result;
        }
        catch (Exception ex) { Trace.Log("startup preference failed: " + ex); return StartupResult.Failed; }
        finally { _startupGate.Release(); }
    }

    /// <summary>把钩子动作投递到 UI 线程，绝不阻塞。
    /// 钩子回调占着全系统输入链：阻塞 Invoke 会让整台机器的键盘卡住（等 WGC 初始化可达 ~130ms），
    /// 且超过 LowLevelHooksTimeout 会被系统静默摘钩。
    /// Send 优先级高于 Input、同优先级 FIFO —— Begin/End 的先后顺序因此保持。</summary>
    static void Dispatch(Action a)
    {
        var app = System.Windows.Application.Current;
        if (app == null) { a(); return; }
        try { app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Send, a); }
        catch { /* UI 线程已在关闭 */ }
    }
}
