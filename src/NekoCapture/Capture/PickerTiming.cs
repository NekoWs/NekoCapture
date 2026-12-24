using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using NekoCapture.Native;
using NekoCapture.Runtime;
using LogWriter = NekoCapture.Core.Trace.LogWriter;

namespace NekoCapture.Capture;

/// <summary>单次选区从触发到首次 WPF 渲染回调的计时。只传递数值和固定阶段名。</summary>
internal sealed class PickerTiming
{
    private static LogWriter? _writer;
    private static long _lastPicker;
    private static IdleSample? _lastIdle;
    [ThreadStatic] private static PickerTiming? _pending;
    private readonly List<(string Stage, long End)> _steps = new(36);
    private readonly long _start;
    private readonly long _inputAge = -1;
    private readonly int _attempt;
    private readonly string _source;
    private long _interval = -1, _layoutStart, _layoutEnd;
    private long _showBegin, _showEnd, _render;
    private Sample _before;
    private IdleSample? _idle;
    private Timer? _watch;
    private bool _done;

    /// <summary>只在启用计时的界面实例中启动独立有界队列，日志与标记位于同一目录。</summary>
    internal static void Initialize()
    {
        if (!ResidentProtocol.WakeTracing || _writer != null) return;
        Start(AppContext.BaseDirectory);
        Core.Trace.RegisterForExit(_writer!);
    }

    /// <summary>在已启用诊断的目录开始写入，启动记录用于核对界面进程。</summary>
    /// <param name="directory">程序目录或隔离验证目录。</param>
    internal static void Start(string directory)
    {
        var path = Path.Combine(directory, "wake-timing.log");
        var writer = new LogWriter(batch => Append(path, batch));
        _writer = writer;
        writer.Enqueue($"date={DateTime.Now:yyyy-MM-dd} pid={Environment.ProcessId} wake1 ready");
    }

    /// <summary>退出时限时排空后台队列。</summary>
    internal static void Stop()
    {
        try { Interlocked.Exchange(ref _writer, null)?.Complete(TimeSpan.FromMilliseconds(250)); } catch { }
    }

    private sealed record IdleSample(long At, long Before, long After, bool Paused, long LastPrefetch);

    /// <summary>只保留最近一次空闲检查，判断预热暂停和工作集恢复，不周期性写盘。</summary>
    /// <param name="before">检查时的工作集字节数。</param>
    /// <param name="after">检查结束时的工作集字节数。</param>
    /// <param name="paused">预热是否因内存压力暂停。</param>
    /// <param name="prefetch">本轮是否尝试预取映像。</param>
    internal static void NoteIdle(long before, long after, bool paused, bool prefetch)
    {
        if (_writer == null) return;
        long now = Stopwatch.GetTimestamp();
        long last = prefetch ? now : Volatile.Read(ref _lastIdle)?.LastPrefetch ?? 0;
        Volatile.Write(ref _lastIdle, new IdleSample(now, before >> 20, after >> 20, paused, last));
    }

    /// <summary>后台批量追加，最多保留一份轮转文件。</summary>
    /// <param name="path">活动日志的绝对路径。</param>
    /// <param name="batch">已附时间戳的多行记录。</param>
    internal static void Append(string path, string batch)
    {
        var file = new FileInfo(path);
        if (file.Exists && file.Length + System.Text.Encoding.UTF8.GetByteCount(batch) > 2 * 1024 * 1024)
            File.Move(path, path + ".1", overwrite: true);
        File.AppendAllText(path, batch);
    }

    /// <summary>仅在同步启动动作期间向新建的运行上下文交接来源，嵌套派发结束时还原外层。</summary>
    /// <param name="args">已验证的常驻命令，单进程热键传空数组。</param>
    /// <param name="received">界面收到消息或单进程投递动作时的单调时钟。</param>
    /// <param name="action">同步启动行为或动作链。</param>
    internal static void Dispatch(string[] args, long received, Action action)
    {
        if (_writer == null) { action(); return; }
        var previous = _pending;
        _pending = new PickerTiming(args, received, Stopwatch.GetTimestamp());
        try { action(); }
        finally { _pending = previous; }
    }

    /// <summary>仅首个动作上下文可取得本次触发的计时对象。</summary>
    /// <returns>未启用或没有关联触发时为空。</returns>
    internal static PickerTiming? Take()
    {
        var timing = _pending;
        _pending = null;
        return timing;
    }

