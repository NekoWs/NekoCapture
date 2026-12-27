using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NekoCapture.Services;

/// <summary>手动保存只替换用户确认过的目标版本，独立窗口共享提交保护。</summary>
public static partial class SaveService
{
    /// <summary>目标已有其他版本，需要重新选择或确认。</summary>
    internal sealed class SaveConflictException() : IOException("The selected destination has changed.");

    /// <summary>用户准备确认时的文件元数据，不读取文件内容。</summary>
    /// <param name="Length">文件大小。</param>
    /// <param name="Created">创建时间。</param>
    /// <param name="Written">最后修改时间。</param>
    /// <param name="Volume">可用时的卷序列号。</param>
    /// <param name="Id">可用时的卷内文件标识。</param>
    internal readonly record struct FileStamp(long Length, long Created, long Written, uint Volume, ulong Id);

    /// <summary>对话框选择的路径、格式和允许覆盖的文件版本。</summary>
    /// <param name="Path">完整目标路径。</param>
    /// <param name="FilterIndex">从一开始的格式编号。</param>
    /// <param name="Original">已确认的文件元数据，空值表示仅允许新建。</param>
    internal readonly record struct SaveSelection(string Path, int FilterIndex, FileStamp? Original = null);

    static readonly ConcurrentDictionary<string, byte> Publishing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>记录即将请求覆盖确认的文件版本。</summary>
    /// <param name="path">用户选定的路径。</param>
    /// <param name="filterIndex">从一开始的格式编号。</param>
    /// <returns>等待用户确认的目标或仅允许新建的路径。</returns>
    internal static SaveSelection InspectTarget(string path, int filterIndex = 1)
    {
        string full = Path.GetFullPath(path);
        return new SaveSelection(full, filterIndex, ReadStamp(full));
    }

    /// <summary>临时文件写完后再核对目标，拒绝并发替换或编码期间变化的已有文件。</summary>
    /// <param name="temporary">已关闭的同目录临时文件。</param>
    /// <param name="target">已确认的目标。</param>
    /// <param name="cancellation">最终提交前检查的取消信号。</param>
    internal static void PublishSaveTarget(string temporary, SaveSelection target, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(target.Path);
        if (!Publishing.TryAdd(path, 0)) throw new SaveConflictException();
        try
        {
            if (target.Original is { } original && ReadStamp(path) != original) throw new SaveConflictException();
            cancellation.ThrowIfCancellationRequested();
            try { File.Move(temporary, path, overwrite: target.Original != null); }
            catch (IOException) when (target.Original == null && File.Exists(path)) { throw new SaveConflictException(); }
        }
        finally { Publishing.TryRemove(path, out _); }
    }

    static FileStamp? ReadStamp(string path)
    {
        // 零访问权限只查询元数据，不阻止其他程序读写、替换或删除该文件。
        using var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
            FileMode.Open, 0, IntPtr.Zero);
        if (!handle.IsInvalid && GetFileInformationByHandle(handle, out var file))
            return new FileStamp(((long)file.SizeHigh << 32) | file.SizeLow, file.Created, file.Written,
                file.Volume, ((ulong)file.IdHigh << 32) | file.IdLow);
        // 部分网络文件系统不提供卷内标识，仍校验大小和时间。
        var info = new FileInfo(path);
        return !info.Exists ? null : new FileStamp(info.Length, info.CreationTimeUtc.ToFileTimeUtc(),
            info.LastWriteTimeUtc.ToFileTimeUtc(), 0, 0);
    }

    // BY_HANDLE_FILE_INFORMATION 中 FILETIME 由两个 DWORD 组成，按四字节对齐。
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct FileDetails
    {
        /// <summary>文件属性。</summary>
        public uint Attributes;
        /// <summary>创建、最后访问、最后写入的时间。</summary>
        public long Created, Accessed, Written;
        /// <summary>卷序列号、长度、链接数与文件标识。</summary>
        public uint Volume, SizeHigh, SizeLow, Links, IdHigh, IdLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security,
        FileMode mode, uint attributes, IntPtr template);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileDetails details);
}
