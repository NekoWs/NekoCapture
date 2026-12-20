using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NekoCapture.Capture;
using NekoCapture.Services;

namespace NekoCapture.Encoding;

/// <summary>在同一次 Win32 剪贴板访问中提交已编码的图片格式。</summary>
internal static class ClipboardImage
{
    private const uint DibFormat = 8;
    private const uint MoveableMemory = 0x0002;
    private const int AccessDenied = 5;
    private const int Busy = 170;
    private const int CannotOpen = unchecked((int)0x800401D0);
    private static readonly IntPtr MessageOnlyWindow = new(-3);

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

    /// <summary>一次提交全部已准备好的图片格式，成功后由系统持有数据。</summary>
    /// <param name="dibMemory">尚未提交的全局 CF_DIB 句柄。</param>
    /// <param name="png">可选的透明 PNG 字节。</param>
    /// <param name="stage">向工作进程报告当前系统调用阶段。</param>
    internal static void Publish(ClipboardMemory dibMemory, byte[]? png, Action<string> stage)
    {
        stage("prepare image handles");
        using var pngMemory = png is null ? null : Allocate(png);
        uint pngFormat = png is null ? 0 : RegisterClipboardFormat("PNG");
        if (png is not null && pngFormat == 0) throw NativeError();

        stage("create clipboard owner");
        IntPtr window = CreateWindowEx(0, "STATIC", "", 0, 0, 0, 0, 0, MessageOnlyWindow, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (window == IntPtr.Zero) throw NativeError();
        try
        {
            stage("open clipboard");
            OpenWithRetry(window);
            bool written = false;
            try
            {
                stage("empty clipboard");
                if (!EmptyClipboard()) throw NativeError();
                if (pngMemory is not null)
                {
                    stage("set clipboard PNG");
                    SetData(pngFormat, pngMemory);
                }
                stage("set clipboard bitmap");
                SetData(DibFormat, dibMemory);
                written = true;
            }
            finally
            {
                if (!CloseClipboard() && written)
                {
                    stage("close clipboard");
                    throw NativeError();
                }
            }
        }
        finally { DestroyWindow(window); }
    }

    private static void OpenWithRetry(IntPtr window)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        int delay = 1;
        while (true)
        {
            if (OpenClipboard(window)) return;
            int error = Marshal.GetLastPInvokeError();
            if (error is not (0 or AccessDenied or Busy)) throw NativeError();
            var remaining = 1000 - (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (remaining <= 0)
                throw new COMException("Could not open the system clipboard.", CannotOpen);
            // 监听器通常只短暂持有剪贴板。先快速重试，持续占用时再拉长间隔。
            Thread.Sleep(Math.Min(delay, remaining));
            delay = Math.Min(50, delay * 2);
        }
    }

    private static ClipboardMemory Allocate(byte[] data)
    {
        var memory = AllocateMemory(data.Length);
        try
        {
            IntPtr address = GlobalLock(memory);
            if (address == IntPtr.Zero) throw NativeError();
            try { Marshal.Copy(data, 0, address, data.Length); }
            finally { GlobalUnlock(memory); }
            return memory;
        }
        catch
        {
            memory.Dispose();
            throw;
        }
    }

    private static ClipboardMemory AllocateMemory(int length)
    {
        var memory = GlobalAlloc(MoveableMemory, (nuint)length);
        if (memory.IsInvalid)
        {
            var error = NativeError();
            memory.Dispose();
            throw error;
        }
        return memory;
    }

    private static void SetData(uint format, ClipboardMemory memory)
    {
        if (SetClipboardData(format, memory) == IntPtr.Zero) throw NativeError();
        memory.SetHandleAsInvalid();
    }

    private static COMException NativeError()
    {
        int result = Marshal.GetHRForLastWin32Error();
        return new COMException("Windows clipboard call failed.", result == 0 ? unchecked((int)0x80004005) : result);
    }

    /// <summary>提交前持有全局内存，系统接收句柄后转移所有权。</summary>
    internal sealed class ClipboardMemory() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => GlobalFree(handle) == IntPtr.Zero;
    }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint extendedStyle, string className, string name, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, ClipboardMemory memory);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern ClipboardMemory GlobalAlloc(uint flags, nuint bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(ClipboardMemory memory);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(ClipboardMemory memory);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr memory);
}
