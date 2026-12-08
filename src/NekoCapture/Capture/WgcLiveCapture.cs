using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;

using NekoCapture.Core;

namespace NekoCapture.Capture;

/// <summary>
/// 基于 Windows.Graphics.Capture（WGC）的实时捕获，两种模式：
/// <see cref="Start"/> 按显示器整帧捕获再裁出区域；<see cref="StartWindow"/> 按窗口本体捕获，
/// 帧即窗口（含 DWM 边框与 Win11 圆角），别的窗口盖上来不会进画面。
/// 失败（无 D3D11/策略禁用等）时由调用方捕获异常回退 GDI（LiveCapture）。
/// API 面与 LiveCapture 对齐：Start / Stop / FrameSampled。
/// </summary>
public sealed class WgcLiveCapture : IDisposable
{
    private const int ReadbackDepth = 4;
    private const int PoolDepth = ReadbackDepth + 2;

    /// <summary>约每 1000/fps 毫秒一帧（帧到达节流）。</summary>
    /// <value>在回读线程同步通知。订阅方应尽快返回，以免帧池填满。</value>
    public event Action<CapturedFrame>? FrameSampled;

    /// <summary>起录成功后发生错误时在回读线程通知控制器收尾。</summary>
    /// <value>接收方应尽快返回。初始化错误由启动方法抛出。</value>
    internal event Action<Exception>? Faulted;

    static WgcLiveCapture()
    {
        // apphost 默认探测上下文无法解析 Microsoft.Windows.SDK.NET 投影程序集（SelfTest 等普通 exe 可以）：
        // 使用方类型首次 JIT 前，从输出目录显式 LoadFrom 预加载一次。
        try
        {
            var p = System.IO.Path.Combine(AppContext.BaseDirectory, "Microsoft.Windows.SDK.NET.dll");
            if (System.IO.File.Exists(p)) System.Reflection.Assembly.LoadFrom(p);
        }
        catch { }
    }

    private readonly FrameSpool? _spool;
    private CaptureRun? _run;
    private double _startQpcMs;
    private WgcNative.Readback? _readback;
    private WgcNative.Readback.HdrRecording? _hdr;
    private DirectXPixelFormat _sourceFormat;

    /// <summary>创建向公开取帧事件交付的 WGC 捕获。</summary>
    public WgcLiveCapture() { }

