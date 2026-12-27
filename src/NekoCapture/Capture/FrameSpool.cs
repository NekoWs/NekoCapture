using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO;
using NekoCapture.Core;

namespace NekoCapture.Capture;

/// <summary>
/// 磁盘暂存帧仓。录制后端填入池化像素缓冲并移交至有界队列，后台写线程按序压缩和写盘。
/// <see cref="OpenReader"/> 完成写入后移交惰性帧列表，读取方按需回读像素。
/// 磁盘空间低或写入失败时触发 <see cref="DiskLow"/>，由控制器结束录制。
/// </summary>
public sealed class FrameSpool : IDisposable
{
    /// <summary>区分支持 LZ4 差分的帧仓与旧帧仓。</summary>
    internal static ReadOnlySpan<byte> Magic => "FCF3"u8;

    /// <summary>新写入的帧仓布局版本。</summary>
    internal const int FormatVersion = 3;

    /// <summary>判断归档或常驻会话引用的帧仓能否读取。</summary>
    /// <param name="version">元数据记录的布局版本。</param>
    /// <returns>当前或兼容的旧版时为 true。</returns>
    internal static bool CanReadVersion(int version) => version is 2 or FormatVersion;

    /// <summary>每帧头字节数：w、h、时间戳、原始字节数、落盘字节数、压缩标志。</summary>
    internal const int HeaderBytes = 28;

    /// <summary>压缩收益门槛的分母：落盘字节数至少比原始少 1/32 才用压缩版本。</summary>
    private const int MinSavingDivisor = 32;

    private const int ParallelCompressionThreshold = 4 << 20;
    private const int QueueByteBudget = 256 << 20;
    private const int KeyFrameIntervalMs = 250;

    private readonly int _fps;
    private readonly object _gate = new();
    private readonly object _poolGate = new();
    private readonly Stack<byte[]> _freeBuffers = new();
    private readonly List<FrameSpoolList.Entry> _index = new();
    private readonly BlockingCollection<Job> _queue;
    private readonly Thread _writer;
    private FileStream? _fs;
    private long _pos;
    private int _spaceCheckIn = 30;
    private bool _diskLowFired;
    private volatile bool _faulted;
    private volatile bool _abandoned;
    private int _finished;

    /// <summary>spool 文件路径，默认在 %TEMP%\NekoCapture 下使用唯一文件名。</summary>
    /// <value>构造后固定不变；文件的删除责任随 <see cref="OpenReader"/> 或 <see cref="Abandon"/> 转移。</value>
    public string Path { get; }

    /// <summary>剩余空间跌破 <see cref="MinFreeBytes"/> 时触发，每条录制至多一次。
    /// 写线程自己发现写盘失败时也用它通知调用方收尾（参数为 -1）。</summary>
    /// <value>回调参数 = 触发时查到的卷剩余字节数。</value>
    public event Action<long>? DiskLow;

    /// <summary>创建 spool 文件并启动后台写线程（已存在则覆盖）。文件头先写格式魔数；
    /// 写句柄以 FileShare.ReadWrite 打开，让同路径的惰性读列表可以立刻打开。</summary>
    /// <param name="path">目标文件路径；null = 落到 %TEMP%\NekoCapture 下按当前时间命名的唯一文件。</param>
    public FrameSpool(string? path = null)
        : this(path, 0) { }

