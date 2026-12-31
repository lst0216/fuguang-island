[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\FuguangIsland'),
    [switch]$RemoveData,
    [switch]$KeepProgramFiles
)

$ErrorActionPreference = 'Continue'

$InstallDir = [System.IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$rootOfDrive = [System.IO.Path]::GetPathRoot($InstallDir).TrimEnd('\')
if ([string]::IsNullOrWhiteSpace($InstallDir) -or $InstallDir -ieq $rootOfDrive -or $InstallDir.Length -lt 4) {
    throw "拒绝在非法或磁盘根目录执行卸载：$InstallDir"
}

$targetPrefix = $InstallDir + '\'

# 1. 只结束本安装目录内的浮光岛进程，绝不碰其它软件或其它目录进程
$stopped = 0
Get-Process -Name 'AuraIsland' -ErrorAction SilentlyContinue | Where-Object {
    try { $null -ne $_.Path -and $_.Path.StartsWith($targetPrefix, [System.StringComparison]::OrdinalIgnoreCase) } catch { $false }
} | ForEach-Object {
    try { Stop-Process -Id $_.Id -Force -ErrorAction Stop; $script:stopped++ } catch { }
}
Start-Sleep -Milliseconds 800

# 2. 自启项：仅当 HKCU Run 的 AuraIsland 值指向本安装目录时才移除
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runRemoved = $false
try {
    $rv = (Get-ItemProperty -Path $runKey -Name 'AuraIsland' -ErrorAction Stop).AuraIsland
    if ($rv -and ([string]$rv).IndexOf($InstallDir, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
        Remove-ItemProperty -Path $runKey -Name 'AuraIsland' -Force -ErrorAction Stop
        $runRemoved = $true
    }
} catch { }

# 3. 桌面快捷方式：只删除目标指向本安装目录的浮光岛快捷方式
$lnkRemoved = $false
try {
    $desk = [Environment]::GetFolderPath('Desktop')
    $lnkPath = Join-Path $desk '浮光岛.lnk'
    if (Test-Path -LiteralPath $lnkPath) {
        $ws = New-Object -ComObject WScript.Shell
        $sc = $ws.CreateShortcut($lnkPath)
        if ($sc.TargetPath -and $sc.TargetPath.StartsWith($targetPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $lnkPath -Force -ErrorAction Stop
            $lnkRemoved = $true
        }
    }
} catch { }

# 4. 程序文件：按白名单精确删除浮光岛自己的文件，保留其它无关文件；data 默认保留
$removedItems = New-Object System.Collections.Generic.List[string]
if (-not $KeepProgramFiles) {
    $versionsDir = Join-Path $InstallDir 'versions'
    if (Test-Path -LiteralPath $versionsDir) {
        # 仅删除包含 AuraIsland.exe 的版本目录，或整个 versions 目录（versions 由本程序专用）
        Remove-Item -LiteralPath $versionsDir -Recurse -Force -ErrorAction SilentlyContinue
        if (-not (Test-Path -LiteralPath $versionsDir)) { $removedItems.Add('versions\') }
    }
    foreach ($f in @('浮光岛.exe', 'current.txt', 'version.txt', 'LICENSE', 'NOTICE.md', '使用说明.md')) {
        $fp = Join-Path $InstallDir $f
        if (Test-Path -LiteralPath $fp) {
            Remove-Item -LiteralPath $fp -Force -ErrorAction SilentlyContinue
            if (-not (Test-Path -LiteralPath $fp)) { $removedItems.Add($f) }
        }
    }
}

$dataRemoved = $false
if ($RemoveData) {
    $dataDir = Join-Path $InstallDir 'data'
    if (Test-Path -LiteralPath $dataDir) {
        Remove-Item -LiteralPath $dataDir -Recurse -Force -ErrorAction SilentlyContinue
        $dataRemoved = (-not (Test-Path -LiteralPath $dataDir))
    }
}

# 若目录已空则顺手移除空目录
if (Test-Path -LiteralPath $InstallDir) {
    $left = @(Get-ChildItem -LiteralPath $InstallDir -Force -ErrorAction SilentlyContinue)
    if ($left.Count -eq 0) { Remove-Item -LiteralPath $InstallDir -Force -ErrorAction SilentlyContinue }
}

[PSCustomObject]@{
    InstallDir          = $InstallDir
    StoppedProcesses    = $stopped
    AutoStartRemoved    = $runRemoved
    ShortcutRemoved     = $lnkRemoved
    ProgramFilesRemoved = (-not $KeepProgramFiles)
    DataRemoved         = $dataRemoved
    DataPreserved       = (Test-Path -LiteralPath (Join-Path $InstallDir 'data'))
} | Format-List | Out-String | Write-Output
