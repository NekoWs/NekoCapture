using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace NekoCapture.Encoding;

/// <summary>按可执行文件身份缓存编码器能力，兼容 LGPL 和用户安装的 FFmpeg。</summary>
internal static class FfmpegCapabilities
{
    private static readonly ConcurrentDictionary<(string Path, long Length, long Modified, string Option), string> Cache = new();

    /// <summary>优先使用外部构建的 libx264；缺少时使用 h264_mf。</summary>
    /// <param name="path">FFmpeg 的绝对路径。</param>
    /// <param name="ct">探测时检查的取消信号。</param>
    /// <returns>需要使用 Media Foundation 时为 true。</returns>
    internal static bool UsesMediaFoundation(string path, CancellationToken ct)
    {
        if (HasEncoder(path, "libx264", ct)) return false;
        if (HasEncoder(path, "h264_mf", ct)) return true;
        throw new InvalidOperationException("FFmpeg requires libx264 or h264_mf for MP4 export");
    }

    /// <summary>检查 FFmpeg 是否包含指定的视频编码器。</summary>
    /// <param name="path">FFmpeg 的绝对路径。</param>
    /// <param name="encoder">FFmpeg 编码器名称。</param>
    /// <param name="ct">探测时检查的取消信号。</param>
    /// <returns>构建中列出此编码器时为 true。</returns>
    internal static bool HasEncoder(string path, string encoder, CancellationToken ct)
    {
        string encoders = Read(path, "-encoders", ct);
        return Regex.IsMatch(encoders, @"(?m)^\s*V\S*\s+" + Regex.Escape(encoder) + @"\s");
    }

    /// <summary>检查构建能否接收带时间戳的 BGRA 并按固定帧率补帧。</summary>
    /// <param name="path">FFmpeg 的绝对路径。</param>
    /// <param name="ct">探测的取消信号。</param>
    /// <returns>包含 Matroska 解封装和 fps 滤镜时为 true。</returns>
    internal static bool SupportsTimestampedInput(string path, CancellationToken ct) =>
        Regex.IsMatch(Read(path, "-demuxers", ct), @"(?m)^\s*D\s+matroska(?:,\S+)?\s") &&
        Regex.IsMatch(Read(path, "-filters", ct), @"(?m)^\s*\S+\s+fps\s");

    private static string Read(string path, string option, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        return Cache.GetOrAdd((info.FullName, info.Length, info.LastWriteTimeUtc.Ticks, option),
            key => Probe(key.Path, key.Option, ct));
    }

    private static string Probe(string path, string option, CancellationToken ct)
    {
        using var process = Process.Start(new ProcessStartInfo(path, "-hide_banner " + option)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        }) ?? throw new InvalidOperationException("FFmpeg capability probe failed to start");
        using var cancellation = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(10000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("FFmpeg capability probe timed out");
        }
        ct.ThrowIfCancellationRequested();
        string text = output.GetAwaiter().GetResult();
        error.GetAwaiter().GetResult();
        if (process.ExitCode != 0) throw new InvalidOperationException("FFmpeg capability probe failed");
        return text;
    }
}
