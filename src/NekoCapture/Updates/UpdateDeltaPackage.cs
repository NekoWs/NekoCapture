using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace NekoCapture.Updates;

/// <summary>从已验证的增量包和本机基础文件重建安装载荷。</summary>
internal static class UpdateDeltaPackage
{
    private const int MaxFileLength = 128 * 1024 * 1024;
    private const long MaxPayloadLength = 512L * 1024 * 1024;
    private const string SetupEntry = "setup.exe";
    private const string PlanEntry = "delta.json";

    /// <summary>获取与当前版本匹配的增量包。</summary>
    /// <param name="release">已验证的发布信息。</param>
    /// <param name="currentVersion">当前运行的稳定版。</param>
    /// <returns>适用的增量描述，缺席或跳版时为空。</returns>
    internal static UpdateDeltaRelease? ForVersion(UpdateRelease release, string currentVersion) =>
        release.Delta is { } delta && delta.From == currentVersion ? delta : null;

    /// <summary>从暂存的增量包重建普通 ZIP 载荷并核对各文件的目标哈希。</summary>
    /// <param name="package">增量包及签名清单均已验证的只读流。</param>
    /// <param name="installed">基础版本的安装目录。</param>
    /// <param name="setup">轻量安装器的本地输出路径。</param>
    /// <param name="payload">安装载荷的本地输出路径。</param>
    /// <param name="delta">签名清单中的增量描述。</param>
    /// <param name="cancellation">取消信号。</param>
    internal static void Rebuild(Stream package, string installed, string setup, string payload,
        UpdateDeltaRelease delta, CancellationToken cancellation)
    {
        using var archive = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count is < 2 or > 514) throw new InvalidDataException("Invalid delta entry count");
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
            if (!entries.TryAdd(entry.FullName, entry)) throw new InvalidDataException("Duplicate delta entry");

        if (!entries.Remove(PlanEntry, out var plan) || plan.Length is < 2 or > 256 * 1024
            || !entries.Remove(SetupEntry, out var setupEntry)) throw new InvalidDataException("Missing delta metadata");
        using var planStream = plan.Open();
        using var document = JsonDocument.Parse(planStream);
        var files = document.RootElement.GetProperty("files");
        if (files.GetArrayLength() is < 1 or > 512) throw new InvalidDataException("Invalid delta file count");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        int index = 0;
        using (var output = ZipFile.Open(payload, ZipArchiveMode.Create))
        {
            foreach (var file in files.EnumerateArray())
            {
                cancellation.ThrowIfCancellationRequested();
                string path = Text(file, "path"), mode = Text(file, "mode");
                if (!ValidPath(path) || !names.Add(path)) throw new InvalidDataException("Invalid delta file path");
                int length = FileLength(file, "length");
                total += length;
                if (total > MaxPayloadLength) throw new InvalidDataException("Delta payload exceeds limit");
                string entryName = "data/" + (index++).ToString(System.Globalization.CultureInfo.InvariantCulture);

                using var result = new MemoryStream(length);
                if (mode == "full")
                {
                    if (!entries.Remove(entryName, out var entry)) throw new InvalidDataException("Missing delta file");
                    result.Write(ReadEntry(entry, length));
                }
                else if (mode is "copy" or "patch")
                {
                    byte[] source = ReadBase(installed, path, FileLength(file, "baseLength"), Text(file, "baseSha256"));
                    if (mode == "copy") result.Write(source);
                    else
                    {
                        if (!entries.Remove(entryName, out var entry) || entry.Length > length + 8L * (length / 32 + 2))
                            throw new InvalidDataException("Invalid delta instructions entry");
                        using var patch = entry.Open();
                        UpdateDeltaCodec.Apply(source, patch, result, length);
                    }
                }
                else throw new InvalidDataException("Unknown delta file mode");

                var data = result.GetBuffer().AsSpan(0, (int)result.Length);
                if (result.Length != length || !HashMatches(data, Text(file, "sha256")))
                    throw new InvalidDataException("Delta target file mismatch: " + path);
                using var destination = output.CreateEntry(path, CompressionLevel.NoCompression).Open();
                destination.Write(data);
            }
        }
        if (entries.Count != 0) throw new InvalidDataException("Unexpected delta entries");
        var setupBytes = ReadEntry(setupEntry, checked((int)delta.SetupLength));
        if (!HashMatches(setupBytes, delta.SetupSha256)) throw new InvalidDataException("Delta installer hash mismatch");
        using var installer = new FileStream(setup, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        installer.Write(setupBytes);
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int length)
    {
        if (entry.Length != length) throw new InvalidDataException("Delta entry length mismatch");
        using var stream = entry.Open();
        var bytes = new byte[length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Delta entry exceeds length");
        return bytes;
    }

    private static byte[] ReadBase(string directory, string path, int length, string sha)
    {
        using var file = new FileStream(Path.Combine(directory, path), FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != length) throw new InvalidDataException("Delta base file length mismatch: " + path);
        var bytes = new byte[length];
        file.ReadExactly(bytes);
        if (!HashMatches(bytes, sha)) throw new InvalidDataException("Delta base file hash mismatch: " + path);
        return bytes;
    }

    private static bool ValidPath(string path) => path.Length is > 0 and <= 220 && path.Split('/').All(part =>
        part.Length > 0 && part[^1] is not (' ' or '.') && part.All(c =>
            char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' or '.'));

    private static string Text(JsonElement element, string key) =>
        element.GetProperty(key).GetString() ?? throw new InvalidDataException("Missing delta file metadata");

    private static int FileLength(JsonElement element, string key) => element.GetProperty(key).GetInt32() is
        (>= 0 and <= MaxFileLength and var length) ? length : throw new InvalidDataException("Invalid delta file length");

    private static bool HashMatches(ReadOnlySpan<byte> bytes, string sha) =>
        Convert.ToHexString(SHA256.HashData(bytes)).Equals(sha, StringComparison.OrdinalIgnoreCase);
}
