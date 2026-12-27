using System;
using System.IO;

namespace NekoCapture.Core;

/// <summary>
/// 临时目录的管家：截图/长图/编码过程中的中间文件都落在 <c>%TEMP%\NekoCapture</c>。
/// 这些文件有的只活几秒，有的要留到「继续滚动」用完；没人收拾就会一直涨——
/// 实测一台天天截图的机器上积到两千多个文件、2.6 GB。
/// 启动时清理超过保留期且未被最近产物引用的自家中间文件。</summary>
public static class TempFiles
{
    /// <summary>中间文件的保留期：超过这个时长的自家文件在下一次启动时清掉。</summary>
    /// <value>24 小时。剪贴板与「继续滚动」的寿命都远短于此。</value>
    public static readonly TimeSpan Keep = TimeSpan.FromHours(24);

    /// <summary>中间文件目录（不存在时由调用方创建）。</summary>
    /// <value>绝对路径：<c>%TEMP%\NekoCapture</c>。</value>
    public static string Dir => Path.Combine(Path.GetTempPath(), "NekoCapture");

    /// <summary>拼一个中间文件的完整路径。</summary>
    /// <param name="name">文件名，含扩展名。</param>
    /// <returns>绝对路径；目录不在此创建。</returns>
    public static string PathOf(string name) => Path.Combine(Dir, name);

    /// <summary>删掉一个中间文件；文件不在、被占用、没权限都静默跳过——清理绝不打断任何流程。</summary>
    /// <param name="path">要删的路径，可为 null。</param>
    public static void Drop(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    /// <summary>清掉超过保留期的中间文件。仅匹配本程序生成的文件名格式。
    /// 每删 64 个让出 20ms：整仓过期文件可能上千个，连续删除会把磁盘队列占满，和正在进行的捕获抢 I/O。</summary>
    /// <param name="retained">仍被最近产物引用的完整路径。</param>
    /// <returns>删掉的文件数。</returns>
    public static int SweepStale(IEnumerable<string>? retained = null)
    {
        int removed = 0, burst = 0;
        var keep = new HashSet<string>(retained ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!Directory.Exists(Dir)) return 0;
            var limit = DateTime.UtcNow - Keep;
            foreach (var f in Directory.EnumerateFiles(Dir))
            {
                if (!IsOwn(Path.GetFileName(f))) continue;
                if (keep.Contains(f)) continue;
                try
                {
                    if (File.GetLastWriteTimeUtc(f) >= limit) continue;
                    File.Delete(f);
                    removed++;
                    if (++burst >= 64) { burst = 0; Thread.Sleep(20); }
                }
                catch { }
            }
        }
        catch { }
        if (removed > 0) Trace.Log($"temp sweep removed {removed} in {clock.ElapsedMilliseconds} ms");
        return removed;
    }

    /// <summary>判定录制文件是否属于本程序的剪贴板临时目录及命名空间。</summary>
    /// <param name="path">待清理的绝对路径。</param>
    /// <returns>目录、随机标识和录制扩展名均匹配时为真。</returns>
    internal static bool IsTemporaryRecording(string path) =>
        string.Equals(Path.GetDirectoryName(path), Dir, StringComparison.OrdinalIgnoreCase)
        && IsRecordingName(Path.GetFileName(path));

    static bool IsRecordingName(string name) =>
        Path.GetExtension(name) is ".gif" or ".webm" or ".mp4" && HasId(name, "capture-");

    static bool HasId(string name, string prefix) => name.StartsWith(prefix, StringComparison.Ordinal)
        && Guid.TryParseExact(Path.GetFileNameWithoutExtension(name.AsSpan())[prefix.Length..], "N", out _);

    /// <summary>核对帧仓的前缀、时间戳、随机标识和后缀。</summary>
    /// <param name="name">不含目录的文件名。</param>
    /// <returns>是否符合当前帧仓文件名格式。</returns>
    internal static bool IsFrameSpool(string name) =>
        name.Length == 62 && name.StartsWith("spool-", StringComparison.Ordinal) && name.EndsWith(".fcf", StringComparison.Ordinal)
        && name[25] == '-' && DateTime.TryParseExact(name.AsSpan(6, 19), "yyyyMMdd-HHmmss-fff",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _)
        && Guid.TryParseExact(name.AsSpan(26, 32), "N", out _);

    static bool IsOwn(string name) =>
        IsRecordingName(name) || IsFrameSpool(name)
        || name.EndsWith(".png", StringComparison.Ordinal) && (HasId(name, "scroll-") || HasId(name, "afterimage-"))
        || name.Equals("scrollpreview.png", StringComparison.OrdinalIgnoreCase)
        || name.Equals("wincap.png", StringComparison.OrdinalIgnoreCase)
        || name.Equals("freezetest.png", StringComparison.OrdinalIgnoreCase);
}
