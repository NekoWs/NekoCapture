using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Encoding;

/// <summary>独立 STA 进程执行系统剪贴板调用，不创建界面、托盘或快捷键服务。</summary>
internal static class ClipboardWorker
{
    private const int ClipboardCannotOpen = unchecked((int)0x800401D0);

    /// <summary>在 STA 启动线程读取单次请求并写回结果。</summary>
    /// <param name="parentId">启动本进程的主体进程标识。</param>
    /// <returns>协议完成时为零，负载或系统调用异常时为一。</returns>
    internal static int Run(int parentId)
    {
        using var input = new BinaryReader(Console.OpenStandardInput());
        using var output = new BinaryWriter(Console.OpenStandardOutput());
        string stage = "startup";
        try
        {
            using var parent = Process.GetProcessById(parentId);
            parent.Exited += (_, _) => Environment.Exit(1);
            parent.EnableRaisingEvents = true;
            if (parent.HasExited) return 1;
            output.Write(ClipboardWire.Ok);
            output.Flush();
            stage = "request";
            if (input.ReadInt32() != ClipboardWire.Magic) throw new InvalidDataException("Invalid clipboard request");
            byte operation = input.ReadByte();
            if (operation == ClipboardWire.ReadImage)
            {
                stage = "read image";
                var frame = BgraImage.FromSource(Clipboard.GetImage());
                output.Write(ClipboardWire.Ok);
                output.Write(frame != null);
                if (frame != null) ClipboardWire.WriteFrame(output, frame);
            }
            else
            {
                stage = "prepare data";
                var publish = Prepare(operation, input);
                output.Write(ClipboardWire.Ok);
                output.Flush();
                stage = "await commit";
                if (input.ReadByte() != ClipboardWire.Commit) throw new InvalidDataException("Invalid clipboard commit");
                if (parent.HasExited) return 1;

                publish(value => stage = value);
                output.Write(ClipboardWire.Ok);
            }
            output.Flush();
            return 0;
        }
        catch (Exception error)
        {
            try
            {
                output.Write(ClipboardWire.Error);
                output.Write(stage);
                output.Write(error.HResult);
                output.Write(error.GetType().Name);
                output.Flush();
            }
            catch (IOException) { }
            return 1;
        }
    }

    /// <summary>剪贴板暂时无法打开时再尝试一次当前操作。</summary>
    /// <param name="action">只执行同一个剪贴板访问阶段的操作。</param>
    internal static void RetryBusy(Action action)
    {
        try { action(); }
        catch (ExternalException error) when (error.HResult == ClipboardCannotOpen)
        {
            Thread.Sleep(80);
            action();
        }
    }

    static Action<Action<string>> Prepare(byte operation, BinaryReader input)
    {
        if (operation == ClipboardWire.Image)
        {
            bool alpha = input.ReadBoolean();
            var (dib, png) = ClipboardImage.Encode(ClipboardWire.ReadFrame(input), alpha);
            return stage => ClipboardImage.Publish(dib, png, stage);
        }

        var data = PrepareOleData(operation, input);
        return stage =>
        {
            stage("set clipboard");
            RetryBusy(() => Clipboard.SetDataObject(data, copy: false));
            // 保留 WPF 给剪贴板监听器处理更新通知的间隔。
            Thread.Sleep(10);
            RetryBusy(() =>
            {
                stage("check clipboard ownership");
                if (!Clipboard.IsCurrent(data)) throw new InvalidOperationException("Clipboard ownership changed before flush");
                stage("flush clipboard");
                Clipboard.Flush();
            });
        };
    }

    static DataObject PrepareOleData(byte operation, BinaryReader input)
    {
        if (operation == ClipboardWire.Text)
        {
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, input.ReadString(), autoConvert: false);
            return data;
        }
        if (operation == ClipboardWire.RecordingFile)
        {
            string path = input.ReadString();
            if (!File.Exists(path)) throw new FileNotFoundException("Missing clipboard recording", path);
            return ClipboardService.BuildFileDataObject(path);
        }
        if (operation == ClipboardWire.Capture)
        {
            string path = input.ReadString();
            var frame = ClipboardWire.ReadFrame(input);
            int length = input.ReadInt32();
            if (length < 0) throw new InvalidDataException("Invalid clipboard GIF");
            var bytes = GC.AllocateUninitializedArray<byte>(length);
            input.BaseStream.ReadExactly(bytes);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
            var bounds = new RectI(0, 0, frame.W, frame.H);
            var sequence = new CapturedSequence { Frames = new[] { frame }, Region = bounds, MonitorBounds = bounds };
            return ClipboardService.BuildDataObject(sequence, bytes, 0, path);
        }
        throw new InvalidDataException("Unknown clipboard operation");
    }
}
