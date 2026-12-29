using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Capture;

/// <summary>按类型保留捕获档案，在后台串行提交媒体、目录和裁剪操作。</summary>
internal sealed partial class CaptureHistory
{
    /// <summary>可直接用于列表和首帧预览的捕获描述。</summary>
    /// <param name="Id">本地文件组的标识。</param>
    /// <param name="Created">捕获完成时间。</param>
    /// <param name="Width">首帧宽度，单位为像素。</param>
    /// <param name="Height">首帧高度，单位为像素。</param>
    /// <param name="Alpha">截图复制时是否提供透明 PNG。</param>
    /// <param name="Video">录制的帧仓描述，截图为空。</param>
    /// <param name="HasHdr">是否存有截图的 HDR 像素。</param>
    internal sealed record Entry(Guid Id, DateTimeOffset Created, int Width, int Height, bool Alpha, VideoInfo? Video,
        bool HasHdr = false);

    /// <summary>恢复录制所需的元数据。</summary>
    /// <param name="Format">帧仓格式版本。</param>
    /// <param name="First">预览所需的首帧索引。</param>
    /// <param name="Region">捕获范围，单位为物理像素。</param>
    /// <param name="Monitor">显示器范围，单位为物理像素。</param>
    /// <param name="Device">显示器设备名。</param>
    /// <param name="Fps">捕获帧率。</param>
    /// <param name="Dropped">丢弃的帧数。</param>
    /// <param name="DurationMs">录制时长，单位为毫秒。</param>
    internal sealed record VideoInfo(int Format, FrameSpoolList.Entry First, RectI Region,
        RectI Monitor, string Device, int Fps, int Dropped, double DurationMs);

    private readonly string _directory;
    private readonly object _queueGate = new();
    private readonly object _filesGate = new();
    private Task _pending = Task.CompletedTask;
    private int _stillLimit, _videoLimit;
    private Entry[] _entries = [];
    private volatile bool _ready;

    /// <summary>从后台发布的只读目录，按完成时间倒序。</summary>
    internal IReadOnlyList<Entry> Entries => Volatile.Read(ref _entries);
    /// <summary>是否已完成首次目录读取。</summary>
    internal bool Ready => _ready;
    /// <summary>目录初始化或条目变化后在后台线程通知。</summary>
    internal event Action? Changed;

    /// <summary>开始在后台加载轻量目录。</summary>
    /// <param name="directory">当前配置独占的持久目录。</param>
    /// <param name="stillLimit">截图保留数量。</param>
    /// <param name="videoLimit">录制保留数量。</param>
    internal CaptureHistory(string directory, int stillLimit, int videoLimit)
    {
        _directory = directory;
        _stillLimit = stillLimit;
        _videoLimit = videoLimit;
        _ = Enqueue(Load);
    }

    /// <summary>更新两类捕获的保留数量，并排队清理超出上限的条目。</summary>
    /// <param name="stillLimit">截图保留数量。</param>
    /// <param name="videoLimit">录制保留数量。</param>
    /// <returns>完成清理尝试的任务。</returns>
    internal Task ApplyLimits(int stillLimit, int videoLimit) => Enqueue(() =>
    {
        _stillLimit = stillLimit;
        _videoLimit = videoLimit;
        Publish(_entries);
    });

    /// <summary>串行移除已确认的单条历史。等待期间即使列表顺序变化，也不改动其他条目。</summary>
    /// <param name="selected">确认时选中的原始条目。</param>
    /// <returns>该条目的目录记录已移除时为真。</returns>
    internal async Task<bool> RemoveAsync(Entry selected)
    {
        bool removed = false;
        await Enqueue(() =>
        {
            if (!Array.Exists(_entries, entry => ReferenceEquals(entry, selected)) || !Remove(selected)) return;
            Volatile.Write(ref _entries, _entries.Where(entry => !ReferenceEquals(entry, selected)).ToArray());
            removed = true;
            Changed?.Invoke();
        }).ConfigureAwait(false);
        return removed;
    }

    /// <summary>以可直接导出的透明 PNG 保存截图。</summary>
    /// <param name="frame">调用期间和排队期间只读的捕获像素。</param>
    /// <param name="alpha">复制时是否提供透明 PNG。</param>
    /// <returns>完成归档尝试的任务。</returns>
    internal Task AddStill(CapturedFrame frame, bool alpha)
    {
        var entry = new Entry(Guid.NewGuid(), DateTimeOffset.Now, frame.W, frame.H, alpha, null, frame.Hdr != null);
        return Enqueue(() => Commit(entry, () =>
        {
            BgraImage.SavePng(frame, MediaPath(entry));
            if (frame.Hdr is { } hdr) HdrStillStorage.Write(HdrPath(entry), hdr);
        }));
    }

    /// <summary>保留独立帧租约，异步登记录制帧仓。</summary>
    /// <param name="sequence">已结束的完整录制。</param>
    /// <returns>完成归档尝试的任务。</returns>
    internal Task AddVideo(CapturedSequence sequence)
    {
        var retained = BakedFrameList.Retain(sequence);
        var created = DateTimeOffset.Now;
        return Enqueue(() =>
        {
            using var lease = retained.Frames as IDisposable;
            var first = FrameMetadata.At(retained.Frames, 0);
            if (retained.Frames is not FrameSpoolList)
                first = first with { Offset = FrameSpool.Magic.Length + FrameSpool.HeaderBytes };
            int format = (retained.Frames as FrameSpoolList)?.Format ?? FrameSpool.FormatVersion;
            var info = new VideoInfo(format, first, retained.Region, retained.MonitorBounds,
                retained.MonitorDevice, retained.Fps, retained.DroppedFrames, retained.TotalMs);
            var entry = new Entry(Guid.NewGuid(), created, first.W, first.H, false, info);
            Commit(entry, () => WriteVideo(entry, retained.Frames));
        });
    }

