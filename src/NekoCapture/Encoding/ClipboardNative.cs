using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace NekoCapture.Encoding;

/// <summary>在 STA 上短暂打开剪贴板。只有打开前的竞争可重试，提交后禁止重放。</summary>
internal static class ClipboardNative
{
    const uint MoveableMemory = 0x0002 | 0x0040;
    const int AccessDenied = 5, Busy = 170;
    const int CannotOpen = unchecked((int)0x800401D0);
    static readonly IntPtr MessageOnlyWindow = new(-3);

    /// <summary>注册或查找自定义剪贴板格式。</summary>
    /// <param name="name">系统内共享的格式名。</param>
    /// <returns>可供发布的格式编号。</returns>
    internal static uint Format(string name)
    {
        uint id = RegisterClipboardFormat(name);
        return id != 0 ? id : throw NativeError();
    }

    /// <summary>从管道线程调度短事务，退避期间让 STA 继续分派消息。</summary>
    /// <param name="dispatcher">持有剪贴板窗口的 STA。</param>
    /// <param name="payload">已准备的各个格式。</param>
    /// <param name="stage">向工作进程报告当前系统调用。</param>
    internal static void Publish(Dispatcher dispatcher, ClipboardPayload payload, Action<string> stage)
    {
        stage("create clipboard owner");
        WithWindow(dispatcher, window =>
        {
            stage("open clipboard");
            RetryBusy(() => dispatcher.Invoke(() =>
            {
                if (!TryOpen(window)) return false;
                bool written = false;
                try
                {
                    stage("empty clipboard");
                    if (!EmptyClipboard()) throw NativeError();
                    foreach (var item in payload.Formats)
                    {
                        stage(item.Stage);
                        SetData(item.Format, item.Memory);
                    }
                    written = true;
                    return true;
                }
                finally
                {
                    if (!CloseClipboard() && written)
                    {
                        var error = NativeError();
                        stage("close clipboard");
                        throw error;
                    }
                }
            }));
        });
    }

