using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static NekoCapture.Encoding.ClipboardNative;
using NekoCapture.Capture;
using NekoCapture.Services;

namespace NekoCapture.Encoding;

/// <summary>预先生成 CF_DIB 和可选的透明 PNG。</summary>
internal static class ClipboardImage
{
    /// <summary>优先读取透明 PNG，缺失或无法解码时回到系统位图。读取占用只在管道线程等待。</summary>
    /// <param name="dispatcher">工作进程的 STA 调度器。</param>
    /// <returns>剪贴板图片，没有可用图片时为空。</returns>
    internal static CapturedFrame? Read(Dispatcher dispatcher)
    {
        CapturedFrame? frame = null;
        RetryBusy(() => dispatcher.Invoke(() =>
        {
            try
            {
                frame = ReadPng() ?? BgraImage.FromSource(Clipboard.GetImage());
                return true;
            }
            catch (ExternalException error) when (error.HResult == unchecked((int)0x800401D0)) { return false; }
        }));
        return frame;
    }

    static CapturedFrame? ReadPng()
    {
        uint png = Format("PNG");
        if (!OpenClipboard(IntPtr.Zero))
        {
            if (Marshal.GetLastPInvokeError() is 0 or 5 or 170)
                throw new COMException("Clipboard is busy.", unchecked((int)0x800401D0));
            throw NativeError();
        }
        byte[] bytes;
        try
        {
            if (!IsClipboardFormatAvailable(png)) return null;
            IntPtr memory = GetClipboardData(png);
            if (memory == IntPtr.Zero) return null;
            nuint length = GlobalSize(memory);
            if (length is < 33 or > 256 * 1024 * 1024) return null;
            IntPtr pointer = LockPng(memory);
            if (pointer == IntPtr.Zero) return null;
            try
            {
                bytes = GC.AllocateUninitializedArray<byte>((int)length);
                Marshal.Copy(pointer, bytes, 0, bytes.Length);
            }
            finally { UnlockPng(memory); }
        }
        finally { if (!CloseClipboard()) throw NativeError(); }
        return DecodePng(bytes);
    }

    /// <summary>校验 PNG 尺寸并解码外部图片，不支持的格式留给位图回退。</summary>
    /// <param name="bytes">已脱离剪贴板所有权的 PNG 数据。</param>
    /// <returns>保留 alpha 的 BGRA 帧，格式损坏或过大时为空。</returns>
    internal static CapturedFrame? DecodePng(byte[] bytes)
    {
        if (bytes.Length < 33 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            || !bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return null;
        uint width = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20));
        if (width == 0 || height == 0 || (ulong)width * height > 64 * 1024 * 1024) return null;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return BgraImage.FromSource(decoder.Frames[0]);
        }
        catch (Exception error) when (error is IOException or FormatException or ArgumentException or NotSupportedException
            or InvalidOperationException or COMException) { return null; }
    }

    [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll", SetLastError = true)] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] static extern bool CloseClipboard();
    [DllImport("kernel32.dll")] static extern nuint GlobalSize(IntPtr memory);
    [DllImport("kernel32.dll", EntryPoint = "GlobalLock")] static extern IntPtr LockPng(IntPtr memory);
    [DllImport("kernel32.dll", EntryPoint = "GlobalUnlock")] static extern bool UnlockPng(IntPtr memory);

    /// <summary>将剪贴板图片预编码为兼容位图和可选的透明 PNG。</summary>
    /// <param name="frame">按从上到下存放的 BGRA 帧。</param>
    /// <param name="includePng">是否保留透明 PNG，并为位图合成白底。</param>
    /// <returns>底行在前的 32 位 CF_DIB 数据和可选的 PNG 文件字节。</returns>
    internal static (byte[] Dib, byte[]? Png) Encode(CapturedFrame frame, bool includePng)
    {
        var (memory, png) = Prepare(frame, includePng);
        using (memory)
        {
            byte[] dib = GC.AllocateUninitializedArray<byte>(checked(HeaderSize + frame.Bgra.Length));
            IntPtr address = GlobalLock(memory);
            if (address == IntPtr.Zero) throw NativeError();
            try { Marshal.Copy(address, dib, 0, dib.Length); }
            finally { GlobalUnlock(memory); }
            return (dib, png);
        }
    }

    private const int HeaderSize = 40;

    /// <summary>将底行在前的 DIB 直接写入由工作进程持有的全局内存。</summary>
    /// <param name="frame">按从上到下存放的 BGRA 帧。</param>
    /// <param name="includePng">是否保留透明 PNG，并为位图合成白底。</param>
    /// <returns>尚未提交的 DIB 句柄及可选 PNG 字节，调用方负责释放句柄。</returns>
    internal static (ClipboardMemory Dib, byte[]? Png) Prepare(CapturedFrame frame, bool includePng)
    {
        if (frame.W <= 0 || frame.H <= 0 || frame.Bgra.Length % 4 != 0
            || (long)frame.W * frame.H != frame.Bgra.Length / 4)
            throw new ArgumentException("Invalid clipboard frame", nameof(frame));

        var bitmap = includePng ? BgraImage.FlattenOver(frame, 255, 255, 255) : frame;
        byte[]? png = includePng ? BgraImage.PngBytes(frame) : null;
        return (BuildDib(bitmap.W, bitmap.H, bitmap.Bgra, null), png);
    }

    /// <summary>普通截图直接从管道分块写入最终 DIB，无需再分配整帧托管像素。</summary>
    /// <param name="input">定位到紧凑 BGRA 帧头的输入管道。</param>
    /// <returns>完整的 DIB，提交前由调用方负责释放。</returns>
    internal static ClipboardMemory ReadDib(BinaryReader input)
    {
        var (width, height, _, _) = ClipboardWire.ReadHeader(input);
        return BuildDib(width, height, null, input.BaseStream);
    }

    private static ClipboardMemory BuildDib(int width, int height, byte[]? pixels, Stream? pipe)
    {
        int stride = checked(width * 4), length = checked(height * stride);
        var header = new byte[HeaderSize];
        BinaryPrimitives.WriteInt32LittleEndian(header, HeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), height);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 32);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20), length);

        var memory = AllocateMemory(checked(HeaderSize + length));
        try
        {
            IntPtr address = GlobalLock(memory);
            if (address == IntPtr.Zero) throw NativeError();
            byte[]? rented = null;
            try
            {
                Marshal.Copy(header, 0, address, header.Length);
                byte[] block = pixels ?? (rented = ArrayPool<byte>.Shared.Rent(Math.Min(length, Math.Max(256 << 10, stride))));
                int rows = block.Length / stride;
                for (int start = 0; start < height; start += rows)
                {
                    int count = Math.Min(rows, height - start);
                    pipe?.ReadExactly(block, 0, count * stride);
                    for (int row = 0; row < count; row++)
                        Marshal.Copy(block, row * stride, address + HeaderSize + (height - 1 - start - row) * stride, stride);
                }
            }
            finally
            {
                GlobalUnlock(memory);
                if (rented != null) ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
            return memory;
        }
        catch
        {
            memory.Dispose();
            throw;
        }
    }

}