    /// <summary>创建直接将帧缓冲交给帧仓的 WGC 捕获。</summary>
    /// <param name="spool">本次会话的帧仓。</param>
    internal WgcLiveCapture(FrameSpool spool) => _spool = spool;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private GraphicsCaptureItem? _item;
    private IntPtr _deviceAbi; // IDirect3DDevice 的 IUnknown 引用
    private RectI _region;
    private RectI _monOrigin;
    // 窗口模式：帧即窗口本体，没有区域裁剪。画布取首帧尺寸并全程固定——
    // GIF 的逻辑屏幕描述符只写首帧宽高，中途改尺寸会让产物错位。
    private bool _windowMode;
    private int _canvasW, _canvasH;
    // 窗口模式的合成投影：边距与静图窗口截图同源，投影本体按首帧轮廓算一次、整段复用。
    // 逐帧重算实测 60ms 一帧（30fps 预算 33ms），而窗口轮廓在一段录制里基本不变。
    private int _shadowMargin;
    private byte[]? _shadowOverlay;
    private SizeInt32 _poolSize;
    private string _refreshDevice = "";
    /// <summary>窗口模式首帧定下的画布尺寸；未起或区域模式为 0。</summary>
    /// <value>(宽, 高) 物理像素。产物里每一帧都是这个尺寸。</value>
    public (int W, int H) CanvasSize => (_canvasW, _canvasH);
    private Windows.Graphics.DirectX.Direct3D11.IDirect3DDevice? _device;
    private double _intervalMs = 33;
    private int _targetFps = 30;
    private bool _includeCursor = true;
    private bool _keepAll;
    private double _dueMs;
    private long _readbackDropped;
    private long _writerDropped;
    private long _frameLost;
    private long _delivered;   // 诊断：TryGetNextFrame 成功数（= WGC 投递率，与拷贝无关）
    private long _keptThrottle; // 诊断：过节流数（= 采样率）
    private long _emptyFrames;  // 诊断：窗口模式收到的 0 宽高空帧数
    /// <summary>取帧线程最后一次异常（null=正常）。测试/诊断用。</summary>
    /// <value>异常完整文本；只在拷贝/解码抛异常时写入，下一次异常覆盖它。</value>
    public string? LastLoopError { get; private set; }
    /// <summary>TryGetNextFrame 空返回次数。</summary>
    /// <value>取帧通知合并后可能没有可取帧。线程安全读。</value>
    public long FramesMissed => Interlocked.Read(ref _frameLost);
    /// <summary>因回读缓冲满或驱动仍忙而跳过的采样数。</summary>
    internal long ReadbackDropped => Interlocked.Read(ref _readbackDropped);
    /// <summary>帧仓队列来不及接收而跳过的帧数。</summary>
    internal long WriterDropped => Interlocked.Read(ref _writerDropped);
    /// <summary>采集时钟相对起录的毫秒数。</summary>
    internal double ElapsedMs => System.Diagnostics.Stopwatch.GetTimestamp() *
        (1000.0 / System.Diagnostics.Stopwatch.Frequency) - _startQpcMs;
    /// <summary>TryGetNextFrame 成功取到的帧数。</summary>
    /// <value>反映 WGC 的真实投递率，与是否过节流、是否拷贝成功无关。线程安全读。</value>
    public long Delivered => Interlocked.Read(ref _delivered);
    /// <summary>实际交付的捕获帧数。线程安全读。</summary>
    public long KeptThrottle => Interlocked.Read(ref _keptThrottle);
    /// <summary>窗口模式下收到的 0 宽高空帧数。</summary>
    /// <value>这类帧不画进产物也不定画布；它一直涨说明目标窗始终没画出内容。线程安全读。</value>
    public long EmptyFrames => Interlocked.Read(ref _emptyFrames);

    /// <summary>启动捕获。region 为虚拟桌面物理像素区域（必须位于 monitor 内）。
    /// WinRT 初始化放在独立 MTA 线程：WPF UI(STA) 线程上直接激活会死锁。</summary>
    /// <param name="monitor">目标显示器。WGC 只能整显示器捕获，这里用它的 Bounds 当帧原点，再从中裁出 region。</param>
    /// <param name="region">虚拟桌面物理像素区域，须完全落在 <paramref name="monitor"/>.Bounds 内；
    /// 越界不在本方法报错，而是首帧拷贝时抛异常并停掉本后端。</param>
    /// <param name="fps">目标帧率，先钳到 AppSettings 上下限；不低于显示器刷新率时跳过帧率节流。</param>
    /// <param name="includeCursor">帧里是否画鼠标指针；系统不支持该开关时按系统默认。</param>
    /// <exception cref="TimeoutException">初始化线程 5s 内没有返回。该线程是后台线程，被弃在 WinRT 调用里也不会拖住进程退出。</exception>
    public void Start(MonitorInfo monitor, RectI region, int fps, bool includeCursor = true)
    {
        Stop();
        if (_run is not null) throw new InvalidOperationException("Previous WGC capture is still stopping");
        _region = region;
        _monOrigin = monitor.Bounds;
        _refreshDevice = monitor.DeviceName;
        _targetFps = Math.Clamp(fps, AppSettings.FpsMin, AppSettings.FpsMax);
        _includeCursor = includeCursor;
        _intervalMs = FpsThrottle.IntervalMs(_targetFps);
        _dueMs = 0;

        StartCapture(() =>
        {
            var display = monitor.ResolveHMonitor();
            Init(display, display, _refreshDevice);
        });
    }

