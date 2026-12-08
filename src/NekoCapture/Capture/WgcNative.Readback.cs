using System.Runtime.InteropServices;

namespace NekoCapture.Capture;

internal static partial class WgcNative
{
    /// <summary>指定合成器为本会话生成新帧的最小间隔。</summary>
    /// <param name="session">尚未启动的捕获会话。</param>
    /// <param name="interval">请求的最小间隔。</param>
    /// <returns>系统保存的实际设置。早期系统不提供此接口。</returns>
    internal static TimeSpan SetMinimumUpdateInterval(object session, TimeSpan interval)
    {
        if (session is not WinRT.IWinRTObject projection)
            throw new InvalidOperationException("WGC session interface unavailable");
        // Windows SDK 26100 的 IGraphicsCaptureSession5。TimeSpan ABI 为带符号的 100ns 计数。
        var version5 = ComQuery(projection.NativeObject.ThisPtr, new Guid("67C0EA62-1F85-5061-925A-239BE0AC09CB"));
        try
        {
            Marshal.ThrowExceptionForHR(Vtable<SetMinimumInterval>(version5, 7)(version5, interval.Ticks));
            Marshal.ThrowExceptionForHR(Vtable<GetMinimumInterval>(version5, 6)(version5, out long actualTicks));
            return TimeSpan.FromTicks(actualTicks);
        }
        finally
        {
            Marshal.Release(version5);
            GC.KeepAlive(session);
        }
    }

