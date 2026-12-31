using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace AuraIsland.Services;

public sealed class ImagePalette
{
    public double AverageLuminance { get; set; } = 0.2;
    public string AccentHex { get; set; } = "#7FB2FF";
    public string DarkTintHex { get; set; } = "#1A1C22";
    public string LightTintHex { get; set; } = "#F3F5F9";
    public string DominantHex { get; set; } = "#556070";
}

public static class ImageService
{
    public static bool IsSupportedImage(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif") return true;
        // Windows 桌面壁纸常存为无扩展名的 TranscodedWallpaper（本质 JPEG），读文件头识别
        if (ext == "") return HasImageHeader(path);
        return false;
    }

    private static bool HasImageHeader(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> b = stackalloc byte[4];
            if (fs.Read(b) < 4) return false;
            if (b[0] == 0xFF && b[1] == 0xD8) return true;               // JPEG
            if (b[0] == 0x89 && b[1] == 0x50) return true;               // PNG
            if (b[0] == 0x42 && b[1] == 0x4D) return true;               // BMP
            if (b[0] == 0x47 && b[1] == 0x49) return true;               // GIF
            return false;
        }
        catch { return false; }
    }

    public static BitmapImage? LoadBitmap(string path, int decodeWidth = 0)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            if (string.IsNullOrEmpty(Path.GetExtension(path)))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var ms = new MemoryStream();
                fs.CopyTo(ms);
                ms.Position = 0;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
            }
            else
            {
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
            }
            return bmp;
        }
        catch { return null; }
    }

    public static BitmapImage? LoadBitmapFromBytes(byte[]? data, int decodeWidth = 0)
    {
        try
        {
            if (data == null || data.Length < 32) return null;
            using var ms = new MemoryStream(data);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    public static ImageSource? LoadThumbnail(string path, int width = 180)
    {
        return LoadBitmap(path, width);
    }

    public static ImagePalette Analyze(string path)
    {
        var result = new ImagePalette();
        try
        {
            var bmp = LoadBitmap(path, 64);
            if (bmp == null) return result;
            var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight;
            if (w <= 0 || h <= 0) return result;
            var px = new byte[w * h * 4];
            conv.CopyPixels(px, w * 4, 0);

            double lumSum = 0;
            var buckets = new Dictionary<int, (double R, double G, double B, double W)>();
            long count = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
                double a = px[i + 3] / 255.0;
                if (a < 0.1) continue;
                double lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                lumSum += lum;
                count++;
                int max = (int)Math.Round(Math.Max(r, Math.Max(g, b)) * 255);
                int min = (int)Math.Round(Math.Min(r, Math.Min(g, b)) * 255);
                double sat = max == 0 ? 0 : (max - min) / (double)max;
                double weight = 0.25 + sat * 2.2;
                if (lum < 0.06 || lum > 0.95) weight *= 0.25;
                int key = ((int)(r * 15) << 8) | ((int)(g * 15) << 4) | (int)(b * 15);
                if (buckets.TryGetValue(key, out var acc))
                    buckets[key] = (acc.R + r * weight, acc.G + g * weight, acc.B + b * weight, acc.W + weight);
                else
                    buckets[key] = (r * weight, g * weight, b * weight, weight);
            }
            if (count == 0) return result;
            result.AverageLuminance = lumSum / count;
            var best = buckets.Values.OrderByDescending(v => v.W).First();
            Color dominant = Color.FromRgb((byte)(best.R / best.W * 255), (byte)(best.G / best.W * 255), (byte)(best.B / best.W * 255));
            result.DominantHex = ToHex(dominant);
            // 取主色并调整到可见但不过艳的强调色
            Color accent = AdjustHsl(dominant, 0.62, 0.56, 0.72);
            if (Saturation(dominant) < 0.12) accent = AdjustHsl(dominant, 0.25, 0.55, 0.72);
            result.AccentHex = ToHex(accent);
            Color darkTint = Mix(Color.FromRgb(0x17, 0x18, 0x1E), dominant, 0.16);
            Color lightTint = Mix(Color.FromRgb(0xFF, 0xFF, 0xFF), dominant, 0.08);
            result.DarkTintHex = ToHex(darkTint);
            result.LightTintHex = ToHex(lightTint);
        }
        catch (Exception ex) { Log.Write("图片取色失败: " + ex.Message); }
        return result;
    }

    public static Color ParseColor(string hex, Color fallback)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(hex)) return fallback;
            var obj = ColorConverter.ConvertFromString(hex.Trim());
            if (obj is Color c) return c;
        }
        catch { }
        return fallback;
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    public static double Saturation(Color c)
    {
        byte max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
        return max == 0 ? 0 : (max - min) / (double)max;
    }

    public static Color Mix(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

    public static Color AdjustHsl(Color c, double sat, double light, double? fixedLuminance = null)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double h = 0, s = 0, l = (max + min) / 2;
        if (max != min)
        {
            double d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h /= 6;
        }
        s = sat; l = light;
        double R, G, B;
        if (s == 0) { R = G = B = l; }
        else
        {
            double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
            double p = 2 * l - q;
            R = HueToRgb(p, q, h + 1.0 / 3);
            G = HueToRgb(p, q, h);
            B = HueToRgb(p, q, h - 1.0 / 3);
        }
        var col = Color.FromRgb((byte)Math.Round(R * 255), (byte)Math.Round(G * 255), (byte)Math.Round(B * 255));
        if (fixedLuminance.HasValue)
        {
            double target = fixedLuminance.Value;
            double lum = Luminance(col);
            if (lum < target) col = Mix(col, Colors.White, (target - lum) / Math.Max(0.01, 1 - lum));
            else if (lum > target) col = Mix(col, Colors.Black, (lum - target) / Math.Max(0.01, lum));
        }
        return col;
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0) t += 1; if (t > 1) t -= 1;
        if (t < 1.0 / 6) return p + (q - p) * 6 * t;
        if (t < 1.0 / 2) return q;
        if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
        return p;
    }
}