    /// <summary>使用录制目标帧率安排后台压缩。</summary>
    /// <param name="path">暂存文件路径；为空时自动选址。</param>
    /// <param name="fps">录制目标帧率；未知时使用测得的帧间隔。</param>
    /// <param name="frameBytes">预计每帧像素字节数，用于限定待写缓冲容量。</param>
    internal FrameSpool(string? path, int fps, long frameBytes = 0)
    {
        _fps = fps;
        int capacity = frameBytes > 0 ? (int)Math.Clamp(QueueByteBudget / frameBytes, 2, 24) : 4;
        _queue = new(capacity);
        Path = path ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NekoCapture",
            $"spool-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.fcf");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        _fs = new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 1 << 18,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        _fs.Write(Magic);
        _pos = Magic.Length;
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "Frame spool" };
        _writer.Start();
    }

    /// <summary>已写入文件的帧数。</summary>
    /// <value>持锁读，线程安全；后台写线程可能比捕获慢几帧，定格之后计数固定。</value>
    public int Count { get { lock (_gate) return _index.Count; } }

    /// <summary>已写入文件的字节数（压缩后，含每帧头与文件魔数）。</summary>
    /// <value>持锁读，线程安全。</value>
    public long BytesWritten { get { lock (_gate) return _pos; } }

    /// <summary>把一帧交给后台写线程：拷贝像素进池化缓冲后入有界队列，压缩与写盘都不占捕获线程。
    /// 队列满时短暂阻塞，形成与磁盘写速匹配的背压；定格或丢弃之后调用静默无效。</summary>
    /// <param name="f">帧。<c>Bgra</c> 在本方法返回后即可复用，后台线程持有的是拷贝。</param>
    public void Add(CapturedFrame f)
    {
        if (!AcceptingFrames) return;
        int length = f.Bgra.Length;
        if (length <= 0) return;
        byte[] buffer = RentBuffer(length);
        Buffer.BlockCopy(f.Bgra, 0, buffer, 0, length);
        Enqueue(buffer, f.W, f.H, f.TimeMs);
    }

    /// <summary>移交录制后端已填好的完整像素缓冲。调用后由帧仓负责归还缓冲，包括拒绝入队时。</summary>
    /// <param name="frame">由 <see cref="RentBuffer"/> 租来的精确像素缓冲及帧元数据；提交后不得再访问其像素。</param>
    internal void AddOwned(CapturedFrame frame) => Enqueue(frame.Bgra, frame.W, frame.H, frame.TimeMs);

    /// <summary>当前是否有空间接收一帧，可用于提前跳过 GPU 回读。</summary>
    internal bool CanQueueFrame => AcceptingFrames && _queue.Count < _queue.BoundedCapacity;

    /// <summary>尝试移交录制像素而不阻塞采集线程。拒绝时也会回收缓冲。</summary>
    /// <param name="frame">填充完成的池化帧。</param>
    /// <returns>像素已交给写线程时为 true。</returns>
    internal bool TryAddOwned(CapturedFrame frame)
        => Enqueue(frame.Bgra, frame.W, frame.H, frame.TimeMs, wait: false);

    private bool AcceptingFrames => !_faulted && !_abandoned && Volatile.Read(ref _finished) == 0;

    private bool Enqueue(byte[] buffer, int width, int height, double timeMs, bool wait = true)
    {
        if (AcceptingFrames && buffer.Length > 0)
        {
            try
            {
                var job = new Job(buffer, buffer.Length, width, height, timeMs);
                if (wait)
                {
                    _queue.Add(job);
                    return true;
                }
                if (_queue.TryAdd(job)) return true;
            }
            catch (InvalidOperationException) { }
        }
        ReturnBuffer(buffer);
        return false;
    }

    /// <summary>定格：等后台写线程把队列写完并关写句柄，交还惰性读列表（文件所有权随之转移给列表，Dispose 时删除）。</summary>
    /// <returns>与此刻索引一致的只读帧列表；一帧未写时返回空列表而不是抛，调用方可安全枚举。</returns>
    public FrameSpoolList OpenReader()
        => OpenReader(lastFrameTimeMs: 0);

    /// <summary>定格帧仓。停录前画面静止时，索引复用末帧直到录制结束。</summary>
    /// <param name="lastFrameTimeMs">最后一个帧位的时间戳，为零时只返回真实帧。</param>
    /// <returns>拥有帧文件租约的只读列表。</returns>
    internal FrameSpoolList OpenReader(double lastFrameTimeMs)
    {
        FinishWriter();
        lock (_gate)
        {
            var entries = _index.ToArray();
            if (entries.Length > 0 && _fps > 0 &&
                Math.Floor((lastFrameTimeMs - entries[0].TimeMs) * _fps / 1000 + 0.5) >
                Math.Floor((entries[^1].TimeMs - entries[0].TimeMs) * _fps / 1000 + 0.5))
            {
                var last = entries[^1];
                Array.Resize(ref entries, entries.Length + 1);
                entries[^1] = last with { TimeMs = lastFrameTimeMs };
            }
            return new FrameSpoolList(Path, entries);
        }
    }

    /// <summary>丢弃整条暂存：停写线程、关句柄并删文件。用于起录后端启动失败——产物根本不会有人来读，文件必须当场消失。</summary>
    public void Abandon()
    {
        _abandoned = true;
        FinishWriter();
        try { File.Delete(Path); } catch { }
    }

    /// <summary>只关写句柄，不删文件：已定格的文件归 <see cref="FrameSpoolList"/> 删，
    /// 未定格的残留交给启动时的 <see cref="CleanupStale"/>。</summary>
    public void Dispose() => FinishWriter();

    /// <summary>停写线程并关句柄；可重复调用。</summary>
    private void FinishWriter()
    {
        if (Interlocked.Exchange(ref _finished, 1) != 0) return;
        try { _queue.CompleteAdding(); } catch (ObjectDisposedException) { }
        try { _writer.Join(); } catch (Exception error) { Trace.Log("frame spool join: " + error); }
        lock (_gate)
        {
            // 磁盘写满时最后几帧可能没真正落盘：记一条 trace，别把失败吞得无迹可查。
            try { _fs?.Flush(); } catch (Exception error) { Trace.Log("frame spool flush: " + error); }
            try { _fs?.Dispose(); } catch (Exception error) { Trace.Log("frame spool close: " + error); }
            _fs = null;
        }
        lock (_poolGate) _freeBuffers.Clear();
    }

    /// <summary>租用精确长度的录制缓冲，优先复用写线程归还的同尺寸块。
    /// 数组内容可能来自上一帧，提交前必须完整覆盖。</summary>
    /// <param name="length">需要的字节数。</param>
    /// <returns>与 <paramref name="length"/> 等长的像素缓冲。</returns>
    internal byte[] RentBuffer(int length)
    {
        lock (_poolGate)
        {
            while (_freeBuffers.Count > 0)
            {
                var buffer = _freeBuffers.Pop();
                if (buffer.Length == length) return buffer;
            }
        }
        return GC.AllocateUninitializedArray<byte>(length);
    }

    /// <summary>归还未提交或写完的帧缓冲。只保留有界数量，写线程结束后直接释放。</summary>
    /// <param name="buffer">要归还的缓冲。</param>
    internal void ReturnBuffer(byte[] buffer)
    {
        lock (_poolGate)
        {
            if (AcceptingFrames && _freeBuffers.Count < _queue.BoundedCapacity + 1) _freeBuffers.Push(buffer);
        }
    }

    /// <summary>后台写线程按批压缩并按捕获顺序落盘。写入失败时通知会话收尾。</summary>
    private void WriteLoop()
    {
        int workers = _fps > 0 ? Math.Clamp(Environment.ProcessorCount / 4, 1, 3) : 1;
        var batches = new[] { new WriteBatch(workers), new WriteBatch(workers) };
        var scratch = new byte[workers][];
        Array.Fill(scratch, Array.Empty<byte>());
        int nextBatch = 0;
        Task? writing = null;
        Job reference = default;
        long referenceOffset = 0;
        int referenceSize = 0;
        int independent = 0, deltas = 0, reused = 0;

        try
        {
            foreach (var first in _queue.GetConsumingEnumerable())
            {
                if (_abandoned) continue;
                var prepared = batches[nextBatch];
                var batch = prepared.Jobs;
                var buffers = prepared.Compression;
                batch[0] = first;
                bool useReference = _fps > 0 && referenceOffset != 0 && first.W == reference.W && first.H == reference.H
                    && first.TimeMs - reference.TimeMs < KeyFrameIntervalMs;
                int count = 1;
                if (useReference && first.Length >= ParallelCompressionThreshold)
                    while (count < batch.Length && _queue.TryTake(out batch[count]))
                        count++;

                if (count == 1)
                    buffers[0].Prepare(first, useReference ? reference : default, referenceSize, ref scratch[0]);
                else
                    Parallel.For(0, count, i => buffers[i].Prepare(batch[i], reference, referenceSize, ref scratch[i]));

                // 压缩当前批时上一批可继续落盘。磁盘写入仍串行，偏移和索引按捕获顺序提交。
                writing?.GetAwaiter().GetResult();
                bool startsGroup = !useReference && _fps > 0;
                if (startsGroup)
                {
                    if (referenceOffset != 0) ReturnBuffer(reference.Buffer);
                    reference = first;
                    referenceOffset = _pos + HeaderBytes;
                    referenceSize = buffers[0].Length;
                }
                writing = WriteAsync(prepared, count, referenceOffset, startsGroup);
                nextBatch = 1 - nextBatch;
            }
            writing?.GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            _faulted = true;
            Trace.Log("frame spool write: " + error);
            if (!_diskLowFired)
            {
                _diskLowFired = true;
                try { DiskLow?.Invoke(-1); } catch { }
            }
        }
        finally
        {
            if (writing != null && !writing.IsCompleted)
                try { writing.GetAwaiter().GetResult(); } catch (Exception error) { Trace.Log("frame spool pending write: " + error); }
            if (_fps > 0) Trace.Log($"frame spool frames={independent}+{deltas}+{reused} bytes={BytesWritten}");
            _queue.CompleteAdding();
            while (_queue.TryTake(out _)) { }
        }

        async Task WriteAsync(WriteBatch prepared, int count, long anchor, bool keepFirst)
        {
            for (int i = 0; i < count; i++)
            {
                var job = prepared.Jobs[i];
                var compressed = prepared.Compression[i];
                await WriteJobAsync(job, compressed, anchor, prepared.Header).ConfigureAwait(false);
                if (compressed.Reuse) reused++;
                else if (compressed.Format is FrameSpoolCodec.Delta or FrameSpoolCodec.SparseDelta) deltas++;
                else independent++;
                if (!keepFirst || i != 0) ReturnBuffer(job.Buffer);
                prepared.Jobs[i] = default;
                compressed.ReleasePixels();

                if (!_diskLowFired && --_spaceCheckIn <= 0)
                {
                    _spaceCheckIn = 30;
                    long free = FreeBytesFor(Path);
                    if (free >= 0 && free < MinFreeBytes)
                    {
                        _diskLowFired = true;
                        DiskLow?.Invoke(free);
                    }
                }
            }
        }
    }

    /// <summary>卷剩余字节；查询失败返回 -1（视为不拦）。</summary>
    /// <param name="pathForVolume">该卷上的任意路径，只用它取根（盘符）来定位卷。</param>
    /// <returns>可用字节数；路径无根、卷未就绪或查询抛异常时返回 -1——磁盘护栏按「查不到就不拦」处理。</returns>
    public static long FreeBytesFor(string pathForVolume)
    {
        try
        {
            var root = System.IO.Path.GetPathRoot(pathForVolume);
            if (string.IsNullOrEmpty(root)) return -1;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : -1;
        }
        catch { return -1; }
    }

    /// <summary>启动时清理早于 24h 且未被最近产物引用的 spool 文件。</summary>
    /// <param name="retained">最近录制仍引用的完整路径。</param>
    public static void CleanupStale(IEnumerable<string>? retained = null)
    {
        try
        {
            var keep = new HashSet<string>(retained ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NekoCapture");
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, "spool-*.fcf"))
                try
                {
                    if (Core.TempFiles.IsFrameSpool(System.IO.Path.GetFileName(f)) && !keep.Contains(f)
                        && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow - Core.TempFiles.Keep) File.Delete(f);
                }
                catch { }
        }
        catch { }
    }

    private async Task WriteJobAsync(Job job, CompressionBuffers compressed, long referenceOffset, byte[] header)
    {
        long dataOffset = referenceOffset;
        if (!compressed.Reuse)
        {
            var fs = _fs ?? throw new ObjectDisposedException(nameof(FrameSpool));
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0, 4), job.W);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4, 4), job.H);
            BinaryPrimitives.WriteDoubleLittleEndian(header.AsSpan(8, 8), job.TimeMs);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16, 4), job.Length);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(20, 4), compressed.Length);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24, 4), compressed.Format);
            dataOffset = _pos + HeaderBytes;
            await fs.WriteAsync(header).ConfigureAwait(false);
            if (compressed.Format is FrameSpoolCodec.Delta or FrameSpoolCodec.SparseDelta)
                BinaryPrimitives.WriteInt64LittleEndian(compressed.Bytes, referenceOffset);
            await fs.WriteAsync(compressed.Bytes.AsMemory(0, compressed.Length)).ConfigureAwait(false);
        }
        lock (_gate)
        {
            _index.Add(new FrameSpoolList.Entry(dataOffset, job.TimeMs, job.W, job.H, job.Length));
            if (!compressed.Reuse) _pos = dataOffset + compressed.Length;
        }
    }

    private sealed class WriteBatch(int workers)
    {
        /// <summary>按捕获顺序排列的当前批像素。</summary>
        public Job[] Jobs { get; } = new Job[workers];
        /// <summary>当前批对应的压缩结果。</summary>
        public CompressionBuffers[] Compression { get; } = Enumerable.Range(0, workers).Select(_ => new CompressionBuffers()).ToArray();
        /// <summary>本批串行写入复用的帧头。</summary>
        public byte[] Header { get; } = new byte[HeaderBytes];
    }

    private sealed class CompressionBuffers
    {
        private byte[] _packed = [];

        /// <summary>本帧准备好的写入数据。</summary>
        public byte[] Bytes { get; private set; } = [];
        /// <summary>包含差分头的有效字节数。</summary>
        public int Length { get; private set; }
        /// <summary>帧头编码标记。</summary>
        public int Format { get; private set; }
        /// <summary>复用参考帧偏移，只登记时间戳。</summary>
        public bool Reuse { get; private set; }

        /// <summary>选择可逆的编码，必要时直接写入原始像素。</summary>
        /// <param name="job">当前帧。</param>
        /// <param name="reference">可用参考帧，默认值表示无参考。</param>
        /// <param name="referenceSize">参考帧压缩后长度，用于限制差分大小。</param>
        /// <param name="scratch">压缩线程独占、批次之间复用的差分像素缓冲。</param>
        public void Prepare(Job job, Job reference, int referenceSize, ref byte[] scratch)
        {
            Reuse = false;
            Bytes = job.Buffer;
            Length = job.Length;
            Format = FrameSpoolCodec.Raw;
            bool comparable = reference.Buffer != null && reference.W == job.W && reference.H == job.H;
            int capacity = job.Length - job.Length / MinSavingDivisor;
            if (_packed.Length < capacity) _packed = GC.AllocateUninitializedArray<byte>(capacity);
            // 上限略低于独立帧的常见大小；场景切换时退回独立压缩。
            int limit = Math.Min(capacity, referenceSize - referenceSize / 8);
            if (comparable && limit > sizeof(long))
            {
                Reuse = job.Buffer.AsSpan().SequenceEqual(reference.Buffer);
                if (Reuse || TryPackDifference(job, reference, limit, ref scratch)) return;
            }

            int packed = FrameSpoolCodec.Pack(job.Buffer, _packed.AsSpan(0, capacity));
            if (packed <= 0 || packed >= capacity) return;
            Bytes = _packed;
            Length = packed;
            Format = FrameSpoolCodec.Lz4;
        }

        /// <summary>写入完成，释放对任务像素缓冲的引用。</summary>
        public void ReleasePixels() => Bytes = [];

        private bool TryPackDifference(Job job, Job reference, int limit, ref byte[] scratch)
        {
            bool sparse = FrameSpoolCodec.CanPackSparse;
            int prefix = sparse ? FrameSpoolCodec.SparseHeaderBytes : sizeof(long);
            if (limit <= prefix) return false;
            int scratchLength = sparse ? (job.Length + 7) / 8 + job.Length / 2 + sizeof(ulong) : job.Length;
            if (scratch.Length < scratchLength) scratch = GC.AllocateUninitializedArray<byte>(scratchLength);
            var delta = scratch.AsSpan(0, scratchLength);
            int deltaLength;
            if (sparse)
            {
                deltaLength = FrameSpoolCodec.PackSparse(job.Buffer, reference.Buffer, delta);
                if (deltaLength <= 0) return false;
            }
            else
            {
                FrameSpoolCodec.Xor(job.Buffer, reference.Buffer, delta);
                deltaLength = job.Length;
            }
            var target = _packed.AsSpan(prefix, limit - prefix);
            int packed = sparse ? FrameSpoolCodec.PackSparseBlocks(delta[..deltaLength], target)
                : FrameSpoolCodec.Pack(delta[..deltaLength], target);
            if (packed <= 0) return false;
            if (sparse) BinaryPrimitives.WriteInt32LittleEndian(_packed.AsSpan(sizeof(long)), deltaLength);
            Bytes = _packed;
            Length = packed + prefix;
            Format = sparse ? FrameSpoolCodec.SparseDelta : FrameSpoolCodec.Delta;
            return true;
        }
    }

    private readonly record struct Job(byte[] Buffer, int Length, int W, int H, double TimeMs);

    /// <summary>剩余 <1GB 停录。</summary>
    public const long MinFreeBytes = 1L << 30;
}
