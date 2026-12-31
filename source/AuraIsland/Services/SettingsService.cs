using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AuraIsland;

public static class AppPaths
{
    public static string Root { get; private set; } = "";
    public static string DataDir => Path.Combine(Root, "data");
    public static string VersionsDir => Path.Combine(Root, "versions");
    public static string SettingsPath => Path.Combine(DataDir, "settings.json");
    public static string WeatherCachePath => Path.Combine(DataDir, "weather_cache.json");
    public static string WallpaperDir => Path.Combine(DataDir, "wallpaper");
    public static string CustomDir => Path.Combine(DataDir, "custom");
    public static string PetDir => Path.Combine(DataDir, "pet");
    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string CurrentVersion { get; private set; } = "1.4";

    /// <summary>从 versions\&lt;ver&gt;\ 反推安装根目录；开发环境则回退到源码上级。</summary>
    public static void Init()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var parent = Directory.GetParent(baseDir);
        var grand = parent?.Parent;
        if (parent != null && grand != null &&
            string.Equals(parent.Name, "versions", StringComparison.OrdinalIgnoreCase))
        {
            Root = grand.FullName;
            CurrentVersion = parent.Name == "" ? "1.0.0" : new DirectoryInfo(baseDir).Name;
        }
        else
        {
            // 开发时：source\AuraIsland\bin\Release\... → 找包含 versions 的目录
            var dir = new DirectoryInfo(baseDir);
            string? found = null;
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "versions")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "data")))
                { found = dir.FullName; break; }
                dir = dir.Parent;
            }
            Root = found ?? Path.Combine(baseDir, "portable");
            CurrentVersion = found != null ? "1.4" : "1.4-dev";
        }
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(VersionsDir);
        Directory.CreateDirectory(WallpaperDir);
        Directory.CreateDirectory(CustomDir);
        Directory.CreateDirectory(LogDir);
    }
}

