using System.Runtime.InteropServices;

namespace NekoCapture.Capture;

internal static partial class WgcNative
{
    private static IntPtr FindOutputAdapter(IntPtr monitor)
    {
        var iid = new Guid("770AAE78-F26F-4DBA-A829-253C83D1B387"); // IDXGIFactory1
        if (CreateDXGIFactory1(ref iid, out var factory) < 0) return IntPtr.Zero;
        try
        {
            var adapters = Vtable<EnumerateDxgi>(factory, 12);
            for (uint index = 0; adapters(factory, index, out var adapter) >= 0; index++)
            {
                try
                {
                    if (!HasMonitor(adapter, monitor)) continue;
                    Marshal.AddRef(adapter);
                    return adapter;
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
        return IntPtr.Zero;
    }

    private static bool HasMonitor(IntPtr adapter, IntPtr monitor)
    {
        var outputs = Vtable<EnumerateDxgi>(adapter, 7);
        for (uint index = 0; outputs(adapter, index, out var output) >= 0; index++)
        {
            try
            {
                if (Vtable<GetOutputDesc>(output, 7)(output, out var desc) >= 0 && desc.Monitor == monitor)
                    return true;
            }
            finally { Marshal.Release(output); }
        }
        return false;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumerateDxgi(IntPtr instance, uint index, out IntPtr result);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetOutputDesc(IntPtr output, out OutputDesc desc);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OutputDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop, Rotation;
        public IntPtr Monitor;
    }
}
