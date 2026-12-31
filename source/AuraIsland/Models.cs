using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using AuraIsland.Services;

namespace AuraIsland;

public class AppSettings
{
    public bool Enabled { get; set; } = true;
    public bool AutoStart { get; set; } = true;
    public int AutoHideMinutes { get; set; } = 3;          // 0 = never
    public string ThemeMode { get; set; } = "Dark";         // Auto / Dark / Light
    public string AccentMode { get; set; } = "Auto";        // Auto / Custom / Wallpaper
    public string AccentHex { get; set; } = "#7FB2FF";
    public double BackgroundOpacity { get; set; } = 0.92;
    public bool StartAnimation { get; set; } = true;
    public bool HoverExpand { get; set; } = false;
    public bool ShowWeather { get; set; } = true;
    public bool ShowDeviceToasts { get; set; } = true;
    public bool ShowMedia { get; set; } = true;
    public bool ShowLyrics { get; set; } = true;
    public bool OnlineLyrics { get; set; } = true;         // 本地找不到时联网匹配并缓存到 data\lyrics
    public bool AutoChorus { get; set; } = true;            // 无 [chorus:] 标记时智能识别重复副歌段
    public bool ShowWave { get; set; } = true;
    public string MediaVisualStyle { get; set; } = "wave"; // wave / bars / dots / off
    public string ArtworkStyle { get; set; } = "square";   // square(圆角方封面) / vinyl(黑胶旋转) / off(关闭封面)
    public bool PillShowArtwork { get; set; } = true;       // 胶囊折叠时也显示小封面
    public bool ShowMediaStack { get; set; } = true;        // 切换播放内容时保留上一个媒体，按应用归类
    public int MediaStackMax { get; set; } = 10;            // 兼容旧版：堆叠应用分类上限（1~10）
    public int MediaStackMaxApps { get; set; } = 10;        // 1.2.6：最多保留 10 个应用/站点分类
    public int MediaStackMaxPerApp { get; set; } = 10;      // 1.2.6：每个分类最多保留最近 10 条
    public string MediaStackLayout { get; set; } = "row";   // row(横排) / list(竖排) / compact(紧凑)
    public string MediaStackMotion { get; set; } = "fade";  // fade(淡入) / slide(滑入) / off(无动效)
    public string MediaStackScope { get; set; } = "all";    // all(全部) / browser(仅网页视频) / music(仅音乐播放器)
    public bool ShowVideoSubtitles { get; set; } = true;    // 同步网页视频字幕（读取网页已开启的 CC/字幕）
    public bool EnableMiniVideo { get; set; } = true;       // 允许浏览器视频打开实时小窗
    public bool ShowInlineVideo { get; set; } = true;       // 1.2.5：胶囊缩略图 + 详情卡内嵌 16:9 动态视频小窗（低帧率抓帧）
    // 1.2.6：视频小窗（独立小窗 / 岛内小屏）尺寸位置记忆、后台续播与控制
    public bool VideoKeepAlive { get; set; } = true;        // 浏览器最小化时让视频小窗继续后台播放（临时保活，收起即还原）
    public bool VideoMiniExpanded { get; set; } = false;    // 独立小窗上次是否放大
    public double VideoMiniLeft { get; set; } = -1;         // 上次位置（DIP），负值表示首次用默认右下角
    public double VideoMiniTop { get; set; } = -1;
    public double VideoMiniWidth { get; set; } = 380;
    public double VideoMiniHeight { get; set; } = 264;
    public double VideoMiniExpandedWidth { get; set; } = 600;
    public double VideoMiniExpandedHeight { get; set; } = 386;
    public double VideoMiniVolumeStep { get; set; } = 5;    // 小窗音量按钮步进（%）
    public string VideoViewMode { get; set; } = "inline";   // inline(岛内小屏) / window(独立小窗)

    // 1.3：屏幕使用时间（本地聚合统计，不截屏、不记按键；可选 API 画像默认关闭）
    public bool EnableScreenUsage { get; set; } = true;     // 是否记录本机活跃时长与前台应用分类
    public string UsageApiUrl { get; set; } = "";           // OpenAI 兼容 API 地址，留空=默认本地免 Key
    public string UsageApiKey { get; set; } = "";
    public string UsageApiModel { get; set; } = "gpt-4o-mini";

