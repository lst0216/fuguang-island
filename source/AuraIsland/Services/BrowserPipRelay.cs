using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;

namespace AuraIsland.Services;

/// <summary>
/// 浏览器后台实时画面中继：
/// Chromium 在浏览器主窗口最小化或被其它窗口完全遮挡时会停止合成视频层（WGC/PrintWindow 都只能拿到黑帧），
/// 但浏览器原生的「画中画」小窗口不受此限制，会持续出实时帧。
/// 这里在确实拿不到主窗口画面时，通过无障碍树触发网页播放器的「画中画 / 小窗播放」按钮，
/// 找到这个原生画中画窗口，把它去置顶、沉到所有窗口最底层，再缩放到浮光岛小窗的视频区域正后方（仅尺寸对齐，不显示出来），
/// 让 WGC 从它抓帧；收起小窗/回到浏览器/退出时关闭画中画，让视频回到网页里。
/// 全程只在用户已打开的视频上操作：不打开网页、不录音、不上传，也不读取或修改视频内容。
/// </summary>
public static class BrowserPipRelay
{
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT lpwndpl);
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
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

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOPMOST = 0x8;
    private const int HWND_TOPMOST = -1;
    private const uint HWND_BOTTOM = 1;
    private const int SW_SHOWNOACTIVATE = 4;
    private const int SW_MINIMIZE = 6;
    private const uint SWP_NOSIZE = 0x1;
    private const uint SWP_NOMOVE = 0x2;
    private const uint SWP_NOACTIVATE = 0x10;
    private const uint SWP_NOOWNERZORDER = 0x200;
    private const uint WM_CLOSE = 0x10;
    private const uint GA_ROOTOWNER = 3;

    private static readonly object Gate = new();
    private static IntPtr _mainHwnd;
    private static IntPtr _pipHwnd;
    private static IntPtr _hostHwnd; // 浮光岛主窗口 / 独立小窗：置于置顶的画中画之上，保证用户看到的是浮光岛 UI 而非浏览器小窗
    private static int _padL, _padT, _padR, _padB;
    private static long _lastAttemptTicks;
    private static long _lastFailLogTicks;
    private static bool _busy;
    private static long _lastHostRaiseTicks;
    private static int _lastAlignX = int.MinValue, _lastAlignY = int.MinValue, _lastAlignW, _lastAlignH;
    private static long _lastClampLogTicks;

    private static bool IsPipButtonName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string n = name.Trim();
        if (n.StartsWith("退出", StringComparison.OrdinalIgnoreCase) || n.StartsWith("exit", StringComparison.OrdinalIgnoreCase)) return false;
        if (n.Equals("画中画", StringComparison.OrdinalIgnoreCase) || n.Equals("画中画模式", StringComparison.OrdinalIgnoreCase) ||
            n.Equals("小窗播放", StringComparison.OrdinalIgnoreCase) || n.Equals("小窗", StringComparison.OrdinalIgnoreCase) ||
            n.Equals("迷你播放器", StringComparison.OrdinalIgnoreCase) || n.Equals("Picture in picture", StringComparison.OrdinalIgnoreCase) ||
            n.Equals("Picture-in-Picture", StringComparison.OrdinalIgnoreCase) || n.Equals("Mini player", StringComparison.OrdinalIgnoreCase) ||
            n.Equals("Enter Picture in picture", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool LooksLikePipChrome(IntPtr hwnd)
    {
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return false;
            var btns = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            foreach (AutomationElement b in btns)
            {
                string n = "";
                try { n = b.Current.Name ?? ""; } catch { continue; }
                if (n.Contains("返回到标签", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("返回标签", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("Back to tab", StringComparison.OrdinalIgnoreCase) ||
                    n.Contains("Back to Tab", StringComparison.OrdinalIgnoreCase) ||
                    n.StartsWith("退出画中画", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static List<IntPtr> ListWindowPidWindows(uint pid)
    {
        var list = new List<IntPtr>();
        try
        {
            EnumWindows((h, _) =>
            {
                try
                {
                    GetWindowThreadProcessId(h, out uint p);
                    if (p == pid) list.Add(h);
                }
                catch { }
                return true;
            }, IntPtr.Zero);
        }
        catch { }
        return list;
    }

    private static IntPtr FindPipWindow(uint pid, IntPtr mainHwnd, HashSet<IntPtr>? exclude, int attempts = 1, int sleepMs = 0)
    {
        for (int i = 0; i < attempts; i++)
        {
            foreach (var h in ListWindowPidWindows(pid))
            {
                if (h == mainHwnd || (exclude != null && exclude.Contains(h))) continue;
                if (!IsWindow(h) || !IsWindowVisible(h) || IsIconic(h)) continue;
                if (!GetWindowRect(h, out var r)) continue;
                int w = r.Right - r.Left, ht = r.Bottom - r.Top;
                if (w < 180 || ht < 120 || w > 1280 || ht > 900) continue;
                var cls = new StringBuilder(96);
                GetClassName(h, cls, cls.Capacity);
                string cn = cls.ToString();
                if (!cn.Contains("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase) && !cn.Contains("MozillaWindowClass", StringComparison.OrdinalIgnoreCase) && !cn.Contains("ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (LooksLikePipChrome(h)) return h;
                // 新弹出的画中画窗口：先记录候选，若整轮都没有带「返回到标签页」按钮的，再用首个新窗口兜底
                if (exclude != null && !exclude.Contains(h))
                {
                    // 暂存到 exclude 的临时标记不现实；返回后由调用方验证，这里直接返回首个新窗口
                    return h;
                }
            }
            if (i < attempts - 1) Thread.Sleep(sleepMs);
        }
        return IntPtr.Zero;
    }

    private static bool InvokePipButton(IntPtr mainHwnd)
    {
        try
        {
            var root = AutomationElement.FromHandle(mainHwnd);
            if (root == null) return false;
            var btns = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            AutomationElement? fallback = null;
            foreach (AutomationElement b in btns)
            {
                string name;
                bool off;
                try { name = (b.Current.Name ?? "").Trim(); off = b.Current.IsOffscreen; } catch { continue; }
                if (!IsPipButtonName(name)) continue;
                if (!off)
                {
                    if (TryInvoke(b)) return true;
                }
                else fallback ??= b;
            }
            if (fallback != null && TryInvoke(fallback)) return true;
        }
        catch (Exception ex)
        {
            LogThrottle("触发画中画按钮异常：" + ex.GetType().Name + " " + ex.Message);
        }
        return false;
    }

    private static bool TryInvoke(AutomationElement el)
    {
        try
        {
            if (el.TryGetCurrentPattern(InvokePattern.Pattern, out object? p) && p is InvokePattern inv)
            {
                inv.Invoke();
                return true;
            }
        }
        catch { }
        return false;
    }

    private static void LogThrottle(string msg, int ms = 6000)
    {
        long now = Environment.TickCount64;
        if (now - _lastFailLogTicks < ms) return;
        _lastFailLogTicks = now;
        try { Log.Write("画中画中继：" + msg); } catch { }
    }

    private static void MeasurePads(IntPtr pip, out int pl, out int pt, out int pr, out int pb)
    {
        pl = pt = pr = pb = 0;
        try
        {
            if (!GetWindowRect(pip, out var wr)) return;
            int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
            if (ww < 60 || wh < 60) return;
            var root = AutomationElement.FromHandle(pip);
            if (root != null)
            {
                var all = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsContentElementProperty, true));
                Rect best = Rect.Empty;
                double bestArea = 0;
                foreach (AutomationElement e in all)
                {
                    try
                    {
                        var ct = e.Current.ControlType;
                        if (ct != ControlType.Pane && ct != ControlType.Image && ct != ControlType.Document) continue;
                        var r = e.Current.BoundingRectangle;
                        if (r.IsEmpty || double.IsInfinity(r.Width) || r.Width < ww * 0.55 || r.Height < wh * 0.30 || r.Height > wh * 0.935) continue;
                        int l = (int)Math.Round(r.Left - wr.Left);
                        int t = (int)Math.Round(r.Top - wr.Top);
                        int rr = (int)Math.Round(wr.Right - r.Right);
                        int bb = (int)Math.Round(wr.Bottom - r.Bottom);
                        if (l < -2 || t < -2 || rr < -2 || bb < -2) continue;
                        if (l > ww * 0.12 || t > wh * 0.28 || rr > ww * 0.12 || bb > wh * 0.12) continue;
                        double area = r.Width * r.Height;
                        if (area > bestArea) { bestArea = area; best = r; }
                    }
                    catch { }
                }
                if (!best.IsEmpty)
                {
                    pl = (int)Math.Round(best.Left - wr.Left);
                    pt = (int)Math.Round(best.Top - wr.Top);
                    pr = (int)Math.Round(wr.Right - best.Right);
                    pb = (int)Math.Round(wr.Bottom - best.Bottom);
                    if (pl >= 0 && pt >= 8 && pr >= 0 && pb >= 0 && pl + pr < ww * 0.2 && pt + pb < wh * 0.3)
                        return;
                }
            }
        }
        catch { }
        // 兜底：按 DPI 估算 Chromium 画中画窗口边距（125% 实测：左 7 / 上 34 / 右 6 / 下 6 DIP）
        double s = 1.0;
        try { uint dpi = GetDpiForWindow(pip); if (dpi >= 48) s = dpi / 96.0; } catch { }
        pl = (int)Math.Round(7 * s);
        pt = (int)Math.Round(34 * s);
        pr = (int)Math.Round(6 * s);
        pb = (int)Math.Round(6 * s);
    }

    private static bool FrameHasPicture(byte[] buf)
    {
        try
        {
            int pixels = buf.Length / 4;
            if (pixels <= 0) return false;
            int step = Math.Max(1, pixels / 480);
            double sum = 0, sum2 = 0; int n = 0;
            for (int i = 0; i < pixels; i += step)
            {
                int o = i * 4;
                double lum = (buf[o] + buf[o + 1] + buf[o + 2]) / 3.0;
                sum += lum; sum2 += lum * lum; n++;
            }
            if (n == 0) return false;
            double mean = sum / n;
            double std = Math.Sqrt(Math.Max(0, sum2 / n - mean * mean));
            // 真实视频画面有明暗纹理；画中画加载中/未合成时是纯黑(9,14,18)或纯蓝灰(57,75,90)
            return mean > 12 && std >= 9;
        }
        catch { return false; }
    }

    /// <summary>
    /// 画中画刚出现时页面正在加载/交接视频，前一两秒可能只是纯色占位。
    /// 在浏览器仍可见时用临时 WGC 会话轮询，确认画中画真正出画面（有明暗纹理）后再把它沉底并最小化浏览器；
    /// 否则一旦提前把页面和画中画都藏起来，Chromium 就不会再为该画中画合成视频帧（只剩纯色/黑帧）。
    /// </summary>
    private static bool WaitForPipPicture(IntPtr pip, int timeoutMs)
    {
        try
        {
            using var probe = new WgcWindowCapture();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (!IsWindow(pip)) return false;
                if (GetWindowRect(pip, out var wr))
                {
                    int w = wr.Right - wr.Left, h = wr.Bottom - wr.Top;
                    if (w >= 180 && h >= 120)
                    {
                        var rect = new System.Drawing.Rectangle(wr.Left, wr.Top, w, h);
                        if (probe.TryCapture(pip, rect, null, 160, 90, out var buf) && buf.Length == 160 * 90 * 4 && FrameHasPicture(buf))
                            return true;
                    }
                }
                Thread.Sleep(160);
            }
        }
        catch { }
        return false;
    }

    private static bool Adopt(IntPtr mainHwnd, IntPtr pip, string how)
    {
        try { GetWindowRect(pip, out var wr); } catch { return false; }
        MeasurePads(pip, out int pl, out int pt, out int pr, out int pb);
        try
        {
            // Chromium 会把被其它窗口完全遮挡的画中画视为不可见并暂停合成（WGC 只剩纯色/黑帧）。
            // 所以画中画必须保持置顶（压过普通窗口），再由浮光岛的置顶主窗口/小窗压在它上面（见 RaiseHostAbovePip），
            // 既让 Chromium 认为它「可见」而持续出实时帧，又不会把浏览器自带的小窗 UI 露给用户。
            long ex = GetWindowLongPtr(pip, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_TOPMOST) == 0)
                SetWindowLongPtr(pip, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TOPMOST));
            SetWindowPos(pip, new IntPtr(HWND_TOPMOST), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }
        catch { }
        lock (Gate)
        {
            _mainHwnd = mainHwnd;
            _pipHwnd = pip;
            _padL = pl; _padT = pt; _padR = pr; _padB = pb;
            _lastAlignX = int.MinValue;
        }
        LogThrottle($"已接管浏览器画中画（{how}，hwnd={pip}，视频边距 L{pl}/T{pt}/R{pr}/B{pb}）", 1);
        return true;
    }

    /// <summary>获取当前为 mainHwnd 服务的画中画来源；返回 false 表示当前没有可用中继。</summary>
    public static bool TryGetSource(IntPtr mainHwnd, out IntPtr pipHwnd, out Int32Rect videoRect)
    {
        pipHwnd = IntPtr.Zero; videoRect = default;
        lock (Gate)
        {
            if (_mainHwnd == IntPtr.Zero || mainHwnd == IntPtr.Zero || _mainHwnd != mainHwnd) return false;
            if (_pipHwnd == IntPtr.Zero || !IsWindow(_pipHwnd))
            {
                _pipHwnd = IntPtr.Zero; _mainHwnd = IntPtr.Zero;
                return false;
            }
            if (!GetWindowRect(_pipHwnd, out var wr)) return false;
            int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
            int vx = wr.Left + _padL, vy = wr.Top + _padT;
            int vw = ww - _padL - _padR, vh = wh - _padT - _padB;
            if (vw < 80 || vh < 60) return false;
            pipHwnd = _pipHwnd;
            videoRect = new Int32Rect(vx, vy, vw, vh);
            return true;
        }
    }

    public static bool IsActiveFor(IntPtr mainHwnd)
    {
        lock (Gate) return _mainHwnd != IntPtr.Zero && _mainHwnd == mainHwnd && _pipHwnd != IntPtr.Zero && IsWindow(_pipHwnd);
    }

    public static bool AnyActive
    {
        get { lock (Gate) return _pipHwnd != IntPtr.Zero && IsWindow(_pipHwnd); }
    }

    /// <summary>浏览器主窗口（或其弹出的窗口）回到前台：播放器可以重新在网页里渲染，应退出中继。</summary>
    public static bool IsBrowserForeground(IntPtr mainHwnd)
    {
        if (mainHwnd == IntPtr.Zero) return false;
        try
        {
            // 最小化的浏览器不算「回到前台」：Windows 偶尔会在最小化后仍把 GetForegroundWindow 报成它，直接排除避免误关中继
            if (IsIconic(mainHwnd)) return false;
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            if (fg == mainHwnd) return true;
            IntPtr owner = GetAncestor(fg, GA_ROOTOWNER);
            if (owner == mainHwnd) return true;
            // 注意：画中画窗口自己被创建/激活时也算「自身」，不能当作浏览器回到前台，否则中继刚接管就被关掉
        }
        catch { }
        return false;
    }

    /// <summary>把浮光岛承载视频的窗口重新提到置顶画中画之上（只调整 z 序，不激活、不抢焦点）。</summary>
    private static void RaiseHostAbovePip(bool force = false)
    {
        try
        {
            IntPtr host = _hostHwnd;
            if (host == IntPtr.Zero || !IsWindow(host)) return;
            long now = Environment.TickCount64;
            if (!force && now - _lastHostRaiseTicks < 1200) return;
            _lastHostRaiseTicks = now;
            SetWindowPos(host, new IntPtr(HWND_TOPMOST), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }
        catch { }
    }

    /// <summary>把画中画窗口对齐到目标视频显示矩形（屏幕物理像素）的正后方，使 WGC 抓到的正好是视频区域。</summary>
    public static bool AlignToTarget(Int32Rect target, IntPtr hostHwnd = default)
    {
        lock (Gate)
        {
            if (hostHwnd != IntPtr.Zero) _hostHwnd = hostHwnd;
            if (_pipHwnd == IntPtr.Zero || !IsWindow(_pipHwnd)) return false;
            if (target.Width < 80 || target.Height < 60) return false;
            int pw = target.Width + _padL + _padR;
            int ph = target.Height + _padT + _padB;
            int x = target.X - _padL;
            int y = target.Y - _padT;
            if (_lastAlignX == x && _lastAlignY == y && _lastAlignW == pw && _lastAlignH == ph)
            {
                RaiseHostAbovePip();
                return true;
            }
            bool ok = SetWindowPos(_pipHwnd, new IntPtr(HWND_TOPMOST), x, y, pw, ph, SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            if (ok)
            {
                _lastAlignX = x; _lastAlignY = y; _lastAlignW = pw; _lastAlignH = ph;
                RaiseHostAbovePip(force: true);
            }
            // 系统对画中画有最小尺寸限制（实测最小宽约 318 物理像素），若目标更窄可能被系统放大；记一次日志便于诊断
            try
            {
                if (GetWindowRect(_pipHwnd, out var wr))
                {
                    int aw = wr.Right - wr.Left, ah = wr.Bottom - wr.Top;
                    if ((aw > pw + 2 || ah > ph + 2) && Environment.TickCount64 - _lastClampLogTicks > 8000)
                    {
                        _lastClampLogTicks = Environment.TickCount64;
                        try { Log.Write($"画中画中继：系统限制了画中画最小尺寸（请求 {pw}×{ph}，实际 {aw}×{ah}）"); } catch { }
                    }
                }
            }
            catch { }
            return ok;
        }
    }

    /// <summary>
    /// 尝试让浏览器进入原生画中画并接管（会阻塞几百毫秒到几秒，应在后台线程调用）。
    /// 可通过无障碍树触发网页播放器的「画中画 / 小窗播放」按钮，或接管已经打开的画中画窗口。
    /// </summary>
    public static bool TryActivate(IntPtr mainHwnd)
    {
        if (mainHwnd == IntPtr.Zero || !IsWindow(mainHwnd)) return false;
        lock (Gate)
        {
            if (_mainHwnd == mainHwnd && _pipHwnd != IntPtr.Zero && IsWindow(_pipHwnd)) return true;
            if (_busy) return false;
            long now = Environment.TickCount64;
            if (now - _lastAttemptTicks < 3000) return false;
            _lastAttemptTicks = now;
            _busy = true;
            // 换了一个浏览器窗口：先关掉旧的中继，避免两个画中画同时挂着
            if (_pipHwnd != IntPtr.Zero && _mainHwnd != mainHwnd)
            {
                var old = _pipHwnd;
                _pipHwnd = IntPtr.Zero; _mainHwnd = IntPtr.Zero;
                try { if (IsWindow(old)) PostMessage(old, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }
            }
        }
        bool tempShown = false;
        WINDOWPLACEMENT restoreWp = default;
        try
        {
            GetWindowThreadProcessId(mainHwnd, out uint pid);
            if (pid == 0) return false;
            var before = new HashSet<IntPtr>(ListWindowPidWindows(pid));

            // 1) 已有画中画窗口（用户自己开的或上一次没关掉）：直接接管
            IntPtr existing = FindPipWindow(pid, mainHwnd, null);
            if (existing != IntPtr.Zero)
                return Adopt(mainHwnd, existing, "接管已打开的画中画");

            // 浏览器最小化时 Chromium 会暂停页面无障碍树（UIA 只剩浏览器外壳，找不到网页播放器的「画中画」按钮），
            // 而且页面处于隐藏/屏幕外时创建出来的画中画窗口不会真正渲染（WGC 只能抓到纯色/黑帧）。
            // 所以这里用 SW_SHOWNOACTIVATE 把浏览器短暂恢复到屏幕上（不抢焦点、不激活），等原生画中画真正开始出画面后再最小化还原。
            // 用户会看到浏览器窗口短暂闪现约 1 秒，这是后台拿到实时画面且不依赖假画面的必要代价。
            if (IsIconic(mainHwnd))
            {
                restoreWp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (GetWindowPlacement(mainHwnd, ref restoreWp))
                {
                    try { ShowWindow(mainHwnd, SW_SHOWNOACTIVATE); } catch { }
                    try
                    {
                        // 提到非置顶窗口最上层，确保 Chromium 判定浏览器页面可见（不被其它普通窗口完全遮挡）；不激活、不抢焦点
                        SetWindowPos(mainHwnd, new IntPtr(0), 0, 0, 0, 0,
                            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
                    }
                    catch { }
                    tempShown = true;
                    Thread.Sleep(160);
                }
            }

            // 2) 触发网页播放器的「画中画 / 小窗播放」按钮（页面树刚唤醒时按钮可能稍晚出现，最多等 1.8 秒）
            bool invoked = false;
            var btnSw = Stopwatch.StartNew();
            while (!invoked && btnSw.ElapsedMilliseconds < 1800)
            {
                invoked = InvokePipButton(mainHwnd);
                if (!invoked) Thread.Sleep(180);
            }
            if (!invoked)
            {
                LogThrottle(tempShown
                    ? "未找到可触发的画中画按钮（页面播放器没有提供画中画/小窗入口，或视频未在播放）"
                    : "未找到可触发的画中画按钮（仅对已打开且正在播放的视频生效）");
                return false;
            }

            // 3) 等待新的画中画窗口出现（一般 0.3~1.5 秒）
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 4500)
            {
                Thread.Sleep(140);
                var list = ListWindowPidWindows(pid);
                foreach (var h in list)
                {
                    if (h == mainHwnd || before.Contains(h)) continue;
                    if (!IsWindow(h) || !IsWindowVisible(h) || IsIconic(h)) continue;
                    if (!GetWindowRect(h, out var r)) continue;
                    int w = r.Right - r.Left, ht = r.Bottom - r.Top;
                    if (w < 160 || ht < 110 || w > 1280 || ht > 900) continue;
                    var cls = new StringBuilder(96);
                    GetClassName(h, cls, cls.Capacity);
                    string cn = cls.ToString();
                    if (!cn.Contains("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase) && !cn.Contains("MozillaWindowClass", StringComparison.OrdinalIgnoreCase))
                        continue;
                    // 画中画刚出现时页面正在加载/交接视频：在浏览器仍可见时等它真正渲染出画面（最多约 4.5 秒，通常 1~2 秒），
                    // 否则立刻把它沉底/最小化浏览器会让 Chromium 永远不合成画面（只剩纯色/黑帧）
                    if (tempShown)
                    {
                        bool ready = WaitForPipPicture(h, 4500);
                        if (!ready)
                            try { Log.Write("画中画中继：等待画中画首帧超时，仍尝试接管（若短暂无画面会自动重试）"); } catch { }
                    }
                    if (Adopt(mainHwnd, h, tempShown ? "临时唤醒页面后触发画中画" : "触发网页画中画按钮"))
                    {
                        if (tempShown)
                            try { Log.Write("画中画中继：已临时唤醒页面触发画中画并重新最小化浏览器（未抢焦点，实时画面已启动）"); } catch { }
                        return true;
                    }
                }
            }
            LogThrottle("已点击画中画，但 4.5 秒内没有出现浏览器原生小窗（可能该站点只支持网页内悬浮小窗）");
            return false;
        }
        catch (Exception ex)
        {
            LogThrottle("启动异常：" + ex.GetType().Name + " " + ex.Message);
            return false;
        }
        finally
        {
            // 还原浏览器：仍是最小化，正常位置/最大化状态不变（不抢焦点）
            if (tempShown)
            {
                try
                {
                    ShowWindow(mainHwnd, SW_MINIMIZE);
                    restoreWp.length = Marshal.SizeOf<WINDOWPLACEMENT>();
                    SetWindowPlacement(mainHwnd, ref restoreWp);
                }
                catch { }
            }
            lock (Gate) _busy = false;
        }
    }

    /// <summary>关闭中继并让视频回到网页。只关闭浮光岛自己接管/触发的画中画窗口。</summary>
    public static void Close(string reason = "")
    {
        IntPtr pip;
        lock (Gate)
        {
            pip = _pipHwnd;
            _pipHwnd = IntPtr.Zero; _mainHwnd = IntPtr.Zero;
            _hostHwnd = IntPtr.Zero;
            _lastAlignX = int.MinValue;
        }
        if (pip != IntPtr.Zero && IsWindow(pip))
        {
            try { PostMessage(pip, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }
            try { Log.Write("画中画中继：已关闭并让视频回到网页" + (string.IsNullOrEmpty(reason) ? "" : $"（{reason}）")); } catch { }
        }
    }

    public static void CloseFor(IntPtr mainHwnd, string reason = "")
    {
        lock (Gate)
        {
            if (_mainHwnd == IntPtr.Zero) return;
            if (mainHwnd != IntPtr.Zero && _mainHwnd != mainHwnd) return;
        }
        Close(reason);
    }
}