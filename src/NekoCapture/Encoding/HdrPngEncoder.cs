using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace NekoCapture.Encoding;

/// <summary>将线性 scRGB 像素编码为 16 位 BT.2100 PQ PNG。</summary>
internal static class HdrPngEncoder
{
    private static readonly uint[] CrcTable = CreateCrcTable();

    /// <summary>写入完整 PNG，保留目标流的所有权。</summary>
    /// <param name="destination">PNG 输出流。</param>
    /// <param name="rgba">按行紧密排列的 RGBA FP16 位模式，使用直通 alpha，scRGB 的 1.0 对应 80 尼特。</param>
    /// <param name="width">图像像素宽度。</param>
    /// <param name="height">图像像素高度。</param>
    /// <param name="alpha">是否写入 PNG 的 alpha 通道。</param>
    /// <param name="cancellation">中止编码的令牌。</param>
    internal static void Write(Stream destination, ReadOnlySpan<short> rgba, int width, int height, bool alpha,
        CancellationToken cancellation = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (rgba.Length % 4 != 0 || (long)width * height != rgba.Length / 4)
            throw new ArgumentException("Pixel buffer length does not match the image dimensions.", nameof(rgba));
        cancellation.ThrowIfCancellationRequested();

        int bytesPerPixel = alpha ? 8 : 6;
        var row = new byte[checked(width * bytesPerPixel + 1)];
        row[0] = 1; // PNG Sub 按未滤波的相邻像素对字节做差。

        destination.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 16;
        header[9] = alpha ? (byte)6 : (byte)2;
        WriteChunk(destination, "IHDR"u8, header);
        WriteChunk(destination, "cICP"u8, [9, 16, 0, 1]);

        using var chunks = new ImageDataStream(destination);
        using (var zlib = new ZLibStream(chunks, CompressionLevel.Fastest, leaveOpen: true))
        {
            int samplesPerRow = width * 4;
            for (int y = 0; y < height; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                EncodeRow(rgba.Slice(y * samplesPerRow, samplesPerRow), row.AsSpan(1), bytesPerPixel);
                zlib.Write(row);
            }
        }
        chunks.Flush();
        WriteChunk(destination, "IEND"u8, []);
    }

    private static void EncodeRow(ReadOnlySpan<short> rgba, Span<byte> row, int bytesPerPixel)
    {
        for (int source = 0, target = 0; source < rgba.Length; source += 4, target += bytesPerPixel)
        {
            double r = ReadFinite(rgba[source]);
            double g = ReadFinite(rgba[source + 1]);
            double b = ReadFinite(rgba[source + 2]);

            // 线性 sRGB 经 D65 XYZ 转换至 BT.2020，转换后才限制 PQ 的编码范围。
            BinaryPrimitives.WriteUInt16BigEndian(row[target..], ToPq(0.6274038959 * r + 0.3292830384 * g + 0.0433130657 * b));
            BinaryPrimitives.WriteUInt16BigEndian(row[(target + 2)..], ToPq(0.0690972894 * r + 0.9195403951 * g + 0.0113623156 * b));
            BinaryPrimitives.WriteUInt16BigEndian(row[(target + 4)..], ToPq(0.0163914389 * r + 0.0880133079 * g + 0.8955952532 * b));
            if (bytesPerPixel == 8)
            {
                double alpha = Math.Clamp(ReadFinite(rgba[source + 3]), 0, 1);
                BinaryPrimitives.WriteUInt16BigEndian(row[(target + 6)..], (ushort)Math.Round(alpha * ushort.MaxValue));
            }
        }

        for (int i = row.Length - 1; i >= bytesPerPixel; i--)
            row[i] = unchecked((byte)(row[i] - row[i - bytesPerPixel]));
    }

    private static double ReadFinite(short bits)
    {
        Half sample = BitConverter.Int16BitsToHalf(bits);
        return Half.IsFinite(sample) ? (double)sample : 0;
    }

    private static ushort ToPq(double linearScRgb)
    {
        const double m1 = 2610.0 / 16384;
        const double m2 = 2523.0 / 32;
        const double c1 = 3424.0 / 4096;
        const double c2 = 2413.0 / 128;
        const double c3 = 2392.0 / 128;
        double normalized = Math.Clamp(linearScRgb * (80.0 / 10000), 0, 1);
        double power = Math.Pow(normalized, m1);
        double pq = Math.Pow((c1 + c2 * power) / (1 + c3 * power), m2);
        return (ushort)Math.Round(pq * ushort.MaxValue);
    }

    private static void WriteChunk(Stream destination, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        destination.Write(number);
        destination.Write(type);
        destination.Write(data);
        uint crc = UpdateCrc(UpdateCrc(uint.MaxValue, type), data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        destination.Write(number);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
            crc = CrcTable[(crc ^ value) & 0xff] ^ (crc >> 8);
        return crc;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320;
            table[i] = crc;
        }
        return table;
    }

    // 一个 zlib 流可跨多个连续 IDAT 块，编码只需保留当前块和当前扫描行。
    private sealed class ImageDataStream(Stream destination) : Stream
    {
        private readonly byte[] buffer = new byte[64 * 1024];
        private int count;

        /// <inheritdoc/>
        public override bool CanRead => false;
        /// <inheritdoc/>
        public override bool CanSeek => false;
        /// <inheritdoc/>
        public override bool CanWrite => true;
        /// <inheritdoc/>
        public override long Length => throw new NotSupportedException();
        /// <inheritdoc/>
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <inheritdoc/>
        public override void Flush()
        {
            if (count == 0)
                return;
            WriteChunk(destination, "IDAT"u8, buffer.AsSpan(0, count));
            count = 0;
        }

        /// <inheritdoc/>
        public override void Write(byte[] bytes, int offset, int length) => Write(bytes.AsSpan(offset, length));

        /// <inheritdoc/>
        public override void Write(ReadOnlySpan<byte> bytes)
        {
            while (!bytes.IsEmpty)
            {
                int length = Math.Min(bytes.Length, buffer.Length - count);
                bytes[..length].CopyTo(buffer.AsSpan(count));
                count += length;
                bytes = bytes[length..];
                if (count == buffer.Length)
                    Flush();
            }
        }

        /// <inheritdoc/>
        public override int Read(byte[] bytes, int offset, int length) => throw new NotSupportedException();
        /// <inheritdoc/>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <inheritdoc/>
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
