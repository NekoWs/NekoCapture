param(
    [Parameter(Mandatory)] [string]$OutDir,
    [string]$Repository = 'NekoWs/NekoCapture',
    [string]$BaseInstaller,
    [string]$BaseManifest
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = (Get-Item -LiteralPath $OutDir).FullName
if (-not $output.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw '增量发布输出目录必须位于仓库内'
}
if ($Repository -cnotmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw '无效的发布仓库' }
if ([bool]$BaseInstaller -ne [bool]$BaseManifest) { throw '需同时提供基础安装包和签名清单' }
$project = [xml](Get-Content -LiteralPath (Join-Path $root 'src/NekoCapture/NekoCapture.csproj') -Raw)
$version = [string]$project.Project.PropertyGroup.Version | Where-Object { $_ }
if ($version -cnotmatch '^\d+\.\d+\.\d+$') { throw '无效的目标版本' }
$targetInstaller = Join-Path $output "NekoCapture-Setup-$version-x64.exe"
$targetTree = (Get-Item -LiteralPath (Join-Path $output 'staging/fd')).FullName

function Get-ByteHash([byte[]]$Bytes) {
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Bytes)).ToLowerInvariant()
}

function Read-SignedManifest([string]$Path) {
    if ((Get-Item -LiteralPath $Path).Length -gt 32768) { throw '基础版本清单过大' }
    $envelope = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
    $manifest = [Convert]::FromBase64String($envelope.manifest)
    $signature = [Convert]::FromBase64String($envelope.signature)
    $key = [Security.Cryptography.RSA]::Create()
    try {
        $key.ImportFromPem([IO.File]::ReadAllText((Join-Path $root 'assets/update-public.pem')))
        if (-not $key.VerifyData($manifest, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256,
                [Security.Cryptography.RSASignaturePadding]::Pkcs1)) { throw '基础版本清单签名不匹配' }
    } finally { $key.Dispose() }
    $signed = [Text.Encoding]::UTF8.GetString($manifest) | ConvertFrom-Json -AsHashtable
    if ($signed.schema -ne 1 -or $signed.repository -cne $Repository -or
        $signed.version -cnotmatch '^\d+\.\d+\.\d+$' -or
        $signed.installer -cne "NekoCapture-Setup-$($signed.version)-x64.exe" -or
        $signed.sha256 -cnotmatch '^[0-9a-f]{64}$' -or $signed.length -lt 1024 -or $signed.length -gt 512MB) {
        throw '基础版本清单字段无效'
    }
    return $signed
}

function Write-ZipEntry($Archive, [string]$Name, [byte[]]$Bytes) {
    $entry = $Archive.CreateEntry($Name, [IO.Compression.CompressionLevel]::Optimal)
    $stream = $entry.Open()
    try { $stream.Write($Bytes, 0, $Bytes.Length) } finally { $stream.Dispose() }
}

function Measure-Deflate([byte[]]$Bytes) {
    $memory = [IO.MemoryStream]::new()
    try {
        $stream = [IO.Compression.DeflateStream]::new($memory, [IO.Compression.CompressionLevel]::Optimal, $true)
        try { $stream.Write($Bytes, 0, $Bytes.Length) } finally { $stream.Dispose() }
        return $memory.Length
    } finally { $memory.Dispose() }
}

