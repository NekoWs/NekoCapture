using System.Runtime.InteropServices;

namespace NekoCapture.Core;

/// <summary>请求运行时回收空闲对象，或在完全空闲时把工作集页交给系统备用列表。</summary>
public static class Memory
{
    /// <summary>提交非阻塞的优化回收请求；运行时自行决定是否执行，不等待终结器。</summary>
    public static void Reclaim() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: false);

    /// <summary>空闲交接后大帧可能仍占用托管堆。仅在堆较大时明确请求一次非压缩后台回收。</summary>
    internal static void ReclaimIdleFrames()
    {
        if (GC.GetTotalMemory(false) >= 64L << 20)
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
        else Reclaim();
    }

    /// <summary>
    /// 仅在完全空闲时裁剪自身工作集，私有提交不随之释放。
    /// 系统可能复用让出的物理页，后续访问所需时间取决于页面是否仍在内存中。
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
