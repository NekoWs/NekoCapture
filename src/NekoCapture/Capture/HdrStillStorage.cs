using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using NekoCapture.Core;

namespace NekoCapture.Capture;

/// <summary>在内部截图文件旁保存可供再次导出的 FP16 scRGB 像素。</summary>
internal static class HdrStillStorage
{
    private static ReadOnlySpan<byte> Magic => "NCH1"u8;

    /// <summary>写入与 SDR 截图一致的 HDR 像素面。</summary>
    /// <param name="path">HDR 文件路径。</param>
    /// <param name="image">需要保存的 HDR 像素。</param>
    internal static void Write(string path, HdrImage image)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(Magic);
        using var compressed = new BrotliStream(file, CompressionLevel.Fastest);
        compressed.Write(MemoryMarshal.AsBytes(image.Rgba.AsSpan()));
    }

    /// <summary>读取 HDR 像素，文件缺失或无效时由调用方继续使用 SDR。</summary>
    /// <param name="path">HDR 文件路径。</param>
    /// <param name="width">SDR 像素面的宽度。</param>
    /// <param name="height">SDR 像素面的高度。</param>
    /// <param name="cancellation">解压时检查的取消信号。</param>
    /// <returns>像素完整时返回 HDR 图像。</returns>
    internal static HdrImage? TryRead(string path, int width, int height, CancellationToken cancellation = default)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            Span<byte> magic = stackalloc byte[Magic.Length];
            file.ReadExactly(magic);
            if (!magic.SequenceEqual(Magic)) return null;
            cancellation.ThrowIfCancellationRequested();
            int samples = checked(width * height * 4);
            var pixels = GC.AllocateUninitializedArray<short>(samples);
            using var compressed = new BrotliStream(file, CompressionMode.Decompress);
            var remaining = MemoryMarshal.AsBytes(pixels.AsSpan());
            while (!remaining.IsEmpty)
            {
                cancellation.ThrowIfCancellationRequested();
                int length = Math.Min(256 * 1024, remaining.Length);
                compressed.ReadExactly(remaining[..length]);
                remaining = remaining[length..];
            }
            return compressed.ReadByte() == -1 ? new HdrImage(pixels) : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException)
        {
            Trace.Log($"HDR still cache: {error.Message}");
            return null;
        }
    }
}
