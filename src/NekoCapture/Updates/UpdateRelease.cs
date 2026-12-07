using System.Security.Cryptography;
using System.Text.Json;

namespace NekoCapture.Updates;

/// <summary>经过发布签名验证的安装包描述。</summary>
/// <param name="Version">产品版本。</param>
/// <param name="Installer">安装包文件名。</param>
/// <param name="Length">安装包字节数。</param>
/// <param name="Sha256">安装包 SHA256。</param>
internal sealed record UpdateRelease(string Version, string Installer, long Length, string Sha256)
{
    /// <summary>发布仓库。</summary>
    internal const string Repository = "NekoWs/NekoCapture";

    /// <summary>可选的相邻稳定版增量包。</summary>
    internal UpdateDeltaRelease? Delta { get; init; }

    /// <summary>安装包在官方仓库的固定版本地址。</summary>
    internal string DownloadUrl => $"https://github.com/{Repository}/releases/download/v{Version}/{Installer}";

    /// <summary>校验签名并解析发布清单，拒绝不匹配的仓库、格式或安装包名。</summary>
    /// <param name="envelope">包含 Base64 清单与 RSA 签名的 JSON。</param>
    /// <returns>通过校验的发布信息。</returns>
    internal static UpdateRelease Parse(byte[] envelope)
    {
        using var outer = JsonDocument.Parse(envelope);
        byte[] manifest = Convert.FromBase64String(outer.RootElement.GetProperty("manifest").GetString()!);
        byte[] signature = Convert.FromBase64String(outer.RootElement.GetProperty("signature").GetString()!);
        using var key = RSA.Create();
        using var resource = typeof(UpdateRelease).Assembly.GetManifestResourceStream("NekoCapture.update-public.pem")!;
        using var reader = new System.IO.StreamReader(resource);
        key.ImportFromPem(reader.ReadToEnd());
        if (!key.VerifyData(manifest, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new CryptographicException("Invalid update manifest signature");
        using var doc = JsonDocument.Parse(manifest);
        var root = doc.RootElement;
        string version = root.GetProperty("version").GetString()!, installer = root.GetProperty("installer").GetString()!;
        string sha = root.GetProperty("sha256").GetString()!;
        long size = root.GetProperty("length").GetInt64();
        if (root.GetProperty("schema").GetInt32() != 1 || root.GetProperty("repository").GetString() != Repository
            || !System.Version.TryParse(version, out var parsed) || parsed.Build < 0 || parsed.Revision > 0
            || parsed.ToString(3) != version || installer != $"NekoCapture-Setup-{version}-x64.exe"
            || size is < 1024 or > 536870912 || sha.Length != 64 || sha.Any(c => !Uri.IsHexDigit(c)))
            throw new System.IO.InvalidDataException("Invalid update manifest");
        return new(version, installer, size, sha.ToLowerInvariant())
        {
            Delta = root.TryGetProperty("delta", out var delta) ? UpdateDeltaRelease.Parse(delta, parsed, size) : null,
        };
    }
}

/// <summary>由发布清单授权的增量包和轻量安装器。</summary>
/// <param name="From">适用的基础版本。</param>
/// <param name="Length">增量包字节数。</param>
/// <param name="Sha256">增量包 SHA256。</param>
/// <param name="SetupLength">轻量安装器字节数。</param>
/// <param name="SetupSha256">轻量安装器 SHA256。</param>
internal sealed record UpdateDeltaRelease(string From, long Length, string Sha256, long SetupLength, string SetupSha256)
{
    /// <summary>解析可选增量条目，无效条目沿用整包。</summary>
    /// <param name="value">签名清单内的增量条目。</param>
    /// <param name="target">目标稳定版。</param>
    /// <param name="fullLength">完整安装包字节数。</param>
    /// <returns>可尝试的增量包。</returns>
    internal static UpdateDeltaRelease? Parse(JsonElement value, Version target, long fullLength)
    {
        if (value.ValueKind != JsonValueKind.Object
            || !Version.TryParse(String("from"), out var from) || from.Build < 0 || from.Revision != -1
            || from.ToString(3) != String("from") || from >= target
            || Number("length") is not (> 0 and var length) || length >= fullLength
            || Number("setupLength") is not (>= 1024 and <= 4 * 1024 * 1024 and var setupLength)
            || String("sha256") is not { Length: 64 } sha || !sha.All(Uri.IsHexDigit)
            || String("setupSha256") is not { Length: 64 } setupSha || !setupSha.All(Uri.IsHexDigit)) return null;
        return new(from.ToString(3), length, sha.ToLowerInvariant(), setupLength, setupSha.ToLowerInvariant());

        string? String(string key) => value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : null;
        long Number(string key) => value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number
            && field.TryGetInt64(out long number) ? number : 0;
    }
}
