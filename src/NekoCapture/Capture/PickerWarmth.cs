using System.Buffers;
using System.Runtime.InteropServices;
using NekoCapture.Core;
using NekoCapture.Native;

namespace NekoCapture.Capture;

/// <summary>空闲时按物理内存余量预取本进程实际用过的映像页，并恢复选区的空白缓冲。</summary>
internal sealed class PickerWarmth : IDisposable
{
    private const int Page = 4096;
    private const int MaxPages = (64 << 20) / Page;
    private const int SampleCount = 128;
    private static readonly IntPtr Process = new(-1);
    private readonly Func<PickerBuffers?> _buffers;
    private readonly Func<bool> _idle;
    private readonly System.Threading.Timer _timer;
    private Range[] _ranges = [];
    private readonly Range[] _sample = new Range[SampleCount];
    private int _busy, _disposed;
    private bool _paused, _learnedPicker;
    private long _requested, _nextPrefetch;

    /// <summary>启动低频检查。只在工作集明显下降时重新预取程序映像。</summary>
    /// <param name="buffers">读取当前设备的空白缓冲，不持有已替换的设备。</param>
    /// <param name="idle">是否没有进行中的捕获、导出或产物保存。</param>
    internal PickerWarmth(Func<PickerBuffers?> buffers, Func<bool> idle)
    {
        _buffers = buffers;
        _idle = idle;
        _timer = new System.Threading.Timer(Refresh, null, 4000, 12000);
    }

    /// <summary>避开本次取帧，并在首次使用后补充选区及渲染所需的代码页。</summary>
    internal void NoteRequest()
    {
        Volatile.Write(ref _requested, Environment.TickCount64);
        if (!Volatile.Read(ref _learnedPicker)) _timer.Change(3000, 12000);
    }

    /// <summary>低内存时暂停，恢复到更高的余量才继续，避免反复换入换出。</summary>
    /// <param name="available">可用物理字节数。</param>
    /// <param name="load">系统报告的物理内存使用百分比。</param>
    /// <param name="paused">此前是否因内存不足暂停。</param>
    /// <returns>当前可以执行低优先级预热时为真。</returns>
    internal static bool CanRefresh(ulong available, uint load, bool paused)
        => paused ? available >= 2UL << 30 && load < 80 : available >= 1UL << 30 && load < 88;

