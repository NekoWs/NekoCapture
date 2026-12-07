using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace NekoCapture.Setup;

/// <summary>以引导器内嵌目录验证外置增量载荷，并持有载荷的只读句柄。</summary>
internal sealed class DeltaPayload : IDisposable
{
    private const string CatalogResource = "NekoCapture.Setup.delta-catalog.tsv";
    private const int MaxEntries = 4096;
    private const int MaxPathLength = 240;
    private const long MaxCatalogBytes = 2L << 20;
    private const long MaxPayloadBytes = 512L << 20;

    /// <summary>增量载荷无法验证，当前安装未进入变更阶段。</summary>
    internal const int Rejected = 24;

    /// <summary>验证外置载荷后退出，不执行安装。</summary>
    internal const string VerifyArgument = "--verify-delta-payload";

    /// <summary>当前引导器是否带有增量载荷目录。</summary>
    internal static bool Enabled { get; }
        = typeof(DeltaPayload).Assembly.GetManifestResourceInfo(CatalogResource) != null;

    private readonly SafeFileHandle? _cleanupHandle;

    private DeltaPayload(ZipArchive archive, SafeFileHandle? cleanupHandle)
    {
        Archive = archive;
        _cleanupHandle = cleanupHandle;
    }

    /// <summary>由同一个只读句柄支持的已验证归档。</summary>
    internal ZipArchive Archive { get; }

    /// <summary>验证载荷，返回持有原文件只读句柄的归档。</summary>
    /// <param name="payload">通过校验的载荷，由调用方释放。失败时为 null。</param>
    /// <param name="allowCleanup">是否为安装成功预留当前句柄的删除权限。</param>
    /// <returns>所有条目的路径、长度和摘要均通过校验时为 true。</returns>
    internal static bool TryOpen(out DeltaPayload? payload, bool allowCleanup = false)
    {
        payload = null;
        if (!Enabled) return false;

        FileStream? stream = null;
        ZipArchive? candidate = null;
        SafeFileHandle? cleanupHandle = null;
        try
        {
            var catalog = ReadCatalog();
            string directory = Path.GetDirectoryName(typeof(DeltaPayload).Assembly.Location)!;
            string path = Path.Combine(directory, "payload.zip");
            if (allowCleanup)
            {
                cleanupHandle = CreateFile(path, GenericReadAndDelete, ShareRead, IntPtr.Zero,
                    OpenExisting, OpenReparsePoint, IntPtr.Zero);
                if (cleanupHandle.IsInvalid)
                {
                    cleanupHandle.Dispose();
                    cleanupHandle = null;
                }
            }
            stream = cleanupHandle != null ? new FileStream(cleanupHandle, FileAccess.Read)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            CheckArchiveDirectory(stream, catalog.Count);
            candidate = new ZipArchive(stream, ZipArchiveMode.Read);
            VerifyEntries(candidate, catalog);
            payload = new DeltaPayload(candidate,
                cleanupHandle != null && IsDirectPath(cleanupHandle, path) ? cleanupHandle : null);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            return false;
        }
        finally
        {
            if (payload == null)
            {
                candidate?.Dispose();
                stream?.Dispose();
                cleanupHandle?.Dispose();
            }
        }
    }

    /// <summary>安装成功后标记已验证的载荷，关闭原句柄时由系统清理。</summary>
    internal void DeleteOnClose()
    {
        // 按句柄标记，避免提权进程关闭后再次按可变路径定位文件。
        byte delete = 1;
        if (_cleanupHandle != null)
            SetFileInformationByHandle(_cleanupHandle, FileDispositionInfo, ref delete, sizeof(byte));
    }

    /// <summary>释放归档和原文件句柄。</summary>
    public void Dispose() => Archive.Dispose();

    private const uint GenericReadAndDelete = 0x80010000;
    private const uint ShareRead = 1;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileDispositionInfo = 4;

