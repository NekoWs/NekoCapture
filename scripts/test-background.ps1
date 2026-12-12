#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Position=0, ValueFromRemainingArguments)]
    [string[]]$Cases = @(),
    [switch]$NoBuild,
    [switch]$List
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw '后台测试需要 Windows。' }
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'test-out/background'
$scratch = Join-Path $artifacts 'temp'
$runner = Join-Path $artifacts 'bin/NekoCapture.HeadlessTests/debug/NekoCapture.HeadlessTests.exe'
$saved = @{}
foreach ($key in 'TEMP','TMP','NC_SETTINGS_DIR','NC_TRACE_FILE','NC_TRACE_KEYS','NC_TEST_EXPORT','NC_TEST_ENCODE_FAIL') {
    $saved[$key] = [Environment]::GetEnvironmentVariable($key)
}
try {
    New-Item -Path $scratch -ItemType Directory -Force | Out-Null
    $env:TEMP = $env:TMP = $scratch
    $env:NC_SETTINGS_DIR = Join-Path $scratch 'profile'
    $env:NC_TRACE_FILE = Join-Path $scratch 'build.log'
    $env:NC_TRACE_KEYS = $env:NC_TEST_EXPORT = $env:NC_TEST_ENCODE_FAIL = $null
    if (!$NoBuild) {
        & dotnet build (Join-Path $root 'NekoCapture.slnx') -c Debug --artifacts-path $artifacts --nologo -v q
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    if (!(Test-Path -LiteralPath $runner -PathType Leaf)) { throw '找不到后台测试程序，请去掉 -NoBuild 再运行。' }
    if ($List) { $Cases = @('--list') }
    & $runner @Cases
    exit $LASTEXITCODE
}
finally {
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) }
}
