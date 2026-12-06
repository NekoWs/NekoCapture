using System.Buffers.Binary;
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
        var bitmap = includePng ? BgraImage.FlattenOver(frame, 255, 255, 255) : frame;
        const int headerSize = 40;
        byte[] dib = new byte[checked(headerSize + bitmap.Bgra.Length)];
        BinaryPrimitives.WriteInt32LittleEndian(dib, headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), bitmap.W);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), bitmap.H);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib.AsSpan(14), 32);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(20), bitmap.Bgra.Length);

        int stride = bitmap.W * 4;
        for (int row = 0; row < bitmap.H; row++)
            bitmap.Bgra.AsSpan(row * stride, stride)
                .CopyTo(dib.AsSpan(headerSize + (bitmap.H - 1 - row) * stride, stride));

        return (dib, includePng ? BgraImage.PngBytes(frame) : null);
    }

    /// <summary>一次提交全部已准备好的图片格式，成功后由系统持有数据。</summary>
    /// <param name="dib">完整 CF_DIB 字节。</param>
    /// <param name="png">可选的透明 PNG 字节。</param>
    /// <param name="stage">向工作进程报告当前系统调用阶段。</param>
    internal static void Publish(byte[] dib, byte[]? png, Action<string> stage)
    {
        stage("prepare image handles");
        using var dibMemory = Allocate(dib);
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
        const int attempts = 21;
        for (int attempt = 1; ; attempt++)
        {
            if (OpenClipboard(window)) return;
            int error = Marshal.GetLastPInvokeError();
            if (error is not (0 or AccessDenied or Busy)) throw NativeError();
            if (attempt == attempts)
                throw new COMException("Could not open the system clipboard.", CannotOpen);
            Thread.Sleep(50);
        }
    }

    private static ClipboardMemory Allocate(byte[] data)
    {
        var memory = GlobalAlloc(MoveableMemory, (nuint)data.Length);
        if (memory.IsInvalid)
        {
            var error = NativeError();
            memory.Dispose();
            throw error;
        }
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

    private sealed class ClipboardMemory() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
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
