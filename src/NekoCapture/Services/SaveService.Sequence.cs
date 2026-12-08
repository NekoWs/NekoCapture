using System.IO;
using System.Windows.Media;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Encoding;

namespace NekoCapture.Services;

/// <summary>录制的后台编码与原子落盘。</summary>
public static partial class SaveService
{
    /// <summary>按录制格式保存序列；编码与临时文件完成后才报告成功。</summary>
    /// <param name="sequence">调用期间持续有效的帧序列。</param>
    /// <returns>目标文件是否完整保存。</returns>
    public static async Task<bool> SaveSequenceAsync(CapturedSequence sequence)
    {
        try { await SaveAutomaticSequenceAsync(sequence); return true; }
        catch (Exception ex) { Trace.Log($"save sequence: {ex}"); return false; }
    }

    /// <summary>按调用方选定的格式与路径保存录制，失败时保留原目标文件并报告异常。</summary>
    /// <param name="sequence">待保存的录制，后台持有独立帧租约。</param>
    /// <param name="path">目标文件路径。</param>
    /// <param name="format">目标录制格式。</param>
    /// <param name="cancellation">开始编码与提交目标前检查的取消信号。</param>
    /// <returns>完整文件落盘后完成的任务。</returns>
    internal static async Task SaveSequenceAsAsync(CapturedSequence sequence, string path, RecordFormat format,
        CancellationToken cancellation = default)
    {
        sequence = BakedFrameList.Retain(sequence);
        using var reader = sequence.Frames as IDisposable;
        var settings = SettingsService.Shared?.Current;
        var matte = HexColor.Parse(settings?.VideoMatteColor ?? "#000000");
        int bitrateMbps = settings?.VideoBitrateMbps ?? AppSettings.DefaultVideoBitrateMbps;
        await BackgroundWork.Run(() =>
        {
            string target = Path.GetFullPath(path);
            string folder = Path.GetDirectoryName(target)!;
            string? ffmpeg = FindEncoder(format);
            if (format != RecordFormat.Gif && ffmpeg == null) throw new InvalidOperationException("ffmpeg not found");
            return SaveRecordingFile(sequence, folder, format, ffmpeg, matte, bitrateMbps, null, false, cancellation, temp =>
            {
                File.Move(temp, target, overwrite: true);
                return target;
            });
        }, cancellation);
    }

    private static async Task<string> SaveAutomaticSequenceAsync(CapturedSequence sequence, byte[]? gif = null,
        bool editorCopy = false)
    {
        sequence = BakedFrameList.Retain(sequence);
        using var reader = sequence.Frames as IDisposable;
        var settings = SettingsService.Shared?.Current;
        var format = settings?.RecordFormat ?? AppSettings.DefaultRecordFormat;
        var matte = HexColor.Parse(settings?.VideoMatteColor ?? "#000000");
        int bitrateMbps = settings?.VideoBitrateMbps ?? AppSettings.DefaultVideoBitrateMbps;
        string stem = Stamp();
        return await BackgroundWork.Run(() =>
        {
            string folder = ResolveFolder();
            string? ffmpeg = FindEncoder(format);
            var selected = ffmpeg == null ? RecordFormat.Gif : format;
            string Publish(string temporary, RecordFormat actual) => MoveToAvailableName(temporary, folder, stem, Extension(actual));
            try { return SaveRecordingFile(sequence, folder, selected, ffmpeg, matte, bitrateMbps, gif, editorCopy, default, t => Publish(t, selected)); }
            catch (Exception ex) when (editorCopy && ffmpeg != null)
            {
                Trace.Log($"autosave {selected} fallback: {ex}");
                return SaveRecordingFile(sequence, folder, RecordFormat.Gif, null, matte, bitrateMbps, gif, true, default, t => Publish(t, RecordFormat.Gif));
            }
        });
    }

    private static string SaveRecordingFile(CapturedSequence sequence, string folder, RecordFormat format,
        string? ffmpeg, Color? matte, int bitrateMbps, byte[]? gif, bool editorTiming, CancellationToken ct, Func<string, string> publish)
    {
        var frames = sequence.Frames;
        if (frames.Count == 0) throw new ArgumentException("no frames", nameof(sequence));
        string temp = Path.Combine(folder, $".fc-save-{Guid.NewGuid():N}.{Extension(format)}");
        try
        {
            ct.ThrowIfCancellationRequested();
            if (ffmpeg != null)
                VideoEncoder.Encode(frames, ffmpeg, temp, VideoFormatFor(format),
                    sequence.Fps > 0 ? sequence.Fps : VideoEncoder.FpsFromFrames(frames),
                    preserveTiming: sequence.Fps > 0, ct: ct, matte: matte, bitrateMbps: bitrateMbps);
            else
            {
                using var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                if (gif != null) file.Write(gif);
                else GifEncoder.Write(file, frames, FrameMetadata.GifDelays(frames, sequence.Fps, editorTiming), ct: ct);
            }
            ct.ThrowIfCancellationRequested();
            return publish(temp);
        }
        finally { try { File.Delete(temp); } catch { } }
    }

    private static string MoveToAvailableName(string temporary, string folder, string stem, string extension)
    {
        while (true)
        {
            string path = Path.Combine(folder, UniqueName(folder, stem, extension));
            try { File.Move(temporary, path); return path; }
            catch (IOException ex) when ((ex.HResult & 0xFFFF) is 80 or 183 && File.Exists(path))
            {
                // 其他保存任务已占用探测到的文件名，沿用已编码的文件继续选名。
            }
        }
    }

    private static string? FindEncoder(RecordFormat format) => format == RecordFormat.Gif ? null : FfmpegLocator.Find(VideoFormatFor(format));
    private static VideoFormat VideoFormatFor(RecordFormat format) => format == RecordFormat.Mp4 ? VideoFormat.Mp4 : VideoFormat.WebM;
    private static string Extension(RecordFormat format) => format switch
    {
        RecordFormat.Mp4 => "mp4",
        RecordFormat.WebM => "webm",
        _ => "gif",
    };
}
