using System.Buffers.Binary;
using System.IO;
using NekoCapture.Capture;

namespace NekoCapture.Encoding;

/// <summary>剪贴板后台进程的二进制请求格式，像素与 GIF 直接写入管道，已编码视频传递文件路径。</summary>
internal static class ClipboardWire
{
    /// <summary>独立进程入口参数。</summary>
    internal const string Argument = "--clipboard-worker";
    /// <summary>协议标识及版本。</summary>
    internal const int Magic = 0x46434303;
    /// <summary>后台进程确认启动、负载就绪或操作完成。</summary>
    internal const byte Ok = 1;
    /// <summary>后台进程报告阶段错误。</summary>
    internal const byte Error = 2;
    /// <summary>主体进程授权已准备好的后台进程开始写入。</summary>
    internal const byte Commit = 3;
    /// <summary>提交期间的系统调用阶段，仅用于定位超时。</summary>
    internal const byte Progress = 4;
    /// <summary>文本写入操作。</summary>
    internal const byte Text = 1;
    /// <summary>静图写入操作。</summary>
    internal const byte Image = 2;
    /// <summary>录制写入操作。</summary>
    internal const byte Capture = 3;
    /// <summary>图片读取操作。</summary>
    internal const byte ReadImage = 4;
    /// <summary>写入已编码的录制文件路径。</summary>
    internal const byte RecordingFile = 5;

    /// <summary>确认工作进程可连续处理请求，不访问剪贴板。</summary>
    internal const byte Probe = 6;

    /// <summary>读取并校验下一请求的完整协议标识。</summary>
    /// <param name="reader">请求管道。</param>
    /// <returns>有新请求时为真，处于空闲状态且管道正常关闭时为假。</returns>
    internal static bool TryReadRequest(BinaryReader reader)
    {
        Span<byte> magic = stackalloc byte[sizeof(int)];
        int count = reader.BaseStream.Read(magic);
        if (count == 0) return false;
        reader.BaseStream.ReadExactly(magic[count..]);
        if (BinaryPrimitives.ReadInt32LittleEndian(magic) != Magic)
            throw new InvalidDataException("Invalid clipboard request");
        return true;
    }

    /// <summary>写出单帧元数据与紧凑 BGRA。</summary>
    /// <param name="writer">请求或响应管道。</param>
    /// <param name="frame">只读像素帧。</param>
    internal static void WriteFrame(BinaryWriter writer, CapturedFrame frame)
    {
        writer.Write(frame.W); writer.Write(frame.H); writer.Write(frame.TimeMs);
        writer.Write(frame.Bgra.Length); writer.Write(frame.Bgra);
    }

    /// <summary>读取并校验一帧紧凑 BGRA。</summary>
    /// <param name="reader">请求或响应管道。</param>
    /// <returns>由接收方持有的独立帧。</returns>
    internal static CapturedFrame ReadFrame(BinaryReader reader)
    {
        var (width, height, time, length) = ReadHeader(reader);
        var pixels = GC.AllocateUninitializedArray<byte>(length);
        reader.BaseStream.ReadExactly(pixels);
        return new CapturedFrame { W = width, H = height, TimeMs = time, Bgra = pixels };
    }

    /// <summary>校验紧凑帧头，允许接收方分块读取随后的像素。</summary>
    /// <param name="reader">定位到帧头的请求或响应管道。</param>
    /// <returns>物理宽高、时间戳与已核实的 BGRA 字节数。</returns>
    internal static (int Width, int Height, double Time, int Length) ReadHeader(BinaryReader reader)
    {
        int width = reader.ReadInt32(), height = reader.ReadInt32();
        double time = reader.ReadDouble();
        int length = reader.ReadInt32();
        if (width <= 0 || height <= 0 || length < 0 || length % 4 != 0 || (long)width * height != length / 4)
            throw new InvalidDataException("Invalid clipboard frame");
        return (width, height, time, length);
    }
}
