using System.Runtime.InteropServices;

namespace NekoCapture.Capture;

/// <summary>为选区保留一个空闲的 D3D11 设备。取帧期间由调用方独占，不缓存会话、纹理或画面。</summary>
internal sealed class PickerDevice : IDisposable
{
    private readonly object _gate = new();
    private IntPtr _monitor, _device;
    private bool _disposed;

    /// <summary>在后台为当前 HDR 显示器创建设备，不启动屏幕采集。</summary>
    /// <param name="monitor">隐藏选区窗所在的显示器。</param>
    internal void Warm(MonitorInfo monitor)
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (DisplayHdr.GetSdrWhiteScale(monitor.DeviceName) == null) return;
                var handle = monitor.ResolveHMonitor();
                lock (_gate) if (_disposed || _device != IntPtr.Zero) return;
                Return(handle, WgcNative.CreateDirect3DDeviceForDisplay(handle, out _));
            }
            catch (Exception error) { Core.Trace.Log("picker device warmup: " + error.Message); }
        });
    }

    /// <summary>取出与本次显示器匹配的设备。调用方负责归还或释放引用。</summary>
    /// <param name="monitor">本次捕获的 HMONITOR。</param>
    /// <returns>缓存的设备引用，未命中时为零。</returns>
    internal IntPtr Take(IntPtr monitor)
    {
        lock (_gate)
        {
            if (_monitor != monitor) return IntPtr.Zero;
            var device = _device;
            _device = IntPtr.Zero;
            return device;
        }
    }

    /// <summary>接管可用设备的引用，释放多余设备或关闭后归还的设备。</summary>
    /// <param name="monitor">设备对应的 HMONITOR。</param>
    /// <param name="device">调用方交出的设备引用。</param>
    internal void Return(IntPtr monitor, IntPtr device)
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _monitor = monitor;
                (_device, device) = (device, _device);
            }
        }
        if (device != IntPtr.Zero) Marshal.Release(device);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        IntPtr device;
        lock (_gate)
        {
            _disposed = true;
            device = _device;
            _device = IntPtr.Zero;
        }
        if (device != IntPtr.Zero) Marshal.Release(device);
    }
}
