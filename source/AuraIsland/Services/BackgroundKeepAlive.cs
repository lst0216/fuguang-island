using System.Runtime.InteropServices;
using System.Text;

namespace AuraIsland.Services;

/// <summary>
/// 浏览器最小化后的「后台续播保活」：
/// Chromium 窗口一旦最小化就不再输出合成帧，任何抓帧方式都拿不到画面。
/// 当用户正在看浮光岛的小窗时，这里把被最小化的浏览器窗口临时恢复为「不可见 + 鼠标穿透 + 置底」状态，
/// 让浏览器继续实时渲染视频，WGC 就能抓到真实画面；退出小窗 / 回到浏览器 / 关闭浮光岛时立即还原窗口原来的位置与最小化状态。
/// 不注入浏览器、不改网页、不读取或上传任何数据。
/// </summary>
public static class BackgroundKeepAlive
{
    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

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

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT p);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_LAYERED = 0x00080000;
    private const long WS_EX_TRANSPARENT = 0x00000020;
    private const uint LWA_ALPHA = 0x2;
    private const int SW_SHOWNOACTIVATE = 4;
    private static readonly IntPtr HWND_BOTTOM = new(1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const uint SWP_NOSENDCHANGING = 0x0400;

    private static readonly object Gate = new();
    private static IntPtr _hwnd;
    private static WINDOWPLACEMENT _origPlacement;
    private static long _origExStyle;
    private static bool _active;
    private static long _lastLogTicks;

    public static bool IsActiveFor(IntPtr hwnd)
    {
        lock (Gate) return _active && _hwnd == hwnd;
    }

    public static bool IsAnyActive
    {
        get { lock (Gate) return _active; }
    }

    /// <summary>把最小化窗口恢复为不可见但持续渲染的状态，供 WGC 抓帧。返回是否处于保活状态。</summary>
    public static bool TryActivate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        lock (Gate)
        {
            try
            {
                if (_active)
                {
                    if (_hwnd == hwnd && IsWindow(_hwnd)) return true;
                    DeactivateLocked(restoreOriginal: true);
                }
                if (!IsWindow(hwnd) || !IsIconic(hwnd)) return false;

                var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                if (!GetWindowPlacement(hwnd, ref wp)) return false;
                long exBefore = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();

                // 恢复但不抢焦点
                ShowWindow(hwnd, SW_SHOWNOACTIVATE);
                // 完全透明（alpha=1）+ 鼠标穿透 + 压到最底：用户看不到、点不到，但 Chromium 仍按“可见窗口”持续渲染
                SetWindowLongPtr(hwnd, GWL_EXSTYLE, (IntPtr)(exBefore | WS_EX_LAYERED | WS_EX_TRANSPARENT));
                SetLayeredWindowAttributes(hwnd, 0, 1, LWA_ALPHA);
                SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_NOSENDCHANGING);

                _hwnd = hwnd;
                _origPlacement = wp;
                _origExStyle = exBefore;
                _active = true;
                if (Environment.TickCount64 - _lastLogTicks > 4000)
                {
                    _lastLogTicks = Environment.TickCount64;
                    Log.Write("后台续播：已让最小化浏览器在后台继续渲染（不可见/鼠标穿透），小窗可实时抓帧");
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("后台续播保活失败: " + ex.Message);
                return false;
            }
        }
    }

    /// <summary>
    /// 结束保活。restoreOriginal=true 时还原为原来的最小化状态（收起小窗/退出程序用）；
    /// false 时只撤销透明与穿透样式，让窗口保持可用（跳回浏览器前调用）。
    /// </summary>
    public static void Deactivate(bool restoreOriginal)
    {
        lock (Gate) DeactivateLocked(restoreOriginal);
    }

    private static void DeactivateLocked(bool restoreOriginal)
    {
        if (!_active) return;
        IntPtr h = _hwnd;
        _active = false; _hwnd = IntPtr.Zero;
        try
        {
            if (h != IntPtr.Zero && IsWindow(h))
            {
                SetLayeredWindowAttributes(h, 0, 255, LWA_ALPHA);
                SetWindowLongPtr(h, GWL_EXSTYLE, (IntPtr)_origExStyle);
                if (restoreOriginal)
                {
                    var wp = _origPlacement;
                    wp.length = Marshal.SizeOf<WINDOWPLACEMENT>();
                    SetWindowPlacement(h, ref wp);
                }
                Log.Write(restoreOriginal ? "后台续播：已还原浏览器窗口的最小化状态" : "后台续播：已撤销保活，浏览器窗口可直接使用");
            }
        }
        catch { }
    }

    /// <summary>每次抓帧前调用：如果用户已经把浏览器切回前台，撤销保活样式并保持窗口可见。</summary>
    public static void CheckForeground()
    {
        IntPtr h;
        lock (Gate) { if (!_active) return; h = _hwnd; }
        try
        {
            if (!IsWindow(h)) { Deactivate(false); return; }
            IntPtr fg = GetForegroundWindow();
            if (fg == h)
            {
                Deactivate(false);
                return;
            }
            if (fg != IntPtr.Zero)
            {
                GetWindowThreadProcessId(fg, out uint fgPid);
                GetWindowThreadProcessId(h, out uint hPid);
                if (fgPid != 0 && fgPid == hPid) Deactivate(false);
            }
        }
        catch { }
    }
}