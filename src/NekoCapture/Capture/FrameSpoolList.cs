using System.Buffers;
using System.Buffers.Binary;
using System.IO;

namespace NekoCapture.Capture;

/// <summary>惰性帧列表：Count/索引器按需从 spool 文件回读单帧（读句柄常驻 + 锁，
/// 后台导出与 UI 拖动可并发）。每帧按头里的压缩标志解压，像素仍是新分配的只读副本。</summary>
public sealed class FrameSpoolList : IReadOnlyList<CapturedFrame>, IDisposable
{
    /// <summary>一帧在 spool 文件里的定位与元数据：写帧时同步登记，回读时按它 Seek。</summary>
    /// <param name="Offset">帧 BGRA 数据在文件中的字节偏移（已跳过 28 字节帧头）。</param>
    /// <param name="TimeMs">相对捕获开始的毫秒时间戳。</param>
    /// <param name="W">帧宽，物理像素。</param>
    /// <param name="H">帧高，物理像素。</param>
    /// <param name="Len">解压后的 BGRA 字节数，恒等于 W*H*4。</param>
    /// <returns>按给定值构造的不可变记录；登记进索引后取值固定。</returns>
    public readonly record struct Entry(long Offset, double TimeMs, int W, int H, int Len);

    private readonly Entry[] _idx;
    private readonly Reader _reader;
    private bool _disposed;

    private sealed class Reader(FileStream stream, bool ownsFile, int format)
    {
        /// <summary>所有切片共享的读取句柄，访问由本实例锁保护。</summary>
        internal readonly FileStream Stream = stream;
        /// <summary>仍持有句柄的视图数量。</summary>
        internal int Leases = 1;
        /// <summary>最后一个视图释放时是否删除文件。</summary>
        internal bool OwnsFile = ownsFile;
        /// <summary>文件魔数识别到的布局版本。</summary>
        public int Format { get; } = format;
        /// <summary>缓存的独立帧位置和尺寸。偏移为零时缓存无效。</summary>
        public Entry Reference { get; set; }
        /// <summary>所有切片共享的参考帧像素，仅在读取锁内访问。</summary>
        public byte[] ReferencePixels { get; set; } = [];
    }

    /// <summary>实际打开的帧仓布局版本，由文件魔数决定。</summary>
    internal int Format => _reader.Format;

    /// <summary>导出帧元数据快照，不读取像素。</summary>
    /// <returns>独立的帧索引数组。</returns>
    internal Entry[] ExportIndex() => (Entry[])_idx.Clone();

    /// <summary>由持久化会话接管文件删除责任，当前列表只关闭句柄。</summary>
    internal void RetainFile() { lock (_reader) _reader.OwnsFile = false; }

    /// <summary>空闲时丢弃可重新解码的参考帧，保留句柄与索引，不等待正在读取的租约。</summary>
    internal void ReleaseIdleReference()
    {
        if (!Monitor.TryEnter(_reader)) return;
        try
        {
            _reader.Reference = default;
            _reader.ReferencePixels = [];
        }
        finally { Monitor.Exit(_reader); }
    }

    /// <summary>打开 spool 文件的只读视图；<paramref name="ownsFile"/> 决定谁负责删文件。
    /// 先校验文件魔数，识别当前布局和兼容的 Brotli 帧仓。</summary>
    /// <param name="path">spool 文件路径，必须已存在（定格后才打开）。</param>
    /// <param name="idx">按到达顺序排列的帧索引。</param>
    /// <param name="ownsFile">是否在最后一个读取视图释放时删除文件。</param>
    internal FrameSpoolList(string path, Entry[] idx, bool ownsFile = true)
    {
        Path = path; _idx = idx;
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
        int format;
        try
        {
            Span<byte> magic = stackalloc byte[4];
            stream.ReadExactly(magic);
            if (magic.SequenceEqual(FrameSpool.Magic)) format = FrameSpool.FormatVersion;
            else if (magic.SequenceEqual("FCF2"u8)) format = 2;
            else throw new InvalidDataException("not a frame spool file");
        }
        catch { stream.Dispose(); throw; }
        _reader = new Reader(stream, ownsFile, format);
    }

    private FrameSpoolList(string path, Entry[] idx, Reader reader)
    {
        Path = path;
        _idx = idx;
        _reader = reader;
    }

