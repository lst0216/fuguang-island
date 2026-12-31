using System.Runtime.InteropServices;
using System.Text;

namespace AuraIsland.Services;

/// <summary>
/// Wallpaper Engine 实时小壁纸抓帧服务：
/// 直接对 WE 正在渲染壁纸的画面窗口（嵌在 WorkerW/Progman 下的渲染子窗口）调用 PrintWindow(PW_RENDERFULLCONTENT)，
/// 再高质量缩小到 640x360 BGRA 双缓冲帧推送给灵动岛。
/// - 不含桌面图标、任务栏或其它软件窗口遮挡；
/// - 不截图落盘、不改动桌面壁纸本身、不占用额外的桌面区域；
/// - 常驻 GDI 对象，循环内零分配；灵动岛收起/隐藏时停止抓帧；
/// - 连续黑帧/抓帧失败时自动标记非实时，交由调用方回退到清晰静态预览（不模糊）。
/// </summary>
public sealed class WeLiveCaptureService : IDisposable
{
    // v1.4.1：输出帧不再写死 640×360 —— 旧版会把任意比例的壁纸画面强行压成 16:9，导致灵动岛里的小壁纸“偏大/偏小/变形”。
    // 现在始终按 Wallpaper Engine 渲染窗口的「真实宽高比」等比输出，并按形态自适应清晰度（胶囊轻量 / 展开清晰）。
    private const int FrameLongSideCompact = 448;   // 胶囊态：只要氛围，低负载
    private const int FrameLongSideDetail = 768;    // 展开态：约等于 524 DIP 岛宽在 125% 缩放下的物理像素，1:1 等效清晰

    private readonly object _stateLock = new();
    private readonly object _swapLock = new();
    private Thread? _worker;
    private volatile bool _disposed;
    private bool _active;
    private int _fps = 4;
    private bool _compactMode;

    private int _outW = 640, _outH = 360;   // 当前输出帧宽高（始终等于源画面真实宽高比的等比缩放）
    private int _outBmpW, _outBmpH;         // 输出 DIB 段当前尺寸
    private byte[] _bufA = new byte[640 * 360 * 4];
    private byte[] _bufB = new byte[640 * 360 * 4];

    private IntPtr _cachedHwnd = IntPtr.Zero;
    private DateTime _lastHwndScanUtc = DateTime.MinValue;
    private DateTime _lastGoodFrameUtc = DateTime.MinValue;
    private DateTime _lastWeLaunchTry = DateTime.MinValue;
    private int _blackStreak;
    private int _failStreak;

    // 常驻 GDI 资源
    private IntPtr _screenDc = IntPtr.Zero;
    private IntPtr _fullDc = IntPtr.Zero;
    private IntPtr _fullBmp = IntPtr.Zero;
    private IntPtr _fullOld = IntPtr.Zero;
    private int _fullW, _fullH;
    private IntPtr _outDc = IntPtr.Zero;
    private IntPtr _outBmp = IntPtr.Zero;
    private IntPtr _outOld = IntPtr.Zero;
    private IntPtr _outBits = IntPtr.Zero;

    /// <summary>参数为 BGRA 帧字节数组（长度 FrameWidth*FrameHeight*4），由后台线程回调。</summary>
    public event Action<byte[]>? FrameReady;

    public string StatusText { get; private set; } = "实时壁纸待机中";
    public string? WeInstallDirHint { get; set; }

    public bool IsLiveActive => (DateTime.UtcNow - _lastGoodFrameUtc).TotalSeconds < 2.0;
    public int LastCaptureCostMs { get; private set; }
    public IntPtr CurrentSourceHwnd => _cachedHwnd;
    /// <summary>当前输出帧宽（按源画面真实宽高比缩放，供灵动岛做 1:1 等效小壁纸布局）。</summary>
    public int FrameW => _outW;
    public int FrameH => _outH;

