using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows.Threading;

namespace AuraIsland.Services;

/// <summary>
/// v1.3 屏幕使用时间：只做本机聚合统计（活跃时长、前台应用名/分类、首次/最后活跃时间）。
/// 不截屏、不记录按键、不保存窗口标题或网页内容；数据仅写入 data\screen_usage.json。
/// </summary>
public sealed class UsageDay
{
    public string Date { get; set; } = "";            // 本地日期 yyyy-MM-dd
    public double ActiveSeconds { get; set; }
    public int FirstMinute { get; set; } = -1;        // 当天首次活跃（距 00:00 的分钟数）
    public int LastMinute { get; set; } = -1;         // 当天最后活跃
    public Dictionary<string, double> Categories { get; set; } = new();
    public Dictionary<string, double> Apps { get; set; } = new();
    // 24 小时分桶活跃秒数（下标 0~23 对应 0~23 点），供灵动岛 24h 曲线与热力扇可视化使用
    public List<double> HourlySeconds { get; set; } = new(Enumerable.Repeat(0.0, 24));
}

public sealed class UsageSummary
{
    public string PeriodKey { get; set; } = "today";
    public string PeriodLabel { get; set; } = "今日";
    public DateTime From { get; set; }
    public DateTime To { get; set; }
    public double TotalSeconds { get; set; }
    public int ActiveDays { get; set; }
    public int CalendarDays { get; set; }
    public double AvgSeconds => ActiveDays > 0 ? TotalSeconds / ActiveDays : 0;
    public List<KeyValuePair<string, double>> Categories { get; set; } = new();
    public List<KeyValuePair<string, double>> Apps { get; set; } = new();
    public Dictionary<string, UsageDay> Days { get; set; } = new();
    public UsageDay? Today { get; set; }
    public double AverageFirstMinute { get; set; } = -1;
    public double AverageLastMinute { get; set; } = -1;
    public string PeakDate { get; set; } = "";
    public double PeakSeconds { get; set; }
    public int LateNightDays { get; set; }
    public int EarlyDays { get; set; }

    public string TopCategory => Categories.Count > 0 ? Categories[0].Key : "暂无";
    public string TopApp => Apps.Count > 0 ? Apps[0].Key : "暂无";
}

public sealed class UsageProfile
{
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public List<string> Tags { get; set; } = new();
}

public sealed class ScreenUsageService
{
    public static ScreenUsageService Shared { get; } = new();

