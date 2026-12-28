using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using NekoCapture.Capture;
using NekoCapture.Core;
using NekoCapture.Services;

namespace NekoCapture.Encoding;

/// <summary>视频输出容器；MP4 使用 H.264，WebM 使用 VP9 并按需保留透明。</summary>
public enum VideoFormat { Mp4 = 0, WebM = 1 }

/// <summary>
/// 定位独立安装的 FFmpeg 组件或系统 FFmpeg；不通过主程序加载 FFmpeg DLL。
/// </summary>
public static class FfmpegLocator
{
    /// <summary>找本机 ffmpeg.exe。</summary>
    /// <returns>可执行文件绝对路径；null = 本机没有 ffmpeg，调用方须回退 GIF 并提示安装。</returns>
    public static string? Find() => Find(VideoFormat.Mp4);

    /// <summary>按导出格式查找精简组件，回退到完整组件和系统 FFmpeg。</summary>
    /// <param name="format">需要的编码格式。</param>
    /// <returns>可执行文件路径，缺少所需组件时为空。</returns>
    public static string? Find(VideoFormat format)
    {
        var specific = (format == VideoFormat.Mp4 ? FfmpegComponentInfo.Mp4 : FfmpegComponentInfo.WebM).ExecutablePath;
        if (specific != null && File.Exists(specific)) return specific;
        var component = FfmpegComponentInfo.ExecutablePath;
        if (component != null && File.Exists(component)) return component;
        return FindSystem();
    }

    private static string? FindSystem()
    {
        // 1) PATH（用户自行装到 PATH 的情形）
        string pathVar;
        try { pathVar = Environment.GetEnvironmentVariable("PATH") ?? ""; }
        catch { pathVar = ""; }
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var cand = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (Path.IsPathFullyQualified(cand) && File.Exists(cand)) return Path.GetFullPath(cand);
            }
            catch { /* 非法路径片段跳过 */ }
        }
        // 2) 常见安装位置（winget Gyan.FFmpeg、choco、手动装 Program Files）
        foreach (var cand in CommonPaths())
            try { if (File.Exists(cand)) return cand; } catch { }
        return null;
    }

    /// <summary>查找包含选定硬件编码器的可执行文件，允许使用完整组件或系统 FFmpeg。</summary>
    /// <param name="preferred">本次导出首先找到的 FFmpeg。</param>
    /// <param name="encoder">硬件编码器名称。</param>
    /// <param name="ct">取消信号。</param>
    /// <returns>包含此编码器的路径，找不到时为空。</returns>
    internal static string? FindHardware(string preferred, string encoder, CancellationToken ct)
    {
        var complete = FfmpegComponentInfo.ExecutablePath;
        foreach (var path in new[] { preferred, complete, FindSystem() }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if (path == null || !File.Exists(path)) continue;
            try
            {
                if (FfmpegCapabilities.HasEncoder(path, encoder, ct)) return path;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException
                or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                Core.Trace.Log($"ffmpeg probe {encoder}: {ex.Message}");
            }
        }
        return null;
    }

    private static IEnumerable<string> CommonPaths()
    {
        // 系统盘不一定是 C:，写死盘符会漏掉装在别的卷上的 ffmpeg
        foreach (var pf in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                 })
            if (!string.IsNullOrEmpty(pf))
                yield return Path.Combine(pf, @"FFmpeg\bin\ffmpeg.exe");
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
        {
            yield return Path.Combine(local, @"Microsoft\WinGet\Links\ffmpeg.exe");
            yield return Path.Combine(local, @"Programs\ffmpeg\bin\ffmpeg.exe");
        }
    }
}

/// <summary>
/// 将 BGRA 帧通过标准输入传给独立 FFmpeg 进程，输出 MP4 或 WebM。
/// </summary>
public static class VideoEncoder
{
    /// <summary>由帧时间戳推平均帧率（保证总时长正确：静态段少帧 → 低 fps，但总时长不变）。</summary>
    /// <param name="frames">帧序列，取首末帧 TimeMs 之差作总时长。</param>
    /// <returns>平均帧率，钳制在 1–240。不足 2 帧或时间戳非递增时回退 30。</returns>
    public static double FpsFromFrames(IReadOnlyList<CapturedFrame> frames)
    {
        if (frames.Count < 2) return 30;
        double dur = FrameMetadata.TimeAt(frames, frames.Count - 1) - FrameMetadata.TimeAt(frames, 0);
        if (dur <= 0) return 30;
        return Math.Clamp((frames.Count - 1) / (dur / 1000.0), 1, 240);
    }

