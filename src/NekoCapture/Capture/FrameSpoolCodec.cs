using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using K4os.Compression.LZ4;

namespace NekoCapture.Capture;

/// <summary>帧仓的无损像素编码。差分帧只引用一张独立帧，支持按任意顺序读取。</summary>
internal static class FrameSpoolCodec
{
    /// <summary>直接存储 BGRA。</summary>
    internal const int Raw = 0;
    /// <summary>由旧帧仓存储的 Brotli 块。</summary>
    internal const int Brotli = 1;
    /// <summary>独立的 LZ4 像素块。</summary>
    internal const int Lz4 = 2;
    /// <summary>独立帧偏移和一个 LZ4 压缩的异或差分块。</summary>
    internal const int Delta = 3;
    /// <summary>独立帧偏移、解压长度和 Brotli 压缩的位掩码与变动通道。</summary>
    internal const int SparseDelta = 4;

    /// <summary>稀疏差分头还记录位掩码与变动通道解压后占用的长度。</summary>
    internal const int SparseHeaderBytes = sizeof(long) + sizeof(int);

    /// <summary>当前 CPU 可在每批像素上并行提取变动通道。</summary>
    internal static bool CanPackSparse => Avx2.IsSupported && Bmi2.X64.IsSupported;

    private static readonly ulong[] ByteMasks = CreateByteMasks();

    /// <summary>在指定大小内压缩像素或差分。</summary>
    /// <param name="source">未压缩数据。</param>
    /// <param name="target">可用的输出缓冲。</param>
    /// <returns>压缩数据长度。空间不足时为零。</returns>
    internal static int Pack(ReadOnlySpan<byte> source, Span<byte> target) => Math.Max(0, LZ4Codec.Encode(source, target));

    /// <summary>压缩稀疏差分的掩码与变动通道。</summary>
    /// <param name="source">连续的掩码和变动通道。</param>
    /// <param name="target">允许使用的输出缓冲。</param>
    /// <returns>写入的数据长度，空间不足为零。</returns>
    internal static int PackSparseBlocks(ReadOnlySpan<byte> source, Span<byte> target) =>
        BrotliEncoder.TryCompress(source, target, out int written, quality: 0, window: 22) ? written : 0;

    /// <summary>把压缩块完整解码到目标缓冲。</summary>
    /// <param name="source">压缩后的数据。</param>
    /// <param name="target">长度为原始数据大小的缓冲。</param>
    /// <param name="format">帧头记录的压缩类型。</param>
    internal static void Unpack(ReadOnlySpan<byte> source, Span<byte> target, int format)
    {
        int written;
        if (format is Brotli or SparseDelta)
        {
            if (!BrotliDecoder.TryDecompress(source, target, out written)) written = -1;
        }
        else written = LZ4Codec.Decode(source, target);
        if (written != target.Length) throw new InvalidDataException("frame decompression failed");
    }

    /// <summary>计算像素差分，或用同一运算还原像素。目标可与左侧缓冲重叠。</summary>
    /// <param name="left">当前帧或未压缩差分。</param>
    /// <param name="right">独立参考帧。</param>
    /// <param name="target">与输入等长的输出缓冲。</param>
    internal static void Xor(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, Span<byte> target)
    {
        var vectors = MemoryMarshal.Cast<byte, Vector<byte>>(target);
        var a = MemoryMarshal.Cast<byte, Vector<byte>>(left);
        var b = MemoryMarshal.Cast<byte, Vector<byte>>(right);
        for (int i = 0; i < vectors.Length; i++) vectors[i] = a[i] ^ b[i];
        for (int i = vectors.Length * Vector<byte>.Count; i < target.Length; i++)
            target[i] = (byte)(left[i] ^ right[i]);
    }

