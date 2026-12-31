using System.Runtime.InteropServices;
using System.Text;

namespace AuraIsland.Services;

public sealed class GamepadSnapshot
{
    public bool Connected { get; set; }
    public int Slot { get; set; } = -1;
    public uint Buttons { get; set; }
    public double LeftX, LeftY, RightX, RightY, LeftTrigger, RightTrigger;
    public bool ForegroundProtected { get; set; }
    public bool IslandForeground { get; set; }
    public string ForegroundProc { get; set; } = "";
    public string ProtectionReason { get; set; } = "非游戏/非全屏前台";
    public string EffectiveMode { get; set; } = "active_only";
}

/// <summary>
/// Xbox 手柄控制服务（XInput 只读轮询，绝不拦截或注入输入，玩游戏时游戏照常收到手柄全部输入）。
/// 隔离原则：游戏或全屏应用在前台时绝不派发任何灵动岛动作；active_only 模式下只有浮光岛自身在前台才响应。
/// </summary>
public sealed class GamepadIslandService
{
    public static GamepadIslandService Shared { get; } = new();

    public const uint BTN_UP = 0x0001, BTN_DOWN = 0x0002, BTN_LEFT = 0x0004, BTN_RIGHT = 0x0008;
    public const uint BTN_START = 0x0010, BTN_BACK = 0x0020, BTN_L3 = 0x0040, BTN_R3 = 0x0080;
    public const uint BTN_LB = 0x0100, BTN_RB = 0x0200;
    public const uint BTN_A = 0x1000, BTN_B = 0x2000, BTN_X = 0x4000, BTN_Y = 0x8000;

    public event Action<GamepadSnapshot>? SnapshotChanged;          // 后台线程触发，UI 订阅需 Dispatcher.Invoke
    public event Action<string>? CommandTriggered;                  // 仅在允许响应时派发："LB","RB","A","B","X","Y","UP","DOWN","LEFT","RIGHT","LT","RT","START","BACK","L3","R3","SCROLL_UP","SCROLL_DOWN"

    private Thread? _thread;
    private volatile bool _running;
    private AppSettings? _settings;
    private Func<IntPtr>? _getIslandHwnd;
    private Func<bool>? _islandEngagedProvider;
    public void SetIslandEngagedProvider(Func<bool>? provider) => _islandEngagedProvider = provider;
    private uint _prevButtons;
    private double _prevLX, _prevLY, _prevRX, _prevRY, _prevLT, _prevRT;
    private DateTime _holdStartUtc = DateTime.MinValue;
    private string _heldDir = "";
    private DateTime _lastRepeatUtc = DateTime.MinValue;
    private int _activeSlot = -1;
    private DateTime _vibrateResetAtUtc = DateTime.MinValue;
    private int _slotToStopVibrate = -1;
    private bool _prevRawEngaged = false;
    private IntPtr _engageOriginHwnd = IntPtr.Zero;
    private bool _engageClearedBySwitch = false;
    private uint _exeCachePid = 0;
    private string _exeCachePath = "";
    private DateTime _exeCacheAtUtc = DateTime.MinValue;

    private GamepadIslandService() { }

    public void Start(AppSettings settings, Func<IntPtr> getIslandHwnd)
    {
        _settings = settings;
        _getIslandHwnd = getIslandHwnd;
        if (_running) return;
        _running = true;
        _thread = new Thread(PollLoop) { IsBackground = true, Name = "AuraIsland.Gamepad.XInput" };
        _thread.Start();
        Log.Write("Xbox 手柄服务已启动（只读 XInput 轮询，游戏/全屏自动隔离，不拦截输入）");
    }

    public void UpdateSettings(AppSettings settings) => _settings = settings;

    public void Stop()
    {
        _running = false;
        try
        {
            var z = new XINPUT_VIBRATION { wLeftMotorSpeed = 0, wRightMotorSpeed = 0 };
            if (_slotToStopVibrate >= 0) XInputSetState(_slotToStopVibrate, ref z);
            else for (int i = 0; i < 4; i++) XInputSetState(i, ref z);
        }
        catch { }
    }

