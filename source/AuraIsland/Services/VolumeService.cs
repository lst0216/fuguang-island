using System.Runtime.InteropServices;
using System.Text;

namespace AuraIsland.Services;

/// <summary>
/// 系统音量与静音（CoreAudio IAudioEndpointVolume 标准 COM 接口封装，托管引用全程存活，避免裸指针 GC 提前释放导致 AccessViolation）。
/// </summary>
public static class VolumeService
{
    private static readonly object Sync = new();
    private static float _lastKnownVolume = 50f;
    private static bool _lastKnownMute = false;

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IntPtr ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int _Slot3_RegisterControlChangeNotify();
        [PreserveSig] int _Slot4_UnregisterControlChangeNotify();
        [PreserveSig] int _Slot5_GetChannelCount();
        [PreserveSig] int _Slot6_SetMasterVolumeLevel();
        [PreserveSig] int _Slot7_GetMasterVolumeLevel();
        // 槽 8 SetMasterVolumeLevelScalar 在部分 Windows 音频驱动上会直接触发原生 AccessViolation，永久禁用，绝不调用！
        [PreserveSig] int _Slot8_DoNotCall_SetMasterVolumeLevelScalar();
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int _Slot10_SetChannelVolumeLevel();
        [PreserveSig] int _Slot11_GetChannelVolumeLevel();
        [PreserveSig] int _Slot12_SetChannelVolumeLevelScalar();
        [PreserveSig] int _Slot13_GetChannelVolumeLevelScalar();
        [PreserveSig] int SetMute(int bMute, IntPtr pEventContext);
        [PreserveSig] int GetMute(out int pbMute);
        [PreserveSig] int _Slot16_GetVolumeStepInfo();
        [PreserveSig] int VolumeStepUp(IntPtr pEventContext);
        [PreserveSig] int VolumeStepDown(IntPtr pEventContext);
    }

    private static IAudioEndpointVolume? OpenEndpoint(out IMMDeviceEnumerator? outEnum, out IMMDevice? outDevice)
    {
        outEnum = null;
        outDevice = null;
        try
        {
            var enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumeratorComObject();
            outEnum = enumerator;
            int hr = enumerator.GetDefaultAudioEndpoint(0 /* eRender */, 1 /* eMultimedia */, out IntPtr devPtr);
            if (hr != 0 || devPtr == IntPtr.Zero) return null;
            var device = (IMMDevice)Marshal.GetObjectForIUnknown(devPtr);
            outDevice = device;
            Marshal.Release(devPtr);
            Guid iid = new("5CDF2C82-841E-4546-9722-0CF74078229A");
            hr = device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out object epObj);
            if (hr != 0 || epObj == null) return null;
            return (IAudioEndpointVolume)epObj;
        }
        catch { return null; }
    }

    private static void ReleaseAll(IAudioEndpointVolume? epv, IMMDevice? dev, IMMDeviceEnumerator? en)
    {
        if (epv != null) { try { Marshal.ReleaseComObject(epv); } catch { } }
        if (dev != null) { try { Marshal.ReleaseComObject(dev); } catch { } }
        if (en != null) { try { Marshal.ReleaseComObject(en); } catch { } }
    }

    public static float GetVolumePercent()
    {
        lock (Sync)
        {
            IAudioEndpointVolume? epv = OpenEndpoint(out var en, out var dev);
            try
            {
                if (epv != null && epv.GetMasterVolumeLevelScalar(out float v) == 0)
                    _lastKnownVolume = Math.Clamp(v * 100f, 0f, 100f);
            }
            catch { }
            finally { ReleaseAll(epv, dev, en); }
            return _lastKnownVolume;
        }
    }

    public static bool GetMute()
    {
        lock (Sync)
        {
            IAudioEndpointVolume? epv = OpenEndpoint(out var en, out var dev);
            try
            {
                if (epv != null && epv.GetMute(out int m) == 0)
                    _lastKnownMute = m != 0;
            }
            catch { }
            finally { ReleaseAll(epv, dev, en); }
            return _lastKnownMute;
        }
    }

    /// <summary>
    /// 通过系统原生 VolumeStepUp / VolumeStepDown 步进逼近目标音量（避开部分声卡驱动中必崩的 SetMasterVolumeLevelScalar 浮点写接口）。
    /// 原生步进步幅通常为 2%，偏差控制在 ±1.2% 内即视为完成。
    /// </summary>
    public static void SetVolumePercent(float percent)
    {
        lock (Sync)
        {
            percent = Math.Clamp(percent, 0f, 100f);
            try
            {
                for (int iter = 0; iter < 45; iter++)
                {
                    IAudioEndpointVolume? epv = OpenEndpoint(out var en, out var dev);
                    try
                    {
                        if (epv == null) return;
                        epv.GetMute(out int muted);
                        if (muted != 0 && percent > 0.5f) { try { epv.SetMute(0, IntPtr.Zero); } catch { } }

                        epv.GetMasterVolumeLevelScalar(out float cur);
                        float curPercent = cur * 100f;
                        _lastKnownVolume = Math.Clamp(curPercent, 0f, 100f);
                        if (Math.Abs(curPercent - percent) <= 1.2f || percent <= 0.2f && curPercent < 1.5f)
                        {
                            _lastKnownVolume = curPercent;
                            return;
                        }
                        if (curPercent < percent) epv.VolumeStepUp(IntPtr.Zero);
                        else epv.VolumeStepDown(IntPtr.Zero);
                    }
                    finally { ReleaseAll(epv, dev, en); }
                    Thread.Sleep(20);
                }
            }
            catch { }
        }
    }

    public static void ToggleMute()
    {
        lock (Sync)
        {
            IAudioEndpointVolume? epv = OpenEndpoint(out var en, out var dev);
            try
            {
                if (epv == null) return;
                if (epv.GetMute(out int m) == 0)
                {
                    int next = m == 0 ? 1 : 0;
                    if (epv.SetMute(next, IntPtr.Zero) == 0) _lastKnownMute = next != 0;
                }
            }
            catch { }
            finally { ReleaseAll(epv, dev, en); }
        }
    }

    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    private const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_SHOWWINDOW = 0x0040;
    private static readonly IntPtr HWND_TOP = new(0);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);

    private static void ForceForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            IntPtr fg = GetForegroundWindow();
            uint curTid = GetCurrentThreadId();
            uint fgTid = GetWindowThreadProcessId(fg, out _);
            uint targetTid = GetWindowThreadProcessId(hwnd, out _);
            bool attached = false;
            try
            {
                if (curTid != fgTid && fgTid != 0) attached |= AttachThreadInput(curTid, fgTid, true);
                if (curTid != targetTid && targetTid != 0) attached |= AttachThreadInput(curTid, targetTid, true);
                if (IsIconic(hwnd)) ShowWindow(hwnd, 9); // SW_RESTORE
                ShowWindow(hwnd, 5); // SW_SHOW
                SetWindowPos(hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
                SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE);
                SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attached)
                {
                    if (curTid != fgTid && fgTid != 0) AttachThreadInput(curTid, fgTid, false);
                    if (curTid != targetTid && targetTid != 0) AttachThreadInput(curTid, targetTid, false);
                }
            }
        }
        catch { }
    }

    private static string WindowTitle(IntPtr h)
    {
        try
        {
            var sb = new StringBuilder(512);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString() ?? "";
        }
        catch { return ""; }
    }

    private static string WindowClass(IntPtr h)
    {
        try
        {
            var sb = new StringBuilder(128);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString() ?? "";
        }
        catch { return ""; }
    }

    private static bool IsSystemShellClass(string cls) =>
        cls.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("tooltips_class32", StringComparison.OrdinalIgnoreCase) ||
        cls.StartsWith("IME", StringComparison.OrdinalIgnoreCase) ||
        cls.Equals("CiceroUIWndFrame", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 最小化窗口的 GetWindowRect 会被系统改成 (-32000,-32000,199×34)，不能按普通尺寸阈值误杀；
    /// 否则浏览器最小化 / 挂后台后就找不到窗口句柄，视频小窗和字幕一起失效。
    /// </summary>
    private static bool IsJunkWindow(IntPtr h, string cls, int w, int hgt, bool iconic)
    {
        if (h == IntPtr.Zero) return true;
        if (IsSystemShellClass(cls)) return true;
        if (iconic)
        {
            // 最小化窗口保留真实类名（Chrome_WidgetWin_1 / MozillaWindowClass 等），只排除空类名
            return string.IsNullOrEmpty(cls);
        }
        return w < 140 || hgt < 90; // 托盘图标、输入法候选框、提示条等小窗
    }

    /// <summary>取窗口的正常尺寸（最小化时用 WINDOWPLACEMENT.rcNormalPosition，避免拿到 199×34 的占位值）。</summary>
    private static (int W, int H, bool Iconic) GetWindowBounds(IntPtr h)
    {
        bool iconic = IsIconic(h);
        if (iconic)
        {
            try
            {
                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (GetWindowPlacement(h, ref wp))
                {
                    int nw = Math.Max(0, wp.rcNormalPosition.Right - wp.rcNormalPosition.Left);
                    int nh = Math.Max(0, wp.rcNormalPosition.Bottom - wp.rcNormalPosition.Top);
                    if (nw > 100 && nh > 80) return (nw, nh, true);
                }
            }
            catch { }
            return (1280, 800, true);
        }
        GetWindowRect(h, out var r);
        return (Math.Max(0, r.Right - r.Left), Math.Max(0, r.Bottom - r.Top), false);
    }

    /// <summary>在指定进程的所有顶层窗口里挑最像主窗口的一个（支持最小化 / 托盘隐藏后的窗口）。</summary>
    private static IntPtr FindBestWindowForProcesses(string[] processNames, string[] titleKeys, string[]? softKeys = null)
    {
        var pids = new HashSet<uint>();
        uint selfPid = (uint)Environment.ProcessId;
        foreach (var name in processNames)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            try
            {
                foreach (var p in System.Diagnostics.Process.GetProcessesByName(name))
                {
                    try { if ((uint)p.Id != selfPid) pids.Add((uint)p.Id); } catch { }
                }
            }
            catch { }
        }
        if (pids.Count == 0) return IntPtr.Zero;

        IntPtr best = IntPtr.Zero;
        int bestScore = 0;
        EnumWindows((h, l) =>
        {
            try
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (!pids.Contains(pid)) return true;
                string cls = WindowClass(h);
                string title = WindowTitle(h);
                var (w, hgt, iconic) = GetWindowBounds(h);
                if (IsJunkWindow(h, cls, w, hgt, iconic)) return true;
                int score = Math.Min(w, 2560) / 12 + Math.Min(hgt, 1440) / 12;
                if (IsWindowVisible(h)) score += 500;
                if (iconic) score += 160;
                if (title.Length > 0) score += 60;
                foreach (var k in titleKeys)
                    if (!string.IsNullOrWhiteSpace(k) && title.Contains(k, StringComparison.OrdinalIgnoreCase)) score += 900;
                if (softKeys != null)
                    foreach (var k in softKeys)
                        if (!string.IsNullOrWhiteSpace(k) && title.Contains(k, StringComparison.OrdinalIgnoreCase)) score += 260;
                if (score > bestScore) { bestScore = score; best = h; }
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    /// <summary>按窗口标题兜底查找（有些应用把主窗口挂在别的进程或 UWP 宿主进程里）。</summary>
    private static IntPtr FindWindowByTitleKeys(string[] titleKeys)
    {
        var keys = titleKeys.Where(k => !string.IsNullOrWhiteSpace(k) && k.Length >= 2).ToArray();
        if (keys.Length == 0) return IntPtr.Zero;
        IntPtr best = IntPtr.Zero;
        int bestScore = 0;
        EnumWindows((h, l) =>
        {
            try
            {
                string title = WindowTitle(h);
                if (title.Length == 0) return true;
                int score = 0;
                foreach (var k in keys)
                    if (title.Contains(k, StringComparison.OrdinalIgnoreCase)) score = Math.Max(score, k.Length);
                if (score == 0) return true;
                string cls = WindowClass(h);
                var (w, hgt, iconic) = GetWindowBounds(h);
                if (IsJunkWindow(h, cls, w, hgt, iconic)) return true;
                score = score * 100 + (IsWindowVisible(h) ? 500 : 0) + Math.Min(w, 2560) / 12;
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == (uint)Environment.ProcessId) return true;
                if (score > bestScore) { bestScore = score; best = h; }
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    /// <summary>把指定进程的窗口（包括最小化或最小化到托盘后隐藏的窗口）恢复到前台。</summary>
    public static bool BringProcessToFront(string[] processNames, string[] titleKeys, string[]? softKeys = null)
    {
        try
        {
            IntPtr h = FindBestWindowForProcesses(processNames, titleKeys, softKeys);
            if (h == IntPtr.Zero) h = FindWindowByTitleKeys(softKeys != null && softKeys.Length > 0 ? softKeys : titleKeys);
            if (h == IntPtr.Zero) h = FindWindowByTitleKeys(titleKeys);
            if (h == IntPtr.Zero) return false;
            ForceForeground(h);
            return true;
        }
        catch { return false; }
    }

    /// <summary>点击消息提醒时回到微信 / QQ 等聊天窗口，方便直接回复。</summary>
    public static bool BringSenderToFront(string appName)
    {
        try
        {
            string s = appName ?? "";
            string[] procs, titles;
            if (s.Contains("企业微信") || s.Contains("WeCom", StringComparison.OrdinalIgnoreCase) || s.Contains("WXWork", StringComparison.OrdinalIgnoreCase))
            { procs = new[] { "WXWork", "WeCom" }; titles = new[] { "企业微信", "WeCom" }; }
            else if (s.Contains("微信") || s.Contains("WeChat", StringComparison.OrdinalIgnoreCase) || s.Contains("Weixin", StringComparison.OrdinalIgnoreCase))
            { procs = new[] { "Weixin", "WeChat", "WeChatAppEx" }; titles = new[] { "微信", "WeChat", "Weixin" }; }
            else if (s.Contains("TIM", StringComparison.OrdinalIgnoreCase))
            { procs = new[] { "TIM" }; titles = new[] { "TIM" }; }
            else if (s.Contains("QQ", StringComparison.OrdinalIgnoreCase))
            { procs = new[] { "QQ", "QQNT", "QQProtect" }; titles = new[] { "QQ" }; }
            else if (s.Contains("钉钉") || s.Contains("DingTalk", StringComparison.OrdinalIgnoreCase))
            { procs = new[] { "DingTalk" }; titles = new[] { "钉钉", "DingTalk" }; }
            else if (s.Contains("Telegram", StringComparison.OrdinalIgnoreCase))
            { procs = new[] { "Telegram" }; titles = new[] { "Telegram" }; }
            else if (s.Contains("飞书") || s.Contains("Lark", StringComparison.OrdinalIgnoreCase))
            { procs = new[] { "Feishu", "Lark" }; titles = new[] { "飞书", "Lark" }; }
            else if (s.Contains("酷狗", StringComparison.OrdinalIgnoreCase))
            { procs = new[] { "KuGou", "kgmusic" }; titles = new[] { "酷狗" }; }
            else if (s.Contains("网易", StringComparison.OrdinalIgnoreCase))
            { procs = new[] { "cloudmusic" }; titles = new[] { "网易云" }; }
            else if (s.Contains("Apple", StringComparison.OrdinalIgnoreCase))
            { procs = new[] { "AppleMusic", "iTunes" }; titles = new[] { "Apple Music", "音乐" }; }
            else
            { procs = Array.Empty<string>(); titles = new[] { s }; }

            return BringProcessToFront(procs, titles);
        }
        catch { return false; }
    }

    /// <summary>解析媒体来源（SMTC 的 SourceAppUserModelId）对应的进程与窗口标题关键词。</summary>
    private static (string[] Procs, string[] Titles, string[] Soft) MediaCandidateInfo(string sourceApp, string mediaTitle)
    {
        string s = (sourceApp ?? "").ToLowerInvariant();
        var titles = new List<string>();
        var procs = new List<string>();
        bool isBrowser = BrowserSupport.IsBrowserApp(sourceApp);
        if (isBrowser)
        {
            procs.AddRange(BrowserSupport.ProcessNames(sourceApp));
            titles.AddRange(BrowserSupport.TitleHints(sourceApp));
        }
        else if (s.Contains("applemusic") || s.Contains("apple.music") || s.Contains("itunes"))
        { procs.AddRange(new[] { "AppleMusic", "iTunes", "Music.UI" }); titles.AddRange(new[] { "Apple Music", "音乐" }); }
        else if (s.Contains("kugou") || s.Contains("kgmusic"))
        { procs.AddRange(new[] { "KuGou", "kgmusic", "KugouMusic" }); titles.AddRange(new[] { "酷狗" }); }
        else if (s.Contains("netease") || s.Contains("cloudmusic") || s.Contains("163"))
        { procs.AddRange(new[] { "cloudmusic" }); titles.AddRange(new[] { "网易云" }); }
        else if (s.Contains("qqmusic"))
        { procs.AddRange(new[] { "QQMusic" }); titles.AddRange(new[] { "QQ音乐" }); }
        else if (s.Contains("spotify")) { procs.AddRange(new[] { "Spotify" }); titles.AddRange(new[] { "Spotify" }); }
        else if (s.Contains("potplayer")) { procs.AddRange(new[] { "PotPlayerMini64", "PotPlayerMini" }); titles.AddRange(new[] { "PotPlayer" }); }
        else if (s.Contains("vlc")) { procs.AddRange(new[] { "vlc" }); titles.AddRange(new[] { "VLC" }); }
        else if (s.Contains("zunemusic") || s.Contains("music.ui")) { procs.AddRange(new[] { "Music.UI" }); titles.AddRange(new[] { "媒体播放器", "Media Player" }); }

        // 从媒体标题里提取 1~2 个可识别片段，用于多窗口时优先找到正在播放的那个
        var soft = new List<string>();
        string t = (mediaTitle ?? "").Trim();
        foreach (var sep in new[] { " - ", " – ", " — ", "|", "_" })
        {
            int idx = t.IndexOf(sep, StringComparison.Ordinal);
            if (idx > 1)
            {
                string part = t.Substring(0, idx).Trim();
                if (part.Length >= 2) { soft.Add(part.Length > 18 ? part.Substring(0, 18) : part); break; }
            }
        }
        if (t.Length >= 2)
        {
            string frag = t.Length > 14 ? t.Substring(0, 14) : t;
            soft.Add(frag);
        }
        // 浏览器类媒体优先按「正在播放的视频页面 / 常见视频站点」匹配标题
        if (isBrowser)
            soft.AddRange(titles);
        return (procs.ToArray(), titles.ToArray(), soft.Distinct().ToArray());
    }

    /// <summary>只查找正在播放的媒体窗口句柄，不激活窗口（供网页字幕 / 视频小窗抓帧使用）。</summary>
    public static IntPtr TryGetMediaWindowHandle(string sourceApp, string mediaTitle)
    {
        try
        {
            var (procs, titles, soft) = MediaCandidateInfo(sourceApp, mediaTitle);
            IntPtr h = FindBestWindowForProcesses(procs, titles, soft);
            if (h == IntPtr.Zero) h = FindWindowByTitleKeys(soft);
            if (h == IntPtr.Zero) h = FindWindowByTitleKeys(titles);
            return h;
        }
        catch { return IntPtr.Zero; }
    }

    /// <summary>跳回正在播放的媒体窗口（Edge B 站视频、Apple Music、酷狗等）。</summary>
    public static bool BringMediaSourceToFront(string sourceApp, string mediaTitle)
    {
        try
        {
            var (procs, titles, soft) = MediaCandidateInfo(sourceApp, mediaTitle);
            IntPtr h = FindBestWindowForProcesses(procs, titles, soft);
            if (h == IntPtr.Zero) h = FindWindowByTitleKeys(soft);
            if (h == IntPtr.Zero) h = FindWindowByTitleKeys(titles);
            if (h == IntPtr.Zero) return false;
            ForceForeground(h);
            return true;
        }
        catch { return false; }
    }
}