    /// <summary>按窗口本体起录。帧就是这一个窗口：别的窗口盖在它上面、它被挪到屏幕另一处，画面里都只有它。
    /// WinRT 初始化放在独立 MTA 线程：WPF UI(STA) 线程上直接激活会死锁。</summary>
    /// <param name="hwnd">目标窗口句柄，须非零。窗口销毁后本后端停止产帧。</param>
    /// <param name="monitor">窗口所在显示器，只用来取刷新率决定「录满还是节流」。</param>
    /// <param name="fps">目标帧率，先钳到 AppSettings 上下限。</param>
    /// <param name="includeCursor">帧里是否画鼠标指针；系统不支持该开关时按系统默认。</param>
    /// <param name="includeShadow">true = 产物四周合成投影（与静图窗口截图同一套算法、同一个边距），
    /// 画布因此向四周各外扩一个边距；false = 画布紧贴窗口本体，不外扩一像素。</param>
    /// <exception cref="ArgumentException"><paramref name="hwnd"/> 为 0。</exception>
    /// <exception cref="TimeoutException">初始化线程 5s 内没有返回。</exception>
    public void StartWindow(IntPtr hwnd, MonitorInfo monitor, int fps, bool includeCursor = true, bool includeShadow = false)
    {
        Stop();
        if (_run is not null) throw new InvalidOperationException("Previous WGC capture is still stopping");
        if (hwnd == IntPtr.Zero) throw new ArgumentException("hwnd=0");
        _windowMode = true;
        _targetFps = Math.Clamp(fps, AppSettings.FpsMin, AppSettings.FpsMax);
        _includeCursor = includeCursor;
        _intervalMs = FpsThrottle.IntervalMs(_targetFps);
        _dueMs = 0;
        _canvasW = _canvasH = 0; // 首帧定画布
        _shadowMargin = includeShadow ? WindowCapture.ShadowMargin(hwnd) : 0;
        _refreshDevice = monitor.DeviceName;

        StartCapture(() => Init(hwnd, monitor.ResolveHMonitor(), _refreshDevice));
    }

    private void StartCapture(Action initialize)
    {
        LastLoopError = null;
        SystemBorderSuppressed = null;
        _delivered = _keptThrottle = _frameLost = _emptyFrames = _readbackDropped = _writerDropped = 0;
        var run = new CaptureRun();
        run.Thread = new Thread(() => CaptureLoop(run, initialize))
        {
            IsBackground = true,
            Name = "WgcCapture",
        };
        _run = run;
        run.Thread.Start();
        if (!run.Initialized.Task.Wait(5000))
        {
            Stop();
            throw new TimeoutException("wgc init timeout");
        }
        if (run.Initialized.Task.Result is { } error)
        {
            Stop();
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        }
    }

    private void Init(IntPtr handle, IntPtr display, string refreshDevice)
    {
        if (handle == IntPtr.Zero) throw new InvalidOperationException("hmonitor=0");
        _deviceAbi = WgcNative.CreateDirect3DDeviceForDisplay(display, out bool hardware);
        _readback = new WgcNative.Readback(_deviceAbi);
        _item = _windowMode ? WgcNative.CreateItemForWindow(handle) : WgcNative.CreateItemForMonitor(handle);

        var insp = new WinRT.IInspectable(WinRT.ComWrappersSupport.GetObjectReferenceForInterface(_deviceAbi));
        _device = WinRT.CastExtensions.As<Windows.Graphics.DirectX.Direct3D11.IDirect3DDevice>(insp);
        _poolSize = _item.Size;
        _sourceFormat = DirectXPixelFormat.B8G8R8A8UIntNormalized;
        if (_spool != null && hardware && DisplayHdr.GetSdrWhiteScale(refreshDevice) is { } white)
        {
            try
            {
                _hdr = new WgcNative.Readback.HdrRecording(_readback, white,
                    _windowMode ? _poolSize.Width : _region.W,
                    _windowMode ? _poolSize.Height : _region.H, _windowMode);
                _sourceFormat = DirectXPixelFormat.R16G16B16A16Float;
                Trace.Log($"wgc HDR tone map white={white:0.###}");
            }
            catch (Exception error) { Trace.Log($"wgc HDR tone map unavailable: {error.Message}"); }
        }
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(
            _device, _sourceFormat, PoolDepth, _poolSize);
        _session = _pool.CreateCaptureSession(_item);
        try { _session.IsCursorCaptureEnabled = _includeCursor; } catch { }
        TrySuppressSystemBorder();

        int refresh = DisplayRefresh.RateOf(refreshDevice);
        _keepAll = refresh > 0 && _targetFps >= refresh;
        Trace.Log($"wgc fps={_targetFps} refresh={refresh} keepAll={_keepAll} interval={_intervalMs:F2}ms");
        if (refresh > _targetFps || (hardware && refresh > 60))
            ConfigureSourceRate(refresh);
    }