    // 1.4 一体版：灵动岛前排「屏幕使用 + 可视化 DIY + 液态玻璃」
    public string DetailHomeTab { get; set; } = "usage";       // usage(默认·屏幕) / pet(灵宠) / media(媒体) / daily(日常)
    public string UsageDefaultChart { get; set; } = "ring";    // ring(星环) / hourly(24h曲线) / heat(热力扇) / bars(条形)
    public string UsagePalette { get; set; } = "aurora";       // aurora / sunset / mint / sakura / mono
    public double UsageDailyGoalHours { get; set; } = 8;       // 每日屏幕目标小时（2~16）
    public bool PillShowUsage { get; set; } = false;           // 胶囊非播放态显示今日用时小标（默认关，保持胶囊干净）
    public double GlassTransparency { get; set; } = 0.35;      // 玻璃通透度 0.1~0.8（越高越通透，液态玻璃卡片底透明度随之调节）

    // 1.4 Wallpaper Engine 实时小壁纸（抓 WE 渲染子窗口画面：无桌面图标、不糊、不动桌面壁纸）
    public bool LiveWallpaperEnabled { get; set; } = true;     // 开启后，壁纸背景优先实时显示 WE 正在播放的画面；抓不到回退清晰静态预览
    public double LiveWallpaperDim { get; set; } = 0.24;       // 壁纸柔光遮罩 0~0.6（默认很轻，边缘略深保证白字可读，中间人物通透）
    public double LiveWallpaperBlur { get; set; } = 0;         // 壁纸模糊 0~20，默认 0 完全不糊
    public int LiveWallpaperFps { get; set; } = 4;
    public string LiveWallpaperFit { get; set; } = "smart";   // smart(竖岛完整显示人物/横胶囊铺满，默认) / fill(始终铺满裁两侧) / fit(始终完整人物)             // 刷新档位 2(省电)/4(均衡)/8(流畅)，胶囊态自动降频
    public double MiniWallpaperScale { get; set; } = 1.0;     // 展开态 1:1 小壁纸整体等比缩放 0.4~1.0（宽高永远按原比例一起缩，不会变形）

    // 1.4 小灵宠（个人学习娱乐用途；默认免 Key 本地对话）
    public bool PetEnabled { get; set; } = true;
    public bool PetShowInPill { get; set; } = true;            // 胶囊右侧显示小灵宠头像（点一下进灵宠页并卖萌）
    public bool PetAnimations { get; set; } = true;            // 可爱动作动画开关；关闭后完全静止最省电
    public string PetSpecies { get; set; } = "cat";            // cat / blue / shiba / bunny / panda / penguin
    public string PetNickname { get; set; } = "团子";
    public string PetPersonality { get; set; } = "软萌";        // 软萌 / 元气 / 傲娇 / 理智
    public string PetAccessory { get; set; } = "none";         // none / bow / crown / glasses / berry / star
    public double PetScale { get; set; } = 1.0;                // 0.75 ~ 1.30
    public string PetCustomMode { get; set; } = "sticker";     // sticker(抠图贴纸) / badge(圆徽章) / card(圆角卡片)
    public string PetCustomImagePath { get; set; } = "";
    public bool PetUseCustomImage { get; set; } = false;
    public bool PetUseApi { get; set; } = false;               // 默认 false = 免 Key 本地对话；true = 走 API 消耗 Token
    public string PetApiUrl { get; set; } = "";                // 留空沿用上方 UsageApiUrl
    public string PetApiKey { get; set; } = "";                // 留空沿用上方 UsageApiKey（一个 API 全系统共用）
    public string PetApiModel { get; set; } = "";              // 留空沿用上方 UsageApiModel

    // 1.4 Token 账本（本地记录浮光岛内 API 调用与手动记账，只存 data\，不进分享包）
    public bool TokenNotifyOnUse { get; set; } = true;         // 每次 API 调用后灵动岛提醒本次消耗 tokens
    public long TokenDailyBudget { get; set; } = 50000;        // 每日 Token 预算护栏（0 = 不限；超额弹窗确认后才调用，绝不偷跑）
    public double TokenPricePerMillion { get; set; } = 0;      // 自填单价（元/百万 tokens），0 = 只记 tokens 不估算金额