    /// <summary>把每组像素中的变动通道汇集起来，保留可还原完整像素的位掩码。</summary>
    /// <param name="pixels">当前帧。</param>
    /// <param name="reference">独立参考帧。</param>
    /// <param name="target">位掩码和差分通道的输出空间，末尾留八个字节用于向量写入。</param>
    /// <returns>输出长度。画面相同为零，超过容量为负数。</returns>
    internal static int PackSparse(ReadOnlySpan<byte> pixels, ReadOnlySpan<byte> reference, Span<byte> target)
    {
        int maskBytes = (pixels.Length + 7) / 8;
        int end = target.Length - sizeof(ulong);
        int pos = maskBytes, index = 0;
        var current = MemoryMarshal.Cast<byte, Vector256<byte>>(pixels);
        var previous = MemoryMarshal.Cast<byte, Vector256<byte>>(reference);
        for (int i = 0; i < current.Length; i++)
        {
            var delta = Avx2.Subtract(current[i], previous[i]);
            uint changed = ~(uint)Avx2.MoveMask(Avx2.CompareEqual(delta, Vector256<byte>.Zero));
            BinaryPrimitives.WriteUInt32LittleEndian(target[(index / 8)..], changed);
            for (int j = 0; changed != 0; j++, changed >>= 8)
            {
                uint mask = changed & 255;
                if (mask == 0) continue;
                if (pos > end) return -1;
                ulong packed = Bmi2.X64.ParallelBitExtract(delta.AsUInt64().GetElement(j), ByteMasks[mask]);
                BinaryPrimitives.WriteUInt64LittleEndian(target[pos..], packed);
                pos += BitOperations.PopCount(mask);
            }
            index += Vector256<byte>.Count;
        }
        for (; index < pixels.Length; index += 8)
        {
            byte mask = 0;
            int count = Math.Min(8, pixels.Length - index);
            for (int channel = 0; channel < count; channel++)
            {
                byte diff = (byte)(pixels[index + channel] - reference[index + channel]);
                if (diff == 0) continue;
                if (pos == target.Length) return -1;
                mask |= (byte)(1 << channel);
                target[pos++] = diff;
            }
            target[index / 8] = mask;
        }
        return pos == maskBytes ? 0 : pos;
    }

    /// <summary>将稀疏差分还原为完整 BGRA 帧，不要求读取机器支持写端指令集。</summary>
    /// <param name="source">解压后的位掩码和变动通道。</param>
    /// <param name="reference">独立参考帧。</param>
    /// <param name="target">完整 BGRA 输出缓冲。</param>
    internal static void UnpackSparse(ReadOnlySpan<byte> source, ReadOnlySpan<byte> reference, Span<byte> target)
    {
        int maskBytes = (target.Length + 7) / 8;
        int pos = maskBytes, at = 0;
        if (source.Length < maskBytes) throw new InvalidDataException("sparse frame mask truncated");
        if (Bmi2.X64.IsSupported && Sse2.IsSupported)
        {
            for (; at + 8 <= target.Length && pos <= source.Length - 8; at += 8)
            {
                uint mask = source[at / 8];
                ulong basis = BinaryPrimitives.ReadUInt64LittleEndian(reference[at..]);
                if (mask != 0)
                {
                    ulong packed = BinaryPrimitives.ReadUInt64LittleEndian(source[pos..]);
                    ulong delta = Bmi2.X64.ParallelBitDeposit(packed, ByteMasks[mask]);
                    basis = Sse2.Add(Vector128.CreateScalarUnsafe(basis).AsByte(),
                        Vector128.CreateScalarUnsafe(delta).AsByte()).AsUInt64().ToScalar();
                    pos += BitOperations.PopCount(mask);
                }
                BinaryPrimitives.WriteUInt64LittleEndian(target[at..], basis);
            }
        }
        for (; at < target.Length; at += 8)
        {
            int mask = source[at / 8];
            int count = Math.Min(8, target.Length - at);
            if (mask >= 1 << count || pos + BitOperations.PopCount((uint)mask) > source.Length)
                throw new InvalidDataException("invalid sparse frame channels");
            for (int channel = 0; channel < count; channel++)
            {
                byte diff = (mask & (1 << channel)) != 0 ? source[pos++] : (byte)0;
                target[at + channel] = (byte)(reference[at + channel] + diff);
            }
        }
        if (pos != source.Length) throw new InvalidDataException("invalid sparse frame length");
    }

    private static ulong[] CreateByteMasks()
    {
        var masks = new ulong[256];
        for (int mask = 1; mask < masks.Length; mask++)
            for (int i = 0; i < 8; i++)
                if ((mask & (1 << i)) != 0) masks[mask] |= 255UL << (i * 8);
        return masks;
    }
}
