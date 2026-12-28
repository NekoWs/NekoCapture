using System.Runtime.InteropServices;

namespace NekoCapture.Native;

/// <summary>枚举显示适配器，供视频导出筛选可用的硬件编码器。</summary>
internal static partial class Win32
{
    /// <summary>与 DISPLAY_DEVICEW 一致的定长缓冲布局。</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        /// <summary>结构字节数。</summary>
        internal int Size;
        /// <summary>系统分配的显示设备名。</summary>
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Name;
        /// <summary>适配器说明。</summary>
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Description;
        /// <summary>设备状态标志。</summary>
        internal uint Flags;
        /// <summary>包含总线和厂商信息的设备标识。</summary>
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Id;
        /// <summary>设备注册表路径。</summary>
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Key;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice info, uint flags);

    /// <summary>判断是否有必要尝试 Intel Quick Sync，避免无对应设备时启动一次失败的编码。</summary>
    /// <returns>发现 Intel 适配器或无法确定 PCI 适配器时为 true。</returns>
    internal static bool MayHaveIntelGraphics()
    {
        bool foundPci = false;
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref device, 0); i++)
        {
            if (device.Id.StartsWith(@"PCI\VEN_8086", StringComparison.OrdinalIgnoreCase)) return true;
            if (device.Id.StartsWith(@"PCI\VEN_", StringComparison.OrdinalIgnoreCase)) foundPci = true;
        }
        return !foundPci;
    }
}