    // 1.4 轻量学习专注：正/倒计时 + 一键学习 + 分时段鼓励（全部本地，不读取学习内容）
    public string StudyTimerMode { get; set; } = "countdown"; // countdown(倒计时，默认) / countup(正计时)
    public int StudyCountdownMinutes { get; set; } = 25;       // 25 / 45 / 60
    public bool StudyEncouragementEnabled { get; set; } = true;
    public string StudyMorningTime { get; set; } = "07:00";
    public string StudyNoonTime { get; set; } = "12:00";
    public string StudyNightTime { get; set; } = "23:30";
    public string StudyMorningMessage { get; set; } = "早安，不用急着满分。先专注这一小步，今天也会很有收获。";
    public string StudyNoonMessage { get; set; } = "先好好吃饭，再慢慢继续。休息不是偷懒，是在找回专注力。";
    public string StudyNightMessage { get; set; } = "已经很晚了，你今天的努力算数。收个尾就休息吧，别熬坏身体。";
    public string StudyEncouragementSource { get; set; } = "custom"; // custom(固定文案) / daily(每日随机·免Key) / api(AI生成)
    // AI 生成文案缓存，格式为 yyyyMMdd|文案：每个时段每天最多生成一次，重启不重复请求。
    public string StudyEncouragementApiCacheMorning { get; set; } = "";
    public string StudyEncouragementApiCacheNoon { get; set; } = "";
    public string StudyEncouragementApiCacheNight { get; set; } = "";

    // 1.4 第二批：全局统一 API（粘贴即识别，灵宠/屏幕画像共用，也可各自单独设置）
    public string GlobalApiPreset { get; set; } = "deepseek";  // deepseek / openai / anthropic / gemini / kimi / qwen / zhipu / siliconflow / custom
    public string PetApiMode { get; set; } = "global";         // global(共用全局 API，默认) / custom(灵宠单独 API) / local(纯本地免 Key)
    public string UsageApiMode { get; set; } = "global";       // global(本地免 Key 日常统计；AI 深度画像用全局 API) / local(屏幕画像只用本地免 Key)
    public string PetChatSystemExtra { get; set; } = "";       // 用户可选：给灵宠补充性格/偏好设定

    // 1.4 第二批：苹果式液态玻璃页签滑块 + 横滑切页
    public bool LiquidTabBar { get; set; } = true;             // 页签液态玻璃滑块与果冻过渡
    public bool TabSwipeGesture { get; set; } = true;          // 在页签栏或内容空白处左右滑动切换一级页签

    // 1.4 第二批：连击快速收回（悬停拉开后连点几下收回）
    public bool MultiClickCollapseEnabled { get; set; } = true;
    public int MultiClickCount { get; set; } = 3;              // 2 双击 / 3 三击（默认） / 4 四击
    public string MultiClickTarget { get; set; } = "peek";     // peek(收回细线，默认) / pill(收回胶囊)

    // 1.4 第二批：Xbox 手柄全键适配与游戏隔离
    public string GamepadMode { get; set; } = "active_only";   // active_only(仅灵动岛展开且在前台时响应，最安全默认) / smart(非游戏时均可用) / off(关闭手柄控制)
    public double GamepadVibration { get; set; } = 0.35;       // 0~1 震动强度（0 = 不振动）
    public bool GamepadVibrateFeedback { get; set; } = true;   // 切页/按键轻微震动反馈

    // 1.4 第二批：屏幕统计细粒度与图表 DIY 面板（整体框架内自动 DIY）
    public string UsageGranularity { get; set; } = "detail";   // detail(细分：B站/腾讯视频/Steam具体游戏等，默认) / category(仅应用大类)
    public bool UsageShowHero { get; set; } = true;
    public bool UsageShowChart { get; set; } = true;
    public bool UsageShowSubApps { get; set; } = true;         // 具体软件与内容明细排行卡
    public bool UsageShowDiy { get; set; } = true;
    public bool UsageShowProfile { get; set; } = true;
    public bool UsageShowToken { get; set; } = true;
    public string UsageCardOrder { get; set; } = "hero,chart,subapps,diy,profile,token"; // 卡片顺序键（逗号分隔）
    public string UsagePresetLayout { get; set; } = "standard"; // standard(标准全景) / minimal(极简数据) / review(深度复盘) / custom

