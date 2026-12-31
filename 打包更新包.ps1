# 打包浮光岛更新包（用于「设置 → 更新与版本 → 导入更新包 (.zip)…」或自动更新源）
# 用法示例：
#   powershell -ExecutionPolicy Bypass -File .\打包更新包.ps1 -Version 2.0.0 -Notes "2.0 更新说明" -DownloadUrl "https://example.com/fg_2.0.0.zip"
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Notes = '浮光岛版本更新',
    [string]$DownloadUrl = '',
    [string]$OutputDir = ''
)

$ErrorActionPreference = 'Stop'

if ($Version -notmatch '^[A-Za-z0-9._-]{1,24}$') {
    throw "版本号不合法（仅限字母、数字、点、横线、下划线，最长24位）：$Version"
}

$srcRoot = $PSScriptRoot
if (-not (Test-Path -LiteralPath (Join-Path $srcRoot 'AuraIsland\AuraIsland.csproj'))) {
    # 也允许从源码根目录调用（脚本放在根目录时）
    $candidate = Join-Path $srcRoot 'source\AuraIsland\AuraIsland.csproj'
    if (Test-Path -LiteralPath $candidate) { $srcRoot = Join-Path $srcRoot 'source' }
}
if (-not (Test-Path -LiteralPath (Join-Path $srcRoot 'AuraIsland\AuraIsland.csproj'))) {
    throw "找不到 AuraIsland 源码目录，请在包含 AuraIsland 与 Launcher 源码的目录下运行本脚本。"
}

$dotnet = 'dotnet'
$localDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
if (Test-Path -LiteralPath $localDotnet) { $dotnet = $localDotnet }

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $srcRoot "..\dist"
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)

$work = Join-Path ([System.IO.Path]::GetTempPath()) ('fg_pack_' + [guid]::NewGuid().ToString('N'))
$pubApp = Join-Path $work 'pub_app'
$pubLauncher = Join-Path $work 'pub_launcher'
$stage = Join-Path $work 'stage'
New-Item -ItemType Directory -Force -Path $stage | Out-Null

try {
    Write-Output "正在发布 AuraIsland v$Version (win-x64 自包含)…"
    & $dotnet publish (Join-Path $srcRoot 'AuraIsland\AuraIsland.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -p:Version=$Version -o $pubApp
    if ($LASTEXITCODE -ne 0) { throw "AuraIsland 发布失败（exit code $LASTEXITCODE）" }

    Write-Output "正在发布启动器 浮光岛.exe…"
    & $dotnet publish (Join-Path $srcRoot 'Launcher\Launcher.csproj') -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -p:Version=$Version -o $pubLauncher
    if ($LASTEXITCODE -ne 0) { throw "启动器发布失败（exit code $LASTEXITCODE）" }

    # 1) 更新包 zip 内容：根目录直接放 AuraIsland.exe 及全部发布文件 + version.txt
    Get-ChildItem -LiteralPath $pubApp -Force | Where-Object { $_.Extension -ne '.pdb' -and $_.Name -notlike '*_wpftmp*' } | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $stage $_.Name) -Recurse -Force
    }
    [System.IO.File]::WriteAllText((Join-Path $stage 'version.txt'), $Version, [System.Text.Encoding]::ASCII)

    $zipPath = Join-Path $OutputDir "浮光岛_${Version}_更新包.zip"
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zipPath -CompressionLevel Optimal -Force

    $sha = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
    $url = if ([string]::IsNullOrWhiteSpace($DownloadUrl)) { "https://你的下载地址/浮光岛_${Version}_更新包.zip" } else { $DownloadUrl }
    $feed = [ordered]@{
        version = $Version
        url     = $url
        sha256  = $sha
        notes   = $Notes
    }
    $feedPath = Join-Path $OutputDir 'update-feed.json'
    [System.IO.File]::WriteAllText($feedPath, ($feed | ConvertTo-Json), (New-Object System.Text.UTF8Encoding($false)))

    Write-Output "更新包已生成：$zipPath"
    Write-Output "更新源文件已生成：$feedPath（SHA256 = $sha）"
    Write-Output "提示：分享更新包时压缩包体积较大，上传后把直链填入 update-feed.json 的 url 字段即可。朋友可在浮光岛「设置 → 更新与版本 → 导入更新包 (.zip)…」手动导入，或配置 update-feed.json 直链自动检查更新（可选保留或覆盖旧版）。"
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
}