    public void SetActive(bool active, int fps = 4, bool compactMode = false)
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _fps = Math.Clamp(fps, 1, 10);
            _active = active;
            _compactMode = compactMode;
            if (_active && _worker == null)
            {
                _worker = new Thread(Loop) { IsBackground = true, Name = "AuraWeLiveCapture", Priority = ThreadPriority.BelowNormal };
                _worker.Start();
            }
        }
    }

    private void Loop()
    {
        while (!_disposed)
        {
            int effFps;
            bool run;
            lock (_stateLock)
            {
                run = _active;
                effFps = _compactMode ? Math.Max(1, Math.Min(2, _fps)) : _fps;
            }
            if (!run)
            {
                StatusText = "实时壁纸待机中";
                Thread.Sleep(380);
                continue;
            }

            // v1.4.1 低占用 · 游戏/全屏让路：前台是游戏或全屏画面时完全停抓（不 PrintWindow、不占 CPU/GPU），离开后自动续上
            if (CheckForegroundGameOrFullscreen() != "")
            {
                StatusText = "检测到游戏/全屏前台，实时小壁纸已自动暂停";
                Thread.Sleep(900);
                continue;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                CaptureOne();
            }
            catch (Exception ex)
            {
                _failStreak++;
                StatusText = "抓帧异常，回退清晰静态预览";
                if (_failStreak % 20 == 1) Log.Write("WE 实时抓帧异常: " + ex.Message);
            }
            sw.Stop();
            LastCaptureCostMs = (int)sw.ElapsedMilliseconds;
            int interval = Math.Max(40, 1000 / effFps - (int)sw.ElapsedMilliseconds);
            Thread.Sleep(interval);
        }
        ReleaseGdi();
    }

    private void CaptureOne()
    {
        if (!IsWindow(_cachedHwnd) || (DateTime.UtcNow - _lastHwndScanUtc).TotalSeconds > 3.0)
        {
            IntPtr fresh = FindWeRenderWindow();
            _lastHwndScanUtc = DateTime.UtcNow;
            if (fresh != _cachedHwnd)
            {
                _cachedHwnd = fresh;
                _blackStreak = 0;
                _failStreak = 0;
            }
        }

        if (_cachedHwnd == IntPtr.Zero || !IsWindow(_cachedHwnd))
        {
            TryAutoStartWeOnce();
            StatusText = "未找到 Wallpaper Engine 动态画面，显示清晰静态预览";
            Thread.Sleep(900);
            return;
        }

        if (!GetWindowRect(_cachedHwnd, out var rc)) return;
        int srcW = rc.Right - rc.Left;
        int srcH = rc.Bottom - rc.Top;
        if (srcW < 100 || srcH < 100)
        {
            _cachedHwnd = IntPtr.Zero;
            return;
        }

        // 输出帧按「源窗口真实宽高比」等比缩放（不再压成 16:9），横屏 / 竖屏 / 带鱼屏 / 4:3 都按原来的比例还原
        var (ow, oh) = ComputeFrameSize(srcW, srcH, _compactMode);
        if (ow != _outW || oh != _outH) ApplyFrameSize(ow, oh);

        if (!EnsureGdi(srcW, srcH)) return;

        // PW_RENDERFULLCONTENT = 2：实测可抓到 WE 渲染内容（flag=0 会黑屏）
        bool ok = PrintWindow(_cachedHwnd, _fullDc, 2);
        if (!ok) ok = PrintWindow(_cachedHwnd, _fullDc, 1);
        if (!ok)
        {
            _failStreak++;
            if (_failStreak >= 4)
            {
                StatusText = "壁纸画面暂时无法读取，已切清晰静态预览";
                _lastGoodFrameUtc = DateTime.MinValue;
                _cachedHwnd = IntPtr.Zero;
                _failStreak = 0;
            }
            return;
        }
        _failStreak = 0;

        SetStretchBltMode(_outDc, 4 /* HALFTONE */);
        SetBrushOrgEx(_outDc, 0, 0, IntPtr.Zero);
        StretchBlt(_outDc, 0, 0, _outW, _outH, _fullDc, 0, 0, srcW, srcH, 0x00CC0020 /* SRCCOPY */);

        byte[] writeBuf;
        byte[] publishBuf;
        lock (_swapLock)
        {
            // _bufA 作为待写入缓冲，交换后 _bufB 为发布缓冲；采用显式双槽轮换保证无分配
            writeBuf = _bufA;
            Marshal.Copy(_outBits, writeBuf, 0, writeBuf.Length);
            // 关键修复：GDI DIB 的 alpha 字节默认全为 0，写入 Bgra32 位图前必须置为 255，否则实时壁纸 100% 透明不可见！
            for (int ai = 3; ai < writeBuf.Length; ai += 4) writeBuf[ai] = 255;
        }

        // 黑帧采样检测（约每 64 像素采 1 个像素）
        long sum = 0; int cnt = 0;
        int totalPx = _outW * _outH;
        for (int p = 0; p < totalPx; p += 64)
        {
            int i = p * 4;
            sum += writeBuf[i] + writeBuf[i + 1] + writeBuf[i + 2];
            cnt++;
        }
        double mean = cnt > 0 ? sum / (3.0 * cnt) : 0;
        if (mean < 3.2)
        {
            _blackStreak++;
            if (_blackStreak >= 5)
            {
                StatusText = "壁纸当前无有效画面，显示清晰静态预览";
                _lastGoodFrameUtc = DateTime.MinValue;
            }
            return;
        }
        _blackStreak = 0;

        // 双缓冲发布：交换 _bufA 与 _bufB，把写完的旧 _bufA 引用交给 UI，后台下一帧写另一个，零 GC 分配
        lock (_swapLock)
        {
            publishBuf = _bufA;
            _bufA = _bufB;
            _bufB = publishBuf;
        }
        _lastGoodFrameUtc = DateTime.UtcNow;
        StatusText = $"实时壁纸 1:1 已连接 · {( _compactMode ? Math.Max(1, Math.Min(2, _fps)) : _fps) }fps · {_outW}×{_outH}";
        try { FrameReady?.Invoke(publishBuf); } catch { }
    }

    // ================= v1.4.1：游戏 / 全屏前台自动让路（低占用，不拖累游戏帧率） =================
    private DateTime _fgGuardAt = DateTime.MinValue;
    private string _fgGuardWhy = "";
    private uint _fgExePid;
    private string _fgExePath = "";
    private DateTime _fgExeAt = DateTime.MinValue;

    private string CheckForegroundGameOrFullscreen()
    {
        try
        {
            var now = DateTime.UtcNow;
            if ((now - _fgGuardAt).TotalMilliseconds < 1500) return _fgGuardWhy;
            _fgGuardAt = now;
            _fgGuardWhy = DetectForegroundGameOrFullscreen();
            return _fgGuardWhy;
        }
        catch { _fgGuardAt = DateTime.UtcNow; _fgGuardWhy = ""; return ""; }
    }

    /// <summary>前台是游戏进程 / 游戏引擎窗口 / Steam·Epic·Xbox 游戏库程序 / 覆盖全屏画面时返回非空；仅做只读检测，1.5 秒最多一次。</summary>
    private string DetectForegroundGameOrFullscreen()
    {
        IntPtr hFg = GetForegroundWindow();
        if (hFg == IntPtr.Zero) return "";
        GetWindowThreadProcessId(hFg, out int pid);
        if (pid <= 0) return "";
        string proc = "";
        try { proc = (System.Diagnostics.Process.GetProcessById(pid).ProcessName ?? "").ToLowerInvariant(); } catch { }
        if (proc.Length == 0) return "";
        if (proc is "lockapp") return "lockscreen";
        if (proc is "explorer" or "shellexperiencehost" or "searchhost" or "searchapp" or "applicationframehost" or "textinputhost" or "progman" or "startmenuexperiencehost")
            return "";
        if (proc.StartsWith("auraisland", StringComparison.Ordinal)) return "";

        var cbuf = new StringBuilder(128);
        GetClassName(hFg, cbuf, cbuf.Capacity);
        string cls = cbuf.ToString();
        if (cls is "UnityWndClass" or "UnrealWindow" or "LaunchUnrealUWindowsClient") return "game:" + proc;

        bool storeLauncher = proc is "steam" or "steamwebhelper" or "uplay" or "ubisoftconnect" or "upc" or "epicgameslauncher" or "battle.net" or "wegame" or "riotclient";
        if (!storeLauncher)
        {
            if (proc is "cs2" or "csgo" or "dota2" or "valorant" or "valorant-win64-shipping" or "genshinimpact" or "yuanshen" or "starrail" or "zenlesszonezero" or "wutheringwaves" or "pubg" or "tslgame" or "league of legends" or "leagueclient"
                or "r5apex" or "overwatch" or "cyberpunk2077" or "gta5" or "gta5_enhanced" or "rdr2" or "eldenring" or "forzahorizon5" or "forzahorizon4"
                || proc.EndsWith("-win64-shipping", StringComparison.Ordinal)
                || proc.StartsWith("f1_", StringComparison.Ordinal)
                || proc.StartsWith("forza", StringComparison.Ordinal)
                || proc.StartsWith("dirtrally", StringComparison.Ordinal))
                return "game:" + proc;

            string exe = GetExePathCached(pid);
            if (exe.Length > 0 && (exe.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase)
                || exe.Contains(@"\epic games\", StringComparison.OrdinalIgnoreCase)
                || exe.Contains(@"\xboxgames\", StringComparison.OrdinalIgnoreCase)))
                return "game:" + proc;
        }

        // 全屏覆盖检测（≥98.5% 显示器）：无边框全屏游戏 / 全屏视频 / F11 全屏
        if (GetWindowRect(hFg, out var rc) && (rc.Right - rc.Left) > 200 && (rc.Bottom - rc.Top) > 200)
        {
            IntPtr mon = MonitorFromWindow(hFg, 2);
            if (mon != IntPtr.Zero)
            {
                var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(mon, ref mi))
                {
                    double w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
                    double mw = mi.rcMonitor.Right - mi.rcMonitor.Left, mh = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                    if (mw > 0 && mh > 0 && w >= mw * 0.985 && h >= mh * 0.985) return "fullscreen:" + proc;
                }
            }
        }
        return "";
    }

    private string GetExePathCached(int pid)
    {
        if (_fgExePid == (uint)pid && (DateTime.UtcNow - _fgExeAt).TotalSeconds < 5) return _fgExePath;
        string p = "";
        try { p = System.Diagnostics.Process.GetProcessById(pid).MainModule?.FileName ?? ""; } catch { }
        _fgExePid = (uint)pid; _fgExePath = p; _fgExeAt = DateTime.UtcNow;
        return p;
    }

    private void TryAutoStartWeOnce()
    {
        if ((DateTime.UtcNow - _lastWeLaunchTry).TotalSeconds < 35) return;
        _lastWeLaunchTry = DateTime.UtcNow;
        try
        {
            string dir = WeInstallDirHint ?? "";
            string exe = "";
            if (!string.IsNullOrWhiteSpace(dir))
            {
                string cand = System.IO.Path.Combine(dir, "wallpaper64.exe");
                if (System.IO.File.Exists(cand)) exe = cand;
            }
            if (exe == "" && System.IO.File.Exists(@"D:\steam\steamapps\common\wallpaper_engine\wallpaper64.exe"))
                exe = @"D:\steam\steamapps\common\wallpaper_engine\wallpaper64.exe";
            if (exe == "" && System.IO.File.Exists(@"C:\Program Files (x86)\Steam\steamapps\common\wallpaper_engine\wallpaper64.exe"))
                exe = @"C:\Program Files (x86)\Steam\steamapps\common\wallpaper_engine\wallpaper64.exe";
            if (exe != "" && !IsProcessRunning("wallpaper64") && !IsProcessRunning("wallpaper32"))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "-silent") { UseShellExecute = true, WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden });
                StatusText = "正在唤醒 Wallpaper Engine…";
            }
        }
        catch { }
    }

    private static bool IsProcessRunning(string name)
    {
        try { return System.Diagnostics.Process.GetProcessesByName(name).Length > 0; } catch { return false; }
    }

        /// <summary>按源画面真实宽高比计算输出帧尺寸（保持 16:9 / 16:10 / 21:9 / 4:3 / 9:16 等比例不变形；胶囊态与展开态清晰度分级）。</summary>
    public static (int W, int H) ComputeFrameSize(int srcW, int srcH, bool compact)
    {
        if (srcW < 2 || srcH < 2) return (640, 360);
        int longSide = compact ? FrameLongSideCompact : FrameLongSideDetail;
        double sc = Math.Min(1.0, longSide / (double)Math.Max(srcW, srcH));
        int w = Math.Max(2, (int)Math.Round(srcW * sc / 2.0) * 2);
        int h = Math.Max(2, (int)Math.Round(srcH * sc / 2.0) * 2);
        return (w, h);
    }

    private void ApplyFrameSize(int w, int h)
    {
        lock (_swapLock)
        {
            _outW = w; _outH = h;
            _bufA = new byte[w * h * 4];
            _bufB = new byte[w * h * 4];
        }
        // 输出 DIB 段尺寸与 _outW/_outH 不一致时，EnsureGdi 会自动重建（见其中 _outBmpW/_outBmpH 判断）
    }

    private bool EnsureGdi(int srcW, int srcH)
    {
        if (_fullDc != IntPtr.Zero && _outDc != IntPtr.Zero && _fullW == srcW && _fullH == srcH && _outBmpW == _outW && _outBmpH == _outH) return true;
        ReleaseGdi();
        try
        {
            _screenDc = GetDC(IntPtr.Zero);
            if (_screenDc == IntPtr.Zero) return false;

            _fullDc = CreateCompatibleDC(_screenDc);
            _fullBmp = CreateCompatibleBitmap(_screenDc, srcW, srcH);
            if (_fullDc == IntPtr.Zero || _fullBmp == IntPtr.Zero) { ReleaseGdi(); return false; }
            _fullOld = SelectObject(_fullDc, _fullBmp);
            _fullW = srcW; _fullH = srcH;

            _outDc = CreateCompatibleDC(_screenDc);
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = _outW,
                    biHeight = -_outH, // 负数：自上而下存储，行序与 WPF WriteableBitmap 一致
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                }
            };
            _outBmp = CreateDIBSection(_outDc, ref bmi, 0, out _outBits, IntPtr.Zero, 0);
            if (_outDc == IntPtr.Zero || _outBmp == IntPtr.Zero || _outBits == IntPtr.Zero) { ReleaseGdi(); return false; }
            _outOld = SelectObject(_outDc, _outBmp);
            _outBmpW = _outW; _outBmpH = _outH;
            return true;
        }
        catch
        {
            ReleaseGdi();
            return false;
        }
    }

    private void ReleaseGdi()
    {
        try
        {
            if (_outDc != IntPtr.Zero) { if (_outOld != IntPtr.Zero) SelectObject(_outDc, _outOld); _outOld = IntPtr.Zero; }
            if (_fullDc != IntPtr.Zero) { if (_fullOld != IntPtr.Zero) SelectObject(_fullDc, _fullOld); _fullOld = IntPtr.Zero; }
            if (_outBmp != IntPtr.Zero) { DeleteObject(_outBmp); _outBmp = IntPtr.Zero; }
            if (_fullBmp != IntPtr.Zero) { DeleteObject(_fullBmp); _fullBmp = IntPtr.Zero; }
            if (_outDc != IntPtr.Zero) { DeleteDC(_outDc); _outDc = IntPtr.Zero; }
            if (_fullDc != IntPtr.Zero) { DeleteDC(_fullDc); _fullDc = IntPtr.Zero; }
            if (_screenDc != IntPtr.Zero) { ReleaseDC(IntPtr.Zero, _screenDc); _screenDc = IntPtr.Zero; }
        }
        catch { }
        _fullW = _fullH = 0;
        _outBmpW = _outBmpH = 0;
        _outBits = IntPtr.Zero;
    }

    public static IntPtr FindWeRenderWindow()
    {
        IntPtr bestChild = IntPtr.Zero, bestTop = IntPtr.Zero;
        long bestChildArea = 0, bestTopArea = 0;
        var procCache = new Dictionary<int, string>();

        string ProcName(int pid)
        {
            if (procCache.TryGetValue(pid, out var n)) return n;
            try { n = System.Diagnostics.Process.GetProcessById(pid).ProcessName ?? ""; } catch { n = ""; }
            procCache[pid] = n;
            return n;
        }

        bool Consider(IntPtr h, bool isChild)
        {
            if (!IsWindowVisible(h)) return true;
            GetWindowThreadProcessId(h, out int pid);
            string pn = ProcName(pid);
            if (!pn.StartsWith("wallpaper", StringComparison.OrdinalIgnoreCase)) return true;

            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls.StartsWith("WPETrayWindow", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("WPEEventWindow", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("IME", StringComparison.OrdinalIgnoreCase) ||
                cls.StartsWith("MSCTFIME", StringComparison.OrdinalIgnoreCase)) return true;
            if (!isChild && (cls.Contains("Editor", StringComparison.OrdinalIgnoreCase) || cls.Contains("Splash", StringComparison.OrdinalIgnoreCase))) return true;

            if (!GetWindowRect(h, out var rc)) return true;
            int w = rc.Right - rc.Left, ht = rc.Bottom - rc.Top;
            if (w < 320 || ht < 200) return true;
            long area = (long)w * ht;
            if (isChild)
            {
                if (area > bestChildArea) { bestChildArea = area; bestChild = h; }
            }
            else
            {
                // 非子窗口时要求尺寸接近全屏，避免抓到 WE 预览缩略图窗口
                if (w >= 1280 && ht >= 700 && area > bestTopArea) { bestTopArea = area; bestTop = h; }
            }
            return true;
        }

        // 1) 找桌面顶层 WorkerW / Progman 下的子窗口（WE 主渲染层挂在这里）
        EnumWindows((top, _) =>
        {
            var clsSb = new StringBuilder(64);
            GetClassName(top, clsSb, clsSb.Capacity);
            string tc = clsSb.ToString();
            if (tc == "WorkerW" || tc == "Progman")
            {
                EnumChildWindows(top, (ch, _) =>
                {
                    // 必须真的是嵌套在 WorkerW/Progman 下的子窗口（GetParent 非零）
                    if (GetParent(ch) != IntPtr.Zero) Consider(ch, true);
                    return true;
                }, IntPtr.Zero);
            }
            return true;
        }, IntPtr.Zero);

        if (bestChild != IntPtr.Zero) return bestChild;

        // 2) 兼容个别 WE 版本未 reparent 到 WorkerW 的顶层全屏渲染窗口
        EnumWindows((top, _) => Consider(top, false), IntPtr.Zero);
        return bestTop;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_stateLock) _active = false;
        try { if (_worker != null && _worker.IsAlive) _worker.Join(1500); } catch { }
        ReleaseGdi();
    }

    // ================= Win32 / GDI =================
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public uint cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public uint[] bmiColors;
        public BITMAPINFO() { bmiHeader = new BITMAPINFOHEADER(); bmiColors = new uint[4]; }
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr hdc, int iStretchMode);
    [DllImport("gdi32.dll")] private static extern bool SetBrushOrgEx(IntPtr hdc, int nXOrg, int nYOrg, IntPtr lppt);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int wSrc, int hSrc, uint rop);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
}
