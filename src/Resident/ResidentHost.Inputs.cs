using NekoCapture.Runtime;

namespace NekoCapture.Resident;

/// <summary>串行读取常驻快照，协调线程只接收读取完成的结果。</summary>
internal sealed partial class ResidentHost
{
    private readonly AutoResetEvent _inputReadReady = new(false);
    private readonly Thread _inputReader;
    private readonly object _readResultGate = new();
    private readonly Queue<InputReadResult> _readResults = new();
    private int _reloadTrayRequested;

    private sealed record InputReadResult(ResidentManifest? Manifest, bool Stale, IntPtr Icon, IntPtr PausedIcon, bool RefreshTray)
    {
        /// <summary>释放未转交协调线程的图标。</summary>
        internal void ReleaseIcons()
        {
            if (Icon != IntPtr.Zero) DestroyIcon(Icon);
            if (PausedIcon != IntPtr.Zero) DestroyIcon(PausedIcon);
        }
    }

    private void RequestInputRead(bool refreshTray = false)
    {
        if (refreshTray) Interlocked.Exchange(ref _reloadTrayRequested, 1);
        _inputReadReady.Set();
    }

    private void ReadInputs()
    {
        long manifestTicks = -1;
        ResidentManifest manifest = new();
        while (!_stopping)
        {
            _inputReadReady.WaitOne();
            if (_stopping) break;
            bool refreshTray = Interlocked.Exchange(ref _reloadTrayRequested, 0) != 0;
            IntPtr icon = IntPtr.Zero, pausedIcon = IntPtr.Zero;
            try
            {
                long stamp = File.Exists(ResidentProtocol.ManifestPath) ? File.GetLastWriteTimeUtc(ResidentProtocol.ManifestPath).Ticks : 0;
                string settings = Path.Combine(ResidentProtocol.DirectoryPath, "settings.json");
                ResidentManifest? changed = null;
                if (stamp != manifestTicks && stamp != 0)
                {
                    changed = ResidentProtocol.ReadManifest();
                    if (changed != null) manifest = changed;
                }
                if (changed != null || refreshTray)
                {
                    icon = LoadTrayIcon(manifest.IconFile);
                    pausedIcon = LoadTrayIcon(manifest.PausedIconFile);
                }
                bool stale = stamp == 0 || (File.Exists(settings) && File.GetLastWriteTimeUtc(settings).Ticks != manifest.SourceTicks);
                var result = new InputReadResult(changed, stale, icon, pausedIcon, refreshTray || stamp != manifestTicks);
                lock (_readResultGate)
                {
                    if (_stopping) break;
                    _readResults.Enqueue(result);
                    icon = pausedIcon = IntPtr.Zero; // 结果队列接管图标所有权。
                }
                manifestTicks = stamp;
                QueueWork(["--inputs-read"]);
            }
            catch (Exception error) { Log(error); }
            finally
            {
                if (icon != IntPtr.Zero) DestroyIcon(icon);
                if (pausedIcon != IntPtr.Zero) DestroyIcon(pausedIcon);
            }
        }
    }

    private static IntPtr LoadTrayIcon(string name)
    {
        string path = Path.Combine(ResidentProtocol.DirectoryPath, Path.GetFileName(name));
        return File.Exists(path) ? TrayIconSource.LoadFile(path) : IntPtr.Zero;
    }

    private void ApplyReadResult()
    {
        InputReadResult result;
        lock (_readResultGate)
        {
            if (!_readResults.TryDequeue(out result!)) return;
        }
        if (result.Manifest is { } manifest)
        {
            _manifest = manifest;
            _manifests.Enqueue(manifest);
            PostMessage(_window, 0x8002, IntPtr.Zero, IntPtr.Zero);
        }
        ReplaceIcon(ref _icon, result.Icon);
        ReplaceIcon(ref _pausedIcon, result.PausedIcon);
        if (result.RefreshTray) UpdateIcon();
        if (result.Stale && !_syncRequested)
        {
            _syncRequested = true;
            _pending.Enqueue(["--resident-sync"]);
            StartWorker();
            FlushPending();
        }
        if (!result.Stale) _syncRequested = false;
    }

    private static void ReplaceIcon(ref IntPtr target, IntPtr icon)
    {
        if (icon == IntPtr.Zero) return;
        if (target != IntPtr.Zero) DestroyIcon(target);
        target = icon;
    }

    private void StopInputReader()
    {
        _inputReadReady.Set();
        lock (_readResultGate)
        {
            while (_readResults.TryDequeue(out var pending)) pending.ReleaseIcons();
        }
        // 慢盘读取可能尚未完成，退出时无需等待它。
    }
}
