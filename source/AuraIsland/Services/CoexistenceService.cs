using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AuraIsland.Services;

public sealed class OverlayCandidate
{
    public IntPtr Handle { get; set; }
    public string ProcessName { get; set; } = "";
    public string Title { get; set; } = "";
    public System.Windows.Rect BoundsPx { get; set; }
    public bool Visible { get; set; }
}

public sealed class CoexistSnapshot
{
    public bool ZhaoxiRunning { get; set; }
    public int ZhaoxiProcessCount { get; set; }
    public bool MelosRunning { get; set; }
    public int OtherVisibleOverlayCount { get; set; }
    public List<OverlayCandidate> OverlayCandidates { get; set; } = new();
    public string Summary { get; set; } = "";
}

/// <summary>
/// 与「朝夕书架」、Melos/AFMediaBar 等桌面灵动岛或小组件共存：
/// - 只读枚举窗口识别重叠；绝不结束任何第三方进程、不改对方注册表/配置/数据目录；
/// - 只有用户明确点击「暂时收起其它悬浮灵动岛」时才对【非主窗口的小型悬浮岛】做可逆 SW_HIDE，
///   退出浮光岛时自动恢复；任务栏、微信、浏览器、朝夕书架主窗口一律不动。
/// </summary>
public static class CoexistenceService
{
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    private delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int idx);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int SW_HIDE = 0;
    private const int SW_SHOWNOACTIVATE = 4;

    private static readonly object Sync = new();
    private static readonly HashSet<IntPtr> HiddenByUs = new();

    private static readonly string[] NeverTouchClasses =
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow", "Progman", "WorkerW",
        "CiceroUIWndFrame", "MSCTFIME UI", "IME", "CabinetWClass", "Chrome_WidgetWin_1", "Chrome_WidgetWin_0",
        "TaskbarWindow"
    };

    public static CoexistSnapshot Inspect()
    {
        var s = new CoexistSnapshot();
        var procNames = new Dictionary<int, string>();
        var procPaths = new Dictionary<int, string>();
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                int id = p.Id;
                string name = p.ProcessName ?? "";
                string path = "";
                try { path = p.MainModule?.FileName ?? ""; } catch { }
                procNames[id] = name;
                procPaths[id] = path;
            }
        }
        catch { }

        int selfPid = Environment.ProcessId;
        int zxCount = 0;
        bool melos = false;
        var candidates = new List<OverlayCandidate>();

        foreach (var kv in procNames)
        {
            int pid = kv.Key;
            string pn = kv.Value ?? "";
            string pth = procPaths.TryGetValue(pid, out var pp) ? pp : "";
            if (pn.Contains("朝夕", StringComparison.OrdinalIgnoreCase) || pth.Contains("朝夕书架", StringComparison.OrdinalIgnoreCase))
                zxCount++;
            if (pn.Equals("AFMediaBar", StringComparison.OrdinalIgnoreCase)) melos = true;
        }

        bool EnumCb(IntPtr h, IntPtr l)
        {
            try
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pid == (uint)selfPid) return true;
                if (!procNames.TryGetValue((int)pid, out var pn)) return true;

                var cn = new StringBuilder(256);
                GetClassName(h, cn, 256);
                string cls = cn.ToString();
                if (NeverTouchClasses.Contains(cls, StringComparer.OrdinalIgnoreCase)) return true;
                if (cls.StartsWith("Qt", StringComparison.OrdinalIgnoreCase)) return true; // 不碰微信等 Qt 窗口

                var tsb = new StringBuilder(512);
                GetWindowText(h, tsb, 512);
                string title = tsb.ToString() ?? "";
                var r = new RECT();
                if (!GetWindowRect(h, out r)) return true;
                double w = r.Right - r.Left, ht = r.Bottom - r.Top;
                if (w <= 10 || ht <= 2) return true;
                bool vis = IsWindowVisible(h);

                bool isMelosOverlay = pn.Equals("AFMediaBar", StringComparison.OrdinalIgnoreCase) &&
                    !title.Equals("TaskbarWindow", StringComparison.OrdinalIgnoreCase) &&
                    !title.Equals("Hidden Window", StringComparison.OrdinalIgnoreCase) &&
                    !title.Contains("PowerStateMonitor", StringComparison.OrdinalIgnoreCase) &&
                    (title == "Melos" || (w >= 80 && w <= 950 && ht >= 6 && ht <= 170 && IsNearScreenTop(r.Top)));

                bool isGenericIsland = false;
                if (!isMelosOverlay && vis && pn is not ("explorer" or "Doubao" or "Weixin" or "WeChat" or "TodayCN" or "AuraIsland"))
                {
                    // 只把名字像灵动岛/顶栏的小置顶悬浮条纳入候选，绝不误碰普通软件窗口
                    string hay = (pn + " " + title).ToLowerInvariant();
                    bool namedLikeBar = hay.Contains("island") || hay.Contains("dynamicbar") || hay.Contains("topbar") || hay.Contains("灵动岛");
                    bool topmost = (GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
                    if (namedLikeBar && topmost && w is >= 80 and <= 950 && ht is >= 6 and <= 170 && IsNearScreenTop(r.Top))
                        isGenericIsland = true;
                }

                if (isMelosOverlay || isGenericIsland)
                {
                    candidates.Add(new OverlayCandidate
                    {
                        Handle = h,
                        ProcessName = pn,
                        Title = string.IsNullOrWhiteSpace(title) ? "(悬浮灵动岛)" : title,
                        BoundsPx = new System.Windows.Rect(r.Left, r.Top, w, ht),
                        Visible = vis
                    });
                }
            }
            catch { }
            return true;
        }

        EnumWindows(EnumCb, IntPtr.Zero);
        int visibleCount = candidates.Count(c => c.Visible);
        s.ZhaoxiRunning = zxCount > 0;
        s.ZhaoxiProcessCount = zxCount;
        s.MelosRunning = melos;
        s.OtherVisibleOverlayCount = visibleCount;
        s.OverlayCandidates = candidates;

        var parts = new List<string>();
        parts.Add(zxCount > 0
            ? $"朝夕书架：正在运行（{zxCount} 个进程）。它的「灵动岛提醒」在它自己的窗口内部，和桌面顶部的浮光岛不在同一层，互不遮挡。"
            : "朝夕书架：当前未在运行。即使之后同时打开，两者进程、配置、数据目录也完全独立。");
        parts.Add(melos
            ? $"Melos / AFMediaBar：正在运行（当前可见桌面悬浮岛 {candidates.Count(c => c.Visible && c.ProcessName == "AFMediaBar")} 个，底部任务栏不受影响）。"
            : "Melos / AFMediaBar：未运行。");
        int othersVis = candidates.Count(c => c.Visible && c.ProcessName != "AFMediaBar");
        if (othersVis > 0) parts.Add($"其它顶部灵动岛悬浮窗：检测到 {othersVis} 个可见。");
        int hiddenNow;
        lock (Sync) hiddenNow = HiddenByUs.Count;
        if (hiddenNow > 0) parts.Add($"已由浮光岛临时收起对方悬浮窗：{hiddenNow} 个（关闭浮光岛会自动恢复）。");
        s.Summary = string.Join("\n", parts);
        return s;
    }

    private static bool IsNearScreenTop(int topPx)
    {
        foreach (var scr in System.Windows.Forms.Screen.AllScreens)
        {
            int top = scr.Bounds.Top;
            if (topPx >= top - 4 && topPx <= top + 110) return true;
        }
        return false;
    }

    /// <summary>仅在用户明确点击时调用：暂时收起其它软件的桌面悬浮灵动岛（不结束进程、不动主窗口/任务栏）。</summary>
    public static int HideOtherOverlayIslands()
    {
        int n = 0;
        var snap = Inspect();
        foreach (var c in snap.OverlayCandidates)
        {
            if (!c.Visible || c.Handle == IntPtr.Zero) continue;
            try
            {
                // 二次校验：确保仍是第三方悬浮岛窗口且可见
                if (!IsWindow(c.Handle) || !IsWindowVisible(c.Handle)) continue;
                if (ShowWindow(c.Handle, SW_HIDE))
                {
                    lock (Sync) HiddenByUs.Add(c.Handle);
                    n++;
                }
            }
            catch { }
        }
        Log.Write($"已临时收起其它悬浮灵动岛 {n} 个（可恢复，退出时自动恢复）");
        return n;
    }

    public static int RestoreHidden()
    {
        int n = 0;
        List<IntPtr> list;
        lock (Sync) { list = HiddenByUs.ToList(); }
        foreach (var h in list)
        {
            try
            {
                if (IsWindow(h))
                {
                    ShowWindow(h, SW_SHOWNOACTIVATE);
                    n++;
                }
            }
            catch { }
            lock (Sync) HiddenByUs.Remove(h);
        }
        if (n > 0) Log.Write($"已恢复对方悬浮灵动岛 {n} 个");
        return n;
    }

    /// <summary>返回当前其它悬浮岛占用的屏幕像素矩形（用于自动错位避让）。</summary>
    public static List<System.Windows.Rect> GetOccupiedRectsPx()
    {
        try
        {
            return Inspect().OverlayCandidates
                .Where(c => c.Visible)
                .Select(c => c.BoundsPx)
                .ToList();
        }
        catch { return new List<System.Windows.Rect>(); }
    }
}
