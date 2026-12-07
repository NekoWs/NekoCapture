using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using NekoCapture.Core;

namespace NekoCapture.Updates;

/// <summary>优先直连 GitHub，连接失败后顺序尝试镜像；镜像只提供传输。</summary>
internal static class UpdateTransport
{
    private static readonly string[] Prefixes = ["", "https://gh-proxy.com/", "https://ghfast.top/"];
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(5), AutomaticDecompression = DecompressionMethods.All,
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private static async Task<T> TrySources<T>(string url, Func<HttpResponseMessage, CancellationToken, Task<T>> read,
        TimeSpan timeout, CancellationToken cancellation)
    {
        Exception? failure = null;
        foreach (string prefix in Prefixes)
        {
            cancellation.ThrowIfCancellationRequested();
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            attempt.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, prefix + url);
                request.Headers.UserAgent.ParseAdd("NekoCapture-Updater/1.0");
                request.Headers.CacheControl = new() { NoCache = true };
                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                attempt.CancelAfter(timeout);
                return await read(response, attempt.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellation.IsCancellationRequested)
            {
                failure = ex; Trace.Log("update source failed: " + prefix + " " + ex.Message);
            }
        }
        throw new IOException("Update sources unavailable", failure);
    }

    /// <summary>获取最新稳定版的签名清单；每个来源最多等待八秒。</summary>
    /// <param name="cancellation">取消信号。</param>
    /// <returns>已验证的最新稳定版本。</returns>
    internal static Task<UpdateRelease> CheckAsync(CancellationToken cancellation) => TrySources(
        $"https://github.com/{UpdateRelease.Repository}/releases/latest/download/update.json", async (response, token) =>
        {
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var output = new MemoryStream();
            byte[] buffer = new byte[4096];
            int count;
            while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
            {
                if (output.Length + count > 32768) throw new InvalidDataException("Update manifest exceeds limit");
                output.Write(buffer, 0, count);
            }
            return UpdateRelease.Parse(output.ToArray());
        }, TimeSpan.FromSeconds(8), cancellation);

    /// <summary>将指定发布附件写入暂存文件，并校验签名清单给出的大小和散列。</summary>
    /// <param name="url">官方附件 URL。</param>
    /// <param name="path">本次下载的暂存文件。</param>
    /// <param name="length">签名清单的附件字节数。</param>
    /// <param name="sha256">签名清单的附件 SHA256。</param>
    /// <param name="progress">已下载的字节数。</param>
    /// <param name="cancellation">取消信号。</param>
    /// <returns>验证通过后的暂存文件路径。</returns>
    internal static Task<string> DownloadAssetAsync(string url, string path, long length, string sha256,
        IProgress<long> progress, CancellationToken cancellation) => TrySources(url, async (response, token) =>
            {
                if (response.Content.Headers.ContentLength is { } size && size != length)
                    throw new InvalidDataException("Installer length mismatch");
                await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer = new byte[65536]; long total = 0, lastReport = 0;
                long started = Environment.TickCount64;
                progress.Report(0);
                while (true)
                {
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
                    stall.CancelAfter(TimeSpan.FromSeconds(8));
                    int count = await input.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                    if (count == 0) break;
                    total += count;
                    if (total > length) throw new InvalidDataException("Installer exceeds signed length");
                    long elapsed = Environment.TickCount64 - started;
                    if (elapsed > 8000 && total * 1000 / elapsed < 32768) throw new IOException("Update source is too slow");
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    if (Environment.TickCount64 - lastReport >= 80) { progress.Report(total); lastReport = Environment.TickCount64; }
                }
                if (total != length || Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant() != sha256)
                    throw new CryptographicException("Installer SHA256 mismatch");
                await output.FlushAsync(token).ConfigureAwait(false);
                progress.Report(total);
                return path;
            }, TimeSpan.FromMinutes(10), cancellation);
}
