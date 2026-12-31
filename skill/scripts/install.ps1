[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\FuguangIsland'),
    [switch]$DesktopShortcut,
    [switch]$NoDesktopShortcut,
    [switch]$EnableAutoStart,
    [switch]$StartNow,
    [switch]$KeepCurrentVersion
)

$ErrorActionPreference = 'Stop'
$version = '1.4.2'

function Copy-CleanTree {
    param([string]$Source, [string]$Target)
    if (-not (Test-Path -LiteralPath $Target)) {
        New-Item -ItemType Directory -Force -Path $Target | Out-Null
    }
    foreach ($item in (Get-ChildItem -LiteralPath $Source -Force)) {
        if ($item.Name -eq 'data' -or $item.Name -eq 'settings.json' -or $item.Extension -eq '.pdb' -or $item.Name -like '*_wpftmp*' -or $item.Name -eq 'cleanup_versions.txt') {
            continue
        }
        $dest = Join-Path $Target $item.Name
        if ($item.PSIsContainer) {
            Copy-CleanTree -Source $item.FullName -Target $dest
        } else {
            Copy-Item -LiteralPath $item.FullName -Destination $dest -Force
        }
    }
}

$InstallDir = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$rootOfDrive = [System.IO.Path]::GetPathRoot($InstallDir).TrimEnd('\')
if ([string]::IsNullOrWhiteSpace($InstallDir) -or $InstallDir.Length -lt 4 -or $InstallDir -ieq $rootOfDrive) {
    throw "安装目录不合法（不能是磁盘根目录）：$InstallDir"
}

# 同时兼容普通安装包（<根>\scripts\install.ps1 + <根>\versions\1.4.2）与 Skill 包（<根>\scripts\install.ps1 + <根>\payload\versions\1.4.2）
$scriptRoot = $PSScriptRoot
$parentOfScripts = Split-Path -Parent $scriptRoot
$payload = $null
$candidates = @(
    (Join-Path $parentOfScripts 'payload'),
    $parentOfScripts,
    $scriptRoot
)
foreach ($cand in $candidates) {
    if (Test-Path -LiteralPath (Join-Path $cand "versions\$version\AuraIsland.exe")) {
        $payload = $cand
        break
    }
}
if ($null -eq $payload) {
    throw "未找到 v$version 干净程序载荷（versions\$version\AuraIsland.exe）。请先把压缩包【完整解压】到普通文件夹后再运行，不要直接在压缩包预览窗口里运行。"
}

Write-Output "浮光岛 v$version 安装 / 免重装升级开始…"
Write-Output "程序来源：$payload"
Write-Output "目标目录：$InstallDir"

# 只结束目标安装目录内的浮光岛进程，绝不碰其它目录的进程或其它软件
$targetPrefix = $InstallDir + '\'
$stopped = 0
Get-Process -Name 'AuraIsland' -ErrorAction SilentlyContinue | Where-Object {
    try { $null -ne $_.Path -and $_.Path.StartsWith($targetPrefix, [System.StringComparison]::OrdinalIgnoreCase) } catch { $false }
} | ForEach-Object {
    try { Stop-Process -Id $_.Id -Force -ErrorAction Stop; $script:stopped++ } catch { }
}
Start-Sleep -Milliseconds 900

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null

$existingSettings = Test-Path -LiteralPath (Join-Path $InstallDir 'data\settings.json')
$oldCurrent = ''
if (Test-Path -LiteralPath (Join-Path $InstallDir 'current.txt')) {
    $oldCurrent = (Get-Content -LiteralPath (Join-Path $InstallDir 'current.txt') -Raw).Trim()
}

# 复制干净程序（递归跳过 data\ 个人数据目录），保留旧 versions 目录以便一键回退
Copy-CleanTree -Source $payload -Target $InstallDir

# 关键：默认把 current.txt 切到新版本 1.4.2（旧脚本保留旧 current.txt 会导致升级后仍启动旧版）
if (-not $KeepCurrentVersion) {
    [System.IO.File]::WriteAllText((Join-Path $InstallDir 'current.txt'), $version, [System.Text.Encoding]::ASCII)
    [System.IO.File]::WriteAllText((Join-Path $InstallDir 'version.txt'), $version, [System.Text.Encoding]::ASCII)
} elseif ($oldCurrent) {
    [System.IO.File]::WriteAllText((Join-Path $InstallDir 'current.txt'), $oldCurrent, [System.Text.Encoding]::ASCII)
}

# 桌面快捷方式（默认创建；传 -NoDesktopShortcut 则跳过）
$makeShortcut = -not $NoDesktopShortcut
if ($makeShortcut) {
    try {
        $desk = [Environment]::GetFolderPath('Desktop')
        $lnkPath = Join-Path $desk '浮光岛.lnk'
        $ws = New-Object -ComObject WScript.Shell
        $sc = $ws.CreateShortcut($lnkPath)
        $sc.TargetPath = Join-Path $InstallDir '浮光岛.exe'
        $sc.WorkingDirectory = $InstallDir
        $iconExe = Join-Path $InstallDir "versions\$version\AuraIsland.exe"
        if (Test-Path -LiteralPath $iconExe) { $sc.IconLocation = "$iconExe,0" }
        $sc.Description = '浮光岛 - 液态玻璃灵动岛（开源免费）'
        $sc.Save()
    } catch {
        Write-Warning "创建桌面快捷方式时出现问题（不影响直接运行）：$($_.Exception.Message)"
    }
}

# 开机自启：仅在显式指定 -EnableAutoStart 时写入
if ($EnableAutoStart) {
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if (-not (Test-Path $runKey)) { New-Item -Path $runKey -Force | Out-Null }
    $launcher = Join-Path $InstallDir '浮光岛.exe'
    Set-ItemProperty -Path $runKey -Name 'AuraIsland' -Value ('"' + $launcher + '" --autostart') -Type String
}

$started = $false
if ($StartNow) {
    try {
        $psi = New-Object System.Diagnostics.ProcessStartInfo
        $psi.FileName = Join-Path $InstallDir '浮光岛.exe'
        $psi.WorkingDirectory = $InstallDir
        $psi.UseShellExecute = $false
        [void][System.Diagnostics.Process]::Start($psi)
        $started = $true
    } catch {
        Start-Process -FilePath (Join-Path $InstallDir '浮光岛.exe') -WorkingDirectory $InstallDir
        $started = $true
    }
}

Write-Output "安装完成！当前版本 = $version，保留个人数据 data\ = $existingSettings（True 表示原配置全部保留未覆盖）。"
if (-not $KeepCurrentVersion -and $oldCurrent -and $oldCurrent -ne $version) {
    Write-Output "已从旧版本 v$oldCurrent 免重装升级到 v$version；旧版本目录仍保留，想回退可在软件「设置 → 更新与版本 → 版本列表」一键切回。"
}

[PSCustomObject]@{
    Success         = $true
    Version         = $version
    InstallDir      = $InstallDir
    Launcher        = Join-Path $InstallDir '浮光岛.exe'
    AutoStart       = [bool]$EnableAutoStart
    DesktopIcon     = $makeShortcut
    Started         = $started
    PreservedData   = $existingSettings
    PreviousVersion = $oldCurrent
} | Format-List | Out-String | Write-Output
