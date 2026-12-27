using System.Diagnostics;
using System.IO;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Services;
using Trace = NekoCapture.Core.Trace;

namespace NekoCapture.Encoding;

/// <summary>串行调度可复用的 STA 剪贴板进程，超时终止进程以阻止迟到写入。</summary>
internal static class ClipboardBroker
{
    static readonly SemaphoreSlim Queue = new(1, 1);
    static readonly TimeSpan AccessTimeout = TimeSpan.FromSeconds(4);
    static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(8);
    static readonly TimeSpan PreparationTimeout = TimeSpan.FromSeconds(20);
    static readonly CancellationTokenSource Shutdown = new();
    static readonly Lazy<Trace.LogWriter> FailureLog = new(() =>
    {
        var writer = new Trace.LogWriter(AppendFailures);
        Trace.RegisterForExit(writer);
        return writer;
    });
    static readonly object WorkerLock = new();
    static Process? _worker;
    static bool _ready;
    static Process? _uncleanWorker;

    /// <summary>当前已启动的工作进程标识，供诊断及协议复用验证。</summary>
    internal static int? WorkerId
    {
        get
        {
            lock (WorkerLock) return _worker?.Id;
        }
    }

    /// <summary>空队列才预热。握手走正常读写路径，既不传递截图也不访问系统剪贴板。</summary>
    internal static void WarmUp()
    {
        _ = Task.Run(async () =>
        {
            if (Shutdown.IsCancellationRequested || !Queue.Wait(0)) return;
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Shutdown.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(2));
                await RunWorkerAsync(ClipboardWire.Probe, _ => { }, deadline.Token).ConfigureAwait(false);
            }
            catch (Exception error) { Trace.Log($"clipboard warmup cleanup: {error.GetType().Name}"); }
            finally { Queue.Release(); }
        });
    }

    /// <summary>取消队列和当前请求并终止工作进程。</summary>
    internal static void Stop()
    {
        Shutdown.Cancel();
        lock (WorkerLock)
        {
            try { if (_worker is { HasExited: false } worker) worker.Kill(); }
            catch (Exception error) { Trace.Log($"clipboard shutdown: {error.GetType().Name}"); }
        }
    }

    static ClipboardBroker()
    {
        if (System.Windows.Application.Current is { } application)
        {
            void Subscribe() => application.Exit += (_, _) => Stop();
            if (application.Dispatcher.CheckAccess()) Subscribe();
            else application.Dispatcher.BeginInvoke(new Action(Subscribe));
        }
    }

    /// <summary>异步发送一次写入请求并等待真实结果。</summary>
    /// <param name="operation">协议操作。</param>
    /// <param name="write">在后台线程序列化负载。</param>
    /// <param name="cancellation">取消等待或正在执行的操作。</param>
    /// <returns>数据是否完整写入并持久化到系统剪贴板。</returns>
    internal static async Task<bool> WriteAsync(byte operation, Action<BinaryWriter> write, CancellationToken cancellation)
    {
        long started = Stopwatch.GetTimestamp();
        var result = await ExchangeAsync(operation, write, cancellation).ConfigureAwait(false);
        if (result.Success)
            Trace.Log($"clipboard operation={operation} completed dt={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}ms");
        return result.Success;
    }

    /// <summary>发布由本次复制创建的临时录制，未授权或确认未发布时立即清理。</summary>
    /// <param name="operation">录制或文件请求。</param>
    /// <param name="path">专用于本次请求的临时文件。</param>
    /// <param name="write">写入请求正文。</param>
    /// <param name="cancellation">取消等待或正在执行的操作。</param>
    /// <returns>是否收到了系统写入成功的回执。</returns>
    internal static async Task<bool> WriteRecordingAsync(byte operation, string path, Action<BinaryWriter> write,
        CancellationToken cancellation)
    {
        var result = await ExchangeAsync(operation, write, cancellation).ConfigureAwait(false);
        // 失去提交回执时，系统可能已经持有文件路径。留给常规过期清理，保证此时仍可粘贴。
        if (!result.Success && !result.Uncertain && TempFiles.IsTemporaryRecording(path)) TempFiles.Drop(path);
        return result.Success;
    }

    /// <summary>分开表示无法访问与成功读取但没有图像。</summary>
    /// <param name="cancellation">取消等待或读取。</param>
    /// <returns>是否完成读取及可用的图片。</returns>
    internal static async Task<(bool Success, CapturedFrame? Frame)> ReadImageResultAsync(CancellationToken cancellation = default)
    {
        var result = await ExchangeAsync(ClipboardWire.ReadImage, _ => { }, cancellation).ConfigureAwait(false);
        return (result.Success, result.Frame);
    }

    readonly record struct Result(bool Success, CapturedFrame? Frame = null, bool Uncertain = false);

    static async Task<Result> ExchangeAsync(byte operation,
        Action<BinaryWriter> write, CancellationToken cancellation)
    {
        using var activity = BackgroundWork.Hold();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation, Shutdown.Token);
        var token = lifetime.Token;
        try
        {
            if (!await Queue.WaitAsync(AccessTimeout, token).ConfigureAwait(false))
            {
                LogFailure(operation, "queue timed out");
                return default;
            }
            try
            {
                return await Task.Run(() => RunWorkerAsync(operation, write, token), token).ConfigureAwait(false);
            }
            finally { Queue.Release(); }
        }
        catch (OperationCanceledException) { return default; }
        catch (Exception error)
        {
            LogFailure(operation, $"could not launch worker: {error.GetType().Name} (0x{error.HResult:X8})");
            return default;
        }
    }

    static async Task<Result> RunWorkerAsync(byte operation,
        Action<BinaryWriter> write, CancellationToken cancellation)
    {
        Process? process = null;
        string stage = "startup";
        string? failure = null;
        bool cancelled = false;
        bool completed = false, authorized = false;
        long started = Stopwatch.GetTimestamp();
        try
        {
            process = await GetWorkerAsync(cancellation).ConfigureAwait(false);
            var writer = new BinaryWriter(process.StandardInput.BaseStream, System.Text.Encoding.UTF8, leaveOpen: true);
            using var reader = new BinaryReader(process.StandardOutput.BaseStream, System.Text.Encoding.UTF8, leaveOpen: true);

            stage = operation == ClipboardWire.ReadImage ? "read image" : "prepare data";
            CapturedFrame? frame = null;
            await RunStage(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                writer.Write(ClipboardWire.Magic); writer.Write(operation);
                write(writer);
                writer.Flush();
                ReadCheckpoint(reader);
                if (operation == ClipboardWire.ReadImage && reader.ReadBoolean()) frame = ClipboardWire.ReadFrame(reader);
            }, operation == ClipboardWire.ReadImage ? AccessTimeout : PreparationTimeout, cancellation).ConfigureAwait(false);
            if (operation != ClipboardWire.ReadImage)
            {
                stage = "write clipboard";
                authorized = true;
                await RunStage(() =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    writer.Write(ClipboardWire.Commit);
                    writer.Flush();
                    ReadCheckpoint(reader, current => stage = current);
                }, AccessTimeout, cancellation).ConfigureAwait(false);
            }
            completed = true;
            return new Result(true, frame);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            return new Result(false, Uncertain: authorized);
        }
        catch (TimeoutException)
        {
            failure = $"{stage} timed out ({Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms total)";
            return new Result(false, Uncertain: authorized);
        }
        catch (Exception error)
        {
            if (error is WorkerFailure { Stage: "open clipboard" or "create clipboard owner" or "empty clipboard" })
                authorized = false;
            string reason = error is InvalidDataException or WorkerFailure ? error.Message : $"{error.GetType().Name} (0x{error.HResult:X8})";
            string exit = process is { HasExited: true } ? $", worker exit={process.ExitCode}" : "";
            failure = $"{stage}: {reason}{exit}";
            return new Result(false, Uncertain: authorized);
        }
        finally
        {
            if (!completed) await CleanupWorkerAsync().ConfigureAwait(false);
            if (failure != null && operation == ClipboardWire.Probe) Trace.Log($"clipboard warmup: {failure}");
            else if (failure != null) LogFailure(operation, failure);
            else if (cancelled) Trace.Log($"clipboard operation={operation}: {stage} cancelled");
        }
    }

    static async Task<Process> GetWorkerAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (_uncleanWorker is { } unclean)
        {
            if (!unclean.HasExited) throw new InvalidOperationException("Previous clipboard worker is still running");
            unclean.Dispose();
            _uncleanWorker = null;
        }
        if (_worker is { HasExited: false } active && _ready) return active;
        await CleanupWorkerAsync().ConfigureAwait(false);
        if (_uncleanWorker != null) throw new InvalidOperationException("Previous clipboard worker is still running");
        string executable = Path.Combine(AppContext.BaseDirectory, "NekoCapture.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
        };
        start.ArgumentList.Add(ClipboardWire.Argument);
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var process = Process.Start(start) ?? throw new InvalidOperationException("Clipboard worker did not start");
        lock (WorkerLock)
        {
            _worker = process;
            cancellation.ThrowIfCancellationRequested();
        }
        using var reader = new BinaryReader(process.StandardOutput.BaseStream, System.Text.Encoding.UTF8, leaveOpen: true);
        await RunStage(() => ReadCheckpoint(reader), StartupTimeout, cancellation).ConfigureAwait(false);
        _ready = true;
        return process;
    }

    static async Task CleanupWorkerAsync()
    {
        Process? process;
        lock (WorkerLock)
        {
            process = _worker;
            _ready = false;
        }
        if (process == null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            if (!process.HasExited) _uncleanWorker = process;
            Trace.Log($"clipboard worker cleanup: {error.GetType().Name}");
        }
        finally
        {
            lock (WorkerLock)
            {
                _worker = null;
                try { process.StandardInput.Close(); } catch { }
                try { process.StandardOutput.Close(); } catch { }
                if (!ReferenceEquals(_uncleanWorker, process)) process.Dispose();
            }
        }
    }

    static async Task RunStage(Action action, TimeSpan timeout, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;
        var task = Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            action();
        }, token);
        try { await task.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _ = task.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            cancellation.ThrowIfCancellationRequested();
            throw new TimeoutException();
        }
    }

    sealed class WorkerFailure(string stage, int code, string type, string details)
        : IOException($"worker {stage}: {type} (0x{code:X8}) {details}".TrimEnd())
    {
        /// <summary>失败时的系统调用阶段。</summary>
        internal string Stage { get; } = stage;
    }

    static void ReadCheckpoint(BinaryReader reader, Action<string>? progress = null)
    {
        byte status = reader.ReadByte();
        while (status == ClipboardWire.Progress && progress != null)
        {
            progress(reader.ReadString());
            status = reader.ReadByte();
        }
        if (status == ClipboardWire.Ok) return;
        if (status != ClipboardWire.Error) throw new InvalidDataException("Invalid clipboard worker response");
        string stage = reader.ReadString();
        int code = reader.ReadInt32();
        string type = reader.ReadString();
        throw new WorkerFailure(stage, code, type, reader.ReadString());
    }

    static void LogFailure(byte operation, string reason)
    {
        string message = $"clipboard operation={operation}: {reason}";
        Trace.Log(message);
        FailureLog.Value.Enqueue($"date={DateTimeOffset.Now:yyyy-MM-dd} {message}");
    }

    static void AppendFailures(string batch)
    {
        string directory = ProductPaths.SettingsDirectory;
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "clipboard.log");
        if (File.Exists(path) && new FileInfo(path).Length >= 128 * 1024) File.WriteAllText(path, batch);
        else File.AppendAllText(path, batch);
    }
}
