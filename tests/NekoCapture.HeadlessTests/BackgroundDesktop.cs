using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using NekoCapture.Native;

namespace NekoCapture.HeadlessTests;

/// <summary>把测试进程绑定到独立的非交互 Win32 桌面，隔离 WPF 输入队列及其辅助窗口。</summary>
internal static class BackgroundDesktop
{
    const uint DesktopReadObjects = 1, DesktopCreateWindow = 2, DesktopCreateMenu = 4,
        DesktopEnumerate = 0x40, DesktopWriteObjects = 0x80;
    const uint WaitTimeout = 258, StartHidden = 1;
    const int ObjectName = 2;

    /// <summary>创建仅供本次验证使用的桌面。初始化失败时直接退出，禁止回退到交互桌面。</summary>
    /// <returns>子进程退出码。隔离失败或超时返回 3。</returns>
    internal static int Launch()
    {
        string name = "NekoCaptureTests_" + Guid.NewGuid().ToString("N");
        var desktop = CreateDesktopW(name, null, IntPtr.Zero, 0, DesktopReadObjects | DesktopCreateWindow
            | DesktopCreateMenu | DesktopEnumerate | DesktopWriteObjects, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var info = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = name, Flags = StartHidden };
            // 保留原生宿主和 DLL 路径，兼容 apphost 与 dotnet 两种启动方式。
            var command = new StringBuilder(Marshal.PtrToStringUni(GetCommandLineW()) + " --test-desktop " + name);
            if (!CreateProcessW(Environment.ProcessPath!, command, IntPtr.Zero, IntPtr.Zero, true, 0,
                IntPtr.Zero, null, ref info, out var child)) throw new Win32Exception();
            try
            {
                uint result = WaitForSingleObject(child.Process, 5 * 60 * 1000);
                if (result == WaitTimeout)
                {
                    TerminateProcess(child.Process, 3);
                    Console.Error.WriteLine("Background tests timed out.");
                    return 3;
                }
                if (result != 0 || !GetExitCodeProcess(child.Process, out int code)) throw new Win32Exception();
                return code;
            }
            finally { CloseHandle(child.Thread); CloseHandle(child.Process); }
        }
        finally { CloseDesktop(desktop); }
    }

    /// <summary>在初始化任何 WPF 组件前核对当前线程的实际桌面。</summary>
    /// <param name="expected">父进程为本次测试创建的唯一桌面名。</param>
    internal static void Verify(string expected)
    {
        var desktop = GetThreadDesktop(Win32.GetCurrentThreadId());
        var name = new StringBuilder(256);
        if (!GetUserObjectInformationW(desktop, ObjectName, name, name.Capacity * sizeof(char), out _))
            throw new Win32Exception();
        if (!expected.StartsWith("NekoCaptureTests_", StringComparison.Ordinal) || name.ToString() != expected)
            throw new InvalidOperationException("Background tests require their own desktop.");
    }

    /// <summary>验证测试没有遗留可见窗口、键盘焦点或指针捕获。</summary>
    internal static void AssertIdle()
    {
        bool visible = false;
        EnumThreadWindows(Win32.GetCurrentThreadId(), (handle, _) => !(visible = Win32.IsWindowVisible(handle)), IntPtr.Zero);
        if (visible || GetCapture() != IntPtr.Zero || GetFocus() != IntPtr.Zero)
            throw new InvalidOperationException("A test left a visible window, keyboard focus or pointer capture.");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        /// <summary>结构体的字节数。</summary>
        public int Size;
        /// <summary>保留字符串、目标桌面和标题。</summary>
        public string? Reserved, Desktop, Title;
        /// <summary>坐标、尺寸、字符网格、颜色与启动标志。</summary>
        public uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        /// <summary>窗口显示方式与保留区大小，均为零。</summary>
        public ushort ShowWindow, ReservedSize;
        /// <summary>保留数据与标准输入和输出句柄。</summary>
        public IntPtr ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo
    {
        /// <summary>测试进程及主线程的句柄。</summary>
        public IntPtr Process, Thread;
        /// <summary>测试进程及主线程的标识。</summary>
        public uint ProcessId, ThreadId;
    }

    delegate bool EnumWindow(IntPtr handle, IntPtr state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDesktopW(string name, string? device, IntPtr mode, uint flags, uint access, IntPtr attributes);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetUserObjectInformationW(IntPtr obj, int index, StringBuilder buffer, int length, out int required);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread, EnumWindow callback, IntPtr state);
    [DllImport("user32.dll")] static extern IntPtr GetCapture();
    [DllImport("user32.dll")] static extern IntPtr GetFocus();
    [DllImport("kernel32.dll")] static extern IntPtr GetCommandLineW();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string file, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity,
        bool inheritHandles, uint flags, IntPtr environment, string? directory, ref StartupInfo info, out ProcessInfo child);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetExitCodeProcess(IntPtr process, out int exitCode);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
}