    private void Refresh(object? state)
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _busy, 1) != 0) return;
        try
        {
            long now = Environment.TickCount64, request = Volatile.Read(ref _requested);
            if (!_idle() || (request != 0 && now - request < 2000)) return;
            var memory = new Win32.MEMORYSTATUSEX();
            if (!Win32.GlobalMemoryStatusEx(memory)) return;
            _paused = !CanRefresh(memory.ullAvailPhys, memory.dwMemoryLoad, _paused);
            if (_paused)
            {
                if (Runtime.ResidentProtocol.WakeTracing)
                {
                    long workingSet = Environment.WorkingSet;
                    PickerTiming.NoteIdle(workingSet, workingSet, true, false);
                }
                return;
            }

            if ((_ranges.Length == 0 || (request != 0 && !_learnedPicker)) && Environment.WorkingSet > 32L << 20)
            {
                var ranges = Snapshot();
                if (ranges.Length != 0)
                {
                    _ranges = ranges;
                    for (int i = 0; i < _sample.Length; i++)
                        _sample[i] = new Range(ranges[i * ranges.Length / _sample.Length].Address, 0);
                    Volatile.Write(ref _learnedPicker, request != 0);
                    Trace.Log($"picker page set bytes={ranges.Sum(r => (long)r.Length)} ranges={ranges.Length}");
                }
            }
            if (!CanContinue(request)) return;
            long before = Environment.WorkingSet;
            bool prefetch = _ranges.Length != 0 && now >= _nextPrefetch && IsCold();
            if (prefetch)
            {
                _nextPrefetch = now + 90000;
                Prefetch(request);
            }
            if (CanContinue(request)) _buffers()?.RefreshPages();
            long after = Environment.WorkingSet;
            if (CanContinue(request)) PickerTiming.NoteIdle(before, after, false, prefetch);
            if (after - before > 8L << 20)
                Trace.Log($"picker pages restored workingSetMiB={before >> 20}->{after >> 20}");
        }
        catch (Exception error)
        {
            Trace.Log($"picker warm pages: {error.Message}");
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private bool CanContinue(long request)
        => Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _requested) == request && _idle();

    private bool IsCold()
    {
        // PSAPI_WORKING_SET_EX_INFORMATION 的第二个指针宽字段以最低位指示页面是否驻留。
        if (!QueryWorkingSetEx(Process, _sample, (uint)(_sample.Length * 2 * IntPtr.Size))) return false;
        int resident = 0;
        foreach (var sample in _sample)
            if ((sample.Length & 1) != 0) resident++;
        return resident < _sample.Length * 3 / 4;
    }

    private static Range[] Snapshot()
    {
        // Windows x64 的 PSAPI_WORKING_SET_BLOCK 低十二位是页属性。只采样普通只读页及可执行只读页。
        long count = Environment.WorkingSet / Page + 8192;
        if (count > 524288 || Environment.SystemPageSize != Page) return [];
        var pages = ArrayPool<nuint>.Shared.Rent((int)count);
        try
        {
            if (!QueryWorkingSet(Process, pages, (uint)(pages.Length * IntPtr.Size))) return [];
            int length = 0;
            int entries = checked((int)pages[0]);
            for (int i = 1; i <= entries; i++)
            {
                if ((pages[i] & 31) is not (1 or 3)) continue;
                pages[length++] = pages[i] & ~(nuint)(Page - 1);
            }
            Array.Sort(pages, 0, length);
            var ranges = new List<Range>();
            int remaining = MaxPages;
            for (int i = 0; i < length && remaining > 0;)
            {
                nuint address = pages[i++];
                if (!ImageRegion(address, out var end)) continue;
                int run = 1;
                while (i < length && run < remaining && pages[i] < end && pages[i] == address + (nuint)(run * Page))
                {
                    run++;
                    i++;
                }
                ranges.Add(new Range(address, (nuint)(run * Page)));
                remaining -= run;
            }
            return ranges.ToArray();
        }
        finally { ArrayPool<nuint>.Shared.Return(pages); }
    }

    private void Prefetch(long request)
    {
        // 映像可以卸载。每批重新核对映射，只把地址交给系统预取，不自行解引用。
        var batch = new Range[64];
        int size = 0;
        foreach (var range in _ranges)
        {
            if (size == 0 && !CanContinue(request)) return;
            if (!ImageRegion(range.Address, out var end) || range.Address + range.Length > end) continue;
            batch[size++] = range;
            if (size < batch.Length) continue;
            PrefetchVirtualMemory(Process, (nuint)size, batch, 0);
            size = 0;
        }
        if (size > 0) PrefetchVirtualMemory(Process, (nuint)size, batch, 0);
    }

    private static bool ImageRegion(nuint address, out nuint end)
    {
        bool found = VirtualQuery(address, out var info, (nuint)Marshal.SizeOf<Region>()) != 0;
        end = info.Base + info.Size;
        return found && info.State == 0x1000 && info.Type == 0x1000000 && info.Protect is 2 or 0x20;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        _timer.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Range(nuint Address, nuint Length);

    [StructLayout(LayoutKind.Sequential)]
    private struct Region
    {
        /// <summary>虚拟内存区域起点。</summary>
        internal nuint Base;
        private nuint _allocationBase;
        private uint _allocationProtect, _partition;
        /// <summary>连续且同保护属性的区域字节数。</summary>
        internal nuint Size;
        /// <summary>内存提交状态。</summary>
        internal uint State;
        /// <summary>当前页面保护属性。</summary>
        internal uint Protect;
        /// <summary>映射类型。</summary>
        internal uint Type;
    }

    [DllImport("psapi.dll")]
    private static extern bool QueryWorkingSet(IntPtr process, [Out] nuint[] pages, uint bytes);
    [DllImport("psapi.dll")]
    private static extern bool QueryWorkingSetEx(IntPtr process, [In, Out] Range[] pages, uint bytes);
    [DllImport("kernel32.dll")]
    private static extern nuint VirtualQuery(nuint address, out Region info, nuint bytes);
    [DllImport("kernel32.dll")]
    private static extern bool PrefetchVirtualMemory(IntPtr process, nuint count, [In] Range[] ranges, uint flags);
}