    /// <summary>解析两个进程共用的 QPC 时钟，缺少或无效的扩展字段只计界面段。</summary>
    /// <param name="args">命令参数，只解析固定位置的计时数值。</param>
    /// <param name="received">界面收到命令的时间。</param>
    /// <param name="dispatched">界面执行命令的时间。</param>
    private PickerTiming(string[] args, long received, long dispatched)
    {
        _start = received;
        _source = args.Length == 0 ? "local" : "ui";
        if (args.Length == 9 && args[0] is "--run-binding" or "--run-trigger" && args[2] == "wake1"
            && long.TryParse(args[3], out long hook) && long.TryParse(args[4], out long age)
            && long.TryParse(args[5], out long queued) && long.TryParse(args[6], out long taken)
            && long.TryParse(args[7], out long sent) && int.TryParse(args[8], out int attempt)
            && attempt > 0 && hook >= 0 && hook <= queued && queued > 0 && queued <= taken && taken <= sent
            && sent <= received && received - (hook == 0 ? queued : hook) <= 600 * Stopwatch.Frequency)
        {
            _source = args[0] == "--run-trigger" ? "tray" : hook == 0 ? "binding" : "hook";
            _start = hook == 0 ? queued : hook;
            _inputAge = hook != 0 && age is >= 0 and <= 600000 ? age : -1;
            _attempt = attempt;
            _steps.Add(("match", queued));
            _steps.Add(("queue", taken));
            _steps.Add(("workerReady", sent));
            _steps.Add(("ipc", received));
        }
        _steps.Add(("dispatch", dispatched));
    }

    /// <summary>开始本次实际开框。重复选区独立计时，不累计上次用户交互。</summary>
    /// <param name="context">动作上下文，首次选区消耗入口时间。</param>
    /// <returns>当前选区独占的计时器，关闭诊断时为空。</returns>
    internal static PickerTiming? Begin(RunContext context)
    {
        if (_writer == null) return null;
        long now = Stopwatch.GetTimestamp();
        var timing = context.Timing ?? new PickerTiming([], now, now);
        context.Timing = null;
        long previous = Interlocked.Exchange(ref _lastPicker, now);
        if (previous != 0) timing._interval = (long)Milliseconds(previous, now);
        timing._steps.Add(("action", now));
        timing._idle = Volatile.Read(ref _lastIdle);
        timing._before = Sample.Read();
        timing._watch = new Timer(_ => timing.Report("waiting", false), null, 1000, Timeout.Infinite);
        timing.Mark("sample");
        return timing;
    }

    /// <summary>标记串行阶段结束。与取帧重叠的隐藏布局单独计时。</summary>
    /// <param name="stage">固定阶段名。</param>
    internal void Mark(string stage)
    {
        lock (_steps)
            if (!_done) _steps.Add((stage, Stopwatch.GetTimestamp()));
    }

    /// <summary>记录取帧期间界面线程的隐藏布局区间。</summary>
    /// <param name="start">布局开始时间。</param>
    internal void Layout(long start)
    {
        lock (_steps) (_layoutStart, _layoutEnd) = (start, Stopwatch.GetTimestamp());
    }

    /// <summary>标记调用 Show 的时刻。WPF 可以在 Show 内同步引发首帧回调。</summary>
    internal void BeginShow()
    {
        lock (_steps)
        {
            _showBegin = Stopwatch.GetTimestamp();
            _steps.Add(("showBegin", _showBegin));
        }
    }

    /// <summary>记录 Show 完整调用区间，若首帧已到达则按首帧时间结算。</summary>
    internal void EndShow()
    {
        lock (_steps)
        {
            if (_done) return;
            _showEnd = Stopwatch.GetTimestamp();
            if (_render == 0) _steps.Add(("showReturn", _showEnd));
            else Finish("render");
        }
    }

    /// <summary>记录首个可见渲染回调。同步回调延至 Show 返回才写入，保留两个时间点。</summary>
    internal void Render()
    {
        lock (_steps)
        {
            if (_done || _render != 0) return;
            _render = Stopwatch.GetTimestamp();
            if (_showEnd != 0) Finish("render");
        }
    }

    /// <summary>渲染、取消或异常只结束一次，后台格式化不持有窗口与像素。</summary>
    /// <param name="outcome">终止阶段名。</param>
    internal void Finish(string outcome) => Report(outcome, true);

