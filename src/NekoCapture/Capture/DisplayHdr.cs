using System.Runtime.InteropServices;

namespace NekoCapture.Capture;

/// <summary>读取显示器当前 HDR 模式及 SDR 参考白。</summary>
internal static class DisplayHdr
{
    private const uint OnlyActivePaths = 2;
    private const int InsufficientBuffer = 122;

    /// <summary>匹配显示器 GDI 设备名，查询当前 HDR 桌面的参考白比例。</summary>
    /// <param name="deviceName">显示器的 GDI 设备名。</param>
    /// <returns>以 80 nits 为单位的参考白。未启用 HDR 或查询失败时返回 null。</returns>
    internal static float? GetSdrWhiteScale(string deviceName)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (GetDisplayConfigBufferSizes(OnlyActivePaths, out uint pathCount, out uint modeCount) != 0)
                return null;
            var paths = new DisplayPath[pathCount];
            // DISPLAYCONFIG_MODE_INFO 共 64 字节，查询时仅为系统提供输出空间。
            IntPtr modes = Marshal.AllocHGlobal(checked((int)modeCount * 64));
            try
            {
                int status = QueryDisplayConfig(OnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
                if (status == InsufficientBuffer) continue;
                if (status != 0) return null;
                for (int i = 0; i < pathCount; i++)
                {
                    var path = paths[i];
                    var source = new SourceName { Header = MakeHeader<SourceName>(1, path.Source.Adapter, path.Source.Id) };
                    if (DisplayConfigGetDeviceInfo(ref source) != 0 ||
                        !string.Equals(source.Name, deviceName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (IsHdr(path.Target))
                    {
                        var white = new SdrWhite { Header = MakeHeader<SdrWhite>(11, path.Target.Adapter, path.Target.Id) };
                        return DisplayConfigGetDeviceInfo(ref white) == 0 && white.Value > 0 ? white.Value / 1000f : 1f;
                    }
                }
                return null;
            }
            finally { Marshal.FreeHGlobal(modes); }
        }
        return null;
    }

    private static bool IsHdr(PathTarget target)
    {
        var current = new AdvancedColor { Header = MakeHeader<AdvancedColor>(15, target.Adapter, target.Id) };
        if (DisplayConfigGetDeviceInfo(ref current) == 0) return current.Mode == 2;

        // 早期系统的高级颜色状态对应 HDR，且结构少一个模式字段。
        current.Header.Type = 9;
        current.Header.Size -= sizeof(uint);
        return DisplayConfigGetDeviceInfo(ref current) == 0 && (current.Flags & 2) != 0;
    }

    private static DeviceHeader MakeHeader<T>(uint type, AdapterId adapter, uint id) where T : struct
        => new() { Type = type, Size = (uint)Marshal.SizeOf<T>(), Adapter = adapter, Id = id };

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterId
    {
        public uint Low;
        public int High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSource
    {
        public AdapterId Adapter;
        public uint Id, ModeIndex, Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTarget
    {
        public AdapterId Adapter;
        public uint Id, ModeIndex, Output, Rotation, Scaling, RefreshNumerator, RefreshDenominator,
            ScanLineOrdering, Available, Status;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayPath
    {
        public PathSource Source;
        public PathTarget Target;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceHeader
    {
        public uint Type, Size;
        public AdapterId Adapter;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceName
    {
        public DeviceHeader Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdvancedColor
    {
        public DeviceHeader Header;
        public uint Flags, Encoding, BitsPerChannel, Mode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SdrWhite
    {
        public DeviceHeader Header;
        public uint Value;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DisplayPath[] paths,
        ref uint modeCount, IntPtr modes, IntPtr topology);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref SourceName request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref AdvancedColor request);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref SdrWhite request);
}