$scratch = Join-Path $output ('staging/delta-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
if (-not $BaseInstaller) {
    $headers = @{ Accept = 'application/vnd.github+json' }
    if ($env:GH_TOKEN) { $headers.Authorization = "Bearer $env:GH_TOKEN" }
    try {
        $latest = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases/latest" -Headers $headers -TimeoutSec 30
    } catch {
        if ($_.Exception.Response.StatusCode -eq [Net.HttpStatusCode]::NotFound) {
            Write-Host '没有可用的上一稳定版，本次仅发布完整安装包'
            return
        }
        throw
    }
    if ($latest.draft -or $latest.prerelease -or $latest.tag_name -cnotmatch '^v(\d+\.\d+\.\d+)$') {
        throw '上一稳定版标签无效'
    }
    $previousTag = [string]$latest.tag_name
    $previousVersion = $previousTag.Substring(1)
    if ([version]$previousVersion -ge [version]$version) {
        Write-Host '没有低于目标版本的相邻稳定版，本次仅发布完整安装包'
        return
    }
    $assetPrefix = "https://github.com/$Repository/releases/download/$previousTag"
    $BaseManifest = Join-Path $scratch 'base-update.json'
    Invoke-WebRequest -Uri "$assetPrefix/update.json" -OutFile $BaseManifest -TimeoutSec 90
    $base = Read-SignedManifest $BaseManifest
    if ($base.version -cne $previousVersion) { throw '上一稳定版标签与签名清单不一致' }
    $BaseInstaller = Join-Path $scratch $base.installer
    Invoke-WebRequest -Uri "$assetPrefix/$($base.installer)" -OutFile $BaseInstaller -TimeoutSec 180
} else {
    $base = Read-SignedManifest $BaseManifest
    if ([version]$base.version -ge [version]$version) { throw '基础版本必须早于目标版本' }
}

$baseFile = Get-Item -LiteralPath $BaseInstaller
if ($baseFile.Length -ne $base.length) { throw '基础安装包长度与签名清单不匹配' }
$baseBytes = [IO.File]::ReadAllBytes($baseFile.FullName)
if ($baseBytes.Length -ne $base.length -or (Get-ByteHash $baseBytes) -cne $base.sha256) {
    throw '基础安装包与签名清单不匹配'
}

# 读取经过签名和哈希校验的托管资源；不运行安装包。
$baseAssembly = [Reflection.Assembly]::Load($baseBytes)
$oldPayload = $baseAssembly.GetManifestResourceStream('NekoCapture.Setup.payload.zip')
if (-not $oldPayload) { throw '基础安装包缺少内嵌载荷' }
$baseArchive = [IO.Compression.ZipArchive]::new($oldPayload, [IO.Compression.ZipArchiveMode]::Read)
try {
    $baseEntries = [Collections.Generic.Dictionary[string,IO.Compression.ZipArchiveEntry]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $baseArchive.Entries) {
        if ($entry.Name) { $baseEntries.Add($entry.FullName, $entry) }
    }
    $files = @(Get-ChildItem -LiteralPath $targetTree -Recurse -File | Sort-Object FullName)
    if ($files.Count -eq 0) { throw '目标安装载荷为空' }
    $catalog = Join-Path $scratch 'delta-catalog.tsv'
    $relativePaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $fileRecords = @(
        foreach ($file in $files) {
            $path = [IO.Path]::GetRelativePath($targetTree, $file.FullName).Replace('\', '/')
            if ($path -cnotmatch '^[A-Za-z0-9._-]+(?:/[A-Za-z0-9._-]+)*$' -or -not $relativePaths.Add($path)) {
                throw "无效的载荷路径: $path"
            }
            [ordered]@{ path = $path; length = $file.Length; sha256 = (Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant() }
        }
    )
    $fileRecords | ForEach-Object { "$($_.sha256)`t$($_.length)`t$($_.path)" } |
        Set-Content -LiteralPath $catalog -Encoding utf8NoBOM

    $setupProject = Join-Path $root 'src/Setup/Setup.csproj'
    $artifacts = Join-Path $scratch 'artifacts'
    $publisher = [Diagnostics.FileVersionInfo]::GetVersionInfo($targetInstaller).CompanyName
    & dotnet build $setupProject -c Release --artifacts-path $artifacts "-p:DeltaCatalog=$catalog" "-p:Company=$publisher" -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw '增量引导器构建失败' }
    $setup = @(Get-ChildItem -LiteralPath (Join-Path $artifacts 'bin') -Filter NekoCapture-Setup.exe -Recurse -File)
    if ($setup.Count -ne 1 -or $setup[0].Length -lt 1024 -or $setup[0].Length -gt 4MB) { throw '增量引导器无效' }

    if (-not ('NekoCapture.Updates.UpdateDeltaCodec' -as [type])) {
        Add-Type -Path (Join-Path $root 'src/NekoCapture/Updates/UpdateDeltaCodec.cs')
    }
    $archivePath = Join-Path $scratch 'delta.zip'
    $deltaArchive = [IO.Compression.ZipFile]::Open($archivePath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        Write-ZipEntry $deltaArchive 'setup.exe' ([IO.File]::ReadAllBytes($setup[0].FullName))
        for ($i = 0; $i -lt $fileRecords.Count; $i++) {
            $record = $fileRecords[$i]
            $new = [IO.File]::ReadAllBytes($files[$i].FullName)
            if ($record.length -ne $new.Length -or $record.sha256 -cne (Get-ByteHash $new)) {
                throw "目标载荷在构建时发生变化: $($record.path)"
            }
            $record.mode = 'full'
            $bytes = $new
            $old = $null
            if ($baseEntries.TryGetValue($record.path, [ref]$old) -and $old.Length -le 64MB -and $new.Length -le 64MB) {
                $source = [byte[]]::new([int]$old.Length)
                $oldStream = $old.Open()
                try { $oldStream.ReadExactly($source, 0, $source.Length) } finally { $oldStream.Dispose() }
                $sourceHash = Get-ByteHash $source
                if ($sourceHash -ceq $record.sha256) {
                    $record.mode = 'copy'
                } elseif ($source.Length -gt 0 -and $new.Length -gt 0) {
                    $patch = [NekoCapture.Updates.UpdateDeltaCodec]::Create($source, $new)
                    if ((Measure-Deflate $patch) -lt (Measure-Deflate $new)) {
                        $record.mode = 'patch'
                        $bytes = $patch
                    }
                }
                if ($record.mode -ne 'full') {
                    $record.baseLength = $source.Length
                    $record.baseSha256 = $sourceHash
                }
            }
            if ($record.mode -ne 'copy') { Write-ZipEntry $deltaArchive "data/$i" $bytes }
        }
        $plan = @{ files = $fileRecords } | ConvertTo-Json -Depth 5 -Compress
        Write-ZipEntry $deltaArchive 'delta.json' ([Text.Encoding]::UTF8.GetBytes($plan))
    } finally { $deltaArchive.Dispose() }

    $size = (Get-Item -LiteralPath $archivePath).Length
    if ($size -ge (Get-Item -LiteralPath $targetInstaller).Length) {
        Write-Host "增量包未缩小下载量 ($size 字节)，本次仅发布完整安装包"
        return
    }
    $name = "NekoCapture-Delta-$($base.version)-to-$version-x64.zip"
    Move-Item -LiteralPath $archivePath -Destination (Join-Path $output $name)
    Write-Host "已生成 $name ($size 字节)"
} finally { $baseArchive.Dispose() }