    /// <summary>这组帧里有没有要保留的透明。透明主要来自捕获方式（窗口录制圆角与投影），但窗口在录制中
    /// 缩小/还原时后段才会露出透明边、首帧可能全不透明，所以抽首、末、中三帧，命中即返回。</summary>
    /// <param name="frames">待编码帧。</param>
    /// <param name="ct">在扫描中检查的取消令牌。</param>
    /// <returns>true = 任一抽样帧有 alpha 不满的像素。</returns>
    public static bool CarriesAlpha(IReadOnlyList<CapturedFrame> frames, CancellationToken ct = default) =>
        CarriesAlpha(frames, null, ct);

    private static bool CarriesAlpha(IReadOnlyList<CapturedFrame> frames, byte[]? buffer, CancellationToken ct)
    {
        if (frames.Count == 0) return false;
        ReadOnlySpan<int> samples = frames.Count switch
        {
            1 => [0],
            2 => [0, 1],
            _ => [0, frames.Count - 1, frames.Count / 2],
        };
        foreach (int index in samples)
        {
            ct.ThrowIfCancellationRequested();
            var bgra = buffer != null && TryReadDirect(frames, index, buffer)
                ? buffer
                : BakedFrameList.Read(frames, index, ct).Bgra;
            for (int o = 3; o < bgra.Length; o += 4)
            {
                if ((o & 16383) == 3) ct.ThrowIfCancellationRequested();
                if (bgra[o] < 250) return true;
            }
        }
        return false;
    }

    /// <summary>构造 FFmpeg 命令行，标准输入为 BGRA。4:2:0 输出把奇数尺寸缩至偶数，单像素维度补到 2。
    /// VP9 使用实时档、行级并行和零前瞻以提高屏幕录制的导出速度。</summary>
    /// <param name="w">输入帧宽（像素），奇数时触发补偶 scale 滤镜。</param>
    /// <param name="h">输入帧高（像素），奇数时同样触发。</param>
    /// <param name="fps">帧率，按 "0.###" 且不变文化格式化，避免区域小数点变成逗号。</param>
    /// <param name="fmt">容器与编码器选择。</param>
    /// <param name="outPath">输出文件绝对路径，带引号拼在末尾。</param>
    /// <param name="alpha">true = 产物要带透明通道：只有 WebM 认，vp9 走 yuva420p 并关掉 alt-ref
    /// （开着时参考帧会把 alpha 抹平）。MP4 的 h264 没有透明通道，这条参数救不了，
    /// 透明由调用方在喂帧前按用户选的填充色拍平。</param>
    /// <param name="mediaFoundation">MP4 使用 Windows Media Foundation H.264 软件编码。</param>
    /// <returns>ffmpeg 的参数串（不含可执行文件名），可直接给 ProcessStartInfo.Arguments。</returns>
    public static string BuildArgs(int w, int h, double fps, VideoFormat fmt, string outPath, bool alpha = false,
        bool mediaFoundation = false) =>
        BuildArgs(w, h, fps, fmt, outPath, alpha, mediaFoundation, bitrateMbps: null);

