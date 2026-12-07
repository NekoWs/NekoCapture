using System;
using System.Collections.Generic;
using System.IO;

namespace NekoCapture.Updates;

/// <summary>用基础文件的复制区间和新增字节表示目标文件。</summary>
public static class UpdateDeltaCodec
{
    private const int Block = 32;
    private const ulong Factor = 257;

    /// <summary>生成可在 ZIP 中压缩的差分指令。</summary>
    /// <param name="source">基础文件字节。</param>
    /// <param name="target">目标文件字节。</param>
    /// <returns>小端整数编码的复制和字面量指令。</returns>
    public static byte[] Create(byte[] source, byte[] target)
    {
        var offsets = new Dictionary<ulong, int>();
        for (int i = 0; i <= source.Length - Block; i += Block / 2)
            offsets.TryAdd(Hash(source, i), i);

        ulong leading = 1;
        for (int i = 1; i < Block; i++) leading = unchecked(leading * Factor);

        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        int at = 0, literal = 0;
        ulong hash = target.Length >= Block ? Hash(target, 0) : 0;
        while (at <= target.Length - Block)
        {
            if (offsets.TryGetValue(hash, out int offset)
                && source.AsSpan(offset, Block).SequenceEqual(target.AsSpan(at, Block)))
            {
                WriteLiteral(at);
                int count = Block, limit = Math.Min(source.Length - offset, target.Length - at);
                while (count < limit && source[offset + count] == target[at + count]) count++;
                writer.Write(offset);
                writer.Write(count);
                literal = at += count;
                if (at <= target.Length - Block) hash = Hash(target, at);
                continue;
            }
            if (at < target.Length - Block)
                hash = unchecked((hash - target[at] * leading) * Factor + target[at + Block]);
            at++;
        }
        WriteLiteral(target.Length);
        return buffer.ToArray();

        void WriteLiteral(int end)
        {
            if (end == literal) return;
            writer.Write(-1);
            writer.Write(end - literal);
            writer.Write(target, literal, end - literal);
        }
    }

    /// <summary>按目标长度重建文件并拒绝越界和多余指令。</summary>
    /// <param name="source">已校验的基础文件字节。</param>
    /// <param name="patch">可读的差分指令流。</param>
    /// <param name="output">目标字节的输出流。</param>
    /// <param name="length">目标文件的字节数。</param>
    public static void Apply(byte[] source, Stream patch, Stream output, long length)
    {
        using var reader = new BinaryReader(patch, System.Text.Encoding.UTF8, leaveOpen: true);
        var buffer = new byte[65536];
        while (length > 0)
        {
            int offset = reader.ReadInt32(), count = reader.ReadInt32();
            if (count <= 0 || count > length || offset < -1 || (offset >= 0 && offset > source.Length - count))
                throw new InvalidDataException("Invalid delta instruction");
            length -= count;
            if (offset >= 0) output.Write(source, offset, count);
            else
            {
                while (count > 0)
                {
                    int size = Math.Min(count, buffer.Length);
                    patch.ReadExactly(buffer.AsSpan(0, size));
                    output.Write(buffer, 0, size);
                    count -= size;
                }
            }
        }
        if (patch.ReadByte() != -1) throw new InvalidDataException("Extra delta instructions");
    }

    private static ulong Hash(byte[] data, int offset)
    {
        ulong hash = 0;
        for (int i = 0; i < Block; i++) hash = unchecked(hash * Factor + data[offset + i]);
        return hash;
    }
}