    /// <summary>读写都以独立消息窗口标识本次访问，避免两个无窗口客户端使用相同的空句柄。</summary>
    /// <param name="dispatcher">持有窗口的 STA。</param>
    /// <param name="action">在管道线程调度的读写事务。</param>
    internal static void WithWindow(Dispatcher dispatcher, Action<IntPtr> action)
    {
        var window = dispatcher.Invoke(() =>
        {
            var handle = CreateWindowEx(0, "STATIC", "", 0, 0, 0, 0, 0, MessageOnlyWindow, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return handle != IntPtr.Zero ? handle : throw NativeError();
        });
        try { action(window); }
        finally { dispatcher.Invoke(() => DestroyWindow(window)); }
    }

    /// <summary>使用当前任务自己的窗口打开剪贴板。</summary>
    /// <param name="window">本次访问的非空窗口句柄。</param>
    /// <returns>已打开为真，暂时被占用为假，其他错误抛出异常。</returns>
    internal static bool TryOpen(IntPtr window)
    {
        if (window == IntPtr.Zero) throw new ArgumentException("Expected a clipboard window.", nameof(window));
        if (OpenClipboard(window)) return true;
        if (Marshal.GetLastPInvokeError() is 0 or AccessDenied or Busy) return false;
        throw NativeError();
    }

    /// <summary>按单调时钟退避，给四秒系统访问预算留出提交和回执时间。</summary>
    /// <param name="attempt">仅在尚未改变剪贴板且系统暂时占用时返回假。</param>
    /// <param name="budgetMs">允许竞争的毫秒数。</param>
    internal static void RetryBusy(Func<bool> attempt, int budgetMs = 3000)
    {
        long started = Stopwatch.GetTimestamp();
        int delay = 1, attempts = 0;
        while (!attempt())
        {
            attempts++;
            int elapsed = (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            int remaining = budgetMs - elapsed;
            if (remaining <= 0) throw new BusyException(attempts, elapsed);
            Thread.Sleep(Math.Min(delay, remaining));
            delay = Math.Min(50, delay * 2);
        }
    }

    /// <summary>打开剪贴板的等待预算耗尽，不采集窗口标题或剪贴板内容。</summary>
    /// <param name="attempts">实际尝试次数。</param>
    /// <param name="elapsed">等待毫秒数。</param>
    internal sealed class BusyException(int attempts, int elapsed) : COMException("Clipboard is busy.", CannotOpen)
    {
        /// <summary>仅在独立剪贴板工作进程中读取占用者，未指定窗口时进程标识为零。</summary>
        /// <returns>重试统计与结束时的占用进程标识。</returns>
        internal string Describe()
        {
            uint pid = 0;
            IntPtr window = GetOpenClipboardWindow();
            if (window != IntPtr.Zero) Native.Win32.GetWindowThreadProcessId(window, out pid);
            return $"attempts={attempts} waitMs={elapsed} holderPid={pid}";
        }
    }

    [DllImport("user32.dll")] static extern IntPtr GetOpenClipboardWindow();
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowEx(uint extendedStyle, string className, string name, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)] static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetClipboardData(uint format, ClipboardMemory memory);
    /// <summary>释放当前线程打开的剪贴板。</summary>
    /// <returns>成功关闭时为真。</returns>
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool CloseClipboard();
    [DllImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint RegisterClipboardFormat(string name);

    /// <summary>将已编码的格式复制到可交给系统持有的内存。</summary>
    /// <param name="data">非空的格式数据。</param>
    /// <returns>尚未发布的全局内存。</returns>
    internal static ClipboardMemory Allocate(byte[] data)
    {
        var memory = AllocateMemory(data.Length);
        try
        {
            IntPtr address = GlobalLock(memory);
            if (address == IntPtr.Zero) throw NativeError();
            try { Marshal.Copy(data, 0, address, data.Length); }
            finally { GlobalUnlock(memory); }
            return memory;
        }
        catch
        {
            memory.Dispose();
            throw;
        }
    }

    /// <summary>分配可移动的全局内存，清零对齐产生的尾部空隙。</summary>
    /// <param name="length">所需字节数。</param>
    /// <returns>调用方持有的全局内存。</returns>
    internal static ClipboardMemory AllocateMemory(int length)
    {
        var memory = GlobalAlloc(MoveableMemory, (nuint)length);
        if (memory.IsInvalid)
        {
            var error = NativeError();
            memory.Dispose();
            throw error;
        }
        return memory;
    }

    private static void SetData(uint format, ClipboardMemory memory)
    {
        if (SetClipboardData(format, memory) == IntPtr.Zero) throw NativeError();
        memory.SetHandleAsInvalid();
    }

    /// <summary>将最近一次 Win32 错误转换为 HRESULT。</summary>
    /// <returns>带失败码的异常。</returns>
    internal static COMException NativeError()
    {
        int result = Marshal.GetHRForLastWin32Error();
        return new COMException("Windows clipboard call failed.", result == 0 ? unchecked((int)0x80004005) : result);
    }

    /// <summary>提交前持有全局内存，系统接收句柄后转移所有权。</summary>
    internal sealed class ClipboardMemory() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => GlobalFree(handle) == IntPtr.Zero;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern ClipboardMemory GlobalAlloc(uint flags, nuint bytes);

    /// <summary>锁定未发布的内存以填入像素。</summary>
    /// <param name="memory">调用方持有的内存。</param>
    /// <returns>可写地址，失败时为零。</returns>
    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern IntPtr GlobalLock(ClipboardMemory memory);

    /// <summary>结束对全局内存的访问。</summary>
    /// <param name="memory">已锁定的内存。</param>
    /// <returns>该内存是否仍被锁定。</returns>
    [DllImport("kernel32.dll")]
    internal static extern bool GlobalUnlock(ClipboardMemory memory);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr memory);
}