    /// <summary>按编码器能力选择自动质量控制或手动目标码率。</summary>
    /// <param name="w">输入帧宽度。</param>
    /// <param name="h">输入帧高度。</param>
    /// <param name="fps">目标帧率。</param>
    /// <param name="fmt">输出格式。</param>
    /// <param name="outPath">输出路径。</param>
    /// <param name="alpha">是否为 WebM 保留透明通道。</param>
    /// <param name="mediaFoundation">是否使用 Media Foundation 编码 MP4。</param>
    /// <param name="bitrateMbps">手动目标码率，单位为 Mbps；空值按画面自动调整。</param>
    /// <param name="hardware">使用 Media Foundation 硬件编码或 Quick Sync VP9。</param>
    /// <param name="timestamped">使用带时间戳的 Matroska 输入。</param>
    /// <returns>供 FFmpeg 进程使用的参数。</returns>
    internal static string BuildArgs(int w, int h, double fps, VideoFormat fmt, string outPath, bool alpha,
        bool mediaFoundation, int? bitrateMbps, bool hardware = false, bool timestamped = false)
    {
        string fpsS = fps.ToString("0.###", CultureInfo.InvariantCulture);
        string rate = RateControl(w, h, fps, fmt, bitrateMbps, mediaFoundation || hardware);
        string codec = fmt == VideoFormat.Mp4
            ? mediaFoundation
                ? $"-c:v h264_mf -hw_encoding {(hardware ? 1 : 0)} -pix_fmt nv12 -movflags +faststart"
                : "-c:v libx264 -pix_fmt yuv420p -preset superfast -bf 0 -movflags +faststart"
            : hardware
                ? "-c:v vp9_qsv -preset veryfast -pix_fmt nv12"
                : $"-c:v libvpx-vp9 -pix_fmt {(alpha ? "yuva420p -auto-alt-ref 0" : "yuv420p")} -row-mt 1 -cpu-used 8 -deadline realtime -tune-content screen -lag-in-frames 0 -threads 8";
        string scale = $"scale={Math.Max(2, w & ~1)}:{Math.Max(2, h & ~1)}:out_color_matrix=bt709:out_range=tv";
        string pixelFormat = alpha ? "yuva420p" : mediaFoundation || hardware ? "nv12" : "yuv420p";
        string filters = $"{scale},format={pixelFormat}";
        string timing = timestamped ? " -fps_mode passthrough -enc_time_base demux" : "";
        const string color = "-colorspace bt709 -color_primaries bt709 -color_trc iec61966-2-1 -color_range tv";
        int x264Threads = Math.Clamp(Environment.ProcessorCount * 2 / 3, 2, (long)w * h >= 1280 * 720 ? 8 : 4);
        string threads = fmt == VideoFormat.Mp4 ? $" -threads {(mediaFoundation ? 2 : x264Threads)}" : "";
        string muxer = fmt == VideoFormat.Mp4 ? "mp4" : "webm";
        int filterThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        string input = timestamped ? "-f matroska" : $"-f rawvideo -pix_fmt bgra -s {w}x{h} -framerate {fpsS}";
        return $"-hide_banner -loglevel error -y -filter_threads {filterThreads} {input} -i pipe:0 -vf {filters}{timing} {codec}{threads} {color} {rate} -f {muxer} \"{outPath}\"";
    }

    private static string RateControl(int w, int h, double fps, VideoFormat format, int? bitrateMbps, bool bitrateOnly)
    {
        if (bitrateMbps is int manual)
            return $"-b:v {Math.Clamp(manual, AppSettings.VideoBitrateMinMbps, AppSettings.VideoBitrateMaxMbps) * 1_000_000}";

        // 1080p60 以 8 Mbps 为基准。高帧率的相邻帧通常更相似，预算随帧率的平方根增长。
        double area = (double)w * h / (1920 * 1080);
        double scale = Math.Pow(area, 0.8) * Math.Sqrt(Math.Clamp(fps, 15, 120) / 60);
        int budget = (int)Math.Clamp(Math.Round(8000 * scale), 600, 32000) * 1000;
        if (bitrateOnly) return $"-b:v {budget}";
        return format == VideoFormat.Mp4
            ? $"-crf 21 -maxrate {budget} -bufsize {budget * 3 / 2}"
            : $"-crf 30 -b:v {budget}";
    }