public static class SettingsService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    public static AppSettings Load()
    {
        AppSettings s;
        try
        {
            if (File.Exists(AppPaths.SettingsPath))
                s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsPath), Options) ?? new AppSettings();
            else
                s = new AppSettings();
        }
        catch
        {
            s = new AppSettings();
        }
        s.RootDir = AppPaths.Root;
        Normalize(s);
        return s;
    }

    public static void Save(AppSettings s)
    {
        try
        {
            s.RootDir = AppPaths.Root;
            var json = JsonSerializer.Serialize(s, Options);
            var tmp = AppPaths.SettingsPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.SettingsPath, true);
        }
        catch (Exception ex) { Log.Write("保存设置失败: " + ex.Message); }
    }

    public static AppSettings Clone(AppSettings s)
    {
        var json = JsonSerializer.Serialize(s, Options);
        var c = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        c.RootDir = s.RootDir;
        return c;
    }

    public static void Normalize(AppSettings s)
    {
        if (s.MediaVisualStyle is not ("wave" or "bars" or "dots" or "off")) s.MediaVisualStyle = "wave";
        if (!s.ShowWave && s.MediaVisualStyle != "off" && s.MediaVisualStyle != "wave") s.ShowWave = true;
        if (s.ArtworkStyle is not ("square" or "vinyl" or "off")) s.ArtworkStyle = "square";
        if (s.MediaStackLayout is not ("row" or "list" or "compact")) s.MediaStackLayout = "row";
        if (s.MediaStackMotion is not ("fade" or "slide" or "off")) s.MediaStackMotion = "fade";
        if (s.MediaStackScope is not ("all" or "browser" or "music")) s.MediaStackScope = "all";
        if (s.MediaStackMax < 1) s.MediaStackMax = 10;
        if (s.MediaStackMax > 10) s.MediaStackMax = 10;
        if (s.IslandPosition is not ("Left" or "LeftQuarter" or "Center" or "RightQuarter" or "Right")) s.IslandPosition = "Center";
        if (s.ScreenTarget is not ("Primary" or "Secondary" or "Cursor")) s.ScreenTarget = "Primary";
        if (s.Orientation is not ("Horizontal" or "Vertical")) s.Orientation = "Horizontal";
        if (s.ThemeMode is not ("Auto" or "Dark" or "Light" or "Wallpaper")) s.ThemeMode = "Dark";
        if (s.CustomOffsetFromLeft < -4000 || s.CustomOffsetFromLeft > 12000) s.CustomOffsetFromLeft = 480;
        if (s.CustomOffsetFromTop < -200 || s.CustomOffsetFromTop > 8000) s.CustomOffsetFromTop = 14;
        if (s.CoexistMode is not ("Auto" or "OnlyAura" or "OnlyOther")) s.CoexistMode = "Auto";
        if (s.UpdateCheckMode is not ("Manual" or "Notify" or "Auto")) s.UpdateCheckMode = "Manual";
        if (s.UpdateDefaultsV141 != true)
        {
            // v1.4.1 自动更新模块：老配置（未写过该字段）首次加载时自动启用「启动检查并灵动岛提醒」
            s.UpdateDefaultsV141 = true;
            if (s.UpdateCheckMode == "Manual") s.UpdateCheckMode = "Notify";
        }
        if (s.OffsetX < -1600) s.OffsetX = -1600;
        if (s.OffsetX > 1600) s.OffsetX = 1600;
        if (s.OffsetY < 0) s.OffsetY = 0;
        if (s.OffsetY > 320) s.OffsetY = 320;
        if (s.NotifyPort <= 1024 || s.NotifyPort >= 65535) s.NotifyPort = 18765;
        if (string.IsNullOrWhiteSpace(s.AccentHex) || s.AccentHex.Length != 7) s.AccentHex = "#7FB2FF";
        if (s.AutoHideMinutes < 0) s.AutoHideMinutes = 0;
        if (s.AutoHideMinutes > 60) s.AutoHideMinutes = 60;
        if (s.BackgroundOpacity < 0.6) s.BackgroundOpacity = 0.6;
        if (s.BackgroundOpacity > 1) s.BackgroundOpacity = 1;
        if (s.ImageBlur < 0) s.ImageBlur = 0;
        if (s.ImageBlur > 48) s.ImageBlur = 48;
        if (s.ImageDim < 0) s.ImageDim = 0;
        if (s.ImageDim > 0.85) s.ImageDim = 0.85;

        if (s.DetailHomeTab == "msg") s.DetailHomeTab = "study"; // 旧消息首页迁移
        if (s.DetailHomeTab is not ("usage" or "study" or "pet" or "media" or "daily")) s.DetailHomeTab = "usage";
        if (s.UsageDefaultChart is not ("ring" or "hourly" or "heat" or "bars")) s.UsageDefaultChart = "ring";
        if (s.UsagePalette is not ("aurora" or "sunset" or "mint" or "sakura" or "mono")) s.UsagePalette = "aurora";
        if (s.UsageDailyGoalHours < 2) s.UsageDailyGoalHours = 2;
        if (s.UsageDailyGoalHours > 16) s.UsageDailyGoalHours = 16;
        if (s.GlassTransparency < 0.1) s.GlassTransparency = 0.1;
        if (s.GlassTransparency > 0.8) s.GlassTransparency = 0.8;
        s.LiveWallpaperDim = Math.Clamp(s.LiveWallpaperDim, 0, 0.6);
        s.MiniWallpaperScale = Math.Clamp(s.MiniWallpaperScale, 0.4, 1.0);
        s.LiveWallpaperBlur = Math.Clamp(s.LiveWallpaperBlur, 0, 20);
        if (s.LiveWallpaperFps != 2 && s.LiveWallpaperFps != 4 && s.LiveWallpaperFps != 8) s.LiveWallpaperFps = 4;
        if (s.LiveWallpaperFit is not ("smart" or "fill" or "fit")) s.LiveWallpaperFit = "smart";
        if (string.IsNullOrWhiteSpace(s.PetNickname)) s.PetNickname = "团子";
        if (s.PetNickname.Length > 12) s.PetNickname = s.PetNickname.Substring(0, 12);
        if (s.PetSpecies is not ("cat" or "blue" or "shiba" or "bunny" or "panda" or "penguin")) s.PetSpecies = "cat";
        if (s.PetPersonality is not ("软萌" or "元气" or "傲娇" or "理智")) s.PetPersonality = "软萌";
        if (s.PetAccessory is not ("none" or "bow" or "crown" or "glasses" or "berry" or "star")) s.PetAccessory = "none";
        if (s.PetScale < 0.75) s.PetScale = 0.75;
        if (s.PetScale > 1.3) s.PetScale = 1.3;
        if (s.PetCustomMode is not ("sticker" or "badge" or "card")) s.PetCustomMode = "sticker";
        s.PetApiUrl ??= ""; s.PetApiKey ??= ""; s.PetApiModel ??= ""; s.PetCustomImagePath ??= "";
        if (s.TokenDailyBudget < 0) s.TokenDailyBudget = 0;
        if (s.TokenDailyBudget > 100000000) s.TokenDailyBudget = 100000000;
        if (s.TokenPricePerMillion < 0) s.TokenPricePerMillion = 0;
        if (s.TokenPricePerMillion > 100000) s.TokenPricePerMillion = 100000;
        if (s.StudyTimerMode is not ("countdown" or "countup")) s.StudyTimerMode = "countdown";
        if (s.StudyCountdownMinutes is not (25 or 45 or 60)) s.StudyCountdownMinutes = 25;
        s.StudyMorningTime = NormalizeStudyTime(s.StudyMorningTime, "07:00");
        s.StudyNoonTime = NormalizeStudyTime(s.StudyNoonTime, "12:00");
        s.StudyNightTime = NormalizeStudyTime(s.StudyNightTime, "23:30");
        s.StudyMorningMessage = NormalizeStudyMessage(s.StudyMorningMessage, "早安，不用急着满分。先专注这一小步，今天也会很有收获。");
        s.StudyNoonMessage = NormalizeStudyMessage(s.StudyNoonMessage, "先好好吃饭，再慢慢继续。休息不是偷懒，是在找回专注力。");
        s.StudyNightMessage = NormalizeStudyMessage(s.StudyNightMessage, "已经很晚了，你今天的努力算数。收个尾就休息吧，别熬坏身体。");
        if (s.StudyEncouragementSource is not ("custom" or "daily" or "api")) s.StudyEncouragementSource = "custom";
        s.StudyEncouragementApiCacheMorning ??= "";
        s.StudyEncouragementApiCacheNoon ??= "";
        s.StudyEncouragementApiCacheNight ??= "";
        if (s.GlobalApiPreset is not ("deepseek" or "openai" or "anthropic" or "gemini" or "kimi" or "qwen" or "zhipu" or "siliconflow" or "custom")) s.GlobalApiPreset = "deepseek";
        if (s.PetApiMode is not ("global" or "custom" or "local")) s.PetApiMode = "global";
        if (s.UsageApiMode is not ("global" or "local")) s.UsageApiMode = "global";
        s.PetChatSystemExtra ??= "";
        if (!s.MultiClickCount.Equals(2) && !s.MultiClickCount.Equals(3) && !s.MultiClickCount.Equals(4)) s.MultiClickCount = 3;
        if (s.MultiClickTarget is not ("peek" or "pill")) s.MultiClickTarget = "peek";
        if (s.GamepadMode is not ("active_only" or "smart" or "off")) s.GamepadMode = "active_only";
        s.GamepadVibration = Math.Clamp(s.GamepadVibration, 0, 1);
        if (s.UsageGranularity is not ("detail" or "category")) s.UsageGranularity = "detail";
        s.UsageCardOrder ??= "hero,chart,subapps,diy,profile,token";
        if (s.UsagePresetLayout is not ("standard" or "minimal" or "review" or "custom")) s.UsagePresetLayout = "custom";
    }

    private static string NormalizeStudyTime(string? value, string fallback)
    {
        if (TimeSpan.TryParseExact((value ?? "").Trim(), new[] { "hh\\:mm", "h\\:mm" }, CultureInfo.InvariantCulture, TimeSpanStyles.None, out var t))
            return t.ToString("hh\\:mm", CultureInfo.InvariantCulture);
        return fallback;
    }

    private static string NormalizeStudyMessage(string? value, string fallback)
    {
        string text = (value ?? "").Trim();
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        return text.Length <= 80 ? text : text[..80];
    }
}

public static class Log
{
    private static readonly object Lock = new();
    public static void Write(string message)
    {
        try
        {
            lock (Lock)
            {
                var path = Path.Combine(AppPaths.LogDir, "app.log");
                if (File.Exists(path) && new FileInfo(path).Length > 1024 * 512)
                    File.Delete(path);
                File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}