    private static bool IsDirectPath(SafeFileHandle handle, string path)
    {
        var finalPath = new StringBuilder(32768);
        const string extended = @"\\?\";
        string expected = path.StartsWith(extended, StringComparison.Ordinal) ? path
            : path.StartsWith(@"\\", StringComparison.Ordinal) ? extended + @"UNC\" + path.Substring(2)
            : extended + path;
        uint length = GetFinalPathNameByHandle(handle, finalPath, (uint)finalPath.Capacity, 0);
        return length > 0 && length < finalPath.Capacity
            && string.Equals(expected, finalPath.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass,
        ref byte information, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    private static void CheckArchiveDirectory(Stream stream, int count)
    {
        const int endRecordLength = 22;
        const uint endSignature = 0x06054b50;
        const uint maxDirectoryBytes = 4 << 20;
        if (stream.Length < endRecordLength || stream.Length > MaxPayloadBytes)
            throw new InvalidDataException("Delta archive exceeds size limits.");

        // 重建器写出无注释的单卷 ZIP。先限制中央目录大小，再让 ZipArchive 读取条目。
        stream.Position = stream.Length - endRecordLength;
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != endSignature || reader.ReadUInt16() != 0 || reader.ReadUInt16() != 0
            || reader.ReadUInt16() != count || reader.ReadUInt16() != count)
            throw new InvalidDataException("Invalid delta archive directory.");
        uint size = reader.ReadUInt32();
        uint offset = reader.ReadUInt32();
        if (size > maxDirectoryBytes || (long)offset + size != stream.Length - endRecordLength || reader.ReadUInt16() != 0)
            throw new InvalidDataException("Invalid delta archive directory bounds.");
        stream.Position = 0;
    }

    private static Dictionary<string, (long Length, string Hash)> ReadCatalog()
    {
        using var resource = typeof(DeltaPayload).Assembly.GetManifestResourceStream(CatalogResource)!;
        if (resource.Length > MaxCatalogBytes) throw new InvalidDataException("Delta catalog exceeds size limit.");
        using var reader = new StreamReader(resource, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        var files = new Dictionary<string, (long Length, string Hash)>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t');
            if (fields.Length != 3 || files.Count == MaxEntries || fields[0].Length != 64
                || fields[0].Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                || !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out long length)
                || length > MaxPayloadBytes - total || !SafePath(fields[2]) || !paths.Add(fields[2]))
                throw new InvalidDataException("Invalid delta catalog entry.");
            files.Add(fields[2], (length, fields[0]));
            total += length;
        }

        if (files.Count == 0) throw new InvalidDataException("Empty delta catalog.");
        foreach (string path in files.Keys)
        {
            for (int slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
            {
                if (paths.Contains(path.Substring(0, slash)))
                    throw new InvalidDataException("Delta catalog contains a file at a directory path.");
            }
        }
        return files;
    }

    private static bool SafePath(string path)
    {
        if (path.Length == 0 || path.Length > MaxPathLength) return false;
        foreach (string part in path.Split('/'))
        {
            if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal)
                || part.Any(c => c < ' ' || "<>:\"\\|?*".IndexOf(c) >= 0)) return false;
            int dot = part.IndexOf('.');
            string name = (dot < 0 ? part : part.Substring(0, dot)).TrimEnd(' ').ToUpperInvariant();
            if (name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                || name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal))
                    && "0123456789¹²³".IndexOf(name[3]) >= 0) return false;
        }
        return true;
    }

    private static void VerifyEntries(ZipArchive archive, Dictionary<string, (long Length, string Hash)> files)
    {
        if (archive.Entries.Count != files.Count) throw new InvalidDataException("Delta archive entry count differs from catalog.");
        var buffer = new byte[81920];
        using var sha = SHA256.Create();
        foreach (var entry in archive.Entries)
        {
            if (!files.TryGetValue(entry.FullName, out var file) || entry.Length != file.Length)
                throw new InvalidDataException("Unexpected delta archive entry: " + entry.FullName);
            files.Remove(entry.FullName);

            using var input = entry.Open();
            long remaining = file.Length;
            int read;
            while ((read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining + 1))) != 0)
            {
                remaining -= read;
                if (remaining < 0) throw new InvalidDataException("Oversized delta archive entry: " + entry.FullName);
                sha.TransformBlock(buffer, 0, read, buffer, 0);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            if (remaining != 0 || !string.Equals(BitConverter.ToString(sha.Hash).Replace("-", ""), file.Hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid delta archive entry: " + entry.FullName);
            sha.Initialize();
        }
    }
}
