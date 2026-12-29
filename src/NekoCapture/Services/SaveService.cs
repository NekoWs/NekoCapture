using System.IO;
using NekoCapture.Capture;
using NekoCapture.Core;

namespace NekoCapture.Services;

/// <summary>
/// 保存捕获产物；自动副本按设置选目录和格式，编辑器自动保存与剪贴板各自完成。
/// </summary>
public static partial class SaveService
{
    /// <summary>将静图保存为 PNG，与自动保存开关无关。</summary>
    /// <param name="frame">只读 BGRA 帧。</param>
    /// <returns>文件是否完整保存。</returns>
    public static bool SavePng(CapturedFrame frame)
    {
        try
        {
            SaveNewStill(frame, Stamp(), SettingsService.Shared?.Current.PreferHdrPng == true);
            return true;
        }
        catch (Exception ex) { Trace.Log($"save png failed: {ex.Message}"); return false; }
    }

    /// <summary>在后台保存 PNG，行为链等待文件完整写入。</summary>
    /// <param name="frame">只读像素帧。</param>
    /// <returns>保存是否成功。</returns>
    public static Task<bool> SavePngAsync(CapturedFrame frame) => BackgroundWork.Run(() => SavePng(frame));

    /// <summary>默认保存位置。仅取得路径，不创建目录。</summary>
    internal static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "NekoCapture");

    /// <summary>解析保存目录：设置指定路径优先（自动建目录），空或非法回退 图片\NekoCapture。</summary>
    /// <returns>绝对路径，目录已尽力创建。设置里的路径建不出来（非法字符 / 无写权限）时
    /// 直接回退默认目录——绝不因设置炸掉捕获；默认目录本身建不出来也照样返回，写盘失败由调用方吞掉。</returns>
    public static string ResolveFolder()
    {
        var custom = SettingsService.Shared?.Current.AutoSavePath;
        if (!string.IsNullOrWhiteSpace(custom))
        {
            try { Directory.CreateDirectory(custom); return custom; }
            catch { /* 非法/不可写路径 → 回退默认，绝不因设置炸掉捕获 */ }
        }
        var def = DefaultFolder;
        try { Directory.CreateDirectory(def); } catch { }
        return def;
    }

    /// <summary>时间戳命名，同秒冲突自动加 (2)(3)…；纯逻辑，可单测。</summary>
    /// <param name="dir">用于探测同名冲突的目录，须已存在；本方法不创建目录。</param>
    /// <param name="stem">主名，不含扩展名分隔点。</param>
    /// <param name="ext">扩展名，<b>不带</b>点（如 <c>png</c>）。</param>
    /// <returns>仅文件名（不含目录）。依次试 <c>stem.ext</c>、<c>stem (2).ext</c> … 直到 <c>stem (999)</c>；
    /// 全撞上则退 GUID 主名，保证同一秒内连拍也不会互相覆盖。</returns>
    public static string UniqueName(string dir, string stem, string ext)
    {
        var name = $"{stem}.{ext}";
        var full = Path.Combine(dir, name);
        if (!File.Exists(full)) return name;
        for (int n = 2; n < 1000; n++)
        {
            name = $"{stem} ({n}).{ext}";
            if (!File.Exists(Path.Combine(dir, name))) return name;
        }
        return $"{stem} ({Guid.NewGuid():N}).{ext}";
    }

    static string Stamp() => $"NekoCapture {DateTime.Now:yyyy-MM-dd HHmmss}";

    /// <summary>后台保存编辑器提交的副本，视频编码失败时保存 GIF。</summary>
    /// <param name="seq">编辑快照，保存期间持有独立源租约。</param>
    /// <param name="gif">剪贴板已编码的 GIF，可为空。</param>
    public static async void MaybeSaveArtifact(CapturedSequence seq, byte[]? gif)
    {
        var settings = SettingsService.Shared?.Current;
        if (settings?.AutoSaveCopy != true) return;
        using var activity = BackgroundWork.Hold();
        string stem = Stamp();
        SavingHint? hint = null;
        string? saved = null;
        try
        {
            if (seq.Frames.Count == 1)
            {
                seq = BakedFrameList.Retain(seq);
                using var lease = seq.Frames as IDisposable;
                await BackgroundWork.Run(() => SaveNewStill(seq.Frames[0], stem, settings.PreferHdrPng));
                return;
            }

            if (settings.RecordFormat != RecordFormat.Gif)
                hint = SavingHint.Start($"{stem}.{Extension(settings.RecordFormat)}");
            saved = await SaveAutomaticSequenceAsync(seq, gif, editorCopy: true);
            Trace.Log($"autosave {saved}");
        }
        catch (Exception ex) { Trace.Log($"autosave failed: {ex}"); }
        finally
        {
            hint?.Done(saved == null ? null : Path.GetFileName(saved));
            Memory.Reclaim();
        }
    }

    /// <summary>点按截图：存 PNG 副本（原始帧，无标注）。</summary>
    /// <param name="frame">待存的原始帧，BGRA 长度须为 <c>W*H*4</c>。本方法只读不改。</param>
    public static void MaybeSavePng(CapturedFrame frame)
    {
        if (SettingsService.Shared?.Current is not { AutoSaveCopy: true } settings) return;
        bool preferHdr = settings.PreferHdrPng;
        _ = BackgroundWork.Run(() =>
        {
            try
            {
                var path = SaveNewStill(frame, Stamp(), preferHdr);
                Trace.Log($"autosave png {path} {frame.W}x{frame.H}");
            }
            catch (Exception ex) { Trace.Log($"autosave png failed: {ex.Message}"); }
            return true;
        });
    }

    private static string SaveNewStill(CapturedFrame frame, string stem, bool preferHdr)
    {
        string dir = ResolveFolder();
        string temporary = Path.Combine(dir, $".fc-save-{Guid.NewGuid():N}.png");
        try
        {
            WriteStillPng(frame, temporary, hdr: preferHdr && frame.Hdr != null);
            return MoveToAvailableName(temporary, dir, stem, "png");
        }
        finally { try { File.Delete(temporary); } catch { } }
    }

    /// <summary>写入所选动态范围的 PNG，HDR 导出需要完整的原始 HDR 像素。</summary>
    /// <param name="frame">待写入的截图。</param>
    /// <param name="path">新文件路径。</param>
    /// <param name="hdr">是否输出 HDR PNG。</param>
    /// <param name="cancellation">编码期间检查的取消信号。</param>
    internal static void WriteStillPng(CapturedFrame frame, string path, bool hdr, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (hdr)
            WriteHdrPng(frame.Hdr ?? throw new InvalidDataException("HDR screenshot pixels unavailable"),
                frame.W, frame.H, path, cancellation);
        else
            BgraImage.SavePng(frame, path);
    }

    /// <summary>将原始 HDR 截图编码到新的 PNG 文件。</summary>
    /// <param name="image">HDR 像素。</param>
    /// <param name="width">图片宽度。</param>
    /// <param name="height">图片高度。</param>
    /// <param name="path">新文件路径。</param>
    /// <param name="cancellation">编码期间检查的取消信号。</param>
    internal static void WriteHdrPng(HdrImage image, int width, int height, string path, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        bool alpha = false;
        var rgba = image.Rgba;
        for (int i = 3; i < rgba.Length; i += 4)
        {
            if (rgba[i] == 0x3c00) continue; // FP16 的 1.0
            alpha = true;
            break;
        }
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Encoding.HdrPngEncoder.Write(file, rgba, width, height, alpha, cancellation);
    }

    /// <summary>
    /// 后台编码的轻提示：只在慢的那次开口。半秒内写完不吭声——文件本来就在眼前出现，
    /// 弹一条只是打断；超过半秒人已经开始找文件，先说「正在保存视频…」，写完换成「已保存 文件名」。
    /// 完成后用实际落盘的文件名更新提示。
    /// </summary>
    sealed class SavingHint
    {
        /// <summary>等多久没写完才开口（ms）。短于这个时长，文件出现得比读完一条提示还快。</summary>
        const int PatienceMs = 600;

        System.Windows.Threading.DispatcherTimer? _timer;
        bool _shown;

        SavingHint(string name)
        {
            if (System.Windows.Application.Current is null) return;   // 没有 UI 的宿主：整条提示静默
            _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PatienceMs) };
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                _shown = true;
                Overlays.NoticeToast.Show(Loc.T(K.Capture.SavingVideo), name, seconds: 8);
            };
            _timer.Start();
        }

        /// <summary>开始计时，须在 UI 线程调用——提示本身也在那里画。</summary>
        /// <param name="name">报给用户的文件名，不含目录。</param>
        /// <returns>提示句柄；编码结束时交给 <see cref="Done"/>。</returns>
        public static SavingHint Start(string name) => new(name);

        /// <summary>收回待显示的提示，已显示的提示在成功后更新。</summary>
        /// <param name="saved">成功落盘的文件名，失败为空。</param>
        public void Done(string? saved)
        {
            var app = System.Windows.Application.Current;
            if (app is null) { _timer?.Stop(); return; }
            app.Dispatcher.BeginInvoke(() =>
            {
                _timer?.Stop();
                if (_shown && saved != null) Overlays.NoticeToast.Show(Loc.F(K.Capture.SavedFileName, saved), seconds: 3);
            });
        }
    }
}
