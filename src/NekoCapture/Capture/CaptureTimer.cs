using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NekoCapture.Capture;

/// <summary>用于 GDI 采样间隔的 Windows 高精度计时器。</summary>
internal sealed class CaptureTimer : IDisposable
{
    private readonly SafeWaitHandle _timer = CreateWaitableTimerEx(IntPtr.Zero, null, 2, 0x00100002);

    /// <summary>在剩余的采样间隔内等待。</summary>
    /// <param name="milliseconds">距下一帧的毫秒数。</param>
    internal void Wait(double milliseconds)
    {
        long due = -Math.Max(1, (long)Math.Ceiling(milliseconds * TimeSpan.TicksPerMillisecond));
        if (!_timer.IsInvalid && SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            WaitForSingleObject(_timer, 100);
        else
            Thread.Sleep(Math.Max(1, (int)Math.Ceiling(milliseconds)));
    }

    /// <summary>释放本次采集的计时器。</summary>
    public void Dispose() => _timer.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeWaitHandle CreateWaitableTimerEx(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll")]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period,
        IntPtr completionRoutine, IntPtr callbackData, bool resume);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
}