/// <summary>Wallpaper Engine 本机壁纸扫描与静态预览接入（仅读取用户本机已购内容，不分发任何壁纸）。</summary>
public static class WallpaperService
{
    public static List<string> FindWorkshopDirectories()
    {
        var results = new List<string>();
        var steamRoots = new List<string>();
        try
        {
            var p = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (!string.IsNullOrWhiteSpace(p)) steamRoots.Add(p.Replace('/', '\\'));
        }
        catch { }
        try
        {
            var p = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
            if (!string.IsNullOrWhiteSpace(p)) steamRoots.Add(p);
        }
        catch { }

        var libraries = new List<string>();
        foreach (var root in steamRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            libraries.Add(root);
            try
            {
                var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    foreach (var line in File.ReadAllLines(vdf))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(line, "\"path\"\\s+\"([^\"]+)\"");
                        if (m.Success)
                        {
                            var lib = m.Groups[1].Value.Replace(@"\\", @"\");
                            if (!libraries.Contains(lib, StringComparer.OrdinalIgnoreCase)) libraries.Add(lib);
                        }
                    }
                }
            }
            catch { }
        }
        // 常见 Steam 库路径兜底
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            foreach (var sub in new[] { "SteamLibrary", "Steam", "Games\\Steam", "Program Files (x86)\\Steam" })
            {
                var candidate = Path.Combine(drive.Name, sub);
                if (Directory.Exists(Path.Combine(candidate, "steamapps")) && !libraries.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    libraries.Add(candidate);
            }
        }
        foreach (var lib in libraries)
        {
            var workshop = Path.Combine(lib, "steamapps", "workshop", "content", "431960");
            if (Directory.Exists(workshop) && !results.Contains(workshop, StringComparer.OrdinalIgnoreCase))
                results.Add(workshop);
        }
        return results;
    }

    /// <summary>把用户选择的路径解析到 431960 工坊目录（支持 Steam 根目录、库目录、steamapps、内容目录等）。</summary>
    public static string? ResolveWorkshopRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        path = path.Trim().Trim('"');
        if (!Directory.Exists(path)) return null;
        var candidates = new List<string>
        {
            path,
            Path.Combine(path, "431960"),
            Path.Combine(path, "content", "431960"),
            Path.Combine(path, "workshop", "content", "431960"),
            Path.Combine(path, "steamapps", "workshop", "content", "431960")
        };
        foreach (var c in candidates)
        {
            if (!Directory.Exists(c)) continue;
            try
            {
                if (Directory.EnumerateDirectories(c).Take(1).Any() && !c.EndsWith("431960"))
                {
                    // 如果目录里还套着 431960
                    var nested = Path.Combine(c, "431960");
                    if (Directory.Exists(nested)) return nested;
                }
            }
            catch { }
            if (c.EndsWith("431960") || HasAnyProject(c)) return c;
        }
        // Wallpaper Engine 安装目录（含 projects/defaultprojects）
        var projects = Path.Combine(path, "projects");
        if (Directory.Exists(projects)) return projects;
        return null;
    }

    private static bool HasAnyProject(string dir)
    {
        try
        {
            if (File.Exists(Path.Combine(dir, "project.json"))) return true;
            foreach (var sub in Directory.EnumerateDirectories(dir).Take(8))
                if (File.Exists(Path.Combine(sub, "project.json"))) return true;
        }
        catch { }
        return false;
    }

    public static WallpaperItem? FromImageFile(string path, string sourceLabel = "图片")
        => BuildImageItem(path, sourceLabel, true);

    private static WallpaperItem? BuildImageItem(string path, string sourceLabel, bool loadThumbnails)
    {
        if (!File.Exists(path) || !ImageService.IsSupportedImage(path)) return null;
        string name = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith("Transcoded", StringComparison.OrdinalIgnoreCase)) name = "当前 Windows 桌面壁纸";
        return new WallpaperItem
        {
            Title = name,
            PreviewPath = path,
            ProjectDir = Path.GetDirectoryName(path) ?? "",
            SourceLabel = sourceLabel,
            Thumbnail = loadThumbnails ? ImageService.LoadThumbnail(path, 220) : null
        };
    }

    public static List<WallpaperItem> Scan(string path, int maxItems = 200, bool loadThumbnails = true)
    {
        var items = new List<WallpaperItem>();
        try
        {
            if (string.IsNullOrWhiteSpace(path)) return items;
            path = path.Trim().Trim('"');
            if (File.Exists(path) && ImageService.IsSupportedImage(path))
            {
                var one = BuildImageItem(path, "图片", loadThumbnails);
                if (one != null) items.Add(one);
                return items;
            }
            if (!Directory.Exists(path)) return items;

            AddDesktopWallpaper(items, loadThumbnails);

            if (File.Exists(Path.Combine(path, "project.json")))
            {
                AddProject(items, path, loadThumbnails);
                return items;
            }

            var root = ResolveWorkshopRoot(path) ?? path;
            if (File.Exists(Path.Combine(root, "project.json")))
            {
                AddProject(items, root, loadThumbnails);
                return items;
            }

            var directImages = Directory.EnumerateFiles(root)
                .Where(ImageService.IsSupportedImage)
                .OrderByDescending(File.GetLastWriteTime)
                .Take(30)
                .ToList();
            foreach (var f in directImages)
            {
                var it = BuildImageItem(f, "本机图片", loadThumbnails);
                if (it != null) items.Add(it);
            }

            var subDirs = Directory.EnumerateDirectories(root)
                .Select(d => new DirectoryInfo(d))
                .OrderByDescending(d => d.LastWriteTime)
                .Take(maxItems)
                .ToList();
            foreach (var d in subDirs)
            {
                if (items.Count >= maxItems) break;
                AddProject(items, d.FullName, loadThumbnails);
            }
        }
        catch (Exception ex) { Log.Write("扫描壁纸失败: " + ex.Message); }
        return items;
    }

    private static void AddDesktopWallpaper(List<WallpaperItem> items, bool loadThumbnails)
    {
        var it = GetDesktopWallpaperItem(loadThumbnails);
        if (it != null) items.Add(it);
    }

    public static WallpaperItem? GetDesktopWallpaperItem(bool loadThumbnails = true)
    {
        try
        {
            var wp = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", null) as string;
            if (!string.IsNullOrWhiteSpace(wp) && File.Exists(wp) && ImageService.IsSupportedImage(wp))
            {
                var it = BuildImageItem(wp, "当前桌面", loadThumbnails);
                if (it != null) { it.Title = "当前 Windows 桌面壁纸"; return it; }
            }
            // 无扩展名 TranscodedWallpaper 兜底
            var tw = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            if (File.Exists(tw) && ImageService.IsSupportedImage(tw))
            {
                var it = BuildImageItem(tw, "当前桌面", loadThumbnails);
                if (it != null) { it.Title = "当前 Windows 桌面壁纸"; return it; }
            }
        }
        catch { }
        return null;
    }

    private static void AddProject(List<WallpaperItem> items, string dir, bool loadThumbnails)
    {
        if (TryReadProject(dir, out var title, out var preview))
        {
            items.Add(new WallpaperItem
            {
                Title = title,
                PreviewPath = preview!,
                ProjectDir = dir,
                SourceLabel = "Wallpaper Engine",
                Thumbnail = loadThumbnails ? ImageService.LoadThumbnail(preview!, 220) : null
            });
        }
    }

    private static bool TryReadProject(string dir, out string title, out string? preview)
    {
        title = new DirectoryInfo(dir).Name;
        preview = null;
        try
        {
            string previewRel = "";
            var pj = Path.Combine(dir, "project.json");
            if (File.Exists(pj))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(pj));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String)
                        title = t.GetString() ?? title;
                    if (root.TryGetProperty("preview", out var p) && p.ValueKind == JsonValueKind.String)
                        previewRel = p.GetString() ?? "";
                }
                catch { }
            }
            if (!string.IsNullOrWhiteSpace(previewRel))
            {
                var cand = Path.Combine(dir, previewRel.Replace('/', '\\'));
                if (File.Exists(cand) && ImageService.IsSupportedImage(cand)) preview = cand;
            }
            if (preview == null)
            {
                foreach (var n in new[] { "preview.jpg", "preview.png", "preview.gif", "preview.jpeg", "preview.bmp" })
                {
                    var cand = Path.Combine(dir, n);
                    if (File.Exists(cand)) { preview = cand; break; }
                }
            }
            return preview != null;
        }
        catch { return false; }
    }

    public static WallpaperItem? BuildItemFromProjectDir(string dir, string sourceLabel = "Wallpaper Engine")
    {
        if (!Directory.Exists(dir)) return null;
        if (TryReadProject(dir, out var title, out var preview) && preview != null)
        {
            return new WallpaperItem
            {
                Title = title,
                PreviewPath = preview,
                ProjectDir = dir,
                SourceLabel = sourceLabel,
                Thumbnail = ImageService.LoadThumbnail(preview, 220)
            };
        }
        return null;
    }

    /// <summary>自动检测本机 Steam 与 Wallpaper Engine 是否已购买安装、工坊已下载壁纸数量、当前各显示器选中的壁纸预览。</summary>
    public static WeDetectionResult DetectWe(bool simulateNotInstalled = false)
    {
        var r = new WeDetectionResult();
        try
        {
            if (simulateNotInstalled || string.Equals(Environment.GetEnvironmentVariable("AURA_SIMULATE_NO_WE"), "1", StringComparison.Ordinal)) return r;
            var steamRoots = new List<string>();
            foreach (var key in new[] { @"HKEY_CURRENT_USER\Software\Valve\Steam", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam" })
            {
                var val = (Registry.GetValue(key, "SteamPath", null) ?? Registry.GetValue(key, "InstallPath", null)) as string;
                if (!string.IsNullOrWhiteSpace(val))
                {
                    val = val.Replace('/', '\\').TrimEnd('\\');
                    if (!steamRoots.Contains(val, StringComparer.OrdinalIgnoreCase)) steamRoots.Add(val);
                }
            }
            r.SteamInstalled = steamRoots.Any(Directory.Exists);

            var libs = new List<string>(steamRoots);
            foreach (var root in steamRoots)
            {
                try
                {
                    var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                    if (!File.Exists(vdf)) continue;
                    foreach (var line in File.ReadAllLines(vdf))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(line, "\"path\"\\s+\"([^\"]+)\"");
                        if (m.Success)
                        {
                            var lib = m.Groups[1].Value.Replace(@"\\", @"\");
                            if (!libs.Contains(lib, StringComparer.OrdinalIgnoreCase)) libs.Add(lib);
                        }
                    }
                }
                catch { }
            }
            foreach (var lib in libs)
            {
                try
                {
                    var weDir = Path.Combine(lib, "steamapps", "common", "wallpaper_engine");
                    if (File.Exists(Path.Combine(weDir, "wallpaper32.exe")) || File.Exists(Path.Combine(weDir, "wallpaper64.exe")) || Directory.Exists(weDir))
                    {
                        if (string.IsNullOrEmpty(r.InstallDir)) r.InstallDir = weDir;
                        r.WeInstalled = File.Exists(Path.Combine(weDir, "wallpaper32.exe")) || File.Exists(Path.Combine(weDir, "wallpaper64.exe"));
                    }
                    var ws = Path.Combine(lib, "steamapps", "workshop", "content", "431960");
                    if (Directory.Exists(ws) && !r.WorkshopDirs.Contains(ws, StringComparer.OrdinalIgnoreCase))
                    {
                        r.WorkshopDirs.Add(ws);
                        int count = 0;
                        foreach (var sub in Directory.EnumerateDirectories(ws).Take(500))
                            if (File.Exists(Path.Combine(sub, "project.json"))) count++;
                        if (count > 0)
                        {
                            r.WorkshopCount += count;
                            r.WeInstalled = true; // 能下载 431960 付费工坊壁纸，说明本机 Steam 已购过 WE
                        }
                    }
                }
                catch { }
            }
            // Steam 卸载表兜底判断
            if (!r.WeInstalled)
            {
                try
                {
                    var v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 431960", "DisplayName", null) as string;
                    if (!string.IsNullOrWhiteSpace(v) && v.Contains("Wallpaper", StringComparison.OrdinalIgnoreCase))
                        r.WeInstalled = true;
                }
                catch { }
            }
            r.WeRunning = System.Diagnostics.Process.GetProcessesByName("wallpaper32").Length > 0 ||
                          System.Diagnostics.Process.GetProcessesByName("wallpaper64").Length > 0;

            // 读取 WE 自身配置里各显示器当前选中的壁纸（config.json 里 active profile -> general.wallpaperconfig.selectedwallpapers）
            r.ActiveWallpapers = ReadActiveWallpapers(r.InstallDir);
        }
        catch (Exception ex) { Log.Write("WE 自动检测异常: " + ex.Message); }
        return r;
    }

    private static List<WeActiveWallpaper> ReadActiveWallpapers(string installDir)
    {
        var list = new List<WeActiveWallpaper>();
        try
        {
            if (string.IsNullOrWhiteSpace(installDir)) return list;
            var cfg = Path.Combine(installDir, "config.json");
            if (!File.Exists(cfg)) return list;
            using var doc = JsonDocument.Parse(File.ReadAllText(cfg));
            JsonElement selected = default;
            bool found = false;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                if (!TryGetIgnoreCase(prop.Value, "general", out var gen)) continue;
                if (!TryGetIgnoreCase(gen, "wallpaperconfig", out var wc)) continue;
                if (!TryGetIgnoreCase(wc, "selectedwallpapers", out var sw)) continue;
                selected = sw; found = true; break;
            }
            if (!found || selected.ValueKind != JsonValueKind.Object) return list;

            foreach (var mon in selected.EnumerateObject())
            {
                // 跳过左右分屏副本（如 Monitor1/L），除非主键不存在
                if (mon.Name.Contains('/') && selected.EnumerateObject().Any(x => x.Name == mon.Name.Split('/')[0])) continue;
                string? filePath = null;
                if (mon.Value.ValueKind == JsonValueKind.Object && mon.Value.TryGetProperty("file", out var fp) && fp.ValueKind == JsonValueKind.String)
                    filePath = fp.GetString();
                if (string.IsNullOrWhiteSpace(filePath)) continue;
                filePath = filePath.Replace('/', '\\');
                string? dir = File.Exists(filePath) ? Path.GetDirectoryName(filePath) : null;
                // 若 file 指向 scene.pkg / mp4 等，其父目录即项目目录
                for (int up = 0; up < 3 && dir != null; up++)
                {
                    if (File.Exists(Path.Combine(dir, "project.json"))) break;
                    var parent = Directory.GetParent(dir)?.FullName;
                    if (parent == null || parent.Length < 5) break;
                    dir = parent;
                }
                if (dir == null || !Directory.Exists(dir)) continue;
                if (TryReadProject(dir, out var title, out var preview) && preview != null)
                {
                    list.Add(new WeActiveWallpaper
                    {
                        MonitorKey = mon.Name,
                        ProjectDir = dir,
                        Title = title,
                        PreviewPath = preview,
                        IsRunningNow = File.Exists(Path.Combine(installDir, "wallpaper32.exe")) &&
                            (System.Diagnostics.Process.GetProcessesByName("wallpaper32").Length > 0 || System.Diagnostics.Process.GetProcessesByName("wallpaper64").Length > 0)
                    });
                }
            }
            // 主屏 Monitor0 排第一
            return list.OrderByDescending(x => x.MonitorKey == "Monitor0").ThenBy(x => x.MonitorKey).ToList();
        }
        catch (Exception ex) { Log.Write("读取 WE 当前壁纸配置失败: " + ex.Message); return list; }
    }

    private static bool TryGetIgnoreCase(JsonElement obj, string name, out JsonElement val)
    {
        foreach (var p in obj.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) { val = p.Value; return true; }
        val = default; return false;
    }

    public static ImagePalette ApplySelection(WallpaperItem item, out string copiedPreview)
        => ApplySelection(item, true, out copiedPreview);

    /// <summary>把选中壁纸的预览复制到 data\wallpaper 并提取配色，避免原文件被移动后失效。</summary>
    public static ImagePalette ApplySelection(WallpaperItem item, bool asBackground, out string copiedPreview)
    {
        copiedPreview = "";
        var palette = ImageService.Analyze(item.PreviewPath);
        try
        {
            Directory.CreateDirectory(AppPaths.WallpaperDir);
            // 清理旧预览
            foreach (var f in Directory.EnumerateFiles(AppPaths.WallpaperDir, "selected_preview.*")) File.Delete(f);
            var ext = Path.GetExtension(item.PreviewPath).ToLowerInvariant();
            var dest = Path.Combine(AppPaths.WallpaperDir, "selected_preview" + ext);
            File.Copy(item.PreviewPath, dest, true);
            copiedPreview = dest;
            File.WriteAllText(Path.Combine(AppPaths.WallpaperDir, "selected_palette.json"), JsonSerializer.Serialize(palette, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Write("保存壁纸预览失败: " + ex.Message); }
        return palette;
    }

    public static ImagePalette? LoadSavedPalette()
    {
        try
        {
            var p = Path.Combine(AppPaths.WallpaperDir, "selected_palette.json");
            if (File.Exists(p))
                return JsonSerializer.Deserialize<ImagePalette>(File.ReadAllText(p));
        }
        catch { }
        return null;
    }
}

public sealed class WeDetectionResult
{
    public bool SteamInstalled { get; set; }
    public bool WeInstalled { get; set; }
    public bool WeRunning { get; set; }
    public string InstallDir { get; set; } = "";
    public List<string> WorkshopDirs { get; } = new();
    public int WorkshopCount { get; set; }
    public List<WeActiveWallpaper> ActiveWallpapers { get; set; } = new();

    public string WorkshopDir => WorkshopDirs.FirstOrDefault() ?? "";
}

public sealed class WeActiveWallpaper
{
    public string MonitorKey { get; set; } = "";
    public string ProjectDir { get; set; } = "";
    public string Title { get; set; } = "";
    public string PreviewPath { get; set; } = "";
    public bool IsRunningNow { get; set; }

    public WallpaperItem ToItem() => new()
    {
        Title = Title,
        PreviewPath = PreviewPath,
        ProjectDir = ProjectDir,
        SourceLabel = IsRunningNow ? $"WE 当前壁纸 · {MonitorKey}" : $"WE 选用壁纸 · {MonitorKey}",
        Thumbnail = ImageService.LoadThumbnail(PreviewPath, 220)
    };
}