    public void Vibrate(AppSettings s, double strengthScale = 1.0)
    {
        if (!s.GamepadVibrateFeedback || s.GamepadVibration <= 0.01 || _slotToStopVibrate < 0 && _activeSlot < 0) return;
        // 不在游戏/全屏隔离状态下震动灵动岛反馈，绝不打扰游戏
        var fg = EvaluateForeground(s, false);
        if (fg.protectedFg) return;
        TriggerVibration(s.GamepadVibration * strengthScale);
    }

    public void TestVibration(AppSettings s)
        => TriggerVibration(Math.Max(0.15, s.GamepadVibration));

    private void TriggerVibration(double intensity)
    {
        try
        {
            intensity = Math.Clamp(intensity, 0, 1);
            ushort val = (ushort)Math.Clamp((int)Math.Round(intensity * 65535), 0, 65535);
            int slot = _activeSlot >= 0 ? _activeSlot : 0;
            var vib = new XINPUT_VIBRATION { wLeftMotorSpeed = (ushort)(val * 0.6), wRightMotorSpeed = val };
            uint rc = XInputSetState(slot, ref vib);
            if (rc != 0)
            {
                for (int i = 0; i < 4; i++)
                    if (XInputSetState(i, ref vib) == 0) { slot = i; break; }
            }
            _slotToStopVibrate = slot;
            _vibrateResetAtUtc = DateTime.UtcNow.AddMilliseconds(140);
        }
        catch { }
    }