    /// <summary>
    /// 编码 frames 到 outPath。progress 报告已写入帧数；ct 取消则杀 ffmpeg 并删半成品。
    /// 帧尺寸须一致（裁剪/烘焙后已保证）。stderr 异步排空，避免管道写满死锁。
    /// <b>任何失败路径都会杀掉 ffmpeg 进程并删掉半成品</b>，不留半个文件。
    /// </summary>
    /// <param name="frames">待编码帧，每一帧的字节数都必须够 w*h*4。</param>
    /// <param name="ffmpegPath">ffmpeg.exe 绝对路径，取 <see cref="FfmpegLocator.Find"/> 的结果。</param>
    /// <param name="outPath">输出文件路径；已存在的同名文件会被 ffmpeg 以 -y 覆盖。</param>
    /// <param name="fmt">容器与编码器。</param>
    /// <param name="fps">帧率，钳制到 1–240。</param>
    /// <param name="progress">报告已写入帧数（计数，不是百分比），可为 null。</param>
    /// <param name="ct">取消令牌；取消即按失败路径处理并抛 <see cref="OperationCanceledException"/>。</param>
    /// <param name="matte">MP4 这类无透明通道容器的填充色：帧里有透明时，喂给 ffmpeg 前先拍平到这个颜色
    /// （只取 RGB，alpha 忽略）。WebM 与 GIF 自带透明通道，这个参数对它们无作用。</param>
    /// <exception cref="ArgumentException">帧序列为空，或首帧尺寸非法、某帧缓冲不足。</exception>
    /// <exception cref="FileNotFoundException">ffmpegPath 指向的文件不存在。</exception>
    /// <exception cref="InvalidOperationException">ffmpeg 启动失败、退出码非 0 或未产出文件。</exception>
    /// <exception cref="TimeoutException">关闭 stdin 后 120s 内 ffmpeg 未退出。</exception>
    public static void Encode(IReadOnlyList<CapturedFrame> frames, string ffmpegPath, string outPath,
        VideoFormat fmt, double fps, IProgress<int>? progress = null, CancellationToken ct = default,
        Color? matte = null) =>
        Encode(frames, ffmpegPath, outPath, fmt, fps, preserveTiming: false, progress, ct, matte);

    /// <summary>编码完整序列，支持时沿用真实帧时间戳，否则按目标帧率补齐输出帧位。</summary>
    /// <param name="frames">只读像素源。</param>
    /// <param name="ffmpegPath">主要 FFmpeg 可执行文件的绝对路径。</param>
    /// <param name="outPath">由调用方提供的临时输出路径。</param>
    /// <param name="fmt">输出容器。</param>
    /// <param name="fps">目标帧率，钳制到 1–240。</param>
    /// <param name="preserveTiming">按帧时间戳定位，并在缺帧时保留上一画面。</param>
    /// <param name="progress">按源帧报告进度。</param>
    /// <param name="ct">取消信号，取消时结束编码进程并删除临时文件。</param>
    /// <param name="matte">MP4 透明区域的填充色。</param>
    /// <param name="bitrateMbps">手动目标码率，单位为 Mbps；空值按画面自动调整。</param>
    internal static void Encode(IReadOnlyList<CapturedFrame> frames, string ffmpegPath, string outPath,
        VideoFormat fmt, double fps, bool preserveTiming, IProgress<int>? progress = null,
        CancellationToken ct = default, Color? matte = null, int? bitrateMbps = null)
    {
        if (frames.Count == 0) throw new ArgumentException("no frames");
        if (!File.Exists(ffmpegPath)) throw new FileNotFoundException("ffmpeg not found", ffmpegPath);
        var first = FrameMetadata.At(frames, 0);
        int w = first.W, h = first.H;
        if (w <= 0 || h <= 0) throw new ArgumentException($"bad size {w}x{h}");
        int frameBytes = checked(w * h * 4);
        fps = Math.Clamp(fps, 1, 240);

        ct.ThrowIfCancellationRequested();
        bool inspectAlpha = fmt == VideoFormat.WebM || matte.HasValue;
        byte[]? sampleBuffer = inspectAlpha && IsDirect(frames)
            ? GC.AllocateUninitializedArray<byte>(frameBytes)
            : null;
        bool hasAlpha = inspectAlpha && CarriesAlpha(frames, sampleBuffer, ct);
        bool alpha = fmt == VideoFormat.WebM && hasAlpha;
        var fill = fmt == VideoFormat.Mp4 && hasAlpha ? matte : null;

        List<VideoFrameTimeline.Run>? distinct = null;
        var timeline = preserveTiming ? VideoFrameTimeline.Create(frames, fps, out distinct) : null;
        bool variableTiming = timeline != null || distinct != null;
        bool mediaFoundation = fmt == VideoFormat.Mp4 && FfmpegCapabilities.UsesMediaFoundation(ffmpegPath, ct);
        string? hardwareEncoder = mediaFoundation ? "h264_mf"
            : fmt == VideoFormat.WebM && !alpha && Native.Win32.MayHaveIntelGraphics() ? "vp9_qsv" : null;
        string? hardwarePath = hardwareEncoder == null ? null : FfmpegLocator.FindHardware(ffmpegPath, hardwareEncoder, ct);
        if (hardwarePath != null)
        {
            try
            {
                Run(hardwarePath, hardware: true);
                return;
            }
            catch (Exception ex) when (ex is FfmpegFailedException or System.ComponentModel.Win32Exception)
            {
                Core.Trace.Log($"ffmpeg {hardwareEncoder} fallback: {ex.Message}");
            }
        }

        Run(ffmpegPath, hardware: false);

        void Run(string path, bool hardware)
        {
            if (variableTiming && SupportsTimestampedInput(path))
            {
                try
                {
                    Write(path, hardware, timestamped: true);
                    return;
                }
                catch (FfmpegFailedException ex) when (!hardware)
                {
                    Core.Trace.Log($"ffmpeg timestamped input fallback: {ex.Message}");
                }
            }
            Write(path, hardware, timestamped: false);
        }

        void Write(string path, bool hardware, bool timestamped)
        {
            var args = BuildArgs(w, h, fps, fmt, outPath, alpha, mediaFoundation, bitrateMbps, hardware, timestamped);
            Core.Trace.Log($"video export format={fmt} hardware={hardware} timestamped={timestamped} fps={fps:0.###} bitrateMbps={bitrateMbps?.ToString() ?? "auto"}");
            EncodeProcess(path, args, outPath, input =>
            {
                var writer = timestamped ? new TimestampedVideoInput(input, fps) : null;
                writer?.WriteHeader(w, h);
                Feed(frames, input, fill, frameBytes, progress, ct, sampleBuffer, timestamped ? distinct : timeline, writer);
            }, ct);
        }

        bool SupportsTimestampedInput(string path)
        {
            try { return FfmpegCapabilities.SupportsTimestampedInput(path, ct); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException
                or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                Core.Trace.Log($"ffmpeg input probe: {ex.Message}");
                return false;
            }
        }
    }