    private Task Enqueue(Action action)
    {
        lock (_queueGate)
        {
            var before = _pending;
            var activity = BackgroundWork.Hold();
            return _pending = Task.Run(async () =>
            {
                using (activity)
                {
                    await before.ConfigureAwait(false);
                    try { action(); }
                    catch (Exception error) { Trace.Log("capture archive: " + error); }
                }
            });
        }
    }

    private void Load()
    {
        var entries = new List<Entry>();
        try
        {
            if (!Directory.Exists(_directory)) return;
            var ids = new HashSet<Guid>();
            foreach (var path in Directory.EnumerateFiles(_directory, "*.json"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out Guid id)) continue;
                ids.Add(id);
                try
                {
                    var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(path));
                    if (entry?.Id == id && entry.Width > 0 && entry.Height > 0 && File.Exists(MediaPath(entry))
                        && (entry.Video == null || FrameSpool.CanReadVersion(entry.Video.Format) && File.Exists(IndexPath(entry))))
                        entries.Add(entry.HasHdr && !File.Exists(HdrPath(entry)) ? entry with { HasHdr = false } : entry);
                }
                catch (Exception error) { Trace.Log("capture archive entry: " + error); }
            }
            foreach (var path in Directory.EnumerateFiles(_directory))
            {
                string extension = Path.GetExtension(path);
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out Guid id)
                    && (extension == ".tmp" || (extension is ".png" or ".fcf" or ".idx" or ".hdr") && !ids.Contains(id)))
                    Drop(path);
            }
        }
        finally
        {
            Publish(entries);
        }
    }

    private void Commit(Entry entry, Action writeMedia)
    {
        Directory.CreateDirectory(_directory);
        var temporary = PathFor(entry, ".tmp");
        try
        {
            writeMedia();
            File.WriteAllText(temporary, JsonSerializer.Serialize(entry));
            File.Move(temporary, DescriptorPath(entry));
        }
        catch
        {
            Drop(temporary);
            Drop(MediaPath(entry));
            if (entry.Video != null) Drop(IndexPath(entry));
            if (entry.HasHdr) Drop(HdrPath(entry));
            throw;
        }
        Publish(_entries.Append(entry));
    }

    private void Publish(IEnumerable<Entry> entries)
    {
        var retained = new List<Entry>();
        int stills = 0, videos = 0;
        foreach (var entry in entries.OrderByDescending(x => x.Created).ThenByDescending(x => x.Id))
        {
            bool keep = entry.Video == null ? ++stills <= _stillLimit : ++videos <= _videoLimit;
            if (keep || !Remove(entry)) retained.Add(entry);
        }
        Volatile.Write(ref _entries, retained.ToArray());
        _ready = true;
        Changed?.Invoke();
    }

    private bool Remove(Entry entry)
    {
        lock (_filesGate)
        {
            if (!Drop(DescriptorPath(entry))) return false;
            Drop(MediaPath(entry));
            if (entry.Video != null) Drop(IndexPath(entry));
            if (entry.HasHdr) Drop(HdrPath(entry));
            return true;
        }
    }

    private void WriteVideo(Entry entry, IReadOnlyList<CapturedFrame> frames)
    {
        string path = MediaPath(entry);
        if (frames is FrameSpoolList source)
        {
            // 同卷只创建独立文件名，跨卷继续流式复制帧仓。
            if (!CreateHardLink(path, source.Path, IntPtr.Zero)) File.Copy(source.Path, path);
            WriteIndex(entry, source);
            return;
        }

        // 即停后补抓的一帧也使用相同的读回与导出路径。
        using var spool = new FrameSpool(path);
        foreach (var frame in frames) spool.Add(frame);
        using var reader = spool.OpenReader();
        if (reader.Count != frames.Count) throw new IOException("incomplete capture archive spool");
        WriteIndex(entry, reader);
        reader.RetainFile();
    }

    private void WriteIndex(Entry entry, FrameSpoolList source)
    {
        using var index = File.Create(IndexPath(entry));
        using var writer = new BinaryWriter(index);
        for (int i = 0; i < source.Count; i++)
        {
            var frame = source.Meta(i);
            writer.Write(frame.Offset);
            writer.Write(frame.TimeMs);
            writer.Write(frame.W);
            writer.Write(frame.H);
            writer.Write(frame.Len);
        }
    }

    private string PathFor(Entry entry, string extension) => Path.Combine(_directory, entry.Id.ToString("N") + extension);
    private string MediaPath(Entry entry) => PathFor(entry, entry.Video == null ? ".png" : ".fcf");
    private string IndexPath(Entry entry) => PathFor(entry, ".idx");
    private string HdrPath(Entry entry) => PathFor(entry, ".hdr");
    private string DescriptorPath(Entry entry) => PathFor(entry, ".json");

    private static bool Drop(string path)
    {
        try { File.Delete(path); return true; }
        catch (Exception error) { Trace.Log("capture archive cleanup: " + error); return false; }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);
}