    private void PollLoop()
    {
        var snap = new GamepadSnapshot();
        while (_running)
        {
            try
            {
                var s = _settings;
                if (_vibrateResetAtUtc != DateTime.MinValue && DateTime.UtcNow >= _vibrateResetAtUtc)
                {
                    _vibrateResetAtUtc = DateTime.MinValue;
                    if (_slotToStopVibrate >= 0)
                    {
                        var zero = new XINPUT_VIBRATION { wLeftMotorSpeed = 0, wRightMotorSpeed = 0 };
                        XInputSetState(_slotToStopVibrate, ref zero);
                        _slotToStopVibrate = -1;
                    }
                }

                int found = -1;
                var state = new XINPUT_STATE();
                int startSlot = _activeSlot >= 0 ? _activeSlot : 0;
                for (int i = 0; i < 4; i++)
                {
                    int slot = (startSlot + i) % 4;
                    if (XInputGetState(slot, ref state) == 0) { found = slot; break; }
                }

                var fg = EvaluateForeground(s ?? new AppSettings(), true);

                if (found < 0)
                {
                    if (snap.Connected || found != snap.Slot)
                    {
                        snap.Connected = false; snap.Slot = -1; snap.Buttons = 0;
                        snap.ForegroundProtected = fg.protectedFg; snap.IslandForeground = fg.islandFg;
                        snap.ForegroundProc = fg.proc; snap.ProtectionReason = fg.reason;
                        snap.EffectiveMode = s?.GamepadMode ?? "active_only";
                        SnapshotChanged?.Invoke(snap);
                    }
                    _activeSlot = -1; _prevButtons = 0; _heldDir = "";
                    Thread.Sleep(500);
                    continue;
                }

                _activeSlot = found;
                uint buttons = state.Gamepad.wButtons;
                double lx = NormAxis(state.Gamepad.sThumbLX, 7864);
                double ly = NormAxis(state.Gamepad.sThumbLY, 7864);
                double rx = NormAxis(state.Gamepad.sThumbRX, 8689);
                double ry = NormAxis(state.Gamepad.sThumbRY, 8689);
                double lt = state.Gamepad.bLeftTrigger / 255.0;
                double rt = state.Gamepad.bRightTrigger / 255.0;

                bool changed = !snap.Connected || snap.Slot != found || snap.Buttons != buttons ||
                    Math.Abs(lx - _prevLX) > 0.08 || Math.Abs(ly - _prevLY) > 0.08 ||
                    Math.Abs(rx - _prevRX) > 0.08 || Math.Abs(ry - _prevRY) > 0.08 ||
                    Math.Abs(lt - _prevLT) > 0.12 || Math.Abs(rt - _prevRT) > 0.12 ||
                    snap.ForegroundProtected != fg.protectedFg || snap.IslandForeground != fg.islandFg;

                if (changed)
                {
                    snap.Connected = true; snap.Slot = found; snap.Buttons = buttons;
                    snap.LeftX = lx; snap.LeftY = ly; snap.RightX = rx; snap.RightY = ry;
                    snap.LeftTrigger = lt; snap.RightTrigger = rt;
                    snap.ForegroundProtected = fg.protectedFg; snap.IslandForeground = fg.islandFg;
                    snap.ForegroundProc = fg.proc; snap.ProtectionReason = fg.reason;
                    snap.EffectiveMode = s?.GamepadMode ?? "active_only";
                    SnapshotChanged?.Invoke(snap);
                }

                if (s != null && s.GamepadMode != "off" && CommandTriggered != null)
                {
                    // 判断当前是否允许灵动岛执行手柄命令（游戏隔离核心闸门）
                    bool canHandle = ShouldHandleNow(s.GamepadMode, fg.protectedFg, fg.islandFg);
                    uint pressed = (uint)(buttons & ~_prevButtons);

                    if (canHandle)
                    {
                        FireEdge(pressed, BTN_LB, "LB");
                        FireEdge(pressed, BTN_RB, "RB");
                        FireEdge(pressed, BTN_A, "A");
                        FireEdge(pressed, BTN_B, "B");
                        FireEdge(pressed, BTN_X, "X");
                        FireEdge(pressed, BTN_Y, "Y");
                        FireEdge(pressed, BTN_START, "START");
                        FireEdge(pressed, BTN_BACK, "BACK");
                        FireEdge(pressed, BTN_L3, "L3");
                        FireEdge(pressed, BTN_R3, "R3");

                        // 十字键方向（按下即发 + 长按 380ms 后每 150ms 连发用于滚动/连续切页）
                        string dir = "";
                        if ((buttons & BTN_UP) != 0 || ly > 0.62) dir = "UP";
                        else if ((buttons & BTN_DOWN) != 0 || ly < -0.62) dir = "DOWN";
                        else if ((buttons & BTN_LEFT) != 0 || lx < -0.62) dir = "LEFT";
                        else if ((buttons & BTN_RIGHT) != 0 || lx > 0.62) dir = "RIGHT";

                        if (dir != _heldDir)
                        {
                            _heldDir = dir;
                            _holdStartUtc = DateTime.UtcNow;
                            _lastRepeatUtc = DateTime.UtcNow;
                            if (!string.IsNullOrEmpty(dir)) CommandTriggered(dir);
                        }
                        else if (!string.IsNullOrEmpty(dir) && (DateTime.UtcNow - _holdStartUtc).TotalMilliseconds > 380)
                        {
                            if ((DateTime.UtcNow - _lastRepeatUtc).TotalMilliseconds >= 150)
                            {
                                _lastRepeatUtc = DateTime.UtcNow;
                                CommandTriggered(dir);
                            }
                        }

                        if (lt > 0.65 && _prevLT <= 0.65) CommandTriggered("LT");
                        if (rt > 0.65 && _prevRT <= 0.65) CommandTriggered("RT");

                        // 右摇杆纵向：滚动详情内容（连续小幅滚动）
                        if (ry > 0.55) CommandTriggered("SCROLL_UP");
                        else if (ry < -0.55) CommandTriggered("SCROLL_DOWN");
                    }
                    else
                    {
                        // 被隔离时重置连发计时，防止切回灵动岛瞬间补发积压指令
                        _heldDir = "";
                        // active_only 下仅在纯桌面（explorer 前台且非游戏）允许按下左摇杆 L3 一键唤醒灵动岛；其余按键一律不响应
                        if (s.GamepadMode == "active_only" && !fg.protectedFg &&
                            (fg.proc.Equals("explorer", StringComparison.OrdinalIgnoreCase) || fg.proc.Equals("shellexperiencehost", StringComparison.OrdinalIgnoreCase)))
                        {
                            uint pk = (uint)(buttons & ~_prevButtons);
                            FireEdge(pk, BTN_L3, "L3");
                        }
                    }
                }

                _prevButtons = buttons;
                _prevLX = lx; _prevLY = ly; _prevRX = rx; _prevRY = ry; _prevLT = lt; _prevRT = rt;
            }
            catch { }
            Thread.Sleep(30);
        }
    }

    private void FireEdge(uint pressed, uint mask, string cmd)
    {
        if ((pressed & mask) != 0) CommandTriggered?.Invoke(cmd);
    }