    // 灵动岛位置与多显示器
    public string IslandPosition { get; set; } = "Center"; // Left / LeftQuarter / Center / RightQuarter / Right
    public string ScreenTarget { get; set; } = "Primary";  // Primary / Secondary / Cursor
    public double OffsetX { get; set; } = 0;               // 水平微调 px
    public double OffsetY { get; set; } = 8;               // 距屏幕顶部下移 px
    public string Orientation { get; set; } = "Horizontal"; // Horizontal(横向胶囊) / Vertical(竖向胶囊)
    public bool PillCompact { get; set; } = true;          // 紧凑精简胶囊：按内容自适应宽窄
    public bool AutoSyncDesktopColor { get; set; } = true; // 壁纸变化时平滑跟随主色（轻量定时检查，不采集屏幕像素）
    public bool UseCustomPos { get; set; } = false;        // 鼠标拖拽自定义摆放位置
    public string CustomScreenDevice { get; set; } = "";   // 拖拽落点所在显示器的 DeviceName
    public double CustomOffsetFromLeft { get; set; } = 480; // 胶囊中心相对该屏 WorkArea 左边缘的 DIP 偏移
    public double CustomOffsetFromTop { get; set; } = 14;   // 胶囊顶部相对该屏 WorkArea 顶部的 DIP 偏移

    // 与朝夕书架 / 其它桌面灵动岛的共存与选择
    public string CoexistMode { get; set; } = "Auto";      // Auto(共存自动避让) / OnlyAura(优先浮光岛) / OnlyOther(优先其它，浮光岛退到托盘)
    public bool AvoidOtherIslands { get; set; } = true;
    public int NotifyPort { get; set; } = 18765;           // 仅用于本机 /ping 在线检测，不接收消息
    public bool AllowQuickJump { get; set; } = true;       // 媒体卡跳回播放源与快捷控制
    public bool LiquidGlass { get; set; } = true;
    public bool QuietMode { get; set; } = false;
    public string City { get; set; } = "北京";
    public double Latitude { get; set; } = 39.904;
    public double Longitude { get; set; } = 116.407;

    // DIY
    public bool UseCustomImage { get; set; } = false;
    public string CustomImagePath { get; set; } = "";
    public double ImageBlur { get; set; } = 16;
    public double ImageDim { get; set; } = 0.42;

    // Wallpaper Engine link (static preview + palette, no live wallpaper hook)
    public bool AutoDetectWe { get; set; } = true;         // 自动识别本机是否已购装 Wallpaper Engine
    public bool AutoApplyWeTheme { get; set; } = true;      // 自动让灵动岛主题跟随当前壁纸配色（无 WE 时回退桌面壁纸取色）
    public bool FollowWallpaper { get; set; } = false;
    public bool UseWallpaperAsIslandBg { get; set; } = false;
    public string WallpaperEnginePath { get; set; } = "";
    public string WallpaperImagePath { get; set; } = "";
    public string WallpaperTitle { get; set; } = "";
    public string WallpaperSourceTag { get; set; } = "";   // 自动联动来源指纹，避免每次启动重复复制预览

    // Update
    public string KeepOldVersionPolicy { get; set; } = "Keep"; // Keep / Overwrite
    public string UpdateFeedUrl { get; set; } = "";            // 留空 = 内置官方更新源（GitHub update-feed.json）
    public bool CheckUpdatesOnStart { get; set; } = false;
    public string UpdateCheckMode { get; set; } = "Notify";   // Manual(手动) / Notify(启动时检查提醒) / Auto(自动更新，按保留/覆盖策略)
    public bool? UpdateDefaultsV141 { get; set; }             // v1.4.1 一次性迁移标记：老用户首次升级自动启用「启动检查提醒」

    [JsonIgnore] public string RootDir { get; set; } = "";
    [JsonIgnore] public string DataDir => Path.Combine(RootDir, "data");
    [JsonIgnore] public string VersionsDir => Path.Combine(RootDir, "versions");
    [JsonIgnore] public string SettingsPath => Path.Combine(DataDir, "settings.json");
}

public class WeatherData
{
    public double Temp { get; set; }
    public double FeelsLike { get; set; }
    public double MaxTemp { get; set; }
    public double MinTemp { get; set; }
    public double Humidity { get; set; }
    public int WeatherCode { get; set; }
    public double Precipitation { get; set; }
    public int RainProbability { get; set; }
    public int IsDay { get; set; } = 1;
    public string Condition { get; set; } = "";
    public string Advice { get; set; } = "";
    public string AdviceShort { get; set; } = "";
    public bool IsRainy { get; set; }
    public DateTime UpdatedAt { get; set; }
    public bool FromCache { get; set; }
    public bool Offline { get; set; }
}