    /// <summary>spool 文件路径；切片与母列表指向同一个文件。</summary>
    /// <value>构造时给定，固定不变；<see cref="Dispose"/> 之后该文件可能已不存在。</value>
    public string Path { get; }
    /// <summary>本视图索引里的帧数。</summary>
    /// <value>切片只数自己那一段，不等于文件里的总帧数；枚举与索引器都以它为界。</value>
    public int Count => _idx.Length;
    /// <summary>帧元数据（时间戳/尺寸），无需回读 BGRA——编辑器 HUD/时间轴高频取用。</summary>
    /// <param name="i">帧序号，0 到 <see cref="Count"/>-1；越界直接抛 <c>IndexOutOfRangeException</c>，不做钳制。</param>
    /// <returns>索引项（readonly struct 副本），含该帧在文件里的字节偏移。</returns>
    public Entry Meta(int i) => _idx[i];

    /// <summary>按需回读第 i 帧。差分帧共用最近读取的独立参考帧；压缩数据可在锁外解码。</summary>
    /// <param name="i">帧序号，0 到 <see cref="Count"/>-1。</param>
    /// <value>每次取都新分配一份像素数组；后台导出与 UI 拖动可并发取不同帧。</value>
    public CapturedFrame this[int i]
    {
        get
        {
            var entry = _idx[i];
            var pixels = GC.AllocateUninitializedArray<byte>(entry.Len);
            ReadPixels(entry, pixels);
            return new CapturedFrame { W = entry.W, H = entry.H, TimeMs = entry.TimeMs, Bgra = pixels };
        }
    }

    /// <summary>把第 i 帧读进给定缓冲，不新分配像素：导出预取复用几块缓冲，长录制不再为每帧分配一次 4K 数组。</summary>
    /// <param name="i">帧序号，0 到 <see cref="Count"/>-1。</param>
    /// <param name="destination">目标缓冲，长度须正好等于 <paramref name="length"/>（压缩帧按缓冲长度校验解压结果）。</param>
    /// <param name="length">期望的帧字节数；与索引记录不符时返回 false，由调用方按原路径读取。</param>
    /// <returns>true = 已写入；false = 缓冲长度不符或帧长与期望不符。</returns>
    internal bool TryReadInto(int i, byte[] destination, int length)
    {
        var entry = _idx[i];
        if (entry.Len != length || destination.Length != length) return false;
        ReadPixels(entry, destination);
        return true;
    }

    private void ReadPixels(Entry entry, byte[] destination)
    {
        byte[]? packed;
        int stored, format;
        lock (_reader) packed = ReadRaw(entry, destination, out stored, out format, allowDelta: true);
        if (packed == null) return;
        try
        {
            if (format == FrameSpoolCodec.SparseDelta)
            {
                ReadSparse(entry, packed.AsSpan(0, stored), destination);
                return;
            }
            int prefix = format == FrameSpoolCodec.Delta ? sizeof(long) : 0;
            FrameSpoolCodec.Unpack(packed.AsSpan(prefix, stored - prefix), destination, format);
            if (prefix > 0)
            {
                long offset = BinaryPrimitives.ReadInt64LittleEndian(packed);
                lock (_reader) FrameSpoolCodec.Xor(destination, ReadReference(entry, offset), destination);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(packed); }
    }

    private void ReadSparse(Entry entry, ReadOnlySpan<byte> packed, byte[] destination)
    {
        long offset = BinaryPrimitives.ReadInt64LittleEndian(packed);
        int length = BinaryPrimitives.ReadInt32LittleEndian(packed[sizeof(long)..]);
        int maskLength = (entry.Len + 7) / 8;
        if (length <= maskLength || length > maskLength + entry.Len)
            throw new InvalidDataException("invalid sparse frame length");
        byte[] unpacked = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            var data = unpacked.AsSpan(0, length);
            FrameSpoolCodec.Unpack(packed[FrameSpoolCodec.SparseHeaderBytes..], data, FrameSpoolCodec.SparseDelta);
            lock (_reader) FrameSpoolCodec.UnpackSparse(data, ReadReference(entry, offset), destination);
        }
        finally { ArrayPool<byte>.Shared.Return(unpacked); }
    }

