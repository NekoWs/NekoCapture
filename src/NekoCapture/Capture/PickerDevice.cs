using System.Runtime.InteropServices;
using Windows.Graphics.Capture;

namespace NekoCapture.Capture;

/// <summary>为选区保留一套显示器捕获项和 D3D11 设备。取帧期间独占，不缓存会话、纹理或画面。</summary>
internal sealed class PickerDevice : IDisposable
{
    private sealed record Target(MonitorInfo Monitor, IntPtr Handle, GraphicsCaptureItem Item, DesktopSnapshot.SnapshotDevice Device);

    private readonly object _gate = new();
    private Target? _ready;
    private bool _disposed, _warming;

    /// <summary>仅用于整屏定格的空白像素。</summary>
    internal PickerBuffers Buffers { get; } = new();

    private static Target Create(MonitorInfo monitor, IntPtr handle, PickerTiming? timing = null)
    {
        var item = WgcNative.CreateItemForMonitor(handle);
        timing?.Mark("hdrItemCreated");
        return new(monitor, handle, item, new DesktopSnapshot.SnapshotDevice(handle));
    }

    /// <summary>在后台准备空白像素、HDR 捕获项与设备，不启动捕获会话。</summary>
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
                float? white = DisplayHdr.GetSdrWhiteScale(monitor.DeviceName);
                Buffers.Prepare(monitor.Bounds.W, monitor.Bounds.H, white.HasValue);
                if (white.HasValue) DesktopSnapshot.PrepareOpaqueTable(1f / white.Value);
                lock (_gate)
                    if (_disposed || (white.HasValue && _ready?.Monitor == monitor && _ready.Handle == handle)) return;
                Store(white.HasValue ? Create(monitor, handle) : null);
            }
            catch (Exception error) { Core.Trace.Log("picker device warmup: " + error.Message); }
            finally { lock (_gate) _warming = false; }
        });
    }

    /// <summary>独占匹配的预热资源，按当前参考白采集新帧。失效的捕获项与设备一起重建一次。</summary>
    /// <param name="monitor">本次定格的完整显示器。</param>
    /// <param name="handle">本次捕获的 HMONITOR。</param>
    /// <param name="white">当前 SDR 参考白倍率。</param>
    /// <param name="timing">本次选区的分段计时。</param>
    /// <returns>同帧的 BGRA 与 HDR 像素。</returns>
    internal CapturedFrame Grab(MonitorInfo monitor, IntPtr handle, float white, PickerTiming? timing = null)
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
        timing?.Mark(cached != null ? "hdrDeviceHit" : "hdrDeviceMiss");
        if (cached != null)
        {
            try { return Capture(cached); }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                timing?.Mark("hdrDeviceRetry");
                Core.Trace.Log("picker target expired: " + error.Message);
            }
        }
        var target = Create(monitor, handle, timing);
        timing?.Mark("hdrDeviceCreated");
        return Capture(target);

        CapturedFrame Capture(Target target)
        {
            CapturedFrame frame;
            try
            {
                frame = DesktopSnapshot.ReadScRgbFrame(target.Item, target.Device, white, preserveAlpha: false,
                    expected: monitor.Bounds, buffers: Buffers, timing: timing);
            }
            catch
            {
                target.Device.Dispose();
                throw;
            }
            Store(target);
            return frame;
        }
    }

    private void Store(Target? target)
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                (_ready, target) = (target, _ready);
            }
        }
        target?.Device.Dispose();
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
        target?.Device.Dispose();
    }
}
