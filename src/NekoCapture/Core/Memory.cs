using System.Runtime.InteropServices;

namespace NekoCapture.Core;

/// <summary>请求运行时回收空闲对象，或在完全空闲时把工作集页交给系统备用列表。</summary>
public static class Memory
{
    /// <summary>提交非阻塞的优化回收请求；运行时自行决定是否执行，不等待终结器。</summary>
    public static void Reclaim() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);

    /// <summary>
    /// 清空当前进程的工作集：任务管理器里的「内存」会降到接近 0，但私有提交不变；
    /// 页面进入 standby 列表，下一次访问是软缺页，通常几毫秒内回到工作集。
    /// 只在界面完全空闲时调用，避免把正在交互的窗口或捕获路径换出。
    /// </summary>
    public static void TrimWorkingSet()
    {
        try { EmptyWorkingSet(GetCurrentProcess()); } catch { }
    }

    [DllImport("psapi.dll", SetLastError = true)]
    private static extern bool EmptyWorkingSet(IntPtr process);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
}
