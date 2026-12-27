using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace NekoCapture.Encoding;

/// <summary>独立 STA 进程执行系统剪贴板调用，不创建界面、托盘或快捷键服务。</summary>
internal static class ClipboardWorker
{
    /// <summary>仅限无界面的剪贴板进程，在 WPF 启动前调用。系统不支持时仍正常处理消息。</summary>
    internal static void DisableInputMethod() => ImmDisableIME(uint.MaxValue);

    [DllImport("imm32.dll")]
    static extern bool ImmDisableIME(uint thread);

    /// <summary>独立线程串行收发管道数据，让 STA 在线程空闲和等待提交时仍能分派窗口及输入法消息。</summary>
    /// <param name="parentId">启动本进程的主体进程标识。</param>
    /// <param name="dispatcher">负责 WPF 对象和系统剪贴板操作的 STA 调度器。</param>
    /// <returns>协议完成时为零，负载或系统调用异常时为一。</returns>
    internal static Task<int> RunAsync(int parentId, Dispatcher dispatcher) =>
        Task.Factory.StartNew(() => Run(parentId, dispatcher), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    static int Run(int parentId, Dispatcher dispatcher)
    {
        using var input = new BinaryReader(Console.OpenStandardInput());
        using var output = new BinaryWriter(Console.OpenStandardOutput());
        string stage = "startup";
        try
        {
            if (Environment.GetEnvironmentVariable("NC_TEST_CLIPBOARD_STATION") is { Length: > 0 } station)
                dispatcher.Invoke(() => VerifyStation(station));
            using var parent = Process.GetProcessById(parentId);
            parent.Exited += (_, _) => Environment.Exit(1);
            parent.EnableRaisingEvents = true;
            if (parent.HasExited) return 1;
            using var reclaim = new System.Threading.Timer(_ =>
            {
                if (GC.GetTotalMemory(false) >= 16L << 20)
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
            });
            output.Write(ClipboardWire.Ok);
            output.Flush();
            while (true)
            {
                stage = "request";
                if (!ClipboardWire.TryReadRequest(input)) return 0;
                reclaim.Change(Timeout.Infinite, Timeout.Infinite);
                RunRequest(input, output, parent, dispatcher, value => stage = value);
                // 大图、PNG 与 GIF 的临时对象在一段安静期后回收，连续复制时不给每次请求增加 GC。
                if (GC.GetTotalMemory(false) >= 16L << 20) reclaim.Change(15000, Timeout.Infinite);
            }
        }
        catch (Exception error)
        {
            try
            {
                output.Write(ClipboardWire.Error);
                output.Write(stage);
                output.Write(error.HResult);
                output.Write(error.GetType().Name);
                output.Write(error is ClipboardNative.BusyException busy ? busy.Describe() : "");
                output.Flush();
            }
            catch (IOException) { }
            return 1;
        }
    }

    // 独立窗口站实测须在工作进程内再次确认隔离；子进程继承失败时禁止读写交互剪贴板。
    static void VerifyStation(string expected)
    {
        var name = new System.Text.StringBuilder(256);
        if (!expected.StartsWith("NekoCaptureClip_", StringComparison.Ordinal)
            || !GetUserObjectInformationW(GetProcessWindowStation(), 2, name, name.Capacity * sizeof(char), out _)
            || name.ToString() != expected || !Guid.TryParseExact(expected["NekoCaptureClip_".Length..], "N", out var id))
            throw new InvalidOperationException("Clipboard worker station mismatch.");
        var desktop = GetThreadDesktop(Native.Win32.GetCurrentThreadId());
        if (!GetUserObjectInformationW(desktop, 2, name, name.Capacity * sizeof(char), out _)
            || name.ToString() != "NekoCaptureTests_" + id.ToString("N"))
            throw new InvalidOperationException("Clipboard worker desktop mismatch.");
    }

    [DllImport("user32.dll")] static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetUserObjectInformationW(IntPtr obj, int index, System.Text.StringBuilder buffer, int length, out int required);

    static void RunRequest(BinaryReader input, BinaryWriter output, Process parent, Dispatcher dispatcher, Action<string> stage)
    {
        byte operation = input.ReadByte();
        if (operation == ClipboardWire.ReadImage)
        {
            stage("read image");
            var frame = ClipboardImage.Read(dispatcher);
            output.Write(ClipboardWire.Ok);
            output.Write(frame != null);
            if (frame != null) ClipboardWire.WriteFrame(output, frame);
        }
        else
        {
            stage("prepare data");
            using var data = ClipboardPayload.Prepare(operation, input, dispatcher);
            AwaitCommit(input, output, parent, stage);
            if (data.Formats.Count != 0)
                ClipboardNative.Publish(dispatcher, data, current =>
                {
                    stage(current);
                    // 固定短消息，不含用户内容。主体可区分等待其他程序和系统提交时的超时。
                    output.Write(ClipboardWire.Progress);
                    output.Write(current);
                    output.Flush();
                });
            output.Write(ClipboardWire.Ok);
        }
        output.Flush();
    }

    static void AwaitCommit(BinaryReader input, BinaryWriter output, Process parent, Action<string> stage)
    {
        output.Write(ClipboardWire.Ok);
        output.Flush();
        stage("await commit");
        if (input.ReadByte() != ClipboardWire.Commit) throw new InvalidDataException("Invalid clipboard commit");
        if (parent.HasExited) throw new InvalidOperationException("Clipboard parent exited");
    }
}
