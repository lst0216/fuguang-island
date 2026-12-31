using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using Microsoft.Win32;

namespace AuraIsland.Services;

public sealed class ThemeSnapshot
{
    public bool UseLightText { get; set; } = true;
    public Color Primary { get; set; }
    public Color Secondary { get; set; }
    public Color Tertiary { get; set; }
    public Color Accent { get; set; }
    public Color AccentSoft { get; set; }
    public Color ChipBg { get; set; }
    public Color Divider { get; set; }
    public Color Border { get; set; }
    public Color BgTop { get; set; }
    public Color BgBottom { get; set; }
    public Color Scrim { get; set; }
    public double ScrimOpacity { get; set; }
    public double BgOpacity { get; set; } = 0.94;
    public bool HasImage { get; set; }
    public string ImagePath { get; set; } = "";
    public double ImageBlur { get; set; }
    public double ImageDim { get; set; }
}

public static class ThemeService
{
    private static ImagePalette? _customPalette;
    private static string _customKey = "";
    private static ImagePalette? _wallpaperPalette;
    private static string _wallpaperKey = "";

    public static bool IsSystemDark()
    {
        try
        {
            var v = Registry.GetValue(@"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0);
            return Convert.ToInt32(v) == 0;
        }
        catch { return true; }
    }

    private static ImagePalette? GetWallpaperPalette(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        string key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
        if (_wallpaperPalette == null || _wallpaperKey != key)
        {
            _wallpaperPalette = ImageService.Analyze(path);
            _wallpaperKey = key;
        }
        return _wallpaperPalette;
    }

    public static ThemeSnapshot Build(AppSettings s, bool? forceDark = null)
    {
        bool systemDark = forceDark ?? IsSystemDark();
        bool baseDark;
        if (s.ThemeMode == "Wallpaper")
        {
            string wpForLum = !string.IsNullOrWhiteSpace(s.WallpaperImagePath) && File.Exists(s.WallpaperImagePath)
                ? s.WallpaperImagePath
                : s.FollowWallpaper && !string.IsNullOrWhiteSpace(s.WallpaperImagePath) ? s.WallpaperImagePath : "";
            ImagePalette? lp = wpForLum != "" ? GetWallpaperPalette(wpForLum) : null;
            baseDark = lp != null ? lp.AverageLuminance < 0.56 : systemDark;
        }
        else baseDark = s.ThemeMode switch
        {
            "Dark" => true,
            "Light" => false,
            _ => systemDark
        };

        string customPath = s.CustomImagePath;
        string wpPath = s.WallpaperImagePath;
        bool useCustom = s.UseCustomImage && !string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath);
        bool useWp = !useCustom && s.FollowWallpaper && (s.UseWallpaperAsIslandBg || s.LiveWallpaperEnabled) && !string.IsNullOrWhiteSpace(wpPath) && File.Exists(wpPath);
        string imagePath = useCustom ? customPath : useWp ? wpPath : "";
        bool hasImage = imagePath != "";

        ImagePalette? palette = null;
        if (hasImage)
        {
            if (useCustom)
            {
                string key = customPath + "|" + File.GetLastWriteTimeUtc(customPath).Ticks;
                if (_customKey != key || _customPalette == null)
                {
                    _customPalette = ImageService.Analyze(customPath);
                    _customKey = key;
                }
                palette = _customPalette;
            }
            else
            {
                palette = GetWallpaperPalette(wpPath);
            }
        }
        ImagePalette? wpPalette = null;
        if (!string.IsNullOrWhiteSpace(wpPath) && File.Exists(wpPath))
            wpPalette = GetWallpaperPalette(wpPath);

        Color accent;
        if (s.AccentMode == "Custom")
        {
            accent = ImageService.ParseColor(s.AccentHex, Color.FromRgb(0x7F, 0xB2, 0xFF));
        }
        else if ((s.AccentMode == "Wallpaper" || (s.AccentMode == "Auto" && s.FollowWallpaper)) && wpPalette != null)
        {
            accent = ImageService.ParseColor(wpPalette.AccentHex, Color.FromRgb(0x7F, 0xB2, 0xFF));
        }
        else
        {
            accent = baseDark ? Color.FromRgb(0x8F, 0xB8, 0xFF) : Color.FromRgb(0x2F, 0x6F, 0xED);
        }

        var snap = new ThemeSnapshot();
        Color textPrimary, textSecondary, textTertiary, chipBg, divider, border;

        bool useLightText;
        double wallpaperGlassCardAlpha = 0.35;
        if (hasImage)
        {
            if (useWp)
            {
                // Wallpaper Engine / 壁纸小壁纸模式：轻遮罩 + 白字 + 暗色半透磨砂玻璃卡，人物清晰通透不糊
                useLightText = true;
                snap.Scrim = Colors.Black;
                snap.ScrimOpacity = s.LiveWallpaperDim;
                wallpaperGlassCardAlpha = Math.Clamp(0.62 - s.GlassTransparency * 0.62, 0.14, 0.56);
            }
            else
            {
                double lum = palette?.AverageLuminance ?? 0.25;
                if (lum > 0.60)
                {
                    // 亮图 → 白色柔光遮罩 + 深色文字
                    useLightText = false;
                    snap.Scrim = Colors.White;
                    snap.ScrimOpacity = Math.Max(s.ImageDim, 0.62);
                }
                else
                {
                    // 暗图 → 黑色遮罩 + 浅色文字
                    useLightText = true;
                    snap.Scrim = Colors.Black;
                    snap.ScrimOpacity = Math.Max(s.ImageDim, 0.36);
                }
            }
        }
        else
        {
            useLightText = baseDark;
            snap.Scrim = Colors.Transparent;
            snap.ScrimOpacity = 0;
        }

        if (useLightText)
        {
            textPrimary = Color.FromRgb(0xF7, 0xF8, 0xFA);
            textSecondary = useWp ? Color.FromRgb(0xD8, 0xDF, 0xEC) : Color.FromRgb(0xB6, 0xBB, 0xC7);
            textTertiary = useWp ? Color.FromRgb(0xB8, 0xC2, 0xD4) : Color.FromRgb(0x8D, 0x94, 0xA3);
            chipBg = useWp ? Color.FromArgb((byte)Math.Clamp((int)Math.Round(wallpaperGlassCardAlpha * 255), 36, 150), 18, 24, 38) : Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF);
            divider = Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF);
            border = Color.FromArgb((byte)(useWp ? 0x38 : 0x2B), 0xFF, 0xFF, 0xFF);
            // 暗底强调色保证亮度
            double lum = ImageService.Luminance(accent);
            if (lum < 0.48) accent = ImageService.Mix(accent, Colors.White, (0.48 - lum) / Math.Max(0.01, 1 - lum));
        }
        else
        {
            textPrimary = Color.FromRgb(0x15, 0x17, 0x1D);
            textSecondary = Color.FromRgb(0x48, 0x4F, 0x5C);
            textTertiary = Color.FromRgb(0x6A, 0x72, 0x81);
            chipBg = Color.FromArgb(0x0F, 0x00, 0x00, 0x00);
            divider = Color.FromArgb(0x18, 0x00, 0x00, 0x00);
            border = Color.FromArgb(0x20, 0x00, 0x00, 0x00);
            double lum = ImageService.Luminance(accent);
            if (lum > 0.48) accent = ImageService.Mix(accent, Colors.Black, (lum - 0.48) / Math.Max(0.01, lum));
        }

        snap.UseLightText = useLightText;
        snap.Primary = textPrimary; snap.Secondary = textSecondary; snap.Tertiary = textTertiary;
        snap.Accent = accent;
        snap.AccentSoft = Color.FromArgb(0x28, accent.R, accent.G, accent.B);
        snap.ChipBg = chipBg; snap.Divider = divider; snap.Border = border;

        if (hasImage)
        {
            snap.HasImage = true;
            snap.ImagePath = imagePath;
            snap.ImageBlur = useWp ? s.LiveWallpaperBlur : s.ImageBlur;
            snap.ImageDim = useWp ? s.LiveWallpaperDim : s.ImageDim;
            snap.BgTop = Colors.Transparent;
            snap.BgBottom = Colors.Transparent;
            snap.BgOpacity = 1.0;
        }
        else
        {
            snap.HasImage = false;
            snap.BgTop = baseDark
                ? ImageService.Mix(Color.FromRgb(0x1E, 0x1F, 0x25), accent, 0.08)
                : ImageService.Mix(Color.FromRgb(0xFF, 0xFF, 0xFF), accent, 0.06);
            snap.BgBottom = baseDark
                ? ImageService.Mix(Color.FromRgb(0x10, 0x11, 0x15), accent, 0.04)
                : ImageService.Mix(Color.FromRgb(0xEC, 0xF0, 0xF6), accent, 0.05);
            snap.BgOpacity = s.BackgroundOpacity;
        }
        return snap;
    }
}