    private void ConfigureSourceRate(int refresh)
    {
        // 合成器按刷新边界产帧。硬件高刷显式请求刷新周期；手动低帧率留出节拍容差。
        double refreshCount = Math.Max(1, Math.Floor((double)refresh / _targetFps));
        var interval = TimeSpan.FromMilliseconds(Math.Max(1, refreshCount * 1000 / refresh - 0.5));
        try
        {
            var actual = WgcNative.SetMinimumUpdateInterval(_session!, interval);
            Trace.Log($"wgc source interval={actual.TotalMilliseconds:F2}ms");
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80004002)) { }
        catch (Exception ex) { Trace.Log($"wgc source interval: {ex.Message.Split('\n')[0]}"); }
    }

    private void CaptureLoop(CaptureRun run, Action initialize)
    {
        var slots = new ReadbackSlot[ReadbackDepth];
        for (int i = 0; i < slots.Length; i++) slots[i] = new ReadbackSlot();
        var available = new Queue<ReadbackSlot>(slots);
        var pending = new Queue<ReadbackSlot>(ReadbackDepth);
        var waitHandles = new WaitHandle[] { slots[0].Ready, run.Wake };
        void SignalFrame(Direct3D11CaptureFramePool sender, object args) => run.Signal();

        try
        {
            initialize();
            if (run.Stopping) return;
            _pool!.FrameArrived += SignalFrame;
            _startQpcMs = System.Diagnostics.Stopwatch.GetTimestamp() *
                (1000.0 / System.Diagnostics.Stopwatch.Frequency);
            _session!.StartCapture();
            run.Initialized.TrySetResult(null);
            SizeInt32? resize = null;
            bool frameSignaled = false;

            while (!run.Stopping)
            {
                if (pending.TryPeek(out var ready) && ready.Ready.WaitOne(0))
                {
                    pending.Dequeue();
                    ReadCompletedFrame(ready);
                    available.Enqueue(ready);
                    continue;
                }
                if (resize is { } newSize && pending.Count == 0)
                {
                    RecreatePool(newSize);
                    resize = null;
                }
                // 暂存纹理繁忙时先让帧留在系统帧池，避免取出后立即丢弃。
                if (resize is null && available.Count > 0 && _pool.TryGetNextFrame() is { } frame)
                {
                    frameSignaled = false;
                    bool retained = false;
                    try
                    {
                        Interlocked.Increment(ref _delivered);
                        resize = QueueFrame(frame, available, pending, out retained);
                    }
                    finally
                    {
                        if (!retained) frame.Dispose();
                    }
                    continue;
                }

                if (frameSignaled && resize is null && available.Count > 0)
                    Interlocked.Increment(ref _frameLost);
                frameSignaled = false;

                if (pending.TryPeek(out var oldest))
                {
                    waitHandles[0] = oldest.Ready;
                    if (WaitHandle.WaitAny(waitHandles) == 0)
                    {
                        pending.Dequeue();
                        ReadCompletedFrame(oldest);
                        available.Enqueue(oldest);
                    }
                    else frameSignaled = true;
                }
                else frameSignaled = run.Wake.WaitOne();
            }

            DrainPendingFrames(pending);
        }
        catch (Exception ex)
        {
            if (!run.Initialized.TrySetResult(ex))
            {
                LastLoopError = ex.ToString();
                Trace.Log($"wgc frame: {ex.Message.Split('\n')[0]}");
                if (!run.Stopping)
                    try { Faulted?.Invoke(ex); } catch { }
            }
        }
        finally
        {
            if (_pool is { } pool)
            {
                try { pool.FrameArrived -= SignalFrame; } catch { }
            }
            foreach (var slot in slots) slot.Dispose();
            CloseCapture();
            run.Wake.Dispose();
        }
    }

    private void DrainPendingFrames(Queue<ReadbackSlot> pending)
    {
        // 最多给在途 GPU 工作一个很短的采样周期，停录不受设备阻塞影响。
        long deadline = Environment.TickCount64 + (long)Math.Clamp(Math.Ceiling(_intervalMs), 1, 16);
        while (pending.TryDequeue(out var slot) &&
            slot.Ready.WaitOne((int)Math.Max(0, deadline - Environment.TickCount64)))
            ReadCompletedFrame(slot);
    }

    private SizeInt32? QueueFrame(Direct3D11CaptureFrame frame, Queue<ReadbackSlot> available,
        Queue<ReadbackSlot> pending, out bool retained)
    {
        retained = false;
        var size = frame.ContentSize;
        if (size.Width <= 0 || size.Height <= 0)
        {
            Interlocked.Increment(ref _emptyFrames);
            return null;
        }
        SizeInt32? resized = _windowMode && (size.Width != _poolSize.Width || size.Height != _poolSize.Height)
            ? size : null;
        int width = Math.Min(size.Width, _poolSize.Width), height = Math.Min(size.Height, _poolSize.Height);
        if (_windowMode && _canvasW > 0)
        {
            width = Math.Min(width, _canvasW - 2 * _shadowMargin);
            height = Math.Min(height, _canvasH - 2 * _shadowMargin);
        }
        var crop = _windowMode ? new RectI(0, 0, width, height)
            : new RectI(_region.X - _monOrigin.X, _region.Y - _monOrigin.Y, _region.W, _region.H);
        if (crop.X < 0 || crop.Y < 0 || crop.X + crop.W > width || crop.Y + crop.H > height || crop.W < 1 || crop.H < 1)
            throw new NotSupportedException($"region {crop} outside frame {width}x{height}");

        double captureMs = Math.Max(0, frame.SystemRelativeTime.TotalMilliseconds - _startQpcMs);
        if (!FpsThrottle.ShouldKeep(captureMs, _intervalMs, _keepAll, ref _dueMs))
            return resized;
        var slot = available.Dequeue();
        // HDR 着色器在 RGBA8 UAV 中按 BGRA 字节顺序写入，将相同格式的暂存纹理交给 CPU。
        slot.EnsureTexture(_readback!, crop.W, crop.H, _hdr == null ? 87u : 28u);
        slot.TimeMs = captureMs;
        if (_hdr is { } hdr) hdr.QueueCopy(frame.Surface, slot.Texture, crop, slot.Ready);
        else _readback!.QueueCopy(frame.Surface, slot.Texture, crop, slot.Ready);
        slot.NotificationPending = true;
        // 在 GPU 完成裁剪前保留源帧，防止帧池重新使用其表面。
        slot.Source = frame;
        retained = true;
        pending.Enqueue(slot);
        return resized;
    }

    private void ReadCompletedFrame(ReadbackSlot slot)
    {
        slot.NotificationPending = false;
        slot.ReleaseSource();
        if (_spool is { } writer && !writer.CanQueueFrame)
        {
            Interlocked.Increment(ref _writerDropped);
            return;
        }
        byte[]? bgra = null;
        try
        {
            if (!_readback!.TryMapRead(slot.Texture, out var data, out int stride))
            {
                Interlocked.Increment(ref _readbackDropped);
                return;
            }
            try
            {
                if (_windowMode)
                    CopyWindowFrame(data, stride, slot.Width, slot.Height, out bgra);
                else
                {
                    bgra = AllocateBuffer(slot.Width * 4 * slot.Height);
                    CopyRows(data, stride, bgra, slot.Width * 4, slot.Height, slot.Width * 4);
                }
            }
            finally { _readback.UnmapRead(slot.Texture); }
            if (bgra is null) return;

            var frame = new CapturedFrame
            {
                Bgra = bgra,
                W = _windowMode ? _canvasW : slot.Width,
                H = _windowMode ? _canvasH : slot.Height,
                TimeMs = slot.TimeMs,
            };
            bgra = null; // 交付后所有权由接收方持有。
            if (_spool is { } spool)
            {
                if (!spool.TryAddOwned(frame))
                {
                    Interlocked.Increment(ref _writerDropped);
                    return;
                }
            }
            else FrameSampled?.Invoke(frame);
            Interlocked.Increment(ref _keptThrottle);
        }
        finally
        {
            if (bgra is not null) _spool?.ReturnBuffer(bgra);
        }
    }

    private byte[] AllocateBuffer(int length)
        => _spool?.RentBuffer(length) ?? GC.AllocateUninitializedArray<byte>(length);

    private static void CopyRows(IntPtr src, int srcStride, byte[] dst, int dstStride, int height,
        int rowBytes, int dstOffset = 0)
    {
        if (srcStride == rowBytes && dstStride == rowBytes)
        {
            Marshal.Copy(src, dst, dstOffset, rowBytes * height);
            return;
        }
        for (int y = 0; y < height; y++)
            Marshal.Copy(src + y * srcStride, dst, dstOffset + y * dstStride, rowBytes);
    }

    private sealed class CaptureRun
    {
        public readonly AutoResetEvent Wake = new(false);
        public readonly TaskCompletionSource<Exception?> Initialized = new();
        public volatile bool Stopping;
        public Thread Thread = null!;

        public void Signal()
        {
            try { Wake.Set(); }
            catch (ObjectDisposedException) { }
        }
    }

    private sealed class ReadbackSlot : IDisposable
    {
        public readonly AutoResetEvent Ready = new(false);
        public IntPtr Texture { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        public double TimeMs { get; set; }
        public bool NotificationPending { get; set; }
        public Direct3D11CaptureFrame? Source { get; set; }

        public void ReleaseSource()
        {
            var source = Source;
            Source = null;
            source?.Dispose();
        }

        public void EnsureTexture(WgcNative.Readback device, int width, int height, uint format)
        {
            if (Texture != IntPtr.Zero && Width == width && Height == height) return;
            var previous = Texture;
            Texture = device.CreateStaging(width, height, format);
            if (previous != IntPtr.Zero) Marshal.Release(previous);
            Width = width;
            Height = height;
        }

        public void Dispose()
        {
            if (!NotificationPending || Ready.WaitOne(0))
            {
                Release();
                return;
            }
            // GPU 仍在读取源表面；在完成通知后归还源帧并释放暂存纹理。
            ThreadPool.UnsafeRegisterWaitForSingleObject(Ready, static (state, _) => ((ReadbackSlot)state!).Release(),
                this, Timeout.Infinite, executeOnlyOnce: true);
        }

        private void Release()
        {
            try { ReleaseSource(); }
            catch (Exception ex) { Trace.Log("wgc release frame: " + ex.Message); }
            if (Texture != IntPtr.Zero) Marshal.Release(Texture);
            Ready.Dispose();
        }
    }

    private void CopyWindowFrame(IntPtr data, int stride, int fw, int fh, out byte[] bgra)
    {
        int m = _shadowMargin;
        if (_canvasW == 0) { _canvasW = fw + 2 * m; _canvasH = fh + 2 * m; }
        int cw = _canvasW, ch = _canvasH;
        int copyW = Math.Min(fw, cw - 2 * m), copyH = Math.Min(fh, ch - 2 * m);
        bgra = AllocateBuffer(cw * 4 * ch);
        if (m > 0)
        {
            _shadowOverlay ??= BuildShadow(cw, ch, data, stride, copyW, copyH, m);
            if (copyW < cw - 2 * m || copyH < ch - 2 * m)
                _shadowOverlay.CopyTo(bgra, 0);
            else
            {
                int strideBytes = cw * 4, marginBytes = m * 4;
                int top = m * strideBytes, bottom = (ch - m) * strideBytes;
                _shadowOverlay.AsSpan(0, top).CopyTo(bgra);
                _shadowOverlay.AsSpan(bottom).CopyTo(bgra.AsSpan(bottom));
                for (int row = top; row < bottom; row += strideBytes)
                {
                    int right = row + strideBytes - marginBytes;
                    _shadowOverlay.AsSpan(row, marginBytes).CopyTo(bgra.AsSpan(row));
                    _shadowOverlay.AsSpan(right, marginBytes).CopyTo(bgra.AsSpan(right));
                }
            }
        }
        else if (copyW < cw || copyH < ch)
            Array.Clear(bgra);

        CopyRows(data, stride, bgra, cw * 4, copyH, copyW * 4, (m * cw + m) * 4);
    }

    private static byte[] BuildShadow(int cw, int ch, IntPtr data, int stride, int bw, int bh, int m)
    {
        var body = new byte[bw * 4 * bh];
        CopyRows(data, stride, body, bw * 4, bh, bw * 4);
        var dst = new byte[cw * 4 * ch];
        var (radius, offsetY) = WindowCapture.ShadowShape(m);
        WindowCapture.SyntheticShadow(dst, cw, ch, body, bw, bh, m, m, radius,
            WindowCapture.ShadowStrength, offsetY);
        return dst;
    }

    /// <summary>按新帧尺寸重建帧池；画布不变，产物尺寸因此不受窗口缩放影响。</summary>
    /// <param name="size">新的帧尺寸（物理像素），来自实际投递的帧。</param>
    private void RecreatePool(SizeInt32 size)
    {
        try
        {
            _pool?.Recreate(_device, _sourceFormat, PoolDepth, size);
            _poolSize = size;
            Trace.Log($"wgc window pool={size.Width}x{size.Height} canvas={_canvasW}x{_canvasH}");
        }
        catch (Exception ex) { Trace.Log("wgc pool recreate: " + ex.Message.Split('\n')[0]); }
    }

    /// <summary>系统提示边框是否已被关闭。</summary>
    /// <value>null = 本系统没有 IGraphicsCaptureSession3（Win10 等），从未尝试；
    /// true = 已关闭，录制期间那条绕整屏的黄色边框不会出现；false = 系统拒绝，保持默认。</value>
    public bool? SystemBorderSuppressed { get; private set; }

    /// <summary>
    /// 尝试关闭 Windows.Graphics.Capture 的系统提示边框。
    /// 这是 Windows 11 的隐私保护特性，关闭需要能力声明 + 用户授权；
    /// 任一条件不满足（Win10 无该接口、未授权被静默忽略）都只记日志并保持系统默认，绝不影响捕获本身。
    /// </summary>
    private bool TrySuppressSystemBorder()
    {
        if (_session is null) return false;
        try
        {
            bool actual = WgcNative.SetBorderRequired(_session, false);
            if (actual)
            {
                // 官方文档：未获 Borderless 授权时 put 会"成功"但值被忽略 —— 回读仍为 true。
                Trace.Log("wgc system border kept: OS ignored IsBorderRequired=false (no Borderless grant)");
                return false;
            }
            SystemBorderSuppressed = true;
            Trace.Log("wgc system border suppressed (IsBorderRequired=false, readback confirms)");
            return true;
        }
        catch (Exception ex)
        {
            Trace.Log(
                "wgc system border kept: " + ex.GetType().Name + " hr=0x" + (ex.HResult & 0xFFFFFFFF).ToString("X8")
                + " " + ex.Message.Split('\n')[0]);
            return false;
        }
    }

    /// <summary>停止捕获并等待回读线程释放帧池和设备。可重复调用。</summary>
    public void Stop()
    {
        if (_run is not { } run) return;
        run.Stopping = true;
        run.Signal();
        if (run.Thread == Thread.CurrentThread) return;
        if (!run.Initialized.Task.IsCompleted && run.Thread.IsAlive) return;
        run.Thread.Join();
        _run = null;
        _windowMode = false;
        _canvasW = _canvasH = 0;
        _shadowMargin = 0;
        _shadowOverlay = null;
    }

    private void CloseCapture()
    {
        try { _session?.Dispose(); } catch { }
        _session = null;
        try { _pool?.Dispose(); } catch { }
        _pool = null;
        _item = null;
        _device = null;
        _hdr?.Dispose();
        _hdr = null;
        _readback?.Dispose();
        _readback = null;
        if (_deviceAbi != IntPtr.Zero)
        {
            Marshal.Release(_deviceAbi);
            _deviceAbi = IntPtr.Zero;
        }
    }

    /// <summary>停止会话并释放其设备。</summary>
    public void Dispose() => Stop();
}
