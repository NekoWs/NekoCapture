using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using NekoCapture.Core;
using NekoCapture.Overlays;
using NekoCapture.Runtime;
using Trace = NekoCapture.Core.Trace;

namespace NekoCapture.Services;

/// <summary>预热界面服务、同步输入快照并整理空闲缓存；常驻进程独立维护托盘和全局手势。</summary>
internal static class ResidentBridge
{
    private static readonly string[] Arguments = Environment.GetCommandLineArgs();
    /// <summary>当前进程由轻量宿主按需启动。</summary>
    internal static bool IsWorker { get; } = Arguments.Contains(ResidentProtocol.WorkerFlag);
    // 仅显式指定实例名和隔离目录时分开独立界面，避免试用窗口把二次启动请求送给日用实例。
    private static string StandaloneSuffix => !IsWorker && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NC_SETTINGS_DIR"))
        && ResidentProtocol.Suffix is { Length: > 0 } suffix ? ".Standalone" + suffix : "";
    /// <summary>本配置的界面互斥名称。</summary>
    internal static string UiMutexName => @"Local\NekoCapture.SingleInstance" + (IsWorker ? ".Worker" + ResidentProtocol.Suffix : StandaloneSuffix);
    /// <summary>启动命令只转发到对应界面实例的消息窗口。</summary>
    internal static string UiSinkName => "NekoCapture.MessageSink" + StandaloneSuffix;
    private static string ResidentPath => Environment.GetEnvironmentVariable("NC_TEST_NO_FG") == "1"
        && Environment.GetEnvironmentVariable("NC_RESIDENT_PATH") is { Length: > 0 } path ? path
            : Path.Combine(AppContext.BaseDirectory, "NekoCapture.Resident.exe");
    private static readonly Queue<Action> Deferred = new();
    private static DispatcherTimer? _idle;
    private static bool _saving, _retiring;
    private static long _activity, _quietSince;
    private static SettingsService? _settings;

    /// <summary>将常规启动交给原生宿主；无原生组件或隔离测试未显式启用时保留单进程模式。</summary>
    /// <param name="arguments">应用参数。</param>
    /// <returns>已交给常驻宿主或提权交接时为 true。</returns>
    internal static bool TryBootstrap(string[] arguments)
    {
        bool forced = Environment.GetEnvironmentVariable("NC_RESIDENT_ENABLED") == "1";
        bool scripted = Environment.GetEnvironmentVariable("NC_TEST_NO_FG") == "1"
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NC_SETTINGS_DIR"));
        if (IsWorker || Environment.GetEnvironmentVariable("NC_RESIDENT_DISABLED") == "1" || (scripted && !forced) || !File.Exists(ResidentPath)) return false;
        string[] request = StartupRequest(arguments);
        if (ResidentProtocol.Send(ResidentProtocol.FindHost(), request)) return true;
        try
        {
            using var bootstrap = new Mutex(false, @"Local\NekoCapture.Bootstrap" + ResidentProtocol.Suffix);
            try { if (!bootstrap.WaitOne(5000)) return false; }
            catch (AbandonedMutexException) { }
            try
            {
                if (ResidentProtocol.Send(ResidentProtocol.FindHost(), request)) return true;
                var settings = new SettingsService();
                settings.Current.ApplyPalette(); Loc.Apply(settings.Current.UiLanguage);
                if (StartupService.ShouldElevate(arguments, scripted || Environment.GetEnvironmentVariable("NC_NO_ELEVATE") == "1",
                    StartupService.IsElevated, settings.Current.RunAsAdmin))
                {
                    var change = StartupService.Configure(settings.Current.RunAtStartup, true, true, StartupService.QuoteArguments(arguments), settings);
                    if (change.Result is not (StartupResult.Cancelled or StartupResult.Failed)) return true;
                }
                if (!scripted && StartupService.IsElevated && settings.Current is { RunAtStartup: true, RunAsAdmin: true })
                    StartupService.Apply(true, true);
                WriteManifest(SnapshotInputs(settings));
                using var resident = Process.Start(new ProcessStartInfo(ResidentPath) { UseShellExecute = false, CreateNoWindow = true });
                var wait = Stopwatch.StartNew();
                while (ResidentProtocol.FindHost() == IntPtr.Zero && wait.ElapsedMilliseconds < 3000) Thread.Sleep(20);
                if (!ResidentProtocol.Send(ResidentProtocol.FindHost(), request)) return false;
                if (request.Length == 0 && settings.Current.StartupToast) ResidentProtocol.Send(ResidentProtocol.FindHost(), ["--resident-welcome"]);
                return true;
            }
            finally { bootstrap.ReleaseMutex(); }
        }
        catch (Exception error) { Trace.Log("resident bootstrap: " + error); return false; }
    }