    private static T Vtable<T>(IntPtr self, int slot) where T : Delegate
        => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), slot * IntPtr.Size));

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetMinimumInterval(IntPtr self, long ticks);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetMinimumInterval(IntPtr self, out long ticks);

    /// <summary>捕获会话独占的 D3D11 回读设备和直接上下文。</summary>
    internal sealed partial class Readback : IDisposable
    {
        private static readonly Guid InterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
        private static readonly Guid D3DDevice = new("DB6F6DDB-AC77-4E88-8253-819DF9BBF140");
        private static readonly Guid Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
        private static readonly Guid DxgiDevice2 = new("05008617-FBFD-4051-A790-144884B4F6A9");
        private static readonly Guid Multithread = new("9B7E4E00-342C-4106-A19F-4F2704F689F0");

        private IntPtr _device, _context, _dxgi;
        private readonly CreateTexture _createTexture;
        private readonly CopyRegion _copyRegion;
        private readonly Map _map;
        private readonly Unmap _unmap;
        private readonly EnqueueEvent _enqueueEvent;

        /// <summary>从捕获设备获取 D3D11 上下文，供回读线程使用。</summary>
        /// <param name="deviceAbi">WinRT 捕获设备的接口指针。</param>
        internal Readback(IntPtr deviceAbi)
        {
            try
            {
                _device = GetD3DInterface(deviceAbi, D3DDevice);
                _dxgi = ComQuery(_device, DxgiDevice2);
                Vtable<GetImmediateContext>(_device, 40)(_device, out _context);
                var protection = ComQuery(_context, Multithread);
                try { Vtable<SetMultithreadProtected>(protection, 5)(protection, 1); }
                finally { Marshal.Release(protection); }
                _createTexture = Vtable<CreateTexture>(_device, 5);
                _copyRegion = Vtable<CopyRegion>(_context, 46);
                _map = Vtable<Map>(_context, 14);
                _unmap = Vtable<Unmap>(_context, 15);
                _enqueueEvent = Vtable<EnqueueEvent>(_dxgi, 16);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <summary>创建允许 CPU 读取的暂存纹理。</summary>
        /// <param name="width">纹理宽度。</param>
        /// <param name="height">纹理高度。</param>
        /// <param name="format">与源纹理相同的 DXGI 格式，默认 BGRA8。</param>
        /// <returns>调用方持有的纹理接口指针。</returns>
        internal IntPtr CreateStaging(int width, int height, uint format = 87)
        {
            const uint staging = 3;
            const uint cpuRead = 0x20000;
            var description = new TextureDescription
            {
                Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
                Format = format, SampleCount = 1, Usage = staging, CpuAccessFlags = cpuRead,
            };
            Marshal.ThrowExceptionForHR(_createTexture(_device, ref description, IntPtr.Zero, out var texture));
            return texture;
        }

        /// <summary>提交裁剪拷贝，GPU 完成后通知回读线程。</summary>
        /// <param name="surface">WGC 帧的 WinRT 表面。</param>
        /// <param name="destination">暂存纹理接口指针。</param>
        /// <param name="region">源纹理中的裁剪范围。</param>
        /// <param name="ready">GPU 完成通知。</param>
        internal void QueueCopy(object surface, IntPtr destination, RectI region, EventWaitHandle ready)
        {
            Copy(surface, destination, region);
            Marshal.ThrowExceptionForHR(_enqueueEvent(_dxgi, ready.SafeWaitHandle));
        }

        /// <summary>裁剪并等待单帧静图的像素回读。</summary>
        /// <param name="surface">WGC 帧的 WinRT 表面。</param>
        /// <param name="destination">暂存纹理接口指针。</param>
        /// <param name="region">源表面中的裁剪范围。</param>
        /// <param name="data">映射后的像素首址，调用方负责解除映射。</param>
        /// <param name="stride">每行字节数。</param>
        internal void CopyAndMap(object surface, IntPtr destination, RectI region, out IntPtr data, out int stride)
        {
            Copy(surface, destination, region);
            Marshal.ThrowExceptionForHR(_map(_context, destination, 0, 1, 0, out var mapped));
            data = mapped.Data;
            stride = (int)mapped.RowPitch;
        }

        private void Copy(object surface, IntPtr destination, RectI region)
        {
            if (surface is not WinRT.IWinRTObject projection)
                throw new InvalidOperationException("WGC surface interface unavailable");
            var source = GetD3DInterface(projection.NativeObject.ThisPtr, Texture2D);
            try
            {
                var box = new Box
                {
                    Left = (uint)region.X, Top = (uint)region.Y,
                    Right = (uint)(region.X + region.W), Bottom = (uint)(region.Y + region.H), Back = 1,
                };
                _copyRegion(_context, destination, 0, 0, 0, 0, source, 0, ref box);
            }
            finally { Marshal.Release(source); }
            GC.KeepAlive(surface);
        }

        /// <summary>读取已完成的暂存纹理，驱动仍忙时跳过本帧。</summary>
        /// <param name="texture">暂存纹理接口指针。</param>
        /// <param name="data">映射后的像素首址，直到调用 <see cref="UnmapRead"/> 前有效。</param>
        /// <param name="stride">每行所占字节数。</param>
        /// <returns>成功映射时为 true。调用方负责解除映射。</returns>
        internal bool TryMapRead(IntPtr texture, out IntPtr data, out int stride)
        {
            const uint doNotWait = 0x100000;
            const int stillDrawing = unchecked((int)0x887A000A);
            int hr = _map(_context, texture, 0, 1, doNotWait, out var mapped);
            data = mapped.Data;
            stride = (int)mapped.RowPitch;
            if (hr == stillDrawing) return false;
            Marshal.ThrowExceptionForHR(hr);
            return true;
        }

        /// <summary>解除已完成的暂存纹理映射。</summary>
        /// <param name="texture">暂存纹理接口指针。</param>
        internal void UnmapRead(IntPtr texture) => _unmap(_context, texture, 0);

        /// <summary>释放会话持有的 D3D11 与 DXGI 接口。</summary>
        public void Dispose()
        {
            if (_dxgi != IntPtr.Zero) { Marshal.Release(_dxgi); _dxgi = IntPtr.Zero; }
            if (_context != IntPtr.Zero) { Marshal.Release(_context); _context = IntPtr.Zero; }
            if (_device != IntPtr.Zero) { Marshal.Release(_device); _device = IntPtr.Zero; }
        }

        private static IntPtr GetD3DInterface(IntPtr inspectable, Guid interfaceId)
        {
            var access = ComQuery(inspectable, InterfaceAccess);
            try
            {
                Marshal.ThrowExceptionForHR(Vtable<GetInterface>(access, 3)(access, ref interfaceId, out var result));
                return result;
            }
            finally { Marshal.Release(access); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TextureDescription
        {
            public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality,
                Usage, BindFlags, CpuAccessFlags, MiscFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Box
        {
            public uint Left, Top, Front, Right, Bottom, Back;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MappedResource
        {
            public IntPtr Data;
            public uint RowPitch, DepthPitch;
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetInterface(IntPtr self, ref Guid iid, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void GetImmediateContext(IntPtr self, out IntPtr context);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetMultithreadProtected(IntPtr self, int enabled);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateTexture(IntPtr self, ref TextureDescription description, IntPtr data, out IntPtr texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void CopyRegion(IntPtr self, IntPtr destination, uint destinationSubresource, uint x, uint y, uint z,
            IntPtr source, uint sourceSubresource, ref Box box);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int Map(IntPtr self, IntPtr resource, uint subresource, uint mapType, uint flags, out MappedResource mapped);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void Unmap(IntPtr self, IntPtr resource, uint subresource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnqueueEvent(IntPtr self, Microsoft.Win32.SafeHandles.SafeWaitHandle ready);
    }
}
