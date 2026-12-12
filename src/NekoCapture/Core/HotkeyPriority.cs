using System.Runtime.InteropServices;

namespace NekoCapture.Core;

/// <summary>仅在快捷键呼出的同步阶段提升当前线程，作用域必须在同一线程内结束。</summary>
internal readonly ref struct HotkeyPriority
{
    private const uint RealtimeClass = 0x100;
    private const int TimeCritical = 15;
    private readonly int _previous;
    private readonly bool _owner;
    [ThreadStatic] private static bool _active;

    /// <summary>当前线程是否正在以快捷键优先级启动操作。</summary>
    internal static bool Active => _active;

    /// <summary>在非实时进程内使用最高动态优先级。系统拒绝调整时沿用当前调度。</summary>
    /// <param name="enabled">本次操作是否启用快捷键加速。</param>
    internal HotkeyPriority(bool enabled)
    {
        if (!enabled || _active || GetPriorityClass(GetCurrentProcess()) is 0 or RealtimeClass) return;
        var thread = GetCurrentThread();
        _previous = GetThreadPriority(thread);
        if (_previous == int.MaxValue) return;
        _owner = _active = _previous == TimeCritical || SetThreadPriority(thread, TimeCritical);
    }

    /// <summary>最外层退出时，仅在优先级发生变化时还原。</summary>
    public void Dispose()
    {
        if (!_owner) return;
        _active = false;
        if (_previous != TimeCritical) SetThreadPriority(GetCurrentThread(), _previous);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")]
    private static extern uint GetPriorityClass(IntPtr process);
    [DllImport("kernel32.dll")]
    private static extern int GetThreadPriority(IntPtr thread);
    [DllImport("kernel32.dll")]
    private static extern bool SetThreadPriority(IntPtr thread, int priority);
}
