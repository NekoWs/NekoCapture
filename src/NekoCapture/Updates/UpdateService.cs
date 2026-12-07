using System.Diagnostics;
using System.IO;
using NekoCapture.Core;
using NekoCapture.Overlays;
using NekoCapture.Services;
using Trace = NekoCapture.Core.Trace;

namespace NekoCapture.Updates;

/// <summary>管理启动检查、版本跳过、下载与安装交接。</summary>
internal sealed partial class UpdateService : IDisposable
{
    private const int DeltaRejected = 24;
    private readonly SettingsService _settings;
    private readonly CaptureController _controller;
    private readonly CancellationTokenSource _shutdown = new();
    private CancellationTokenSource? _download;
    private UpdateToast? _toast;
    private IDisposable? _toastLease;

    /// <summary>创建更新服务，所有界面操作从 UI 线程进入。</summary>
    /// <param name="settings">配置服务。</param>
    /// <param name="controller">捕获任务状态。</param>
    internal UpdateService(SettingsService settings, CaptureController controller) { _settings = settings; _controller = controller; }

    /// <summary>当前产品版本。</summary>
    internal static string CurrentVersion => typeof(UpdateService).Assembly.GetName().Version!.ToString(3);

    /// <summary>按设置在启动后检查一次；同一常驻会话的界面重建不重复检查。</summary>
    internal async void Start()
    {
        if (!_settings.Current.AutoCheckUpdates || Environment.GetEnvironmentVariable("NC_TEST_NO_FG") == "1") return;
        try
        {
            bool first = await BackgroundWork.Run(() =>
            {
                var host = Runtime.ResidentProtocol.FindHost();
                uint pid = (uint)Environment.ProcessId;
                if (host != IntPtr.Zero) Native.Win32.GetWindowThreadProcessId(host, out pid);
                using var process = Process.GetProcessById((int)pid);
                string session = pid + ":" + process.StartTime.ToUniversalTime().Ticks;
                string path = Path.Combine(SettingsService.Dir, "update-session.txt");
                if (File.Exists(path) && File.ReadAllText(path) == session) return false;
                Directory.CreateDirectory(SettingsService.Dir); File.WriteAllText(path, session);
                return true;
            });
            if (first && !_shutdown.IsCancellationRequested) await CheckAsync(false);
        }
        catch (Exception ex) { Trace.Log("update startup: " + ex.Message); }
    }

    private void CloseToast()
    {
        if (_toast is { } toast) { toast.IsHitTestVisible = false; Fluent.CloseWithFade(toast); }
        _toast = null;
        _toastLease?.Dispose(); _toastLease = null;
    }

    private async void Install(UpdateRelease release)
    {
        if (_download != null || _shutdown.IsCancellationRequested) return;
        using var activity = BackgroundWork.Hold();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _download = cancellation;
        UpdatePreparation.Ready? prepared = null;
        bool reserved = false;
        var disabled = new List<(System.Windows.Window Window, bool Enabled)>();
        try
        {
            var delta = UpdateDeltaPackage.ForVersion(release, CurrentVersion);
            do
            {
                Downloaded = 0;
                DownloadTotal = delta?.Length ?? release.Length;
                Publish(UpdateStage.Downloading);
                _toast?.SetProgress(0, DownloadTotal);
                var progress = new Progress<(long Done, long Total)>(value =>
                {
                    if (Stage != UpdateStage.Downloading) return;
                    Downloaded = value.Done; DownloadTotal = value.Total;
                    _toast?.SetProgress(Downloaded, DownloadTotal); Changed?.Invoke();
                });
                prepared = await Task.Run(() => UpdatePreparation.PrepareAsync(release, delta, AppContext.BaseDirectory,
                    progress, cancellation.Token));
                cancellation.Token.ThrowIfCancellationRequested();
                Publish(UpdateStage.Waiting);
                _toast?.SetWaiting(false);
                while (BackgroundWork.ActiveCount > (_toastLease != null ? 2 : 1) || !_controller.TryReserveUpdate())
                    await Task.Delay(250, cancellation.Token);
                reserved = true;
                foreach (System.Windows.Window window in System.Windows.Application.Current.Windows)
                {
                    if (ReferenceEquals(window, _toast)) continue;
                    disabled.Add((window, window.IsEnabled)); window.IsEnabled = false;
                }
                await _controller.SaveResidentSessionAsync();
                cancellation.Token.ThrowIfCancellationRequested();
                Publish(UpdateStage.Installing);
                _toast?.SetWaiting(true);
                int exitCode = await RunInstallerAsync(prepared.Path, prepared.IsDelta, cancellation.Token);
                if (exitCode == 0) { CloseToast(); break; }
                // 增量安装器在关闭主程序和写入安装目录前报告载荷校验失败。
                if (exitCode != DeltaRejected || !prepared.IsDelta) throw new IOException("Installer exit code " + exitCode);
                Trace.Log("update delta fallback: installer rejected reconstructed payload");
                prepared.Finish(false); prepared = null;
                ReleaseHandoff();
                delta = null;
            } while (true);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Publish(UpdateStage.Cancelled); CloseToast();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!_shutdown.IsCancellationRequested) Publish(_dismissedStage);
        }
        catch (Exception ex)
        {
            Trace.Log("update install: " + ex); Publish(UpdateStage.Failed); _toast?.SetFailed();
        }
        finally
        {
            _download = null; Changed?.Invoke();
            ReleaseHandoff();
            prepared?.Finish(Stage == UpdateStage.Failed);
        }

        void ReleaseHandoff()
        {
            if (reserved) { _controller.ReleaseUpdate(); reserved = false; }
            foreach (var item in disabled) item.Window.IsEnabled = item.Enabled;
            disabled.Clear();
        }
    }

    private static async Task<int> RunInstallerAsync(string installer, bool incremental, CancellationToken cancellation)
    {
        var start = new ProcessStartInfo(installer) { UseShellExecute = true, WorkingDirectory = Environment.SystemDirectory };
        bool elevated = StartupService.IsElevated;
        if (!elevated) start.Verb = "runas";
        start.Arguments = StartupService.QuoteArguments(new[] { "--silent", "--restart", "--dir", Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
            "--settings", SettingsService.FilePath, "--language", Loc.IsEnglish ? "en" : "zh" }
            .Concat(elevated ? new[] { "--restart-elevated" } : Array.Empty<string>()));
        Process? launched;
        try { launched = Process.Start(start); }
        catch (System.ComponentModel.Win32Exception ex) when (incremental && ex.NativeErrorCode != 1223)
        {
            Trace.Log("update delta installer start: " + ex.Message);
            return DeltaRejected;
        }
        if (launched == null && incremental) return DeltaRejected;
        using var process = launched ?? throw new IOException("Installer did not start");
        await process.WaitForExitAsync(cancellation);
        return process.ExitCode;
    }

    /// <summary>停止检查与下载，关闭更新提示。</summary>
    public void Dispose() { _currentNoticeTimer?.Stop(); _shutdown.Cancel(); _download?.Cancel(); CloseToast(); }
}
