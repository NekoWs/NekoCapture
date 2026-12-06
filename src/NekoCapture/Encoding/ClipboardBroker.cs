using System.Diagnostics;
using System.IO;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Services;
using Trace = NekoCapture.Core.Trace;

namespace NekoCapture.Encoding;

/// <summary>串行调度短生命周期的 STA 剪贴板进程，超时终止进程以阻止迟到写入。</summary>
internal static class ClipboardBroker
{
    static readonly SemaphoreSlim Queue = new(1, 1);
    static readonly TimeSpan AccessTimeout = TimeSpan.FromSeconds(4);
    static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(8);
    static readonly TimeSpan PreparationTimeout = TimeSpan.FromSeconds(20);
    static readonly CancellationTokenSource Shutdown = new();
    static readonly object LogLock = new();
    static Process? _uncleanWorker;

    static ClipboardBroker()
    {
        if (System.Windows.Application.Current is { } application)
        {
            void Subscribe() => application.Exit += (_, _) => Shutdown.Cancel();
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
        var result = await ExchangeAsync(operation, write, cancellation).ConfigureAwait(false);
        return result.Success;
    }

    /// <summary>异步读取剪贴板图片，不在主体进程触发延迟渲染。</summary>
    /// <param name="cancellation">取消等待或读取。</param>
    /// <returns>读取成功的图片；超时、繁忙或没有图片时为空。</returns>
    internal static async Task<CapturedFrame?> ReadImageAsync(CancellationToken cancellation)
    {
        var result = await ExchangeAsync(ClipboardWire.ReadImage, _ => { }, cancellation).ConfigureAwait(false);
        return result.Success ? result.Frame : null;
    }

    static async Task<(bool Success, CapturedFrame? Frame)> ExchangeAsync(byte operation,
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
                return (false, null);
            }
            try
            {
                if (_uncleanWorker is { } worker)
                {
                    if (!worker.HasExited) return (false, null);
                    worker.Dispose();
                    _uncleanWorker = null;
                }
                return await Task.Run(() => RunWorkerAsync(operation, write, token), token).ConfigureAwait(false);
            }
            finally { Queue.Release(); }
        }
        catch (OperationCanceledException) { return (false, null); }
        catch (Exception error)
        {
            LogFailure(operation, $"could not launch worker: {error.GetType().Name} (0x{error.HResult:X8})");
            return (false, null);
        }
    }

    static async Task<(bool Success, CapturedFrame? Frame)> RunWorkerAsync(byte operation,
        Action<BinaryWriter> write, CancellationToken cancellation)
    {
        string executable = Path.Combine(AppContext.BaseDirectory, "NekoCapture.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
        };
        start.ArgumentList.Add(ClipboardWire.Argument);
        start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var process = Process.Start(start) ?? throw new InvalidOperationException("Clipboard worker did not start");
        string stage = "startup";
        string? failure = null;
        bool cancelled = false;
        bool completed = false;
        try
        {
            var writer = new BinaryWriter(process.StandardInput.BaseStream, System.Text.Encoding.UTF8, leaveOpen: true);
            var reader = new BinaryReader(process.StandardOutput.BaseStream, System.Text.Encoding.UTF8, leaveOpen: true);
            await RunStage(() => ReadCheckpoint(reader), StartupTimeout, cancellation).ConfigureAwait(false);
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
                await RunStage(() =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    writer.Write(ClipboardWire.Commit);
                    writer.Flush();
                    ReadCheckpoint(reader);
                }, AccessTimeout, cancellation).ConfigureAwait(false);
            }
            completed = true;
            return (true, frame);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            return (false, null);
        }
        catch (TimeoutException)
        {
            failure = $"{stage} timed out";
            return (false, null);
        }
        catch (Exception error)
        {
            string reason = error is InvalidDataException ? error.Message : $"{error.GetType().Name} (0x{error.HResult:X8})";
            string exit = process.HasExited ? $", worker exit={process.ExitCode}" : "";
            failure = $"{stage}: {reason}{exit}";
            return (false, null);
        }
        finally
        {
            try
            {
                if (completed && !process.HasExited)
                {
                    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
                    catch (TimeoutException) { }
                }
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                if (!process.HasExited) _uncleanWorker = process;
                string cleanup = $"worker cleanup: {error.GetType().Name} (0x{error.HResult:X8})";
                failure = failure is null ? cleanup : $"{failure}, {cleanup}";
            }
            try { process.StandardInput.Close(); } catch { }
            try { process.StandardOutput.Close(); } catch { }
            if (!ReferenceEquals(_uncleanWorker, process)) process.Dispose();
            if (failure != null) LogFailure(operation, failure);
            else if (cancelled) Trace.Log($"clipboard operation={operation}: {stage} cancelled");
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

    static void ReadCheckpoint(BinaryReader reader)
    {
        byte status = reader.ReadByte();
        if (status == ClipboardWire.Ok) return;
        if (status != ClipboardWire.Error) throw new InvalidDataException("Invalid clipboard worker response");
        string stage = reader.ReadString();
        int code = reader.ReadInt32();
        string type = reader.ReadString();
        throw new InvalidDataException($"worker {stage}: {type} (0x{code:X8})");
    }

    static void LogFailure(byte operation, string reason)
    {
        string message = $"clipboard operation={operation}: {reason}";
        Trace.Log(message);
        try
        {
            lock (LogLock)
            {
                string directory = ProductPaths.SettingsDirectory;
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "clipboard.log");
                string line = $"[{DateTimeOffset.Now:O}] {message}{Environment.NewLine}";
                if (File.Exists(path) && new FileInfo(path).Length >= 128 * 1024) File.WriteAllText(path, line);
                else File.AppendAllText(path, line);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
    }
}