    private sealed class StoreFile
    {
        public int Version { get; set; } = 1;
        public Dictionary<string, UsageDay> Days { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, UsageDay> _days = new();
    private DispatcherTimer? _timer;
    private Dispatcher? _dispatcher;
    private DateTime _lastSampleLocal = DateTime.MinValue;
    private DateTime _lastSaveLocal = DateTime.MinValue;
    private bool _loaded;
    private bool _enabled;
    private bool _timerRunning;
    private string _lastApp = "";
    private string _lastCat = "";
    private const int MaxStoredDays = 800;

    public string DataFile => Path.Combine(AppPaths.DataDir, "screen_usage.json");
    public bool IsEnabled => _enabled;
    public bool TimerRunning => _timerRunning;

    private ScreenUsageService() { }

    public void SetEnabled(bool enabled, Dispatcher dispatcher)
    {
        EnsureLoaded();
        _enabled = enabled;
        _dispatcher = dispatcher;
        if (!enabled)
        {
            StopTimerAndSave();
            return;
        }
        if (_timerRunning) return;
        if (_timer == null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            _timer.Tick += (_, _) => Sample();
        }
        _lastSampleLocal = DateTime.MinValue;
        _timer.Start();
        _timerRunning = true;
        Log.Write("屏幕使用时间：已开始本地采样（内存关键词匹配细分归类如B站/腾讯视频/Steam具体游戏，仅落盘归类名与时长，不截屏、不记按键、不写原始窗口标题）");
    }

    public void Start(Dispatcher dispatcher) => SetEnabled(true, dispatcher);

    public void Stop()
    {
        StopTimerAndSave();
    }

    private void StopTimerAndSave()
    {
        if (_timer != null) _timer.Stop();
        if (_timerRunning) Log.Write("屏幕使用时间：已暂停本地采样");
        _timerRunning = false;
        SaveLocked();
    }

    public void Flush() => SaveLocked();

    private void EnsureLoaded()
    {
        lock (_gate)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                if (!File.Exists(DataFile)) return;
                var store = JsonSerializer.Deserialize<StoreFile>(File.ReadAllText(DataFile), JsonOpts);
                if (store?.Days == null) return;
                foreach (var kv in store.Days)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
                    kv.Value.Date = kv.Key;
                    kv.Value.Categories ??= new();
                    kv.Value.Apps ??= new();
                    EnsureHourly(kv.Value);
                    _days[kv.Key] = kv.Value;
                }
                PruneOldLocked();
            }
            catch (Exception ex)
            {
                Log.Write("读取屏幕使用时间数据失败（将重新开始）: " + ex.Message);
                _days.Clear();
            }
        }
    }

    private static void EnsureHourly(UsageDay d)
    {
        if (d.HourlySeconds == null) { d.HourlySeconds = new List<double>(new double[24]); return; }
        if (d.HourlySeconds.Count == 24) return;
        var fixedList = new List<double>(new double[24]);
        for (int i = 0; i < 24 && i < d.HourlySeconds.Count; i++) fixedList[i] = d.HourlySeconds[i];
        d.HourlySeconds = fixedList;
    }

    public static double[] SumHourly(UsageSummary s)
    {
        var arr = new double[24];
        foreach (var kv in s.Days)
        {
            var list = kv.Value?.HourlySeconds;
            if (list == null) continue;
            for (int i = 0; i < 24 && i < list.Count; i++) arr[i] += list[i];
        }
        if (arr.All(x => x <= 0) && s.Today?.HourlySeconds != null)
        {
            for (int i = 0; i < 24 && i < s.Today.HourlySeconds.Count; i++) arr[i] = s.Today.HourlySeconds[i];
        }
        return arr;
    }

    private void PruneOldLocked()
    {
        var cutoff = DateTime.Today.AddDays(-MaxStoredDays).ToString("yyyy-MM-dd");
        foreach (var key in _days.Keys.Where(k => string.CompareOrdinal(k, cutoff) < 0).ToList())
            _days.Remove(key);
    }

    private void SaveLocked()
    {
        try
        {
            lock (_gate)
            {
                _lastSaveLocal = DateTime.Now;
                Directory.CreateDirectory(AppPaths.DataDir);
                PruneOldLocked();
                var store = new StoreFile { Version = 1, Days = new Dictionary<string, UsageDay>(_days) };
                var json = JsonSerializer.Serialize(store, JsonOpts);
                var tmp = DataFile + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                File.Move(tmp, DataFile, true);
            }
        }
        catch (Exception ex)
        {
            Log.Write("保存屏幕使用时间数据失败: " + ex.Message);
        }
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            _days.Clear();
            SaveLocked();
        }
        Log.Write("屏幕使用时间：用户已清空本地记录");
    }

    // ================= 采样 =================
    private void Sample()
    {
        try
        {
            var now = DateTime.Now;
            var last = _lastSampleLocal;
            _lastSampleLocal = now;
            if (GetIdleSeconds() > 75) return;
            if (last == DateTime.MinValue) return;
            double delta = Math.Clamp((now - last).TotalSeconds, 0, 12);
            if (delta <= 0.2) return;

            string app = "桌面/系统", cat = "系统与工具";
            try
            {
                var (proc, title, exePath) = GetForegroundProcessInfo();
                var pl = (proc ?? "").Trim().ToLowerInvariant();
                if (pl.Contains("auraisland"))
                {
                    // 用户点开/悬停浮光岛本身不算一项娱乐应用：归到上一个正在使用的应用
                    app = string.IsNullOrEmpty(_lastApp) ? "浮光岛" : _lastApp;
                    cat = string.IsNullOrEmpty(_lastCat) ? "系统与工具" : _lastCat;
                }
                else
                {
                    (app, cat) = Classify(proc, title, exePath);
                    _lastApp = app; _lastCat = cat;
                }
            }
            catch { }

            var key = now.ToString("yyyy-MM-dd");
            var minute = now.Hour * 60 + now.Minute;
            lock (_gate)
            {
                if (!_days.TryGetValue(key, out var day))
                {
                    day = new UsageDay { Date = key };
                    _days[key] = day;
                }
                day.ActiveSeconds += delta;
                EnsureHourly(day);
                if (now.Hour >= 0 && now.Hour < 24) day.HourlySeconds[now.Hour] += delta;
                if (day.FirstMinute < 0 || minute < day.FirstMinute) day.FirstMinute = minute;
                if (day.LastMinute < 0 || minute > day.LastMinute) day.LastMinute = minute;
                day.Categories[cat] = day.Categories.TryGetValue(cat, out var cs) ? cs + delta : delta;
                day.Apps[app] = day.Apps.TryGetValue(app, out var aps) ? aps + delta : delta;
                if ((now - _lastSaveLocal).TotalSeconds >= 45) SaveLocked();
            }
        }
        catch { }
    }

    private static uint GetIdleSeconds()
    {
        var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
        if (!GetLastInputInfo(ref lii)) return 0;
        return unchecked((uint)Environment.TickCount - lii.dwTime) / 1000u;
    }

    private static (string proc, string title, string exePath) GetForegroundProcessInfo()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return ("", "", "");
        GetWindowThreadProcessId(h, out uint pid);
        if (pid == 0) return ("", "", "");
        string proc = "", exePath = "";
        try
        {
            var p = System.Diagnostics.Process.GetProcessById((int)pid);
            proc = p.ProcessName ?? "";
            try { exePath = p.MainModule?.FileName ?? ""; } catch { }
        }
        catch { }
        var sb = new StringBuilder(256);
        GetWindowText(h, sb, sb.Capacity);
        return (proc, sb.ToString(), exePath);
    }

    private static (string App, string Category) Classify(string proc, string title, string exePath = "")
    {
        var p = (proc ?? "").Trim().ToLowerInvariant();
        var t = title ?? "";
        var tl = t.ToLowerInvariant();

        // 1. Steam / Epic 具体游戏库路径识别：只提取「游戏文件夹名/归类名」，绝不把原始窗口标题写盘
        string ep = (exePath ?? "").Replace('/', '\\');
        if (ep.Contains("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase))
        {
            int idx = ep.IndexOf("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase) + "\\steamapps\\common\\".Length;
            string rest = ep.Substring(idx);
            int slash = rest.IndexOf('\\');
            string folder = slash > 0 ? rest.Substring(0, slash) : rest;
            string gameName = CleanSteamFolderName(folder);
            if (!string.IsNullOrWhiteSpace(gameName))
                return ("Steam · " + gameName, "游戏娱乐");
        }

        // 浏览器：在内存里匹配标题关键词做细粒度归类，只落盘细类名（如「哔哩哔哩」「腾讯视频」），不落原始网页标题
        var browser = BrowserDisplay(p);
        if (browser != null)
        {
            if (ContainsAny(tl, "bilibili", "哔哩哔哩")) return ("哔哩哔哩", "影音视频");
            if (ContainsAny(tl, "腾讯视频", "v.qq.com")) return ("腾讯视频", "影音视频");
            if (ContainsAny(tl, "爱奇艺", "iqiyi")) return ("爱奇艺", "影音视频");
            if (ContainsAny(tl, "优酷", "youku")) return ("优酷", "影音视频");
            if (ContainsAny(tl, "芒果tv", "mgtv")) return ("芒果TV", "影音视频");
            if (ContainsAny(tl, "youtube", "youtu.be")) return ("YouTube", "影音视频");
            if (ContainsAny(tl, "netflix")) return ("Netflix", "影音视频");
            if (ContainsAny(tl, "西瓜视频")) return ("西瓜视频", "影音视频");
            if (ContainsAny(tl, "抖音", "douyin")) return ("抖音", "影音视频");
            if (ContainsAny(tl, "搜狐视频")) return ("搜狐视频", "影音视频");
            if (ContainsAny(tl, "网易云音乐", "music.163")) return ("网易云音乐", "音乐陪伴");
            if (ContainsAny(tl, "qq音乐", "y.qq.com")) return ("QQ音乐", "音乐陪伴");
            if (ContainsAny(tl, "酷狗", "kugou")) return ("酷狗音乐", "音乐陪伴");
            if (ContainsAny(tl, "spotify")) return ("Spotify", "音乐陪伴");
            if (ContainsAny(tl, "豆包", "doubao.com")) return ("豆包", "AI 与数码");
            if (ContainsAny(tl, "deepseek")) return ("DeepSeek", "AI 与数码");
            if (ContainsAny(tl, "kimi.com", "kimi.moonshot", "kimi智能助手")) return ("Kimi", "AI 与数码");
            if (ContainsAny(tl, "腾讯元宝", "yuanbao.tencent", "yuanbao.ai")) return ("腾讯元宝", "AI 与数码");
            if (ContainsAny(tl, "通义", "qianwen", "tongyi.aliyun")) return ("通义千问", "AI 与数码");
            if (ContainsAny(tl, "chatgpt")) return ("ChatGPT", "AI 与数码");
            if (ContainsAny(tl, "claude")) return ("Claude", "AI 与数码");
            if (ContainsAny(tl, "github")) return ("GitHub", "编程与创作");
            if (ContainsAny(tl, "知乎", "zhihu")) return ("知乎", "浏览器与资讯");
            if (ContainsAny(tl, "微博", "weibo")) return ("微博", "浏览器与资讯");
            if (ContainsAny(tl, "小红书", "xiaohongshu")) return ("小红书", "浏览器与资讯");
            if (ContainsAny(tl, "百度文库", "百度")) return ("百度", "浏览器与资讯");
            return (browser, "浏览器与资讯");
        }

        // 影音视频
        if (p is "bilibili" or "哔哩哔哩" or "tencentvideo" or "qqlive" or "iqiyi" or "youku" or "douyin" or "vlc" or "potplayer" or "potplayermini64" or "mpc-hc64" or "mpv" or "video.ui")
            return (FriendlyVideo(p), "影音视频");
        if (ContainsAny(p, "bilibili", "qqlive", "iqiyi", "youku"))
            return (FriendlyVideo(p), "影音视频");

        // 音乐
        if (ContainsAny(p, "applemusic", "itunes", "kugou", "cloudmusic", "qqmusic", "spotify"))
            return (FriendlyMusic(p), "音乐陪伴");

        // AI 工具（与科技数码画像相关）
        if (ContainsAny(p, "doubao", "chatgpt", "claude", "kimi", "deepseek", "tongyi", "wenxinyiyan", "copilot"))
            return (FriendlyAi(p), "AI 与数码");

        // 编程与创作
        if (p is "code" or "devenv" or "pycharm64" or "idea64" or "rider64" or "webstorm64" or "sublime_text" or "notepad++" or "windowsterminal" or "wt" or "pwsh" or "powershell" or "cmd" or "git-bash" or "mintty" or "cursor" or "trae" or "postman" or "docker desktop" or "blender" or "photoshop" or "illustrator" or "premiere" or "afterfx" or "jianying" or "capcut" or "obs64" or "bandicam"
            || ContainsAny(p, "pycharm", "idea64", "rider", "visualstudio", "vscode", "jianying", "capcut"))
            return (FriendlyDev(p), "编程与创作");

        // 办公学习
        if (p is "winword" or "excel" or "powerpnt" or "wps" or "et" or "wpp" or "onenote" or "notion" or "obsidian" or "anki" or "acrord32" or "sumatrapdf" or "notepad" or "wordpad" or "wpspdf" or "foxitpdfreader" or "typora")
            return (FriendlyOffice(p), "办公学习");

        // 社交沟通
        if (p is "wechat" or "weixin" or "wechatappex" or "qq" or "tim" or "dingtalk" or "feishu" or "lark" or "telegram" or "discord" or "slack" or "teams" or "ms-teams" or "outlook" or "thunderbird" or "wxwork"
            || ContainsAny(p, "wechat", "weixin", "telegram", "discord"))
            return (FriendlySocial(p), "社交沟通");

        // 游戏娱乐：平台商店客户端与具体游戏分开记（Steam 商店归「Steam 平台」，具体游戏记具体游戏名）
        if (p is "steam" or "steamwebhelper") return ("Steam 平台", "游戏娱乐");
        if (p is "cs2" or "csgo") return ("Steam · CS2", "游戏娱乐");
        if (p is "dota2") return ("Steam · Dota 2", "游戏娱乐");
        if (p is "pubg" or "tslgame") return ("Steam · PUBG 绝地求生", "游戏娱乐");
        if (p is "valorant" or "valorant-win64-shipping") return ("无畏契约", "游戏娱乐");
        if (p is "genshinimpact" or "yuanshen") return ("原神", "游戏娱乐");
        if (p is "starrail") return ("崩坏：星穹铁道", "游戏娱乐");
        if (p is "zenlesszonezero") return ("绝区零", "游戏娱乐");
        if (p is "wutheringwaves") return ("鸣潮", "游戏娱乐");
        if (p is "uplay" or "ubisoftconnect" or "upc") return ("育碧 Connect", "游戏娱乐");
        if (p is "epicgameslauncher") return ("Epic 平台", "游戏娱乐");
        if (p is "battle.net") return ("战网平台", "游戏娱乐");
        if (p is "wegame") return ("WeGame 平台", "游戏娱乐");
        if (ContainsAny(p, "league of legends", "leagueclient")) return ("英雄联盟", "游戏娱乐");
        // 常见游戏 exe 兜底（不在列表的 Steam 游戏已通过上方 steamapps\common 路径覆盖）
        if (p.EndsWith("-win64-shipping", StringComparison.Ordinal))
        {
            string stem = p.Replace("-win64-shipping", "");
            stem = char.ToUpperInvariant(stem[0]) + stem.Substring(1);
            return ("游戏 · " + stem, "游戏娱乐");
        }

        // 未识别游戏：检查 exe 是否位于常见非 C 盘游戏安装目录（带 Game 目录特征）不做猜测，保持其他归类

        // 系统与工具
        if (p is "explorer" or "searchhost" or "startmenuexperiencehost" or "shellexperiencehost" or "taskmgr" or "systemsettings" or "control" or "lockapp" or "logonui" or "dwm" or "applicationframehost" or "textinputhost")
            return ("桌面/系统", "系统与工具");

        if (string.IsNullOrWhiteSpace(p)) return ("未知", "其他");
        var name = p.Length <= 16 ? char.ToUpperInvariant(p[0]) + p.Substring(1) : p.Substring(0, 16);
        return (name, "其他");
    }

    private static bool ContainsAny(string s, params string[] keys) => keys.Any(k => s.Contains(k, StringComparison.OrdinalIgnoreCase));

    private static string? BrowserDisplay(string p) => p switch
    {
        "msedge" => "Edge",
        "chrome" => "Chrome",
        "firefox" => "Firefox",
        "quark" => "夸克",
        "qqbrowser" => "QQ 浏览器",
        "360se" or "360chrome" or "360chromex" => "360 浏览器",
        "sogouexplorer" => "搜狗浏览器",
        "brave" => "Brave",
        "opera" => "Opera",
        "vivaldi" => "Vivaldi",
        "uc" or "ucbrowser" => "UC 浏览器",
        "2345explorer" => "2345 浏览器",
        "baidubrowser" => "百度浏览器",
        _ => null
    };

    private static string FriendlyVideo(string p) => p switch
    {
        "bilibili" or "哔哩哔哩" => "哔哩哔哩",
        "tencentvideo" or "qqlive" => "腾讯视频",
        "iqiyi" => "爱奇艺",
        "youku" => "优酷",
        "douyin" => "抖音",
        _ => "影音播放器"
    };

    private static string FriendlyMusic(string p) => p switch
    {
        var x when x.Contains("applemusic") || x.Contains("itunes") => "Apple Music",
        var x when x.Contains("kugou") => "酷狗音乐",
        var x when x.Contains("cloudmusic") => "网易云音乐",
        var x when x.Contains("qqmusic") => "QQ 音乐",
        var x when x.Contains("spotify") => "Spotify",
        _ => "音乐播放器"
    };

    private static string FriendlyAi(string p) => p switch
    {
        var x when x.Contains("doubao") => "豆包",
        var x when x.Contains("chatgpt") => "ChatGPT",
        var x when x.Contains("claude") => "Claude",
        var x when x.Contains("kimi") => "Kimi",
        var x when x.Contains("deepseek") => "DeepSeek",
        var x when x.Contains("tongyi") => "通义",
        _ => "AI 助手"
    };

    private static string FriendlyDev(string p) => p switch
    {
        "code" => "VS Code",
        "devenv" => "Visual Studio",
        "pycharm64" => "PyCharm",
        "idea64" => "IntelliJ IDEA",
        "rider64" => "Rider",
        "webstorm64" => "WebStorm",
        "sublime_text" => "Sublime Text",
        "notepad++" => "Notepad++",
        "windowsterminal" or "wt" or "pwsh" or "powershell" or "cmd" => "终端",
        "cursor" => "Cursor",
        "trae" => "Trae",
        "blender" => "Blender",
        "photoshop" => "Photoshop",
        "premiere" => "Premiere",
        "afterfx" => "After Effects",
        "jianying" => "剪映",
        "obs64" => "OBS",
        _ => p.Length > 0 ? char.ToUpperInvariant(p[0]) + p.Substring(1) : "开发工具"
    };

    private static string FriendlyOffice(string p) => p switch
    {
        "winword" => "Word",
        "excel" => "Excel",
        "powerpnt" => "PowerPoint",
        "wps" or "wpspdf" => "WPS",
        "et" => "WPS 表格",
        "wpp" => "WPS 演示",
        "notepad" => "记事本",
        "onenote" => "OneNote",
        "notion" => "Notion",
        "obsidian" => "Obsidian",
        "anki" => "Anki",
        "acrord32" or "sumatrapdf" or "foxitpdfreader" => "PDF 阅读器",
        "typora" => "Typora",
        _ => "办公学习应用"
    };

    private static string FriendlySocial(string p) => p switch
    {
        "wechat" or "weixin" or "wechatappex" => "微信",
        "qq" or "tim" => "QQ",
        "wxwork" or "wecom" => "企业微信",
        "dingtalk" => "钉钉",
        "feishu" or "lark" => "飞书",
        "telegram" => "Telegram",
        "discord" => "Discord",
        "slack" => "Slack",
        "teams" or "ms-teams" => "Teams",
        "outlook" => "Outlook",
        "thunderbird" => "邮件",
        _ => "即时通讯"
    };

    private static string FriendlyGame(string p) => p switch
    {
        "steam" or "steamwebhelper" => "Steam",
        "uplay" or "ubisoftconnect" or "upc" => "育碧",
        "epicgameslauncher" => "Epic Games",
        "battle.net" => "战网",
        "wegame" => "WeGame",
        "riotclient" => "Riot Client",
        "cs2" => "CS2",
        "valorant" => "无畏契约",
        _ => "游戏"
    };

    private static string CleanSteamFolderName(string folder)
    {
        string f = (folder ?? "").Trim();
        if (string.IsNullOrEmpty(f)) return "";
        string fl = f.ToLowerInvariant();
        if (fl is "steamworks shared" or "commonredist" or "directx redist") return "";
        return fl switch
        {
            "counter-strike global offensive" or "cs2" => "CS2",
            "counter-strike" => "CS 1.6",
            "dota 2 beta" or "dota2" => "Dota 2",
            "pubg" => "PUBG 绝地求生",
            "apex legends" => "Apex 英雄",
            "apex" => "Apex 英雄",
            "elden ring" => "艾尔登法环",
            "blackmythwukong" or "black myth wukong" => "黑神话：悟空",
            "palworld" => "幻兽帕鲁",
            "forza horizon 5" or "forza horizon 4" or "forzahorizon5" => "极限竞速：地平线",
            "cyberpunk 2077" => "赛博朋克 2077",
            "red dead redemption 2" => "荒野大镖客 2",
            "gta v" or "grand theft auto v" => "GTA V",
            "valorant" => "无畏契约",
            "wallpaper_engine" or "wallpaper engine" => "Wallpaper Engine",
            _ => f.Length > 24 ? f.Substring(0, 24) : f
        };
    }

    // ================= 聚合 =================
    public UsageSummary BuildSummary(string periodKey, DateTime? nowOverride = null)
    {
        EnsureLoaded();
        var now = nowOverride ?? DateTime.Now;
        var today = now.Date;
        DateTime from;
        string label;
        switch (periodKey)
        {
            case "week":
                from = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
                label = "本周";
                break;
            case "month":
                from = new DateTime(today.Year, today.Month, 1);
                label = "本月";
                break;
            case "year":
                from = new DateTime(today.Year, 1, 1);
                label = "今年";
                break;
            default:
                periodKey = "today"; from = today; label = "今日";
                break;
        }

        var summary = new UsageSummary
        {
            PeriodKey = periodKey,
            PeriodLabel = label,
            From = from,
            To = today,
            CalendarDays = Math.Max(1, (today - from).Days + 1)
        };

        lock (_gate)
        {
            var catTotals = new Dictionary<string, double>();
            var appTotals = new Dictionary<string, double>();
            double firstSum = 0, lastSum = 0; int firstN = 0, lastN = 0;
            foreach (var kv in _days.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (!DateTime.TryParse(kv.Key, out var d)) continue;
                d = d.Date;
                if (d < from || d > today) continue;
                var day = kv.Value;
                if (day.ActiveSeconds <= 0.5) continue;
                summary.Days[kv.Key] = day;
                summary.TotalSeconds += day.ActiveSeconds;
                summary.ActiveDays++;
                if (day.FirstMinute >= 0) { firstSum += day.FirstMinute; firstN++; }
                if (day.LastMinute >= 0)
                {
                    lastSum += day.LastMinute; lastN++;
                    if (day.LastMinute >= 23 * 60) summary.LateNightDays++;
                }
                if (day.FirstMinute >= 0 && day.FirstMinute <= 8 * 60) summary.EarlyDays++;
                if (day.ActiveSeconds > summary.PeakSeconds)
                {
                    summary.PeakSeconds = day.ActiveSeconds;
                    summary.PeakDate = kv.Key;
                }
                foreach (var c in day.Categories) catTotals[c.Key] = (catTotals.TryGetValue(c.Key, out var v) ? v : 0) + c.Value;
                foreach (var a in day.Apps) appTotals[a.Key] = (appTotals.TryGetValue(a.Key, out var v) ? v : 0) + a.Value;
            }
            summary.Categories = catTotals.OrderByDescending(k => k.Value).ThenBy(k => k.Key).ToList();
            summary.Apps = appTotals.OrderByDescending(k => k.Value).ThenBy(k => k.Key).ToList();
            summary.AverageFirstMinute = firstN > 0 ? firstSum / firstN : -1;
            summary.AverageLastMinute = lastN > 0 ? lastSum / lastN : -1;
            _days.TryGetValue(today.ToString("yyyy-MM-dd"), out var todayDay);
            summary.Today = todayDay;
        }
        return summary;
    }

    public static string FormatDuration(double seconds)
    {
        if (seconds < 1) return "0 分钟";
        var mins = (int)Math.Round(seconds / 60.0);
        if (mins < 1) return "<1 分钟";
        if (mins < 60) return $"{mins} 分钟";
        return $"{mins / 60} 小时 {mins % 60} 分钟";
    }

    public static string FormatClock(double minuteOfDay)
    {
        if (minuteOfDay < 0) return "—";
        var m = ((int)Math.Round(minuteOfDay) % 1440 + 1440) % 1440;
        return $"{m / 60:00}:{m % 60:00}";
    }

    public static double ShareOf(IEnumerable<KeyValuePair<string, double>> list, string key, double total)
    {
        if (total <= 0) return 0;
        var v = list.FirstOrDefault(x => x.Key == key).Value;
        return v / total;
    }

    // ================= 本地免 Key 画像 =================
    public static UsageProfile BuildLocalProfile(UsageSummary s)
    {
        var p = new UsageProfile();
        var label = s.PeriodLabel;
        if (s.TotalSeconds < 60)
        {
            p.Title = $"{label}画像：还在积累数据";
            p.Text = "目前记录还不到 1 分钟，正常用一会儿电脑后再回来刷新，就能看到基于本地活跃时长的周期画像。";
            return p;
        }

        double total = s.TotalSeconds;
        double share(string cat) => ShareOf(s.Categories, cat, total);
        var tags = new List<string>();
        var top = s.TopCategory;
        double topShare = s.Categories.Count > 0 ? s.Categories[0].Value / total : 0;
        double devShare = share("编程与创作");
        double officeShare = share("办公学习");
        double videoShare = share("影音视频");
        double musicShare = share("音乐陪伴");
        double socialShare = share("社交沟通");
        double gameShare = share("游戏娱乐");
        double browserShare = share("浏览器与资讯");
        double aiShare = share("AI 与数码");

        bool techLikely = aiShare >= 0.06 || s.Apps.Take(5).Any(a => a.Key is "豆包" or "ChatGPT" or "Claude" or "DeepSeek" or "Cursor" or "VS Code" or "终端") && (browserShare + devShare + aiShare) >= 0.35;
        if (techLikely || (browserShare >= 0.4 && s.Apps.Any(a => a.Key is "Edge" or "Chrome") && devShare + aiShare >= 0.1))
            tags.Add("科技/数码爱好者");
        if (devShare + officeShare >= 0.35 || top is "编程与创作" or "办公学习")
            tags.Add("专注学习型");
        if (videoShare >= 0.3 || top == "影音视频")
            tags.Add("影音探索者");
        if (musicShare >= 0.22)
            tags.Add("音乐陪伴型");
        if (socialShare >= 0.25)
            tags.Add("高频社交派");
        if (gameShare >= 0.22)
            tags.Add("游戏玩家");
        if (tags.Count == 0 && browserShare >= 0.35)
            tags.Add("信息收集者");
        if (s.ActiveDays >= 3 && s.AvgSeconds >= 90 * 60)
            tags.Add("节奏稳定型");
        if (s.AverageFirstMinute >= 0 && s.AverageFirstMinute <= 8 * 60 && s.ActiveDays >= 2)
            tags.Add("早起行动派");
        if (s.AverageLastMinute >= 23 * 60 + 15)
            tags.Add("夜间灵感型");
        if (tags.Count == 0 || (s.ActiveDays >= 2 && topShare < 0.42 && s.TotalSeconds >= 20 * 60))
            tags.Add("多线均衡型");

        tags = tags.Distinct().Take(3).ToList();
        if (tags.Count == 0) tags.Add("轻量使用者");

        p.Tags = tags;
        p.Title = $"{label}画像：{string.Join(" × ", tags)}";

        var sb = new StringBuilder();
        sb.Append($"{label}累计活跃 {FormatDuration(s.TotalSeconds)}");
        if (s.ActiveDays > 1) sb.Append($"，{s.ActiveDays} 个活跃日，活跃日均 {FormatDuration(s.AvgSeconds)}");
        if (!string.IsNullOrEmpty(s.PeakDate) && DateTime.TryParse(s.PeakDate, out var pd))
            sb.Append($"，最投入的一天是 {pd:M月d日}（{FormatDuration(s.PeakSeconds)}）");
        sb.Append("。");
        if (s.TopCategory != "暂无")
        {
            var topCatPct = (int)Math.Round(topShare * 100);
            sb.Append($" 时间最集中在「{s.TopCategory}」({topCatPct}%)");
            if (s.TopApp != "暂无" && s.TopApp != s.TopCategory) sb.Append($"；单应用最高是「{s.TopApp}」");
            sb.Append("。");
        }
        if (s.AverageFirstMinute >= 0 && s.AverageLastMinute >= 0)
            sb.Append($" 活跃时段大约从 {FormatClock(s.AverageFirstMinute)} 到 {FormatClock(s.AverageLastMinute)}。");

        string advice;
        if (videoShare >= 0.3) advice = "影音娱乐占比最高：试试给刷视频设 25 分钟番茄钟，到点起身活动一下，把时间留给真正想做的事。";
        else if (devShare + officeShare >= 0.35) advice = "专注类内容占比高，这是你的优势；记得每 45–60 分钟远眺或走动 2 分钟，别让久坐偷走状态。";
        else if (socialShare >= 0.25) advice = "社交沟通比较频繁：可以把群消息集中到固定时段回复，给深度专注留出整块时间。";
        else if (gameShare >= 0.22) advice = "游戏娱乐是主要放松方式：给自己设一个结束时间点，玩完再切回学习/工作会更轻松。";
        else if (browserShare >= 0.35) advice = "浏览器与资讯占比最高：收藏夹里挑重点看，比无意识刷标签页更省精力。";
        else advice = "整体分布比较均衡，保持规律作息比单看时长更重要。";
        sb.Append(" " + advice);
        p.Text = sb.ToString();
        return p;
    }

    // ================= 可选 API 评测（仅用户点击时触发） =================
    public static async Task<string> BuildApiProfileAsync(AppSettings settings, UsageSummary s, CancellationToken ct = default)
    {
        if (settings.UsageApiMode == "local")
            throw new InvalidOperationException("当前屏幕画像设为纯本地免 Key；如需 AI 深度评测，到「AI 与 API」切到使用全局 API。");

        var stats = new
        {
            period = s.PeriodLabel,
            from = s.From.ToString("yyyy-MM-dd"),
            to = s.To.ToString("yyyy-MM-dd"),
            activeDays = s.ActiveDays,
            totalMinutes = Math.Round(s.TotalSeconds / 60.0),
            avgMinutesPerActiveDay = Math.Round(s.AvgSeconds / 60.0),
            avgFirstActive = FormatClock(s.AverageFirstMinute),
            avgLastActive = FormatClock(s.AverageLastMinute),
            categories = s.Categories.Select(x => new { name = x.Key, minutes = Math.Round(x.Value / 60.0) }).ToList(),
            topDetailAppsAndContent = s.Apps.Take(12).Select(x => new { name = x.Key, minutes = Math.Round(x.Value / 60.0) }).ToList(),
            dailyMinutes = s.Days.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => new { date = d.Key, minutes = Math.Round(d.Value.ActiveSeconds / 60.0) }).TakeLast(120).ToList()
        };
        var statsJson = JsonSerializer.Serialize(stats, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        const string sys = "你是善意的个人数字习惯观察员。只根据用户提供的【本地聚合统计】写一段中文趣味周期画像，可参考细分项（如哔哩哔哩、腾讯视频、Steam具体游戏、豆包等网页或软件）指出时间主要花在哪件事上。不得编造数据，不做医学或心理人格诊断。格式：第一行「画像标签：...」；第二行「解读：...」；第三行「建议：...」。总字数 120–200 字，语气轻松、具体、有帮助。";
        string user = "请根据以下聚合统计数据生成周期画像（只包含聚合分类名、细分归类名与时长数字，不含原始窗口标题）：\n" + statsJson;
        string text = await GlobalApiClient.CompleteAsync(settings, "usage", sys, user, null, ct).ConfigureAwait(false);
        text = text.Trim();
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("API 返回内容为空");
        return text;
    }

    // ================= Win32 =================
    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
}