using System.Text;
using System.Threading.Channels;

namespace NekoCapture.Core;

/// <summary>
/// 诊断日志优先使用指定路径，开发构建默认写入工作区。后台按序追加，写入失败或队列已满时允许丢弃。
/// </summary>
public static class Trace
{
    static readonly List<LogWriter> ExitWriters = [];
    /// <summary>跟踪日志落点；程序不是从仓库里的构建输出运行时为 null，那时一个字都不写。</summary>
    static readonly string? Path = ResolveFromEnv() ?? Resolve();
    static readonly LogWriter? Writer = CreateWriter();

    static LogWriter? CreateWriter()
    {
        if (Path is not { } file) return null;
        var writer = new LogWriter(batch => AppendBatch(file, batch));
        RegisterForExit(writer);
        return writer;
    }

    /// <summary>所有诊断队列并发排空，共用进程退出等待上限。</summary>
    /// <param name="writer">随进程存活的日志队列。</param>
    internal static void RegisterForExit(LogWriter writer)
    {
        lock (ExitWriters)
        {
            if (ExitWriters.Count == 0)
                AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                {
                    try { LogWriter.CompleteAll(TimeSpan.FromMilliseconds(250), ExitWriters.ToArray()); }
                    catch { }
                };
            ExitWriters.Add(writer);
        }
    }

    static void AppendBatch(string file, string batch)
    {
        try { System.IO.File.AppendAllText(file, batch); }
        catch (System.IO.IOException error) when ((error.HResult & 0xffff) is 32 or 33)
        {
            // 另一个进程可能也在追加，短暂等待一次后重试仍由后台任务完成。
            Thread.Sleep(10);
            System.IO.File.AppendAllText(file, batch);
        }
    }

    /// <summary>环境变量 <c>NC_TRACE_FILE</c> 给出的日志路径（诊断用）；没设或目录为空时为 null。</summary>
    /// <returns>可写的日志路径，或 null。</returns>
    static string? ResolveFromEnv()
    {
        var p = Environment.GetEnvironmentVariable("NC_TRACE_FILE");
        if (string.IsNullOrWhiteSpace(p)) return null;
        try
        {
            var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(p)) ?? "";
            return dir.Length <= 3 ? null : System.IO.Path.GetFullPath(p);
        }
        catch { return null; }
    }

    /// <summary>从程序目录向上五级取日志落点。</summary>
    /// <returns>日志路径；程序装在仓库构建输出之外时为 null。</returns>
    /// <remarks>装进 Program Files 或数据盘之后，向上五级会走到盘根：那里要么写不进去，
    /// 要么在盘根长出一个没人认领、也没人清的日志文件。两种都不如不写。</remarks>
    static string? Resolve()
    {
        var p = System.IO.Path.GetFullPath(System.IO.Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "nc-trace.log"));
        var dir = System.IO.Path.GetDirectoryName(p) ?? "";
        // 目录名短到只剩盘符，说明五级已经越过仓库根走到卷上
        return dir.Length <= 3 ? null : p;
    }

    /// <summary>追加一行带毫秒时间戳的跟踪记录。</summary>
    /// <param name="msg">日志正文；时间戳与换行由本方法负责，调用方不必自带。</param>
    public static void Log(string msg)
    {
        Writer?.Enqueue(msg);
    }

    /// <summary>在后台按入队顺序批量写日志，积压达到上限时允许丢弃新日志。</summary>
    internal sealed class LogWriter
    {
        const int Capacity = 512;
        const int BatchSize = 64;
        readonly Channel<(DateTime Time, string? Message, Func<string>? Format)> _queue =
            Channel.CreateBounded<(DateTime, string?, Func<string>?)>(
            new BoundedChannelOptions(Capacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                AllowSynchronousContinuations = false
            });
        readonly Task _worker;

        /// <summary>创建一个后台写入任务。</summary>
        /// <param name="write">追加一批已格式化日志的操作，仅由后台任务调用。</param>
        internal LogWriter(Action<string> write)
        {
            _worker = Task.Run(() => DrainAsync(write));
        }

        /// <summary>记录调用时间并尝试入队，不等待后台文件操作。</summary>
        /// <param name="message">日志正文。</param>
        /// <returns>成功入队时为 true，队列已满或关闭时为 false。</returns>
        internal bool Enqueue(string message) => _queue.Writer.TryWrite((DateTime.Now, message, null));

        /// <summary>投递已完成的数值快照，由后台线程格式化。</summary>
        /// <param name="format">不访问界面对象的格式化函数。</param>
        /// <returns>成功入队时为 true。</returns>
        internal bool Enqueue(Func<string> format) => _queue.Writer.TryWrite((DateTime.Now, null, format));

        /// <summary>关闭队列并限时等待已有日志写完。</summary>
        /// <param name="timeout">最多等待的时间。</param>
        /// <returns>后台任务已结束时为 true。</returns>
        internal bool Complete(TimeSpan timeout)
        {
            _queue.Writer.TryComplete();
            return _worker.Wait(timeout);
        }

        /// <summary>先关闭各队列再统一等待写入结束。</summary>
        /// <param name="timeout">合计等待时长上限。</param>
        /// <param name="writers">需要排空的日志队列。</param>
        /// <returns>全部写完时为 true。</returns>
        internal static bool CompleteAll(TimeSpan timeout, params LogWriter[] writers)
        {
            foreach (var writer in writers) writer._queue.Writer.TryComplete();
            return Task.WaitAll(writers.Select(writer => writer._worker).ToArray(), timeout);
        }

        async Task DrainAsync(Action<string> write)
        {
            while (await _queue.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                var batch = new StringBuilder();
                for (int i = 0; i < BatchSize && _queue.Reader.TryRead(out var item); i++)
                {
                    try
                    {
                        string? text = item.Message ?? item.Format?.Invoke();
                        batch.Append($"[{item.Time:HH:mm:ss.fff}] ").Append(text).Append('\n');
                    }
                    catch { }
                }
                try { write(batch.ToString()); }
                catch { }
            }
        }
    }
}