    private byte[] ReadReference(Entry entry, long offset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (offset < FrameSpool.Magic.Length + FrameSpool.HeaderBytes || offset >= entry.Offset)
            throw new InvalidDataException("invalid reference frame offset");
        var reference = entry with { Offset = offset, TimeMs = 0 };
        if (_reader.Reference != reference)
        {
            _reader.Reference = default;
            if (_reader.ReferencePixels.Length != entry.Len)
                _reader.ReferencePixels = GC.AllocateUninitializedArray<byte>(entry.Len);
            var packed = ReadRaw(reference, _reader.ReferencePixels, out int stored, out int format, allowDelta: false);
            if (packed != null)
            {
                try { FrameSpoolCodec.Unpack(packed.AsSpan(0, stored), _reader.ReferencePixels, format); }
                finally { ArrayPool<byte>.Shared.Return(packed); }
            }
            _reader.Reference = reference;
        }
        return _reader.ReferencePixels;
    }

    private byte[]? ReadRaw(Entry entry, byte[] destination, out int storedLength, out int format, bool allowDelta)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var stream = _reader.Stream;
        if (entry.Offset < FrameSpool.Magic.Length + FrameSpool.HeaderBytes)
            throw new InvalidDataException("frame header out of range");
        stream.Seek(entry.Offset - FrameSpool.HeaderBytes, SeekOrigin.Begin);
        Span<byte> header = stackalloc byte[FrameSpool.HeaderBytes];
        stream.ReadExactly(header);
        int rawLength = BinaryPrimitives.ReadInt32LittleEndian(header[16..20]);
        int stored = BinaryPrimitives.ReadInt32LittleEndian(header[20..24]);
        format = BinaryPrimitives.ReadInt32LittleEndian(header[24..28]);
        int maxFormat = _reader.Format == 2 ? FrameSpoolCodec.Brotli : allowDelta ? FrameSpoolCodec.SparseDelta : FrameSpoolCodec.Lz4;
        if (format < 0 || format > maxFormat) throw new InvalidDataException("unknown frame compression flag");
        if (rawLength != entry.Len || stored <= 0 || stored > rawLength ||
            BinaryPrimitives.ReadInt32LittleEndian(header[0..4]) != entry.W ||
            BinaryPrimitives.ReadInt32LittleEndian(header[4..8]) != entry.H ||
            (format == FrameSpoolCodec.Delta && stored <= sizeof(long)) ||
            (format == FrameSpoolCodec.SparseDelta && stored <= FrameSpoolCodec.SparseHeaderBytes))
            throw new InvalidDataException("frame header mismatch");
        storedLength = stored;
        if (format == FrameSpoolCodec.Raw)
        {
            if (stored != rawLength) throw new InvalidDataException("raw frame length mismatch");
            stream.ReadExactly(destination, 0, rawLength);
            return null;
        }
        var packed = ArrayPool<byte>.Shared.Rent(stored);
        try { stream.ReadExactly(packed.AsSpan(0, stored)); return packed; }
        catch { ArrayPool<byte>.Shared.Return(packed); throw; }
    }

    /// <summary>顺序逐帧回读（每帧一次 Seek+解压），全程不物化整段视频。</summary>
    /// <returns>惰性迭代器：每次 MoveNext 才读一帧；列表中途被 Dispose，后续读取会抛异常。</returns>
    public IEnumerator<CapturedFrame> GetEnumerator()
    {
        for (int i = 0; i < _idx.Length; i++) yield return this[i];
    }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>范围切片（导出用）：不复制帧数据，读时按段索引。</summary>
    /// <param name="from">起始帧序号，越界被钳到 [0, Count-1]；空索引时钳到 0。</param>
    /// <param name="len">帧数，与 <paramref name="from"/> 一起钳到不超过 <see cref="Count"/>。</param>
    /// <returns>持有独立租约的切片；母列表释放后仍可读取和创建子切片。</returns>
    public FrameSpoolList Slice(int from, int len)
    {
        from = Math.Clamp(from, 0, Math.Max(0, _idx.Length - 1));
        len = Math.Clamp(len, 0, _idx.Length - from);
        lock (_reader)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var slice = new FrameSpoolList(Path, _idx[from..(from + len)], _reader);
            _reader.Leases++;
            return slice;
        }
    }

    /// <summary>释放本视图；最后一份租约关闭句柄并清理归本进程所有的帧仓。</summary>
    public void Dispose()
    {
        lock (_reader)
        {
            if (_disposed) return;
            _disposed = true;
            if (--_reader.Leases != 0) return;
            _reader.Stream.Dispose();
            _reader.ReferencePixels = [];
            if (_reader.OwnsFile) try { File.Delete(Path); } catch { }
        }
    }
}
