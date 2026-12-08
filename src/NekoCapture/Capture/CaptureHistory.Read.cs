using System.IO;
using System.Windows.Media.Imaging;
using NekoCapture.Overlays;
using NekoCapture.Services;

namespace NekoCapture.Capture;

/// <summary>按需打开捕获媒体，列表只读取轻量目录。</summary>
internal sealed partial class CaptureHistory
{
    /// <summary>读取单张截图，按需恢复 HDR 像素。</summary>
    /// <param name="entry">截图条目。</param>
    /// <param name="includeHdr">是否读取额外的 HDR 像素。</param>
    /// <returns>保留原始透明度的图像。</returns>
    internal CapturedFrame ReadStill(Entry entry, bool includeHdr = true)
    {
        using var stream = OpenFile(MediaPath(entry));
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = BgraImage.FromSource(bitmap) ?? throw new InvalidDataException("empty capture archive image");
        var hdr = includeHdr && entry.HasHdr ? HdrStillStorage.TryRead(HdrPath(entry), frame.W, frame.H) : null;
        return hdr == null ? frame : new CapturedFrame { Bgra = frame.Bgra, W = frame.W, H = frame.H, Hdr = hdr };
    }

    /// <summary>原子保存所选的 SDR 或 HDR PNG。</summary>
    /// <param name="entry">截图条目。</param>
    /// <param name="path">用户选择的目标路径。</param>
    /// <param name="cancellation">复制的取消信号。</param>
    /// <param name="hdr">是否按原始 HDR 像素编码。</param>
    /// <returns>目标写入完成的任务。</returns>
    internal async Task SaveStillAsAsync(Entry entry, string path, CancellationToken cancellation, bool hdr = false)
    {
        using var activity = BackgroundWork.Hold();
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".nc-{Guid.NewGuid():N}.tmp");
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (hdr)
            {
                var image = HdrStillStorage.TryRead(HdrPath(entry), entry.Width, entry.Height, cancellation)
                    ?? throw new InvalidDataException("HDR screenshot pixels unavailable");
                SaveService.WriteHdrPng(image, entry.Width, entry.Height, temporary, cancellation);
            }
            else
            {
                using var source = OpenFile(MediaPath(entry));
                await using var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 64 * 1024, useAsync: true);
                await source.CopyToAsync(target, cancellation).ConfigureAwait(false);
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) Drop(temporary); }
    }

    /// <summary>读取定尺寸预览，录制只打开首帧所在位置。</summary>
    /// <param name="entry">所选条目。</param>
    /// <returns>冻结位图，可交给 UI 线程。</returns>
    internal BitmapSource ReadPreview(Entry entry)
    {
        const int maxWidth = 680, maxHeight = 480;
        if (entry.Video is { } video)
        {
            using var frames = new FrameSpoolList(MediaPath(entry), [video.First], ownsFile: false);
            var frame = frames[0];
            var (pixels, width, height) = ScrollPreviewWindow.Thumbnail(frame.Bgra, frame.W, frame.H, maxWidth, maxHeight);
            return BgraImage.ToSource(new CapturedFrame { Bgra = pixels, W = width, H = height });
        }

        using var stream = OpenFile(MediaPath(entry));
        double scale = Math.Min((double)maxWidth / entry.Width, (double)maxHeight / entry.Height);
        var preview = new BitmapImage();
        preview.BeginInit();
        preview.CacheOption = BitmapCacheOption.OnLoad;
        preview.StreamSource = stream;
        if (scale < 1) preview.DecodePixelWidth = Math.Max(1, (int)(entry.Width * scale));
        preview.EndInit();
        preview.Freeze();
        return preview;
    }

    /// <summary>为编辑、复制与导出打开惰性帧仓，调用方须释放帧列表。</summary>
    /// <param name="entry">录制条目。</param>
    /// <param name="cancellation">读取索引的取消信号。</param>
    /// <returns>自带单独读取句柄的录制序列。</returns>
    internal CapturedSequence ReadVideo(Entry entry, CancellationToken cancellation)
    {
        var video = entry.Video ?? throw new InvalidDataException("capture archive entry is not a recording");
        FrameSpoolList frames;
        lock (_filesGate)
        {
            using var index = OpenFile(IndexPath(entry));
            const int entryBytes = sizeof(long) + sizeof(double) + 3 * sizeof(int);
            if (index.Length == 0 || index.Length % entryBytes != 0 || index.Length / entryBytes > Array.MaxLength)
                throw new InvalidDataException("invalid capture archive index size");
            var entries = new FrameSpoolList.Entry[index.Length / entryBytes];
            using var reader = new BinaryReader(index);
            for (int i = 0; i < entries.Length; i++)
            {
                if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                var frame = new FrameSpoolList.Entry(reader.ReadInt64(), reader.ReadDouble(), reader.ReadInt32(),
                    reader.ReadInt32(), reader.ReadInt32());
                if (frame.W <= 0 || frame.H <= 0 || (long)frame.W * frame.H != frame.Len / 4
                    || frame.Len % 4 != 0 || frame.Offset < FrameSpool.Magic.Length + FrameSpool.HeaderBytes)
                    throw new InvalidDataException("invalid capture archive index");
                entries[i] = frame;
            }
            frames = new FrameSpoolList(MediaPath(entry), entries, ownsFile: false);
        }
        return new CapturedSequence
        {
            Frames = frames, Region = video.Region, MonitorBounds = video.Monitor,
            MonitorDevice = video.Device, Fps = video.Fps, DroppedFrames = video.Dropped
        };
    }

    private static FileStream OpenFile(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
}