public class CalendarSnapshot
{
    public string SolarTerm { get; set; } = "";
    public string SolarTermNote { get; set; } = "";
    public string LunarText { get; set; } = "";
    public string FestivalToday { get; set; } = "";
    public string NextFestivalName { get; set; } = "";
    public int DaysToNextFestival { get; set; }
    public string NextSolarTermName { get; set; } = "";
    public int DaysToNextSolarTerm { get; set; }
    public string DayText { get; set; } = "";
    public string FullDate { get; set; } = "";
}

public class BatteryPart : INotifyPropertyChanged
{
    private string _label = "";
    private int? _level;
    private bool _charging;
    public string Label { get => _label; set { _label = value; OnChanged(); } }
    public int? Level
    {
        get => _level;
        set
        {
            _level = value; OnChanged(); OnChanged(nameof(LevelText)); OnChanged(nameof(HasValue)); OnChanged(nameof(BarWidth));
        }
    }
    public bool Charging { get => _charging; set { _charging = value; OnChanged(); OnChanged(nameof(LevelText)); } }
    public bool HasValue => Level.HasValue;
    public string LevelText => Level.HasValue ? (Level.Value + "%") : "—";
    public double BarWidth => Level.HasValue ? Math.Max(2, Level.Value * 0.42) : 0;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public class DeviceInfo : INotifyPropertyChanged
{
    private bool _isConnected;
    private string _statusText = "";
    private DateTime _updatedAt;
    private string _computedSource = "";
    private bool _isDemo;

    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string Category { get; set; } = "other";   // earbuds / headphones / controller / mouse / keyboard / other
    public string Brand { get; set; } = "generic";
    public string KindHint { get; set; } = "";        // "classic" / "le"
    public ObservableCollection<BatteryPart> Parts { get; set; } = new();

    public bool IsConnected
    {
        get => _isConnected;
        set { _isConnected = value; OnChanged(); OnChanged(nameof(ConnectionText)); }
    }
    public string StatusText { get => _statusText; set { _statusText = value; OnChanged(); } }
    public DateTime UpdatedAt { get => _updatedAt; set { _updatedAt = value; OnChanged(); } }
    public string Source { get => _computedSource; set { _computedSource = value; OnChanged(); } }
    [JsonIgnore] public bool IsDemo { get => _isDemo; set { _isDemo = value; OnChanged(); } }

    public string ConnectionText => IsConnected ? "已连接" : "未连接";
    public string BrandLabel => DeviceClassifier.BrandDisplay(Brand);
    public string CategoryLabel => DeviceClassifier.CategoryDisplay(Category);
    public string Subtitle => $"{BrandLabel} · {CategoryLabel}";
    public string AccentHex => DeviceClassifier.AccentFor(Brand, Category);
    public bool HasBattery => Parts.Any(p => p.Level.HasValue);
    public bool ShowParts => Category is "earbuds" or "headphones";
    public BatteryPart? PrimaryPart => Parts.FirstOrDefault(p => p.Level.HasValue);
    public string HeadlineBattery => PrimaryPart != null ? PrimaryPart.LevelText : (IsConnected ? "已连接" : "未连接");
    public string ToastBattery => Parts.Count == 0 ? (IsConnected ? "已连接 · 电量未公开" : "") : string.Join("   ", Parts.Where(p => p.Level.HasValue).Select(p => $"{p.Label} {p.Level}%"));

    public void NotifyBatteryChanged()
    {
        OnChanged(nameof(HasBattery));
        OnChanged(nameof(PrimaryPart));
        OnChanged(nameof(HeadlineBattery));
        OnChanged(nameof(ToastBattery));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public class WallpaperItem : INotifyPropertyChanged
{
    private string _title = "";
    private string _previewPath = "";
    private string _projectDir = "";
    private bool _isSelected;
    public string Title { get => _title; set { _title = value; OnChanged(); } }
    public string PreviewPath { get => _previewPath; set { _previewPath = value; OnChanged(); } }
    public string ProjectDir { get => _projectDir; set { _projectDir = value; OnChanged(); } }
    public bool IsSelected { get => _isSelected; set { _isSelected = value; OnChanged(); } }
    public string SourceLabel { get; set; } = "";
    [JsonIgnore] public System.Windows.Media.ImageSource? Thumbnail { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}
