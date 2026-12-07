param(
    [Parameter(Mandatory)] [string]$OutDir,
    [string]$Repository = 'NekoWs/NekoCapture',
    [string]$KeyPath
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = [xml](Get-Content -LiteralPath (Join-Path $root 'src/NekoCapture/NekoCapture.csproj') -Raw)
$version = [string]$project.Project.PropertyGroup.Version | Where-Object { $_ }
$name = "NekoCapture-Setup-$version-x64.exe"
$installer = Join-Path $OutDir $name
if (-not (Test-Path -LiteralPath $installer)) { throw "缺少安装包: $installer" }
$pem = if ($KeyPath) { [IO.File]::ReadAllText((Resolve-Path -LiteralPath $KeyPath)) } else { $env:UPDATE_SIGNING_KEY }
if ([string]::IsNullOrWhiteSpace($pem)) { throw '需要 UPDATE_SIGNING_KEY secret 或 -KeyPath 私钥路径' }
$rsa = [Security.Cryptography.RSA]::Create()
$trusted = [Security.Cryptography.RSA]::Create()
try {
    $rsa.ImportFromPem($pem)
    $trusted.ImportFromPem([IO.File]::ReadAllText((Join-Path $root 'assets/update-public.pem')))
    if (-not [Linq.Enumerable]::SequenceEqual[byte]($rsa.ExportSubjectPublicKeyInfo(), $trusted.ExportSubjectPublicKeyInfo())) {
        throw '签名密钥与客户端内置公钥不匹配'
    }
    $manifest = [ordered]@{
        schema = 1
        repository = $Repository
        version = $version
        installer = $name
        length = (Get-Item -LiteralPath $installer).Length
        sha256 = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
        publishedUtc = [DateTime]::UtcNow.ToString('O')
    }
    $artifacts = @($name, "NekoCapture-$version-x64-offline.zip")
    $deltas = @(Get-ChildItem -LiteralPath $OutDir -File -Filter "NekoCapture-Delta-*-to-$version-x64.zip")
    if ($deltas.Count -gt 1) { Write-Warning '发现多个增量包，本次仅签入完整安装包' }
    if ($deltas.Count -eq 1) {
      try {
        $delta = $deltas[0]
        $suffix = [Regex]::Escape("-to-$version-x64.zip")
        $deltaName = [Regex]::Match($delta.Name, '^NekoCapture-Delta-(\d+\.\d+\.\d+)' + $suffix + '$')
        if (-not $deltaName.Success -or [version]$deltaName.Groups[1].Value -ge [version]$version -or
            $delta.Length -ge $manifest.length) {
            throw '增量包文件名、版本或体积无效'
        }
        $from = $deltaName.Groups[1].Value
        $archive = [IO.Compression.ZipFile]::OpenRead($delta.FullName)
        try {
            $setup = $archive.GetEntry('setup.exe')
            if (-not $setup -or $setup.Length -lt 1024 -or $setup.Length -gt 4MB) { throw '增量包引导器无效' }
            $stream = $setup.Open()
            try { $setupHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant() }
            finally { $stream.Dispose() }
            $manifest.delta = [ordered]@{
                from = $from
                length = $delta.Length
                sha256 = (Get-FileHash -LiteralPath $delta.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
                setupLength = $setup.Length
                setupSha256 = $setupHash
            }
            $artifacts += $delta.Name
        } finally { $archive.Dispose() }
      } catch { Write-Warning "无法签入增量包，本次仅签入完整安装包。$($_.Exception.Message)" }
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($manifest | ConvertTo-Json -Compress))
    $signature = $rsa.SignData($bytes, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $envelope = [ordered]@{ manifest = [Convert]::ToBase64String($bytes); signature = [Convert]::ToBase64String($signature) }
    [IO.File]::WriteAllText((Join-Path $OutDir 'update.json'), ($envelope | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false))
    $sums = @(Get-ChildItem -LiteralPath $OutDir -File | Where-Object { $_.Name -in $artifacts } | Sort-Object Name | ForEach-Object {
        "{0}  {1}" -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
    })
    [IO.File]::WriteAllLines((Join-Path $OutDir 'SHA256SUMS.txt'), $sums, [Text.UTF8Encoding]::new($false))
    Write-Host "已生成 $version 的签名更新清单"
} finally { $pem = $null; $rsa.Dispose(); $trusted.Dispose() }
