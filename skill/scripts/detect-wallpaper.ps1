[CmdletBinding()]
param(
    [switch]$Json,
    [switch]$SimulateNoWe
)

$ErrorActionPreference = 'Continue'

function Get-RegStr($keyPath, $name) {
    try { return (Get-ItemProperty -LiteralPath $keyPath -Name $name -ErrorAction Stop).$name } catch { return $null }
}

function Get-PropCI($obj, [string]$name) {
    if ($null -eq $obj) { return $null }
    foreach ($p in $obj.PSObject.Properties) {
        if ($p.Name -ieq $name) { return $p.Value }
    }
    return $null
}

function Test-ImageExt([string]$path) {
    if ([string]::IsNullOrWhiteSpace($path)) { return $false }
    $ext = [System.IO.Path]::GetExtension($path).ToLowerInvariant()
    return ($ext -in @('.jpg', '.jpeg', '.png', '.gif', '.bmp', '.webp'))
}

function Read-WeProject([string]$dir) {
    $title = Split-Path -Leaf $dir
    $preview = $null
    $pj = Join-Path $dir 'project.json'
    if (Test-Path -LiteralPath $pj) {
        try {
            $j = Get-Content -LiteralPath $pj -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($j.title) { $title = [string]$j.title }
            if ($j.preview) {
                $cand = Join-Path $dir ([string]$j.preview).Replace('/', '\')
                if ((Test-Path -LiteralPath $cand) -and (Test-ImageExt $cand)) { $preview = $cand }
            }
        } catch { }
    }
    if ($null -eq $preview) {
        foreach ($n in @('preview.jpg', 'preview.png', 'preview.gif', 'preview.jpeg', 'preview.bmp')) {
            $c = Join-Path $dir $n
            if (Test-Path -LiteralPath $c) { $preview = $c; break }
        }
    }
    return [PSCustomObject]@{ Title = $title; Preview = $preview; Found = ($null -ne $preview) }
}

$steamRoots = New-Object System.Collections.Generic.List[string]
foreach ($regPath in @('HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam')) {
    $v = Get-RegStr $regPath 'SteamPath'
    if (-not $v) { $v = Get-RegStr $regPath 'InstallPath' }
    if ($v) {
        $norm = ([string]$v).Replace('/', '\').TrimEnd('\')
        if ($norm -and -not ($steamRoots -contains $norm)) { $steamRoots.Add($norm) }
    }
}
$steamInstalled = $false
foreach ($r in $steamRoots) {
    if (Test-Path -LiteralPath $r) { $steamInstalled = $true }
}
$appUninst = Get-RegStr 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam' 'InstallLocation'
if ($appUninst -and (Test-Path -LiteralPath $appUninst)) {
    $steamInstalled = $true
    $un = ([string]$appUninst).TrimEnd('\')
    if (-not ($steamRoots -contains $un)) { $steamRoots.Add($un) }
}

$libs = New-Object System.Collections.Generic.List[string]
foreach ($r in $steamRoots) { if (-not ($libs -contains $r)) { $libs.Add($r) } }
foreach ($r in $steamRoots) {
    $vdf = Join-Path $r 'steamapps\libraryfolders.vdf'
    if (Test-Path -LiteralPath $vdf) {
        try {
            foreach ($line in (Get-Content -LiteralPath $vdf -Encoding UTF8 -ErrorAction SilentlyContinue)) {
                $m = [regex]::Match($line, '"path"\s+"([^"]+)"')
                if ($m.Success) {
                    $lp = $m.Groups[1].Value.Replace('\\', '\').TrimEnd('\')
                    if ($lp -and -not ($libs -contains $lp)) { $libs.Add($lp) }
                }
            }
        } catch { }
    }
}

$weInstalled = $false
$installDir = ''
$workshopDirs = New-Object System.Collections.Generic.List[string]
$workshopCount = 0

foreach ($lib in $libs) {
    try {
        $weDir = Join-Path $lib 'steamapps\common\wallpaper_engine'
        $hasExe = (Test-Path -LiteralPath (Join-Path $weDir 'wallpaper64.exe')) -or (Test-Path -LiteralPath (Join-Path $weDir 'wallpaper32.exe'))
        if ($hasExe) {
            $weInstalled = $true
            if ([string]::IsNullOrWhiteSpace($installDir)) { $installDir = $weDir }
        }
        $ws = Join-Path $lib 'steamapps\workshop\content\431960'
        if (Test-Path -LiteralPath $ws) {
            if (-not ($workshopDirs -contains $ws)) { $workshopDirs.Add($ws) }
            $cnt = 0
            foreach ($sub in (Get-ChildItem -LiteralPath $ws -Directory -ErrorAction SilentlyContinue | Select-Object -First 500)) {
                if (Test-Path -LiteralPath (Join-Path $sub.FullName 'project.json')) { $cnt++ }
            }
            if ($cnt -gt 0) { $workshopCount += $cnt; $weInstalled = $true }
        }
    } catch { }
}

if (-not $weInstalled) {
    $unName = Get-RegStr 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 431960' 'DisplayName'
    if ($unName -and ([string]$unName -match 'Wallpaper')) { $weInstalled = $true }
}

$weRunning = (@(Get-Process -Name 'wallpaper32', 'wallpaper64' -ErrorAction SilentlyContinue).Count -gt 0)

$activeWps = New-Object System.Collections.Generic.List[object]
if ($weInstalled -and $installDir) {
    $cfgPath = Join-Path $installDir 'config.json'
    if (-not (Test-Path -LiteralPath $cfgPath)) {
        $alt = Join-Path $env:APPDATA 'wallpaper_engine\config.json'
        if (Test-Path -LiteralPath $alt) { $cfgPath = $alt }
    }
    if (Test-Path -LiteralPath $cfgPath) {
        try {
            $cfg = Get-Content -LiteralPath $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
            $selected = $null
            # 动态遍历所有 profile 键，绝不硬编码任何个人 profile 名称，也不把 profile 键名输出（可能含个人用户名）
            foreach ($profProp in $cfg.PSObject.Properties) {
                $pv = $profProp.Value
                if ($null -eq $pv -or -not ($pv -is [PSCustomObject])) { continue }
                $gen = Get-PropCI $pv 'general'
                $wc = Get-PropCI $gen 'wallpaperconfig'
                $sw = Get-PropCI $wc 'selectedwallpapers'
                if ($null -ne $sw -and ($sw -is [PSCustomObject])) { $selected = $sw; break }
            }
            if ($null -ne $selected) {
                $seenMon = @{}
                foreach ($mp in $selected.PSObject.Properties) {
                    $mk = $mp.Name
                    $mv = $mp.Value
                    if ($mk.Contains('/')) {
                        $baseMk = $mk.Split('/')[0]
                        if ($null -ne (Get-PropCI $selected $baseMk)) { continue }
                    }
                    $fileProp = if ($mv -is [PSCustomObject]) { $mv.PSObject.Properties['file'] } else { $null }
                    $fp = if ($fileProp) { [string]$fileProp.Value } else { '' }
                    if ([string]::IsNullOrWhiteSpace($fp)) { continue }
                    $fp = $fp.Replace('/', '\')
                    $dir = $null
                    if (Test-Path -LiteralPath $fp -PathType Leaf) { $dir = Split-Path -Parent $fp }
                    for ($up = 0; $up -lt 3 -and $dir; $up++) {
                        if (Test-Path -LiteralPath (Join-Path $dir 'project.json')) { break }
                        $parent = Split-Path -Parent $dir
                        if (-not $parent -or $parent.Length -lt 4 -or $parent -eq $dir) { break }
                        $dir = $parent
                    }
                    if ($dir -and (Test-Path -LiteralPath $dir)) {
                        $proj = Read-WeProject $dir
                        if ($proj.Found -and -not $seenMon.ContainsKey($mk)) {
                            $seenMon[$mk] = $true
                            $activeWps.Add([PSCustomObject]@{
                                MonitorKey    = $mk
                                Title         = $proj.Title
                                PreviewPath   = $proj.Preview
                                ProjectDir    = $dir
                                IsRunningNow  = $weRunning
                            })
                        }
                    }
                }
            }
        } catch { }
    }
}

# 主屏 Monitor0 排第一
$activeSorted = @($activeWps | Sort-Object @{ Expression = { if ($_.MonitorKey -eq 'Monitor0') { 0 } else { 1 } } }, MonitorKey)

$desktopWp = Get-RegStr 'HKCU:\Control Panel\Desktop' 'WallPaper'
$fallbackMsg = ''

if ($SimulateNoWe) {
    $weInstalled = $false
    $weRunning = $false
    $installDir = ''
    $workshopDirs = New-Object System.Collections.Generic.List[string]
    $workshopCount = 0
    $activeSorted = @()
    $fallbackMsg = '（模拟模式）未检测到 Wallpaper Engine：已干净回退到 Windows 桌面壁纸配色或默认主题，可使用本地图片 DIY。'
} elseif (-not $weInstalled) {
    $fallbackMsg = '未检测到本机已购买/安装 Wallpaper Engine：将自动回退到 Windows 桌面壁纸配色或默认主题；也可使用本地图片 DIY。'
} else {
    $fallbackMsg = '已检测到本机 Wallpaper Engine（前提：使用者本人已在 Steam 购买并拥有使用权）。仅读取本地静态预览图取色/作可选背景，不分发壁纸本体、不绕过付费。'
}

$result = [PSCustomObject]@{
    SimulatedNoWe   = [bool]$SimulateNoWe
    SteamInstalled  = [bool]$steamInstalled
    SteamLibraries  = @($libs)
    WeInstalled     = [bool]$weInstalled
    WeRunning       = [bool]$weRunning
    InstallDir      = $installDir
    WorkshopDirs    = @($workshopDirs)
    WorkshopCount   = [int]$workshopCount
    ActiveWallpapers = $activeSorted
    DesktopWallpaper = $desktopWp
    FallbackMessage = $fallbackMsg
}

if ($Json) {
    $result | ConvertTo-Json -Depth 6
} else {
    Write-Output "Steam 已安装: $($result.SteamInstalled)（共检测到 $($result.SteamLibraries.Count) 个库目录）"
    Write-Output "Wallpaper Engine 已安装: $($result.WeInstalled)（当前运行中: $($result.WeRunning)）"
    if ($result.WeInstalled) {
        Write-Output "安装目录: $($result.InstallDir)"
        Write-Output "已下载工坊壁纸项目数（含 project.json）: $($result.WorkshopCount)"
        Write-Output "当前选用壁纸（按屏幕）："
        foreach ($w in $result.ActiveWallpapers) {
            Write-Output ("  [{0}] {1}`n       预览图: {2}" -f $w.MonitorKey, $w.Title, $w.PreviewPath)
        }
    }
    Write-Output $result.FallbackMessage
}
