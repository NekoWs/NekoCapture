using System.IO;
using System.Security.Cryptography;
using NekoCapture.Core;

namespace NekoCapture.Updates;

/// <summary>准备完整安装包或经过校验的增量安装器及载荷。</summary>
internal static class UpdatePreparation
{
    /// <summary>下载并校验官方发行附件。</summary>
    /// <param name="url">发行附件 URL。</param>
    /// <param name="path">暂存路径。</param>
    /// <param name="length">签名清单的附件字节数。</param>
    /// <param name="sha256">签名清单的附件 SHA256。</param>
    /// <param name="progress">当前附件的下载进度。</param>
    /// <param name="cancellation">取消信号。</param>
    /// <returns>传输完成后的暂存路径。</returns>
    internal delegate Task<string> Fetch(string url, string path, long length, string sha256,
        IProgress<long> progress, CancellationToken cancellation);

    /// <summary>安装器在交接期间保持只读，防止验证后被替换。</summary>
    /// <param name="Path">安装器路径。</param>
    /// <param name="Lock">安装器的只读句柄。</param>
    /// <param name="IsDelta">是否使用了增量包。</param>
    internal sealed record Ready(string Path, FileStream Lock, bool IsDelta)
    {
        /// <summary>释放交接锁，并按安装结果清理本次暂存文件。</summary>
        /// <param name="retain">失败恢复是否还需要保留暂存文件。</param>
        internal void Finish(bool retain)
        {
            Lock.Dispose();
            if (!retain) Clean(Path);
        }
    }

    /// <summary>优先准备适用的增量，失败时下载和验证完整安装包。</summary>
    /// <param name="release">已验证的发布信息。</param>
    /// <param name="delta">当前版本允许使用的增量描述。</param>
    /// <param name="installed">当前程序目录。</param>
    /// <param name="progress">当前附件的已下载字节数和总字节数。</param>
    /// <param name="cancellation">取消信号。</param>
    /// <param name="fetch">附件传输实现，缺省使用官方来源及镜像。</param>
    /// <returns>通过校验的安装器及交接锁。</returns>
    internal static async Task<Ready> PrepareAsync(UpdateRelease release, UpdateDeltaRelease? delta, string installed,
        IProgress<(long Done, long Total)> progress, CancellationToken cancellation, Fetch? fetch = null)
    {
        fetch ??= UpdateTransport.DownloadAssetAsync;
        var folder = Path.Combine(Path.GetTempPath(), "NekoCapture", "updates", Guid.NewGuid().ToString("N"));
        var setup = Path.Combine(folder, release.Installer);
        if (delta != null)
        {
            var zip = Path.Combine(folder, "delta.zip");
            try
            {
                Directory.CreateDirectory(folder);
                string name = $"NekoCapture-Delta-{delta.From}-to-{release.Version}-x64.zip";
                string url = $"https://github.com/{UpdateRelease.Repository}/releases/download/v{release.Version}/{name}";
                await fetch(url, zip, delta.Length, delta.Sha256,
                    new AssetProgress(progress, delta.Length), cancellation).ConfigureAwait(false);
                using (var package = VerifyAndHold(zip, delta.Length, delta.Sha256))
                    UpdateDeltaPackage.Rebuild(package, installed, setup, Path.Combine(folder, "payload.zip"), delta, cancellation);
                File.Delete(zip);
                return new(setup, VerifyAndHold(setup, delta.SetupLength, delta.SetupSha256), true);
            }
            catch (Exception ex)
            {
                Clean(setup);
                cancellation.ThrowIfCancellationRequested();
                Trace.Log("update delta fallback: " + ex.Message);
            }
        }

        try
        {
            cancellation.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folder);
            await fetch(release.DownloadUrl, setup, release.Length, release.Sha256,
                new AssetProgress(progress, release.Length), cancellation).ConfigureAwait(false);
            return new(setup, VerifyAndHold(setup, release.Length, release.Sha256), false);
        }
        catch { Clean(setup); throw; }
    }

    private static FileStream VerifyAndHold(string path, long length, string sha256)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length != length || !Convert.ToHexString(SHA256.HashData(stream)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Update asset changed after download");
            stream.Position = 0;
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    private static void Clean(string installer)
    {
        string folder = Path.GetDirectoryName(installer)!;
        foreach (string file in new[] { installer, Path.Combine(folder, "payload.zip"), Path.Combine(folder, "delta.zip") })
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        try { Directory.Delete(folder); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class AssetProgress(IProgress<(long Done, long Total)> progress, long length) : IProgress<long>
    {
        /// <inheritdoc/>
        public void Report(long value) => progress.Report((value, length));
    }
}