    private static string[] StartupRequest(string[] arguments)
    {
        string[] flags = ["--settings", "--help", "--edit-last", "--edit-last-video", "--scroll", "--delay", "--pin-clip", "--pause-toggle",
            "--ocr", "--welcome", "--picker", "--tray-menu", "--editor", "--pin", "--run-binding"];
        int index = Array.FindIndex(arguments, argument => flags.Contains(argument));
        if (Environment.GetEnvironmentVariable("NC_TEST_NO_FG") == "1")
        {
            int test = Array.FindIndex(arguments, argument => argument is "--run-binding" or "--resident-test-key" or "--editorkey" or "--resident-test-stall");
            if (test >= 0) index = test;
        }
        return index < 0 ? [] : arguments[index..];
    }

    /// <summary>连接运行中的界面，恢复惰性产物并发布真实可运行绑定。</summary>
    internal static void InitializeWorker()
    {
        if (!IsWorker) return;
        _settings = AppHost.Current.Settings;
        AppHost.Current.Controller.RestoreResidentSession();
        InputsChanged();
        _settings.Changed += InputsChanged;
        int paused = Array.IndexOf(Arguments, "--resident-paused");
        HotkeyManager.Paused = paused >= 0 && Arguments.ElementAtOrDefault(paused + 1) == "1";
        _quietSince = Environment.TickCount64;
        _idle = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(500) };
        _idle.Tick += IdleTick; _idle.Start();
        ResidentProtocol.Send(ResidentProtocol.FindHost(), ["--resident-ready", Environment.ProcessId.ToString()]);
    }

    private static bool _writingInputs, _inputsPending;

    // 设置变化时只排队一次。界面继续响应，当前写入完成后直接发布最新配置。
    private static async void InputsChanged()
    {
        if (_settings == null) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            if (!dispatcher.HasShutdownStarted) _ = dispatcher.BeginInvoke(new Action(InputsChanged));
            return;
        }
        if (_writingInputs) { _inputsPending = true; return; }
        _writingInputs = true;
        try
        {
            do
            {
                _inputsPending = false;
                try
                {
                    var snapshot = SnapshotInputs(_settings);
                    await BackgroundWork.Run(() => { WriteManifest(snapshot); return true; });
                }
                catch (Exception error) { Trace.Log("resident inputs: " + error); }
            } while (_inputsPending && _settings != null);
        }
        finally { _writingInputs = false; }
    }

    /// <summary>配色变化时排队发布常驻托盘图标与加载身份。</summary>
    internal static void RefreshTray() => InputsChanged();

    private static (ResidentManifest Manifest, TrayService.IconStyle Style) SnapshotInputs(SettingsService settings)
    {
        var value = settings.Current;
        var style = TrayService.CurrentIconStyle;
        var clicks = TriggerExecution.TrayClicks(value.Gestures);
        var manifest = new ResidentManifest
        {
            Enabled = value.Gestures.Enabled,
            HotkeyBoost = value.HotkeyBoost,
            TraySingle = clicks.Single, TrayDouble = clicks.Double,
            Inputs = value.Gestures.ToBindings().Select(binding => new ResidentInput
            {
                Id = binding.Id, Key = binding.Chord.Key, Mods = (int)binding.Chord.Mods, Trigger = (int)binding.Trigger,
                Priority = binding.Priority, DoubleClickMs = binding.DoubleClickMs, LongPressMs = binding.LongPressMs
            }).ToArray(),
            Tooltip = TrayService.ActiveTip(value),
            IconRevision = style.Revision,
            PausedTooltip = Loc.T(K.Tray.NekoCapturePausedHotkeysReleased)
        };
        manifest.Signature = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value.Gestures)));
        return (manifest, style);
    }

    private static void WriteManifest((ResidentManifest Manifest, TrayService.IconStyle Style) snapshot)
    {
        var (manifest, style) = snapshot;
        manifest.SourceTicks = File.Exists(SettingsService.FilePath) ? File.GetLastWriteTimeUtc(SettingsService.FilePath).Ticks : 0;
        TrayService.SaveResidentIcons(style);
        string json = JsonSerializer.Serialize(manifest, ResidentJson.Default.ResidentManifest);
        if (File.Exists(ResidentProtocol.ManifestPath))
        {
            using var file = new FileStream(ResidentProtocol.ManifestPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            if (reader.ReadToEnd() == json) return;
        }
        string temporary = ResidentProtocol.ManifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json);
            File.Move(temporary, ResidentProtocol.ManifestPath, overwrite: true);
        }
        finally { try { File.Delete(temporary); } catch { } }
    }

    /// <summary>受理常驻命令；菜单立即显示，操作产物的请求等待快照保存完成。</summary>
    /// <param name="sender">发送方窗口。</param>
    /// <param name="payload">WM_COPYDATA 参数。</param>
    /// <returns>合法命令已受理时为 true。</returns>
    internal static bool Receive(IntPtr sender, IntPtr payload)
    {
        long received = Stopwatch.GetTimestamp();
        if (!IsWorker || _retiring || ResidentProtocol.Receive(sender, payload, ResidentPath) is not { } arguments) return false;
        _activity++; _quietSince = Environment.TickCount64;
        // 窗口入口与热键入口不等会话保存：保存的是上一份产物的元数据，和打开选区/菜单无关。
        // 让它们走 Send 并立即执行，用户不必为后台写盘多等一拍。
        bool immediate = arguments.FirstOrDefault() is "--tray-menu" or "--picker" or "--run-binding"
            or "--run-trigger" or "--settings" or "--help" or "--scroll" or "--delay" or "--pin-clip"
            or "--pause-toggle" or "--welcome" or "--resident-welcome" or "--editor" or "--pin";
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            EnsureIdleTimer();
            if (arguments.FirstOrDefault() is "--run-binding" or "--run-trigger" or "--picker")
                Capture.PickerTiming.Dispatch(arguments, received, () => Execute(arguments));
            else if (immediate || !_saving) Execute(arguments);
            else Deferred.Enqueue(() => Execute(arguments));
        }, immediate ? DispatcherPriority.Send : DispatcherPriority.Normal);
        return true;
    }

    /// <summary>托盘动作在 UI 线程执行；保存快照期间与其他请求共同按到达顺序等待。</summary>
    /// <param name="action">菜单选择对应的实际动作。</param>
    internal static void RunTrayAction(Action action)
    {
        _activity++; _quietSince = Environment.TickCount64;
        EnsureIdleTimer();
        if (_saving) Deferred.Enqueue(action); else action();
    }

    /// <summary>空闲整理完成后停掉 500 ms 检查，让进程真正静下来；下一次入口再唤醒。</summary>
    private static void EnsureIdleTimer()
    {
        if (_idle is { IsEnabled: false }) _idle.Start();
    }

    private static void Execute(string[] arguments)
    {
        var host = AppHost.Current;
        host.Controller.NoteActivity();
        string command = arguments.FirstOrDefault() ?? "";
        switch (command)
        {
            case "--run-binding":
                var dto = host.Settings.Current.Gestures.Bindings.FirstOrDefault(binding => binding.Id == arguments.ElementAtOrDefault(1) && binding.Enabled);
                if (dto?.ToBinding() is { } binding) GestureInvoker.RunOnUi(host, binding, dto);
                break;
            case "--settings": SettingsWindow.ShowOrFocus(Page(arguments)); break;
            case "--help": HelpWindow.ShowOrFocus(); break;
            case "--edit-last": host.Controller.EditLastStill(); break;
            case "--edit-last-video": _ = host.Controller.EditLastVideoAsync(); break;
            case "--scroll": host.Controller.BeginScrollCapture(); break;
            case "--delay": host.Controller.BeginDelayedCapture(); break;
            case "--pin-clip": _ = host.Controller.PinFromClipboardAsync(); break;
            case "--pause-toggle": host.Tray.TogglePause(); break;
            case "--ocr": host.Controller.OcrStoredStill(); break;
            case "--resident-welcome":
                bool firstRun = !host.Settings.Current.FirstRunHintShown;
                if (firstRun) host.Settings.Mutate(settings => settings.FirstRunHintShown = true);
                WelcomeToast.Show(host.Settings.Current.Gestures.CaptureKeyText(), host.Settings.Current.Gestures.RecordKeyText(), firstRun);
                break;
            case "--welcome":
                var gestures = host.Settings.Current.Gestures;
                WelcomeToast.Show(gestures.CaptureKeyText(), gestures.RecordKeyText());
                break;
            case "--run-trigger": TriggerExecution.Run(host, arguments.ElementAtOrDefault(1) ?? ""); break;
            case "--picker": host.Controller.BeginScopeSelection(); break;
            case "--tray-menu":
                host.Tray.ShowMenu(long.TryParse(arguments.ElementAtOrDefault(1), out long requestedAt) ? requestedAt : Environment.TickCount64);
                break;
            case "--editor": if (arguments.ElementAtOrDefault(1) is { } png) host.Controller.OpenEditorWithPng(png); break;
            case "--pin": if (arguments.ElementAtOrDefault(1) is { } image) host.Controller.PinWithPng(image); break;
            case "--resident-sync": InputsChanged(); break;
            case "--resident-refresh-hook": host.Hotkeys.Install(); break;
            case "--editorkey":
                if (Environment.GetEnvironmentVariable("NC_TEST_NO_FG") == "1" && int.TryParse(arguments.ElementAtOrDefault(1), out int key))
                    host.Controller.FeedEditorKey(System.Windows.Input.ModifierKeys.None, System.Windows.Input.KeyInterop.KeyFromVirtualKey(key));
                break;
            case "--resident-test-stall":
                if (Environment.GetEnvironmentVariable("NC_TEST_NO_FG") == "1" && int.TryParse(arguments.ElementAtOrDefault(1), out int delay)) Thread.Sleep(Math.Clamp(delay, 0, 1500));
                break;
            case "--resident-exit": Application.Current.Shutdown(); break;
        }
    }

    private static string? Page(string[] arguments)
    {
        int index = Array.IndexOf(arguments, "--page");
        return index >= 0 ? arguments.ElementAtOrDefault(index + 1) : null;
    }

    private static async void IdleTick(object? sender, EventArgs args)
    {
        if (_saving) return;
        bool visible = Application.Current.Windows.Cast<Window>().Any(window => window.IsVisible);
        if (visible || Busy) { _quietSince = Environment.TickCount64; return; }
        if (Environment.TickCount64 - _quietSince < 3000) return;
        // 冷启动时若首个命令先到，预热会被捕获状态跳过；之后回到空闲就补一次，
        // 让下一击重新走已渲染的选区壳。
        AppHost.Current.Controller.WarmPicker();
        _saving = true; long generation = _activity;
        try
        {
            await AppHost.Current.Controller.SaveResidentSessionAsync(idle: true);
            if (generation == _activity && Deferred.Count == 0 && !Busy)
            {
                AppHost.Current.Controller.ReleaseResidentBuffers();
                if (ElementProbe.Stalled)
                { _idle?.Stop(); _retiring = true; Application.Current.Shutdown(); return; }
                if (_settings?.Current.HotkeyBoost != true) Memory.ReclaimIdleFrames();
                _idle?.Stop();
                Trace.Log("resident idle-ready");
                return;
            }
        }
        catch (Exception error)
        {
            Trace.Log("resident suspend: " + error);
            _quietSince = Environment.TickCount64 + 30000;
        }
        finally { _saving = false; }
        while (Deferred.TryDequeue(out var request)) request();
    }

    /// <summary>捕获、产物处理或组件安装尚未结束。</summary>
    internal static bool Busy => !AppHost.Current.Controller.CanSuspend
        || BackgroundWork.Busy || VideoComponentInstall.AnyBusy;

    /// <summary>常驻会话正在写盘；此时清空工作集会让保存线程与产物页一起换出。</summary>
    internal static bool Saving => _saving;

    /// <summary>同步运行时暂停状态；仅传递布尔状态，不传递按键。</summary>
    /// <param name="paused">是否暂停全局手势。</param>
    /// <param name="byUser">用户是否主动暂停，供托盘和新界面进程使用。</param>
    internal static void PublishPause(bool paused, bool byUser)
    {
        if (IsWorker) ResidentProtocol.Send(ResidentProtocol.FindHost(), ["--resident-pause", paused ? "1" : "0", byUser ? "1" : "0"]);
    }

    /// <summary>权限重启或主动退出前收起原生宿主，下一实例按目标权限重建。</summary>
    internal static void RetireHost()
    {
        if (!IsWorker) return;
        ResidentProtocol.Send(ResidentProtocol.FindHost(), ["--resident-retire"]);
        var wait = Stopwatch.StartNew();
        while (ResidentProtocol.FindHost() != IntPtr.Zero && wait.ElapsedMilliseconds < 1000) Thread.Sleep(10);
    }

    /// <summary>解除当前界面的配置订阅与空闲检查。</summary>
    internal static void StopWorker()
    {
        _idle?.Stop();
        if (_settings != null) _settings.Changed -= InputsChanged;
        _settings = null;
    }
}