    /// <summary>
    /// 纯逻辑隔离闸门（自测与实机共用）：
    /// - off：任何情况都不响应；
    /// - 前台是游戏/全屏保护窗口（protectedFg=true）：无论哪一档模式都绝不响应（游戏优先）；
    /// - active_only：只有灵动岛或本软件窗口在前台（islandFg=true）才响应；
    /// - smart：非游戏/非全屏前台（如桌面或普通窗口）即可响应。
    /// </summary>
    public static bool ShouldHandleNow(string mode, bool protectedFg, bool islandFg)
    {
        if (mode == "off") return false;
        if (protectedFg) return false;
        if (mode == "active_only") return islandFg;
        return true; // smart 模式：只要不是游戏/全屏就响应
    }

    public static string RunSelfTest()
    {
        var cases = new (string Name, string Mode, bool Prot, bool Island, bool Expected)[]
        {
            ("关闭模式-桌面", "off", false, false, false),
            ("关闭模式-岛前台", "off", false, true, false),
            ("游戏前台-active_only", "active_only", true, false, false),
            ("游戏前台但岛误判前台-active_only", "active_only", true, true, false),
            ("游戏前台-smart(绝不干扰游戏)", "smart", true, false, false),
            ("全屏视频-smart", "smart", true, false, false),
            ("岛前台未开游戏-active_only", "active_only", false, true, true),
            ("点在别的软件上-active_only", "active_only", false, false, false),
            ("桌面普通窗口-smart", "smart", false, false, true)
        };
        int pass = cases.Count(c => ShouldHandleNow(c.Mode, c.Prot, c.Island) == c.Expected);
        return $"手柄游戏隔离逻辑自测 {pass}/{cases.Length} 通过" + (pass == cases.Length ? "（全过）" : "（存在未通过项！）");
    }

    private static double NormAxis(short v, int deadzone)
    {
        double d = v / 32768.0;
        if (Math.Abs(d) < deadzone / 32768.0) return 0;
        return Math.Clamp(d, -1.0, 1.0);
    }

