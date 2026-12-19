using System.Runtime.InteropServices;

namespace NekoCapture.Capture;

/// <summary>整屏不透明 HDR 像素的查表转换与分行读回。</summary>
internal static partial class DesktopSnapshot
{
    private const float ScRgbShoulderKnee = 0.8f;
    private const int ScRgbParallelPixels = 1 << 20;
    private static OpaqueScRgbTable? _lastOpaqueScRgbTable;

    /// <summary>为预期的 HDR 显示器准备转换表，取帧时仍核对实际曝光。</summary>
    /// <param name="exposure">当前参考白的倒数。</param>
    internal static void PrepareOpaqueTable(float exposure) => GetOpaqueTable(exposure);

    private static OpaqueScRgbTable GetOpaqueTable(float exposure)
    {
        var table = Volatile.Read(ref _lastOpaqueScRgbTable);
        if (table == null || table.Exposure != exposure)
        {
            table = new OpaqueScRgbTable(exposure);
            Volatile.Write(ref _lastOpaqueScRgbTable, table);
        }

        return table;
    }

    private static void ReadOpaqueScRgb(IntPtr data, int stride, int width, int height, float exposure,
        short[] rgba, byte[] bgra)
    {
        var table = GetOpaqueTable(exposure);
        int rowLength = width * 4;
        bool boost = Core.HotkeyPriority.Active;
        void ReadRows(int begin, int end)
        {
            for (int y = begin; y < end; y++)
            {
                int offset = y * rowLength;
                Marshal.Copy(IntPtr.Add(data, y * stride), rgba, offset, rowLength);
                ConvertOpaqueScRgb(rgba.AsSpan(offset, rowLength), bgra.AsSpan(offset, rowLength), table);
            }
        }

        int workers = Math.Min(Math.Min(boost ? 6 : 4, Environment.ProcessorCount),
            Math.Min(height, bgra.Length / 4 / ScRgbParallelPixels));
        if (workers <= 1)
        {
            ReadRows(0, height);
            return;
        }
        // 空闲后线程池可能还未恢复并发。先到的线程继续领取行块，全部完成后再解除映射。
        int rows = Math.Max(1, height / (workers * 8));
        int next = 0;
        Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, _ =>
        {
            using var priority = new Core.HotkeyPriority(boost);
            while (true)
            {
                int begin = Interlocked.Add(ref next, rows) - rows;
                if (begin >= height) break;
                ReadRows(begin, Math.Min(begin + rows, height));
            }
        });
    }

    private static void ConvertOpaqueScRgb(Span<short> rgba, Span<byte> bgra, OpaqueScRgbTable table)
    {
        const short opaque = 0x3c00;
        float[] linear = table.Linear;
        byte[] encoded = table.Encoded;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            ushort ri = unchecked((ushort)rgba[i]);
            ushort gi = unchecked((ushort)rgba[i + 1]);
            ushort bi = unchecked((ushort)rgba[i + 2]);
            float r = linear[ri], g = linear[gi], b = linear[bi];
            float peak = MathF.Max(r, MathF.Max(g, b));
            if (peak > ScRgbShoulderKnee)
            {
                const float shoulder = 1 - ScRgbShoulderKnee;
                float scale = (1 - shoulder * shoulder / (peak - ScRgbShoulderKnee + shoulder)) / peak;
                bgra[i] = EncodeSrgb(b * scale);
                bgra[i + 1] = EncodeSrgb(g * scale);
                bgra[i + 2] = EncodeSrgb(r * scale);
            }
            else
            {
                bgra[i] = encoded[bi];
                bgra[i + 1] = encoded[gi];
                bgra[i + 2] = encoded[ri];
            }
            bgra[i + 3] = 255;
            rgba[i + 3] = opaque;
        }
    }

    private sealed class OpaqueScRgbTable
    {
        /// <summary>生成表时使用的参考白倒数。</summary>
        public readonly float Exposure;
        /// <summary>由 FP16 位模式索引的曝光后线性值。</summary>
        public readonly float[] Linear = new float[ushort.MaxValue + 1];
        /// <summary>由 FP16 位模式索引的中间调 sRGB 值。</summary>
        public readonly byte[] Encoded = new byte[ushort.MaxValue + 1];

        /// <summary>为所有可能的 FP16 位模式生成转换表。</summary>
        /// <param name="exposure">参考白的倒数。</param>
        public OpaqueScRgbTable(float exposure)
        {
            Exposure = exposure;
            for (int i = 0; i < Linear.Length; i++)
            {
                float value = GetLinear(unchecked((short)i)) * exposure;
                Linear[i] = value;
                Encoded[i] = EncodeSrgb(value);
            }
        }
    }
}
