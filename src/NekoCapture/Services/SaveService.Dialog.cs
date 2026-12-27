using System.IO;
using System.Windows;
using Microsoft.Win32;
using NekoCapture.Core;
using NekoCapture.Encoding;

namespace NekoCapture.Services;

/// <summary>校验另存路径并在产物完整写出后提交文件。</summary>
public static partial class SaveService
{
    /// <summary>在后台查找可用的录制编码器，取消时不再等待慢速路径。</summary>
    /// <param name="cancellation">停止等待组件探测的信号。</param>
    /// <returns>两种视频容器是否各有对应组件。</returns>
    internal static Task<(bool Mp4, bool WebM)> VideoFormatsAsync(CancellationToken cancellation = default) =>
        Task.Run(() =>
        {
            bool mp4 = FfmpegLocator.Find(VideoFormat.Mp4) != null;
            cancellation.ThrowIfCancellationRequested();
            return (mp4, FfmpegLocator.Find(VideoFormat.WebM) != null);
        }, cancellation).WaitAsync(cancellation);

    /// <summary>编辑器与历史记录共用的录制格式列表，首选格式缺少组件时选择 GIF。</summary>
    /// <param name="preferred">设置中的首选录制格式。</param>
    /// <param name="available">当前组件支持的视频容器。</param>
    /// <returns>保存筛选项和从一开始的选中编号。</returns>
    internal static (string Filter, int Selected) RecordingFilter(RecordFormat preferred, (bool Mp4, bool WebM) available)
    {
        var labels = Loc.T(K.Editor.Mp4VideoMp4WebmVideo).Split('|');
        var choices = new List<(RecordFormat Format, int Label)>();
        if (available.Mp4) choices.Add((RecordFormat.Mp4, 0));
        if (available.WebM) choices.Add((RecordFormat.WebM, 2));
        choices.Add((RecordFormat.Gif, 4));
        int selected = choices.FindIndex(item => item.Format == preferred);
        return (string.Join("|", choices.Select(item => $"{labels[item.Label]}|{labels[item.Label + 1]}")),
            selected < 0 ? choices.Count : selected + 1);
    }

    /// <summary>打开文件保存对话框，只允许当前可用格式，覆盖确认对应最终路径。</summary>
    /// <param name="owner">对话框所属窗口。</param>
    /// <param name="filter">由标签与具体扩展名组成的保存筛选项。</param>
    /// <param name="suggestedName">建议文件名。</param>
    /// <param name="filterIndex">初始筛选项，从 1 开始。</param>
    /// <param name="initialDirectory">初始目录，空值沿用系统对话框位置。</param>
    /// <returns>用户确认的文件路径，取消时为空。</returns>
    internal static SaveSelection? ChooseSavePath(Window owner, string filter, string suggestedName,
        int filterIndex = 1, string? initialDirectory = null)
    {
        var dialog = new SaveFileDialog
        {
            Filter = filter,
            FilterIndex = filterIndex,
            FileName = suggestedName,
            InitialDirectory = initialDirectory ?? "",
            AddExtension = true,
            OverwritePrompt = false,
        };
        string title = Loc.T(K.Common.SaveAs);
        SaveSelection? selected = null;
        dialog.FileOk += (_, args) =>
        {
            string path = dialog.FileName;
            if (!HasSaveExtension(path, filter))
            {
                MessageBox.Show(Loc.T(K.Common.ExtensionMismatch), title, MessageBoxButton.OK, MessageBoxImage.Warning);
                args.Cancel = true;
                return;
            }

            // 同一次探测决定提示与提交权限，编码期间新出现的文件不能被覆盖。
            SaveSelection target;
            try { target = InspectTarget(path, dialog.FilterIndex); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                MessageBox.Show(Loc.T(K.Common.SaveFailed), title, MessageBoxButton.OK, MessageBoxImage.Warning);
                args.Cancel = true;
                return;
            }
            if (target.Original != null && MessageBox.Show(Loc.F(K.Save.ConfirmReplace, path), title,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                args.Cancel = true;
                return;
            }
            selected = target;
        };
        return dialog.ShowDialog(owner) == true ? selected : null;
    }

    /// <summary>校验最终文件名是否具有受支持的扩展名。</summary>
    /// <param name="path">保存对话框确认的文件路径。</param>
    /// <param name="filter">由标签与具体扩展名组成的保存筛选项。</param>
    /// <returns>文件名合法且属于任一支持格式时为真。</returns>
    internal static bool HasSaveExtension(string path, string filter)
    {
        string name = Path.GetFileName(path);
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        string extension = Path.GetExtension(name);
        if (extension.Length == 0) return false;
        var fields = filter.Split('|');
        for (int i = 1; i < fields.Length; i += 2)
        {
            if (fields[i].Equals("*" + extension, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>在目标目录写入完整临时文件，成功后按对话框的权限提交。</summary>
    /// <param name="target">目标路径及覆盖授权。</param>
    /// <param name="write">创建、写入并关闭临时文件的操作。</param>
    /// <param name="cancellation">写入和提交前检查的取消信号。</param>
    internal static void WriteSaveTarget(SaveSelection target, Action<string> write, CancellationToken cancellation = default)
    {
        string path = Path.GetFullPath(target.Path);
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".fc-save-{Guid.NewGuid():N}{Path.GetExtension(path)}");
        try
        {
            cancellation.ThrowIfCancellationRequested();
            write(temporary);
            PublishSaveTarget(temporary, target, cancellation);
        }
        finally { try { File.Delete(temporary); } catch { } }
    }
}
