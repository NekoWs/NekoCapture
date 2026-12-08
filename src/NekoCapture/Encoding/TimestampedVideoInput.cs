using System.Buffers.Binary;
using System.IO;

namespace NekoCapture.Encoding;

/// <summary>将有时间戳的 BGRA 帧写为可顺序读取的 Matroska 输入。</summary>
internal sealed class TimestampedVideoInput(Stream output, double fps)
{
    private const int TicksPerSecond = 10_000;
    private long _lastTick = -1;

    /// <summary>写入流头，声明唯一的视频轨和输入像素布局。</summary>
    /// <param name="width">像素宽度。</param>
    /// <param name="height">像素高度。</param>
    internal void WriteHeader(int width, int height)
    {
        // EBML 头与未知长度 Segment。块均有长度，读取端无须 seek。
        output.Write(Convert.FromHexString("1A45DFA3A34286810142F7810142F2810442F381084282886D6174726F736B61428781044285810218538067FF"));
        WriteMaster(output, 0x1549A966, info =>
        {
            WriteUInt(info, 0x2AD7B1, 1_000_000_000 / TicksPerSecond);
            WriteElement(info, 0x4D80, "NekoCapture"u8);
            WriteElement(info, 0x5741, "NekoCapture"u8);
        });
        WriteMaster(output, 0x1654AE6B, tracks => WriteMaster(tracks, 0xAE, track =>
        {
            WriteUInt(track, 0xD7, 1); // TrackNumber
            WriteUInt(track, 0x73C5, 1); // TrackUID
            WriteUInt(track, 0x83, 1); // TrackType: video
            WriteElement(track, 0x86, "V_UNCOMPRESSED"u8);
            WriteUInt(track, 0x23E383, (ulong)Math.Round(1_000_000_000 / fps)); // DefaultDuration
            WriteMaster(track, 0xE0, video =>
            {
                WriteUInt(video, 0xB0, (uint)width);
                WriteUInt(video, 0xBA, (uint)height);
                WriteElement(video, 0x2EB524, "BGRA"u8);
            });
        }));
    }

    /// <summary>写入一张源帧，保留相对首帧的实际采集时间。</summary>
    /// <param name="pixels">紧凑 BGRA 像素。</param>
    /// <param name="timeMs">相对首帧的毫秒时间戳。</param>
    internal void WriteFrame(ReadOnlySpan<byte> pixels, double timeMs)
    {
        // 每个 Cluster 含一张关键帧。用固定宽度写元素长度和时间戳，避免逐帧分配或复制像素。
        Span<byte> header = stackalloc byte[35];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x1F43B675);
        const ulong sizeMarker = 1UL << 56;
        BinaryPrimitives.WriteUInt64BigEndian(header[4..], sizeMarker | ((ulong)pixels.Length + 23));
        header[12] = 0xE7;
        header[13] = 0x88;
        long timestamp = Math.Max(_lastTick + 1, (long)Math.Round(timeMs * TicksPerSecond / 1000));
        BinaryPrimitives.WriteUInt64BigEndian(header[14..], (ulong)timestamp);
        header[22] = 0xA3;
        BinaryPrimitives.WriteUInt64BigEndian(header[23..], sizeMarker | ((ulong)pixels.Length + 4));
        BinaryPrimitives.WriteUInt32BigEndian(header[31..], 0x81000080); // 轨道 1，零相对时间，关键帧
        output.Write(header);
        output.Write(pixels);
        _lastTick = timestamp;
    }

    private static void WriteMaster(Stream stream, uint id, Action<MemoryStream> write)
    {
        using var data = new MemoryStream();
        write(data);
        WriteElement(stream, id, data.GetBuffer().AsSpan(0, (int)data.Length));
    }

    private static void WriteUInt(Stream stream, uint id, ulong value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        WriteElement(stream, id, bytes);
    }

    private static void WriteElement(Stream stream, uint id, ReadOnlySpan<byte> data)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, id);
        int start = 0;
        while (bytes[start] == 0) start++;
        stream.Write(bytes[start..4]);
        BinaryPrimitives.WriteUInt64BigEndian(bytes, (1UL << 56) | (uint)data.Length);
        stream.Write(bytes);
        stream.Write(data);
    }
}