    private (bool protectedFg, bool islandFg, string proc, string reason) EvaluateForeground(AppSettings s, bool includeProtectionDetails)
    {
                    IntPtr hFg = GetForegroundWindow();
            string proc = "";
            uint pid = 0;
            string cls = "";
            bool islandFg = false;
            int selfPid = System.Diagnostics.Process.GetCurrentProcess().Id;
            if (hFg != IntPtr.Zero)
            {
                GetWindowThreadProcessId(hFg, out pid);
                try { proc = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName ?? ""; } catch { }
                var cbuf = new StringBuilder(128);
                GetClassName(hFg, cbuf, cbuf.Capacity);
                cls = cbuf.ToString();
                IntPtr own = _getIslandHwnd?.Invoke() ?? IntPtr.Zero;
                string pl0 = proc.ToLowerInvariant();
                if ((int)pid == selfPid || (own != IntPtr.Zero && hFg == own) || pl0.Contains("auraisland")) islandFg = true;
            }

            // 灵动岛因 ShowActivated=False（WS_EX_NOACTIVATE）点按不抢前台焦点：
            // 仅当用户自岛展开后尚未把前台焦点切去别的应用窗口时，才把展开态视作“岛操作中”；
            // 一旦用户点击游戏、浏览器、聊天软件等任意其他窗口，hFg 改变，islandFg 立即失效。
            bool rawEngaged = false;
            try { rawEngaged = !islandFg && _islandEngagedProvider?.Invoke() == true; } catch { }
            if (!rawEngaged)
            {
                _engageOriginHwnd = IntPtr.Zero;
                _engageClearedBySwitch = false;
            }
            else
            {
                if (!_prevRawEngaged)
                {
                    _engageOriginHwnd = hFg;
                    _engageClearedBySwitch = false;
                }
                else if (hFg != IntPtr.Zero && _engageOriginHwnd != IntPtr.Zero && hFg != _engageOriginHwnd)
                {
                    _engageClearedBySwitch = true;
                }
                if (!_engageClearedBySwitch) islandFg = true;
            }
            _prevRawEngaged = rawEngaged;

            if (hFg == IntPtr.Zero) return (false, islandFg, "桌面/无前台", "桌面");
            string pl = proc.ToLowerInvariant();
            if (pl is "explorer" or "shellexperiencehost" or "searchhost" or "searchapp" or "applicationframehost" or "textinputhost" or "progman")
                return (false, islandFg, proc, "系统桌面/开始菜单");

            // 明确游戏进程（商店启动器除外）
            bool isStoreLauncher = pl is "steam" or "steamwebhelper" or "uplay" or "ubisoftconnect" or "upc" or "epicgameslauncher" or "battle.net" or "wegame" or "riotclient";
            bool isKnownGameProc = !isStoreLauncher && (
                pl is "cs2" or "csgo" or "dota2" or "valorant" or "valorant-win64-shipping" or "genshinimpact" or "yuanshen" or "starrail" or "zenlesszonezero" or "wutheringwaves" or "pubg" or "tslgame" or "league of legends" or "leagueclient"
                or "r5apex" or "overwatch" or "cyberpunk2077" or "gta5" or "gta5_enhanced" or "rdr2" or "eldenring" or "forzahorizon5" or "forzahorizon4"
                || pl.EndsWith("-win64-shipping", StringComparison.Ordinal)
                || pl.StartsWith("f1_", StringComparison.Ordinal)
                || pl.StartsWith("forza", StringComparison.Ordinal)
                || pl.StartsWith("dirtrally", StringComparison.Ordinal));

            bool isEngineWindow = cls is "UnityWndClass" or "UnrealWindow" or "LaunchUnrealUWindowsClient";
            string exePath = "";
            if (!isStoreLauncher && (isKnownGameProc || isEngineWindow || includeProtectionDetails))
                exePath = GetExePathCached(pid);

            bool inGameLib = !isStoreLauncher && exePath.Length > 0 && (
                exePath.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase)
                || exePath.Contains(@"\epic games\", StringComparison.OrdinalIgnoreCase)
                || exePath.Contains(@"\xboxgames\", StringComparison.OrdinalIgnoreCase));

            if (isEngineWindow) return (true, false, proc, $"游戏引擎窗口（{cls}），已自动隔离");
            if (isKnownGameProc || inGameLib) return (true, false, proc, $"游戏进程 {proc} 在前台，已自动隔离");

            // 全屏覆盖检测：窗口矩形覆盖显示器 98.5% 以上（游戏无边框全屏、视频全屏、F11 全屏）
            try
            {
                if (GetWindowRect(hFg, out RECT r) && (r.Right - r.Left) > 200 && (r.Bottom - r.Top) > 200)
                {
                    IntPtr mon = MonitorFromWindow(hFg, 2); // MONITOR_DEFAULTTONEAREST
                    var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                    if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi))
                    {
                        double w = r.Right - r.Left, h = r.Bottom - r.Top;
                        double mw = mi.rcMonitor.Right - mi.rcMonitor.Left, mh = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                        bool covers = w >= mw * 0.985 && h >= mh * 0.985;
                        if (covers && !pl.StartsWith("auraisland", StringComparison.Ordinal))
                        {
                            return (true, false, proc, $"前台 {proc} 覆盖全屏（游戏/全屏画面），已自动隔离");
                        }
                    }
                }
            }
            catch { }
return (false, islandFg, proc, islandFg ? "浮光岛在前台" : $"普通窗口前台（{proc}）");
    }

    private string GetExePathCached(uint pid)
    {
        if (pid == 0) return "";
        var now = DateTime.UtcNow;
        if (_exeCachePid == pid && (now - _exeCacheAtUtc).TotalSeconds < 3) return _exeCachePath;
        string path = "";
        try { path = System.Diagnostics.Process.GetProcessById((int)pid).MainModule?.FileName ?? ""; } catch { }
        _exeCachePid = pid;
        _exeCachePath = path;
        _exeCacheAtUtc = now;
        return path;
    }

    private static bool IsWindowOwnedByProcess(uint pid)
    {
        // 当前调用在后台线程：枚举当前线程可见顶层窗口代价略高，这里用 GetGUIThreadInfo / 进程名判断已覆盖，辅助检查忽略
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_VIBRATION
    {
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(int dwUserIndex, ref XINPUT_STATE pState);

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputSetState(int dwUserIndex, ref XINPUT_VIBRATION pVibration);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}