    private void Report(string outcome, bool final)
    {
        lock (_steps)
        {
            if (_done) return;
            long end = outcome == "render" && _render != 0 ? _render : Stopwatch.GetTimestamp();
            _done = final;
            _watch?.Dispose();
            var after = Sample.Read();
            var wall = DateTime.Now;
            var steps = _steps.ToArray();
            long layoutStart = _layoutStart, layoutEnd = _layoutEnd;
            long showEnd = _showEnd;
            _writer?.Enqueue(() => Format(steps, wall, outcome, end, after, layoutStart, layoutEnd, showEnd));
        }
    }

    private string Format((string Stage, long End)[] steps, DateTime wall, string outcome,
        long end, Sample after, long layoutStart, long layoutEnd, long showEnd)
    {
        var line = new StringBuilder(768);
        line.Append(CultureInfo.InvariantCulture, $"date={wall:yyyy-MM-dd} id={Environment.ProcessId}-{_start} source={_source} result={outcome}");
        line.Append(CultureInfo.InvariantCulture, $" totalMs={Milliseconds(_start, end):F2} inputAgeMs={_inputAge} attempt={_attempt} intervalMs={_interval}");
        line.Append(CultureInfo.InvariantCulture, $" wsMiB={_before.WorkingSet}->{after.WorkingSet} availMiB={_before.Available}->{after.Available}");
        long faults = _before.Faults < 0 || after.Faults < 0 ? -1 : unchecked((uint)(after.Faults - _before.Faults));
        line.Append(CultureInfo.InvariantCulture, $" faults={faults} gen2={after.Gen2 - _before.Gen2}");
        if (_idle is { } idle)
        {
            long reference = steps.First(s => s.Stage == "action").End;
            line.Append(CultureInfo.InvariantCulture, $" idleSampleAgeMs={Milliseconds(idle.At, reference):F0} idleWsMiB={idle.Before}->{idle.After} paused={idle.Paused}");
            if (idle.LastPrefetch != 0)
                line.Append(CultureInfo.InvariantCulture, $" prefetchAgeMs={Milliseconds(idle.LastPrefetch, reference):F0}");
        }
        if (layoutStart != 0)
            line.Append(CultureInfo.InvariantCulture, $" parallelLayoutMs={Milliseconds(layoutStart, layoutEnd):F2}");
        if (showEnd != 0)
            line.Append(CultureInfo.InvariantCulture, $" showMs={Milliseconds(_showBegin, showEnd):F2} renderInShow={end <= showEnd && outcome == "render"}");
        line.Append(" stagesMs");
        long last = _start;
        foreach (var step in steps)
        {
            line.Append(CultureInfo.InvariantCulture, $" {step.Stage}={Milliseconds(last, step.End):F2}");
            last = step.End;
        }
        line.Append(CultureInfo.InvariantCulture, $" {outcome}={Milliseconds(last, end):F2}");
        return line.ToString();
    }

    private static double Milliseconds(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;

    private readonly record struct Sample(long WorkingSet, long Available, long Faults, int Gen2)
    {
        /// <summary>查询本进程工作集、软硬缺页合计及系统可用内存，查询失败以负值表示。</summary>
        /// <returns>不触发托管堆回收的即时采样。</returns>
        internal static Sample Read()
        {
            var status = new Win32.MEMORYSTATUSEX();
            long available = Win32.GlobalMemoryStatusEx(status) ? (long)(status.ullAvailPhys >> 20) : -1;
            bool ok = GetProcessMemoryInfo(new IntPtr(-1), out var counters, (uint)Marshal.SizeOf<Counters>());
            return new(ok ? (long)(counters.WorkingSet >> 20) : -1, available,
                ok ? (long)counters.Faults : -1, GC.CollectionCount(2));
        }
    }

    // x64 PROCESS_MEMORY_COUNTERS。只读取累计缺页数与当前工作集。
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct Counters
    {
        /// <summary>软硬缺页合计。</summary>
        [FieldOffset(4)] internal uint Faults;
        /// <summary>当前工作集字节数。</summary>
        [FieldOffset(16)] internal nuint WorkingSet;
    }

    [DllImport("psapi.dll")]
    private static extern bool GetProcessMemoryInfo(IntPtr process, out Counters counters, uint size);
}
