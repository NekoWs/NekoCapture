using System.Runtime.InteropServices;
using Windows.Graphics.Capture;

namespace NekoCapture.Capture;

/// <summary>为选区保留一套显示器捕获项和 D3D11 设备。取帧期间独占，不缓存会话、纹理或画面。</summary>
internal sealed class PickerDevice : IDisposable
{
    private sealed record Target(MonitorInfo Monitor, IntPtr Handle, GraphicsCaptureItem Item, IntPtr Device);

    private readonly object _gate = new();
    private Target? _ready;
    private bool _disposed, _used, _warming;

    private static Target Create(MonitorInfo monitor, IntPtr handle)
    {
        var item = WgcNative.CreateItemForMonitor(handle);
        return new(monitor, handle, item, WgcNative.CreateDirect3DDeviceForDisplay(handle, out _));
    }

    /// <summary>在后台准备 HDR 捕获项与设备。空闲整理时替换用过的设备，释放驱动暂存区。</summary>
    /// <param name="monitor">下次选区预计使用的显示器。</param>
    internal void Warm(MonitorInfo monitor)
    {
        lock (_gate)
        {
            if (_disposed || _warming) return;
            _warming = true;
        }
        _ = Task.Run(() =>
        {
            try
            {
                var handle = monitor.ResolveHMonitor();
                bool hdr = DisplayHdr.GetSdrWhiteScale(monitor.DeviceName) != null;
                lock (_gate)
                    if (_disposed || (hdr && !_used && _ready?.Monitor == monitor && _ready.Handle == handle)) return;
                Store(hdr ? Create(monitor, handle) : null, used: false);
            }
            catch (Exception error) { Core.Trace.Log("picker device warmup: " + error.Message); }
            finally { lock (_gate) _warming = false; }
        });
    }

    /// <summary>独占匹配的预热资源，按当前参考白采集新帧。失效的捕获项与设备一起重建一次。</summary>
    /// <param name="monitor">本次定格的完整显示器。</param>
    /// <param name="handle">本次捕获的 HMONITOR。</param>
    /// <param name="white">当前 SDR 参考白倍率。</param>
    /// <returns>同帧的 BGRA 与 HDR 像素。</returns>
    internal CapturedFrame Grab(MonitorInfo monitor, IntPtr handle, float white)
    {
        Target? cached = null;
        lock (_gate)
        {
            if (_ready?.Monitor == monitor && _ready.Handle == handle)
            {
                cached = _ready;
                _ready = null;
            }
        }
        if (cached != null)
        {
            try { return Capture(cached); }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                Core.Trace.Log("picker target expired: " + error.Message);
            }
        }
        return Capture(Create(monitor, handle));

        CapturedFrame Capture(Target target)
        {
            CapturedFrame frame;
            try
            {
                frame = DesktopSnapshot.ReadScRgbFrame(target.Item, target.Device, white, preserveAlpha: false,
                    expected: monitor.Bounds);
            }
            catch
            {
                Marshal.Release(target.Device);
                throw;
            }
            Store(target, used: true);
            return frame;
        }
    }

    private void Store(Target? target, bool used)
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _used = used;
                (_ready, target) = (target, _ready);
            }
        }
        if (target != null) Marshal.Release(target.Device);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Target? target;
        lock (_gate)
        {
            _disposed = true;
            target = _ready;
            _ready = null;
        }
        if (target != null) Marshal.Release(target.Device);
    }
}
