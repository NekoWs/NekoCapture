using System.Buffers.Binary;
using System.IO;
using System.Windows.Threading;
using NekoCapture.Services;
using static NekoCapture.Encoding.ClipboardNative;

namespace NekoCapture.Encoding;

/// <summary>准备阶段持有每种格式的全局内存，系统接收后由安全句柄解除本地所有权。</summary>
internal sealed class ClipboardPayload : IDisposable
{
    const uint Dib = 8, UnicodeText = 13, FileDrop = 15;
    readonly List<(uint Format, ClipboardMemory Memory, string Stage)> _formats = new(3);

    /// <summary>按粘贴优先级排列的格式、句柄和诊断阶段。</summary>
    internal IReadOnlyList<(uint Format, ClipboardMemory Memory, string Stage)> Formats => _formats;

    /// <summary>从请求管道读取完整负载。准备失败或未获授权时不修改系统剪贴板。</summary>
    /// <param name="operation">写入类型或预热请求。</param>
    /// <param name="input">请求正文。</param>
    /// <param name="dispatcher">处理 WPF 图片编码的 STA 调度器。</param>
    /// <returns>授权前由调用方独占的待提交数据，预热请求为空。</returns>
    internal static ClipboardPayload Prepare(byte operation, BinaryReader input, Dispatcher dispatcher)
    {
        var result = new ClipboardPayload();
        try
        {
            switch (operation)
            {
                case ClipboardWire.Probe:
                    using (ClipboardImage.Prepare(new Capture.CapturedFrame { W = 1, H = 1, Bgra = [0, 0, 0, 255] }, false).Dib) { }
                    break;
                case ClipboardWire.Text:
                    string text = input.ReadString();
                    if (text.Contains('\0')) throw new InvalidDataException("Embedded NUL in clipboard text.");
                    result.Add(UnicodeText, Allocate(System.Text.Encoding.Unicode.GetBytes(text.ReplaceLineEndings("\r\n") + '\0')),
                        "set clipboard text");
                    break;
                case ClipboardWire.Image:
                    if (!input.ReadBoolean()) result.Add(Dib, ClipboardImage.ReadDib(input), "set clipboard bitmap");
                    else
                    {
                        var frame = ClipboardWire.ReadFrame(input);
                        // WPF 编码会创建消息窗口，只在有消息循环的 STA 上执行。
                        var png = dispatcher.Invoke(() => BgraImage.PngBytes(frame));
                        result.Add(Format("PNG"), Allocate(png), "set clipboard PNG");
                        result.AddPreview(frame);
                    }
                    break;
                case ClipboardWire.RecordingFile:
                    string path = input.ReadString();
                    if (!File.Exists(path)) throw new FileNotFoundException("Missing clipboard recording.");
                    result.AddFile(path);
                    break;
                case ClipboardWire.Capture:
                    result.PrepareGif(input);
                    break;
                default:
                    throw new InvalidDataException("Unknown clipboard operation.");
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    void PrepareGif(BinaryReader input)
    {
        string path = input.ReadString();
        var frame = ClipboardWire.ReadFrame(input);
        int length = input.ReadInt32();
        if (length <= 0) throw new InvalidDataException("Invalid clipboard GIF.");
        var bytes = GC.AllocateUninitializedArray<byte>(length);
        input.BaseStream.ReadExactly(bytes);
        AddFile(path);
        AddPreview(frame);
        Add(Format(ClipboardService.GifFormat), Allocate(bytes), "set clipboard GIF");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
    }

    void AddPreview(Capture.CapturedFrame frame)
    {
        var preview = BgraImage.FlattenOver(frame, 255, 255, 255);
        Add(Dib, ClipboardImage.Prepare(preview, false).Dib, "set clipboard bitmap");
    }

    void AddFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0'))
            throw new InvalidDataException("Invalid clipboard file path.");
        // DROPFILES 固定头之后是 UTF-16 路径列表。文件名和列表各有一个宽空字符终止符。
        const int header = 20;
        var data = new byte[checked(header + (path.Length + 2) * 2)];
        BinaryPrimitives.WriteInt32LittleEndian(data, header);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), 1);
        System.Text.Encoding.Unicode.GetBytes(path.AsSpan(), data.AsSpan(header));
        Add(FileDrop, Allocate(data), "set clipboard file");
    }

    void Add(uint format, ClipboardMemory memory, string stage) => _formats.Add((format, memory, stage));

    /// <summary>释放尚未转交给系统的全部格式。</summary>
    public void Dispose()
    {
        foreach (var item in _formats) item.Memory.Dispose();
        _formats.Clear();
    }
}