    private sealed class FfmpegFailedException(string message) : InvalidOperationException(message);

    private static void EncodeProcess(string path, string args, string outPath, Action<Stream> feed, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(path, args)
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        Process? p = null;
        using var cancellation = ct.Register(() =>
        {
            try { if (p is { HasExited: false }) p.Kill(entireProcessTree: true); } catch { }
        });
        try
        {
            p = Process.Start(psi) ?? throw new FfmpegFailedException("ffmpeg start returned null");
            ct.ThrowIfCancellationRequested();
            // 先挂上 stderr 异步读取：ffmpeg 写日志时若 stderr 缓冲满会阻塞，与 stdin 写互锁 → 死锁。
            Task<string> errTask = p.StandardError.ReadToEndAsync();

            var input = p.StandardInput.BaseStream;
            try
            {
                feed(input);
                input.Close();
            }
            catch (IOException) when (!ct.IsCancellationRequested && p.WaitForExit(1000) && p.ExitCode != 0)
            {
                throw new FfmpegFailedException($"ffmpeg 退出码 {p.ExitCode}：{Tail(errTask.GetAwaiter().GetResult())}");
            }

            if (!p.WaitForExit(120000))
                throw new TimeoutException("ffmpeg 未在 120s 内退出");
            ct.ThrowIfCancellationRequested();
            string err = errTask.GetAwaiter().GetResult();
            if (p.ExitCode != 0)
                throw new FfmpegFailedException($"ffmpeg 退出码 {p.ExitCode}：{Tail(err)}");
            if (!File.Exists(outPath) || new FileInfo(outPath).Length == 0)
                throw new FfmpegFailedException("ffmpeg 未产出文件");
        }
        catch
        {
            try
            {
                if (p is { HasExited: false })
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(2000);
                }
            }
            catch { }
            if (p != null) try { File.Delete(outPath); } catch { }
            ct.ThrowIfCancellationRequested();
            throw;
        }
        finally { p?.Dispose(); }
    }

    /// <summary>按顺序把 BGRA 帧写进管道。直通帧并行解压并复用缓冲；烘焙与管道写入重叠。</summary>
    /// <param name="frames">只读帧源。</param>
    /// <param name="stdin">由调用方负责关闭的输出流。</param>
    /// <param name="matte">MP4 拍平用的底色，空值时直接写出。</param>
    /// <param name="frameBytes">每帧的预期字节数。</param>
    /// <param name="progress">报告已写入的帧数。</param>
    /// <param name="ct">取消信号，停止提交新帧并等待正在读取的帧结束。</param>
    /// <param name="sampleBuffer">可复用的透明度抽样缓冲。</param>
    /// <param name="timeline">待提交的源帧索引和固定帧率下的保持次数；为空时逐帧写入。</param>
    /// <param name="timestamped">可选的时间戳写入器，直接保留每张源帧的时刻。</param>
    internal static void Feed(IReadOnlyList<CapturedFrame> frames, Stream stdin, Color? matte, int frameBytes,
        IProgress<int>? progress, CancellationToken ct, byte[]? sampleBuffer = null,
        IReadOnlyList<VideoFrameTimeline.Run>? timeline = null, TimestampedVideoInput? timestamped = null)
    {
        bool plain = IsDirect(frames);
        double firstTime = timestamped is null ? 0 : FrameMetadata.TimeAt(frames, 0);
        int count = timeline?.Count ?? frames.Count;
        int depth = Math.Min(count, plain ? (frameBytes >= (16 << 20) ? 2 : 3) : 1);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = new Queue<(Task<byte[]> Work, byte[]? Buffer)>(depth);

        void Prefetch(int position, byte[]? buffer)
        {
            int index = timeline?[position].SourceIndex ?? position;
            pending.Enqueue((Task.Run(() =>
            {
                stop.Token.ThrowIfCancellationRequested();
                if (buffer != null && TryReadDirect(frames, index, buffer))
                {
                    if (matte is { } color) BgraImage.FlattenPixels(buffer, buffer, color.R, color.G, color.B);
                    return buffer;
                }

                var frame = BakedFrameList.Read(frames, index, stop.Token);
                if (frame.Bgra.Length != frameBytes)
                    throw new InvalidOperationException($"frame {index} size {frame.Bgra.Length} != {frameBytes}");
                return matte is { } mt ? BgraImage.FlattenOver(frame, mt.R, mt.G, mt.B, assumeAlpha: true).Bgra : frame.Bgra;
            }, stop.Token), buffer));
        }

        try
        {
            for (int index = 0; index < depth; index++)
            {
                byte[]? buffer = null;
                if (plain)
                    buffer = index == 0 && sampleBuffer?.Length == frameBytes
                        ? sampleBuffer : GC.AllocateUninitializedArray<byte>(frameBytes);
                Prefetch(index, buffer);
            }

            for (int position = 0; position < count; position++)
            {
                var (work, buffer) = pending.Dequeue();
                var pixels = work.GetAwaiter().GetResult();
                int next = position + depth;
                // 烘焙结果拥有独立像素，直通帧必须等写完才可复用缓冲。
                if (next < count && buffer == null) Prefetch(next, null);
                int source = timeline?[position].SourceIndex ?? position;
                int repeats = timeline?[position].Count ?? 1;
                if (timestamped != null)
                {
                    ct.ThrowIfCancellationRequested();
                    timestamped.WriteFrame(pixels.AsSpan(0, frameBytes), FrameMetadata.TimeAt(frames, source) - firstTime);
                }
                else
                    for (int repeat = 0; repeat < repeats; repeat++)
                    {
                        ct.ThrowIfCancellationRequested();
                        stdin.Write(pixels, 0, frameBytes);
                    }
                if (next < count && buffer != null) Prefetch(next, buffer);
                progress?.Report(source + 1);
            }
        }
        finally
        {
            stop.Cancel();
            foreach (var (work, _) in pending)
                try { work.GetAwaiter().GetResult(); } catch { }
        }
    }

    private static bool IsDirect(IReadOnlyList<CapturedFrame> frames) =>
        frames is FrameSpoolList || frames is BakedFrameList { IsPlain: true };

    private static bool TryReadDirect(IReadOnlyList<CapturedFrame> frames, int index, byte[] buffer) =>
        frames is FrameSpoolList spool
            ? spool.TryReadInto(index, buffer, buffer.Length)
            : ((BakedFrameList)frames).TryReadPlainInto(index, buffer, buffer.Length);

    private static string Tail(string s)
    {
        s = (s ?? "").Trim();
        return s.Length <= 400 ? s : "…" + s[^400..];
    }
}
