using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using NekoCapture.Encoding;

namespace NekoCapture.HeadlessTests;

static partial class Program
{
    static void TestHdrPng()
    {
        float[] samples =
        [
            0, 0, 0, 1, 1, 1, 1, 1, 12.5f, 12.5f, 12.5f, 0.5f, 128, 128, 128, 1,
            1, 0, 0, 0.5f, 0, 1, 0, 1, -0.25f, 1, 0, 1, float.NaN, float.PositiveInfinity, 1, float.NaN,
        ];
        ushort[] expected =
        [
            0, 0, 0, 65535, 31841, 31841, 31841, 65535, 49271, 49271, 49271, 32768, 65535, 65535, 65535, 65535,
            28878, 16712, 10761, 32768, 24982, 31299, 17875, 65535, 21341, 31177, 17642, 65535, 14597, 9511, 31130, 0,
        ];
        short[] rgba = Array.ConvertAll(samples, HalfBits);
        using var output = new MemoryStream();
        HdrPngEncoder.Write(output, rgba, 4, 2, alpha: true);
        byte[] rows = ReadHdrPng(output.ToArray(), 4, 2, 8, out int chunks);
        Require(chunks == 1, "小图应只写入一个 IDAT 块。");
        for (int i = 0; i < expected.Length; i++)
        {
            ushort actual = BinaryPrimitives.ReadUInt16BigEndian(rows.AsSpan(i * 2));
            Require(actual == expected[i], $"HDR PNG 第 {i} 个样本应为 {expected[i]}，实际为 {actual}。");
        }

        output.SetLength(0);
        const int width = 256;
        const int height = 64;
        var random = new Random(13);
        var noise = new short[width * height * 4];
        for (int i = 0; i < noise.Length; i++)
            noise[i] = HalfBits(random.NextSingle() * 12.5f);
        HdrPngEncoder.Write(output, noise, width, height, alpha: false);
        rows = ReadHdrPng(output.ToArray(), width, height, 6, out chunks);
        Require(chunks > 1, "多块 IDAT 应还原为单个完整的 zlib 流。");
        Require(BinaryPrimitives.ReadUInt16BigEndian(rows) > 0, "不透明 HDR PNG 应保存 RGB 样本。");

        output.SetLength(0);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            HdrPngEncoder.Write(output, rgba, 4, 2, alpha: true, cancellation: cancelled.Token);
            throw new InvalidOperationException("已取消的 HDR 编码应抛出取消异常。");
        }
        catch (OperationCanceledException)
        {
            Require(output.Length == 0, "编码前取消时输出应为空。");
        }
    }

    static byte[] ReadHdrPng(ReadOnlySpan<byte> png, int width, int height, int bytesPerPixel, out int imageChunks)
    {
        Require(png[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), "PNG 签名应正确。");
        using var compressed = new MemoryStream();
        int chunkIndex = 0;
        imageChunks = 0;
        png = png[8..];
        while (!png.IsEmpty)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png);
            var type = png.Slice(4, 4);
            var data = png.Slice(8, length);
            uint expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(png[(8 + length)..]);
            uint crc = uint.MaxValue;
            foreach (byte value in png.Slice(4, 4 + length))
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
            }
            Require(~crc == expectedCrc, "PNG 块应包含有效 CRC。");
            png = png[(12 + length)..];
            if (chunkIndex == 0)
            {
                Require(type.SequenceEqual("IHDR"u8) && data.Length == 13, "IHDR 应位于首块。");
                Require(BinaryPrimitives.ReadInt32BigEndian(data) == width &&
                    BinaryPrimitives.ReadInt32BigEndian(data[4..]) == height && data[8] == 16 &&
                    data[9] == (bytesPerPixel == 8 ? 6 : 2) && data[10..].SequenceEqual(new byte[3]),
                    "IHDR 应标明 16 位 RGB 或 RGBA 及原始像素尺寸。");
            }
            else if (chunkIndex == 1)
            {
                Require(type.SequenceEqual("cICP"u8) && data.SequenceEqual(new byte[] { 9, 16, 0, 1 }),
                    "cICP 应在 IDAT 前标明全范围 BT.2100 PQ RGB。");
            }
            else if (png.IsEmpty)
            {
                Require(type.SequenceEqual("IEND"u8) && length == 0, "IEND 应位于末块。");
            }
            else
            {
                Require(type.SequenceEqual("IDAT"u8), "IDAT 块应连续排列。");
                imageChunks++;
                compressed.Write(data);
            }
            chunkIndex++;
        }

        int rowSize = width * bytesPerPixel;
        var result = new byte[rowSize * height];
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        for (int y = 0; y < height; y++)
        {
            Require(zlib.ReadByte() == 1, "扫描行应使用 Sub 滤波。");
            var row = result.AsSpan(y * rowSize, rowSize);
            zlib.ReadExactly(row);
            for (int i = bytesPerPixel; i < row.Length; i++)
                row[i] = unchecked((byte)(row[i] + row[i - bytesPerPixel]));
        }
        Require(zlib.ReadByte() == -1, "解压后应恰好包含声明的扫描行。");
        return result;
    }
}