public static class AutostartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AuraIsland";

    public static string LauncherPath => Path.Combine(AppPaths.Root, "浮光岛.exe");

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (key == null) return;
            if (enabled)
            {
                string exe = File.Exists(LauncherPath) ? LauncherPath : (Environment.ProcessPath ?? "");
                if (string.IsNullOrEmpty(exe)) return;
                key.SetValue(ValueName, $"\"{exe}\" --autostart");
            }
            else
            {
                key.DeleteValue(ValueName, false);
            }
        }
        catch (Exception ex) { Log.Write("设置开机自启失败: " + ex.Message); }
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return key?.GetValue(ValueName) != null;
        }
        catch { return false; }
    }
}

public sealed class UpdateManifest
{
    public string Version { get; set; } = "";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Notes { get; set; } = "";
}

public sealed class UpdateResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string Version { get; set; } = "";
}

public static class UpdateService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>内置官方更新源（无需用户配置）：GitHub 最新 Release API 为主，仓库 update-feed.json 的多个镜像 CDN 兜底。</summary>
    public static readonly string[] OfficialSources = new[]
    {
        "https://api.github.com/repos/lst0216/fuguang-island/releases/latest",
        "https://fastly.jsdelivr.net/gh/lst0216/fuguang-island@main/update-feed.json",
        "https://gcore.jsdelivr.net/gh/lst0216/fuguang-island@main/update-feed.json",
        "https://testingcf.jsdelivr.net/gh/lst0216/fuguang-island@main/update-feed.json",
        "https://cdn.jsdelivr.net/gh/lst0216/fuguang-island@main/update-feed.json",
        "https://raw.githubusercontent.com/lst0216/fuguang-island/main/update-feed.json"
    };

    /// <summary>官方更新源主入口（仅用于界面提示）。</summary>
    public const string OfficialFeedUrl = "https://api.github.com/repos/lst0216/fuguang-island/releases/latest";

    /// <summary>当前是否在用内置官方源（更新源留空即为官方源）。</summary>
    public static bool UsingOfficialFeed(string? configured) => string.IsNullOrWhiteSpace(configured);

    public static string CurrentVersion
    {
        get
        {
            try
            {
                var cur = Path.Combine(AppPaths.Root, "current.txt");
                if (File.Exists(cur))
                {
                    var v = File.ReadAllText(cur).Trim();
                    if (!string.IsNullOrWhiteSpace(v)) return v;
                }
            }
            catch { }
            return AppPaths.CurrentVersion;
        }
    }

    public static string ReadCurrentTxt()
    {
        try
        {
            var cur = Path.Combine(AppPaths.Root, "current.txt");
            if (File.Exists(cur)) return File.ReadAllText(cur).Trim();
        }
        catch { }
        return "";
    }

    public static void WriteCurrentTxt(string version)
    {
        try { File.WriteAllText(Path.Combine(AppPaths.Root, "current.txt"), version); } catch { }
    }

    public static List<string> ListVersions()
    {
        var list = new List<string>();
        try
        {
            if (!Directory.Exists(AppPaths.VersionsDir)) return list;
            foreach (var d in Directory.GetDirectories(AppPaths.VersionsDir))
            {
                if (File.Exists(Path.Combine(d, "AuraIsland.exe")))
                    list.Add(Path.GetFileName(d));
            }
        }
        catch { }
        return list.OrderBy(v => ParseVersionLoose(v)).ToList();
    }

    private static Version ParseVersionLoose(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return new Version(0, 0);
        var clean = new string(v.Where(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        return Version.TryParse(clean, out var ver) ? ver : new Version(0, 0);
    }

    private static bool SameVersion(string? a, string? b)
        => ParseVersionLoose(a) == ParseVersionLoose(b);

    public static bool SwitchVersion(string version, out string message)
    {
        message = "";
        var dir = Path.Combine(AppPaths.VersionsDir, version);
        var exe = Path.Combine(dir, "AuraIsland.exe");
        if (!File.Exists(exe)) { message = "该版本文件不完整，无法切换。"; return false; }
        WriteCurrentTxt(version);
        message = $"已切换到 {version}";
        return true;
    }

    public static void CleanupPendingVersions()
    {
        try
        {
            var file = Path.Combine(AppPaths.DataDir, "cleanup_versions.txt");
            if (!File.Exists(file)) return;
            var cur = CurrentVersion;
            foreach (var line in File.ReadAllLines(file))
            {
                string v = line.Trim();
                if (string.IsNullOrEmpty(v) || v == cur || !IsSafeVersion(v)) continue;
                string dir = Path.Combine(AppPaths.VersionsDir, v);
                if (!dir.StartsWith(AppPaths.VersionsDir, StringComparison.OrdinalIgnoreCase)) continue;
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
            File.Delete(file);
        }
        catch { }
    }

    public static void RestartIntoCurrent(string? extraArgs = null)
    {
        try
        {
            // 延迟约 1.2 秒再由独立 cmd 拉起启动器，确保旧进程完全释放文件锁与托盘图标
            string launcher = AutostartService.LauncherPath;
            string cmdLine;
            if (File.Exists(launcher))
            {
                cmdLine = $"/c ping 127.0.0.1 -n 2 >nul & start \"\" \"{launcher}\" {extraArgs ?? ""}";
            }
            else
            {
                var cur = CurrentVersion;
                var exe = Path.Combine(AppPaths.VersionsDir, cur, "AuraIsland.exe");
                cmdLine = $"/c ping 127.0.0.1 -n 2 >nul & start \"\" \"{exe}\" {extraArgs ?? ""}";
            }
            Process.Start(new ProcessStartInfo("cmd.exe", cmdLine)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch (Exception ex) { Log.Write("重启失败: " + ex.Message); }
    }

    public static string DetectPackageVersion(string extractedDir)
    {
        try
        {
            var vf = Path.Combine(extractedDir, "version.txt");
            if (File.Exists(vf))
            {
                var v = File.ReadAllText(vf).Trim();
                if (IsSafeVersion(v)) return v;
            }
            var mf = Path.Combine(extractedDir, "manifest.json");
            if (File.Exists(mf))
            {
                var node = JsonNode.Parse(File.ReadAllText(mf));
                var v = node?["version"]?.GetValue<string>()?.Trim() ?? "";
                if (IsSafeVersion(v)) return v;
            }
            var dll = Path.Combine(extractedDir, "AuraIsland.dll");
            if (File.Exists(dll))
            {
                var ver = FileVersionInfo.GetVersionInfo(dll).ProductVersion ?? "";
                ver = ver.Split('+')[0].Trim();
                if (IsSafeVersion(ver)) return ver;
            }
        }
        catch { }
        return "";
    }

    public static bool IsSafeVersion(string v)
    {
        if (string.IsNullOrWhiteSpace(v) || v.Length > 24) return false;
        foreach (char c in v)
            if (!(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_')) return false;
        return true;
    }

    private static string? FindPackageFolder(string dir)
    {
        // 支持三种包结构：1) 标准更新包（根目录即 AuraIsland.exe）
        // 2) 普通安装包（浮光岛\versions\1.4\AuraIsland.exe）
        // 3) Skill 包（浮光岛Skill\payload\versions\1.4\AuraIsland.exe）
        // 优先选择带 version.txt 的目录，其次取语义版本号最高的 AuraIsland.exe 所在目录。
        var candidates = new List<(string Dir, Version Ver, bool HasMark, int Depth)>();
        void Walk(string cur, int depth)
        {
            if (depth > 6 || candidates.Count > 40) return;
            try
            {
                string exe = Path.Combine(cur, "AuraIsland.exe");
                if (File.Exists(exe))
                {
                    string vf = Path.Combine(cur, "version.txt");
                    string verStr = File.Exists(vf) ? File.ReadAllText(vf).Trim() : (FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "");
                    candidates.Add((cur, ParseVersionLoose(verStr), File.Exists(vf), depth));
                }
                foreach (var sub in Directory.GetDirectories(cur))
                {
                    string nm = Path.GetFileName(sub);
                    if (nm.Equals("data", StringComparison.OrdinalIgnoreCase) || nm.Equals("runtimes", StringComparison.OrdinalIgnoreCase)) continue;
                    Walk(sub, depth + 1);
                }
            }
            catch { }
        }
        Walk(dir, 0);
        if (candidates.Count == 0) return null;
        return candidates.OrderByDescending(c => c.HasMark).ThenByDescending(c => c.Ver).ThenBy(c => c.Depth).First().Dir;
    }

    /// <summary>导入本地更新包（zip）。Keep = 保留旧版本可回退；Overwrite = 覆盖删除旧版。</summary>
    public static async Task<UpdateResult> ImportPackageAsync(string zipPath, string policy, string? explicitVersion = null)
    {
        var result = new UpdateResult();
        string temp = Path.Combine(AppPaths.DataDir, "update_tmp_" + Guid.NewGuid().ToString("N"));
        try
        {
            if (!File.Exists(zipPath)) { result.Message = "找不到更新包文件。"; return result; }
            Directory.CreateDirectory(temp);
            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, temp, true));
            string? pkgDir = FindPackageFolder(temp);
            if (pkgDir == null) { result.Message = "更新包不完整：没有找到 AuraIsland.exe。"; return result; }
            string version = explicitVersion?.Trim() ?? DetectPackageVersion(temp);
            if (string.IsNullOrWhiteSpace(version)) version = DetectPackageVersion(pkgDir);
            if (!IsSafeVersion(version)) { result.Message = "更新包缺少合法的版本号（version.txt / manifest.json）。"; return result; }
            if (string.Equals(version, CurrentVersion, StringComparison.OrdinalIgnoreCase) || SameVersion(version, CurrentVersion))
            {
                result.Message = $"当前已经是 {version}，无需重复安装。";
                return result;
            }

            string target = Path.Combine(AppPaths.VersionsDir, version);
            if (Directory.Exists(target)) Directory.Delete(target, true);
            await Task.Run(() =>
            {
                Directory.CreateDirectory(target);
                foreach (var entry in Directory.GetFileSystemEntries(pkgDir))
                {
                    var name = Path.GetFileName(entry);
                    if (name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (File.Exists(entry)) File.Copy(entry, Path.Combine(target, name), true);
                    else CopyDirectory(entry, Path.Combine(target, name));
                }
            });
            if (!File.Exists(Path.Combine(target, "AuraIsland.exe")))
            {
                Directory.Delete(target, true);
                result.Message = "安装失败：新版本缺少可执行文件。";
                return result;
            }

            string oldVersion = CurrentVersion;
            WriteCurrentTxt(version);
            if (AutostartService.IsEnabled()) AutostartService.SetEnabled(true); // 仅刷新已有自启项的路径，不强行替用户开启
            if (policy == "Overwrite")
            {
                // 正在运行的旧版本目录可能被系统文件锁占用，写入延迟清理清单，由新版本下次启动时删除
                var pending = ListVersions().Where(v => v != version).ToList();
                var cleanupFile = Path.Combine(AppPaths.DataDir, "cleanup_versions.txt");
                File.WriteAllLines(cleanupFile, pending);
            }
            result.Success = true;
            result.Version = version;
            result.Message = policy == "Overwrite"
                ? $"已安装 v{version}（策略：覆盖旧版），旧版 v{oldVersion} 将在下次重启完成后自动清理。"
                : $"已安装 v{version}，旧版 v{oldVersion} 已保留，可在下方版本列表中随时一键切换回退。";
            return result;
        }
        catch (Exception ex)
        {
            result.Message = "导入失败：" + ex.Message;
            return result;
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
        }
    }

    private static void CopyDirectory(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src))
            File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src))
            CopyDirectory(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    public static async Task<(UpdateManifest? Manifest, string Message)> CheckRemoteAsync(string feedUrl)
    {
        // v1.4.1 自动更新：更新源留空 = 内置官方源（GitHub 最新 Release API + 多镜像 CDN 兜底）
        var urls = new List<string>();
        if (string.IsNullOrWhiteSpace(feedUrl)) urls.AddRange(OfficialSources);
        else urls.Add(feedUrl.Trim());

        string lastErr = "";
        foreach (var u in urls)
        {
            try
            {
                var json = await Http.GetStringAsync(u);
                var m = JsonSerializer.Deserialize<UpdateManifest>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (m == null || string.IsNullOrWhiteSpace(m.Version))
                    m = TryParseGithubRelease(json); // GitHub Release API 返回的是 release JSON → 转 UpdateManifest
                if (m == null || string.IsNullOrWhiteSpace(m.Version)) { lastErr = "更新源返回内容无法识别。"; continue; }
                if (string.Equals(m.Version, CurrentVersion, StringComparison.OrdinalIgnoreCase))
                    return (m, $"当前已是最新版本 v{CurrentVersion}。");
                return (m, $"发现新版本 v{m.Version}" + (string.IsNullOrWhiteSpace(m.Notes) ? "" : "：" + m.Notes));
            }
            catch (Exception ex) { lastErr = ex.Message; }
        }
        return (null, "检查更新失败：" + lastErr);
    }

    /// <summary>把 GitHub Releases API 的 latest release JSON 转成 UpdateManifest（优先选「普通安装包」zip 资产）。</summary>
    private static UpdateManifest? TryParseGithubRelease(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("tag_name", out var tagEl)) return null;
            string ver = (tagEl.GetString() ?? "").TrimStart('v', 'V');
            if (string.IsNullOrWhiteSpace(ver)) return null;
            var m = new UpdateManifest { Version = ver };
            if (root.TryGetProperty("body", out var bodyEl)) m.Notes = (bodyEl.GetString() ?? "").Trim();
            if (m.Notes.Length > 180) m.Notes = m.Notes[..180] + "…";
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                string bestUrl = "", bestSha = ""; int bestScore = -1;
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    string dl = a.TryGetProperty("browser_download_url", out var dEl) ? (dEl.GetString() ?? "") : "";
                    if (dl == "" || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                    int score = name.Contains("普通安装包") ? 3 : name.Contains("更新包") ? 2 : name.Contains("Skill") ? 1 : 0;
                    if (score > bestScore)
                    {
                        bestScore = score; bestUrl = dl;
                        bestSha = a.TryGetProperty("digest", out var dgEl) ? (dgEl.GetString() ?? "") : "";
                        if (bestSha.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) bestSha = bestSha[7..];
                    }
                }
                if (bestUrl != "") { m.Url = bestUrl; m.Sha256 = bestSha; }
            }
            return m;
        }
        catch { return null; }
    }

    public static async Task<string> DownloadAndVerifyAsync(UpdateManifest m)
    {
        if (string.IsNullOrWhiteSpace(m.Url)) return "";
        string dir = Path.Combine(AppPaths.DataDir, "updates");
        Directory.CreateDirectory(dir);
        string dest = Path.Combine(dir, $"AuraIsland_{m.Version}.zip");
        using (var resp = await Http.GetAsync(m.Url))
        {
            resp.EnsureSuccessStatusCode();
            using var fs = File.Create(dest);
            await resp.Content.CopyToAsync(fs);
        }
        if (!string.IsNullOrWhiteSpace(m.Sha256))
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(dest);
            var hash = Convert.ToHexString(await sha.ComputeHashAsync(fs));
            if (!hash.Equals(m.Sha256.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("更新包 SHA256 校验失败，已拒绝安装。");
        }
        return dest;
    }
}