using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace AuraIsland.Services;

/// <summary>媒体堆叠里保存的一条最近播放记录（只存在本机 data\media_stack.json，不上传）。</summary>
public sealed class MediaStackEntry
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string SourceApp { get; set; } = "";
    public string Category { get; set; } = "";   // 1.2.6：按应用/站点归类（B站、腾讯视频、豆包、Apple Music、酷狗…）
    public bool IsBrowser { get; set; }
    public string ArtworkBase64 { get; set; } = "";
    public DateTime SeenAtUtc { get; set; }
}

/// <summary>媒体堆叠持久化与封面缩略图工具。v1.2.6：最多 10 个应用分类，每个分类保留最近 10 条，整体只有几十 KB。</summary>
public static class MediaStackStore
{
    public const int DefaultMaxApps = 10;
    public const int DefaultMaxPerApp = 10;

    public static string FilePath => Path.Combine(AppPaths.DataDir, "media_stack.json");

    public static string MakeKey(string sourceApp, string title, string artist)
        => ((sourceApp ?? "").Trim().ToLowerInvariant() + "|" + (title ?? "").Trim().ToLowerInvariant() + "|" + (artist ?? "").Trim().ToLowerInvariant());

    /// <summary>归类名称：浏览器视频按站点（B站/腾讯视频/爱奇艺…）分；识别不出站点时按浏览器名；音乐/应用按软件名。</summary>
    public static string CategoryOf(MediaStackEntry e) => CategoryOf(e.SourceApp, e.Title, e.IsBrowser, e.Category);

    public static string CategoryOf(string sourceApp, string title, bool isBrowser, string preferred = "")
    {
        if (!string.IsNullOrWhiteSpace(preferred)) return preferred.Trim();
        if (isBrowser)
        {
            string site = WebVideoSubtitleService.DetectSite(title, "");
            if (!string.IsNullOrWhiteSpace(site)) return site;
            string bn = BrowserSupport.ShortName(sourceApp);
            return string.IsNullOrWhiteSpace(bn) ? "浏览器" : bn.Trim();
        }
        string s = ShortSourceName(sourceApp, false);
        return string.IsNullOrWhiteSpace(s) ? "其他应用" : s.Trim();
    }

    public static List<MediaStackEntry> Load(int maxApps, int maxPerApp = DefaultMaxPerApp)
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<MediaStackEntry>();
            var list = JsonSerializer.Deserialize<List<MediaStackEntry>>(File.ReadAllText(FilePath)) ?? new List<MediaStackEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<MediaStackEntry>();
            foreach (var e in list)
            {
                if (e == null || string.IsNullOrWhiteSpace(e.Title)) continue;
                if (string.IsNullOrWhiteSpace(e.Key)) e.Key = MakeKey(e.SourceApp, e.Title, e.Artist);
                if (!seen.Add(e.Key)) continue;
                if (e.ArtworkBase64 != null && e.ArtworkBase64.Length > 24000) e.ArtworkBase64 = "";
                if (e.SeenAtUtc == default) e.SeenAtUtc = DateTime.UtcNow;
                e.Category = CategoryOf(e);
                result.Add(e);
            }
            ApplyLimits(result, maxApps, maxPerApp);
            return result;
        }
        catch (Exception ex) { Log.Write("读取媒体堆叠失败: " + ex.Message); return new List<MediaStackEntry>(); }
    }

    public static void Save(IEnumerable<MediaStackEntry> items)
    {
        try
        {
            var arr = items.Take(100).ToList();
            var json = JsonSerializer.Serialize(arr, new JsonSerializerOptions { WriteIndented = false });
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex) { Log.Write("保存媒体堆叠失败: " + ex.Message); }
    }

    /// <summary>应用上限：只保留最近活跃的 maxApps 个分类，每个分类只保留最近 maxPerApp 条。返回是否有变化。</summary>
    public static bool ApplyLimits(List<MediaStackEntry> list, int maxApps, int maxPerApp)
    {
        maxApps = Math.Clamp(maxApps, 1, DefaultMaxApps);
        maxPerApp = Math.Clamp(maxPerApp, 1, DefaultMaxPerApp);
        bool changed = false;
        foreach (var e in list)
        {
            if (string.IsNullOrWhiteSpace(e.Category)) { e.Category = CategoryOf(e); changed = true; }
        }
        var groups = list
            .GroupBy(e => e.Category, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                Name = g.Key,
                Latest = g.Max(x => x.SeenAtUtc),
                Items = g.OrderByDescending(x => x.SeenAtUtc).Take(maxPerApp).ToList(),
                Total = g.Count()
            })
            .OrderByDescending(g => g.Latest)
            .Take(maxApps)
            .ToList();
        if (groups.Any(g => g.Total > maxPerApp)) changed = true;
        var ordered = groups.SelectMany(g => g.Items).OrderByDescending(x => x.SeenAtUtc).ToList();
        if (ordered.Count != list.Count) changed = true;
        if (!changed)
        {
            // 顺序也可能因去重发生变化，逐项确认
            for (int i = 0; i < ordered.Count; i++)
                if (!ReferenceEquals(ordered[i], list[i])) { changed = true; break; }
        }
        if (!changed) return false;
        list.Clear();
        list.AddRange(ordered);
        return true;
    }

    /// <summary>把当前媒体写入所属应用分类（按来源+标题+歌手去重），并应用「10 个应用分类 × 每类 10 条」上限。</summary>
    public static bool Record(List<MediaStackEntry> list, MediaSnapshot snap, AppSettings settings, string siteName = "")
    {
        if (snap == null || snap.IsEmpty) return false;
        bool browser = IsBrowserApp(snap.SourceApp);
        string scope = settings.MediaStackScope;
        if (scope == "browser" && !browser) return false;
        if (scope == "music" && browser) return false;

        int maxApps = Math.Clamp(settings.MediaStackMaxApps <= 0 ? DefaultMaxApps : settings.MediaStackMaxApps, 1, DefaultMaxApps);
        int maxPerApp = Math.Clamp(settings.MediaStackMaxPerApp <= 0 ? DefaultMaxPerApp : settings.MediaStackMaxPerApp, 1, DefaultMaxPerApp);
        string category = browser
            ? (string.IsNullOrWhiteSpace(siteName) ? CategoryOf(snap.SourceApp, snap.Title, true) : siteName.Trim())
            : CategoryOf(snap.SourceApp, snap.Title, false);
        string key = MakeKey(snap.SourceApp, snap.Title, snap.Artist);
        int oldIndex = list.FindIndex(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));
        if (oldIndex == 0)
        {
            var top = list[0];
            bool patch = false;
            if (!string.Equals(top.Category, category, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(siteName))
            {
                top.Category = category; patch = true;
            }
            if (string.IsNullOrEmpty(top.ArtworkBase64) && snap.Artwork is { Length: > 0 })
            {
                top.ArtworkBase64 = DownscaleArtwork(snap.Artwork, 64);
                patch = true;
            }
            if (top.IsBrowser != browser) { top.IsBrowser = browser; patch = true; }
            if (patch) ApplyLimits(list, maxApps, maxPerApp);
            return patch;
        }

        MediaStackEntry entry;
        if (oldIndex > 0)
        {
            entry = list[oldIndex];
            list.RemoveAt(oldIndex);
        }
        else
        {
            entry = new MediaStackEntry { Key = key, Title = snap.Title.Trim(), Artist = (snap.Artist ?? "").Trim(), SourceApp = snap.SourceApp ?? "", IsBrowser = browser };
        }
        entry.Title = snap.Title.Trim();
        entry.Artist = (snap.Artist ?? "").Trim();
        entry.SourceApp = snap.SourceApp ?? "";
        entry.IsBrowser = browser;
        // 站点已知时用站点分类；否则保留已有分类（旧记录从 Edge 补全到 B站）或按应用名
        if (!string.IsNullOrWhiteSpace(siteName)) entry.Category = siteName.Trim();
        else if (string.IsNullOrWhiteSpace(entry.Category)) entry.Category = category;
        entry.SeenAtUtc = DateTime.UtcNow;
        if (string.IsNullOrEmpty(entry.ArtworkBase64) && snap.Artwork is { Length: > 0 })
            entry.ArtworkBase64 = DownscaleArtwork(snap.Artwork, 64);
        list.Insert(0, entry);
        ApplyLimits(list, maxApps, maxPerApp);
        return true;
    }

    /// <summary>把已记录但当时还没识别出站点的浏览器条目补全分类（例如先记成 Edge，稍后识别为 B站）。</summary>
    public static bool RefreshBrowserCategories(List<MediaStackEntry> list, string currentKey, string siteName)
    {
        if (string.IsNullOrWhiteSpace(siteName)) return false;
        bool changed = false;
        var cur = list.FirstOrDefault(e => string.Equals(e.Key, currentKey, StringComparison.OrdinalIgnoreCase));
        string curApp = cur?.SourceApp ?? "";
        foreach (var e in list)
        {
            if (!e.IsBrowser) continue;
            bool isCurrent = string.Equals(e.Key, currentKey, StringComparison.OrdinalIgnoreCase);
            // 同一浏览器里当时没认出站点、只记为浏览器名的旧条目，跟随当前已识别站点归入对应分类
            bool isSameBrowserUnclassified = !isCurrent && !string.IsNullOrWhiteSpace(curApp)
                && string.Equals(e.SourceApp, curApp, StringComparison.OrdinalIgnoreCase)
                && string.Equals(e.Category, ShortSourceName(e.SourceApp, true), StringComparison.OrdinalIgnoreCase);
            if (!isCurrent && !isSameBrowserUnclassified) continue;
            if (!string.Equals(e.Category, siteName, StringComparison.OrdinalIgnoreCase)) { e.Category = siteName; changed = true; }
        }
        return changed;
    }

    public static bool IsBrowserApp(string sourceApp) => BrowserSupport.IsBrowserApp(sourceApp);

    public static string ShortSourceName(string sourceApp, bool isBrowser)
    {
        if (isBrowser)
        {
            string bn = BrowserSupport.ShortName(sourceApp);
            return string.IsNullOrWhiteSpace(bn) ? "浏览器" : bn;
        }
        string s = (sourceApp ?? "").ToLowerInvariant();
        if (s.Contains("applemusic") || s.Contains("apple.music") || s.Contains("itunes")) return "Apple Music";
        if (s.Contains("kugou") || s.Contains("kgmusic")) return "酷狗";
        if (s.Contains("netease") || s.Contains("cloudmusic") || s.Contains("163")) return "网易云";
        if (s.Contains("qqmusic")) return "QQ音乐";
        if (s.Contains("spotify")) return "Spotify";
        if (s.Contains("potplayer")) return "PotPlayer";
        if (s.Contains("vlc")) return "VLC";
        if (isBrowser) return "浏览器";
        return MediaService.FriendlyPlayerName(sourceApp);
    }

    /// <summary>把封面缩成小方形 JPEG 并返回 Base64，最大边长 64px，避免堆叠占用内存。</summary>
    public static string DownscaleArtwork(byte[]? raw, int size = 64)
    {
        if (raw == null || raw.Length == 0) return "";
        try
        {
            using var ms = new MemoryStream(raw);
            using var src = new Bitmap(ms);
            int side = Math.Max(8, Math.Min(size, 96));
            using var dst = new Bitmap(side, side, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(dst))
            {
                g.Clear(System.Drawing.Color.FromArgb(38, 42, 54));
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                double scale = Math.Max((double)side / src.Width, (double)side / src.Height);
                int sw = Math.Max(1, (int)Math.Round(src.Width * scale));
                int sh = Math.Max(1, (int)Math.Round(src.Height * scale));
                int ox = (side - sw) / 2, oy = (side - sh) / 2;
                g.DrawImage(src, new Rectangle(ox, oy, sw, sh));
            }
            using var outMs = new MemoryStream();
            var enc = ImageCodecInfo.GetImageEncoders().FirstOrDefault(x => x.MimeType == "image/jpeg");
            if (enc != null)
            {
                var ep = new EncoderParameters(1);
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 78L);
                dst.Save(outMs, enc, ep);
                ep.Dispose();
            }
            else dst.Save(outMs, ImageFormat.Jpeg);
            return Convert.ToBase64String(outMs.ToArray());
        }
        catch { return ""; }
    }
}

/// <summary>堆叠分类视图项：一个应用/站点一个分类，展示分类内条数与最新一条摘要。</summary>
public sealed class StackGroupVm
{
    public string Name { get; }
    public int Count { get; }
    public string CountLabel { get; }
    public string Summary { get; }
    public bool IsActive { get; }
    public bool HasCurrent { get; }
    public ImageSource? Art { get; }
    public System.Windows.Media.Brush? ArtBrush { get; }
    public string Tooltip { get; }

    public StackGroupVm(string name, List<MediaStackEntry> entries, bool isActive, bool hasCurrent)
    {
        Name = name;
        Count = entries.Count;
        CountLabel = entries.Count.ToString();
        IsActive = isActive;
        HasCurrent = hasCurrent;
        var latest = entries.OrderByDescending(e => e.SeenAtUtc).FirstOrDefault();
        Summary = latest == null ? "" : latest.Title;
        Tooltip = $"{name} · {entries.Count} 条最近播放（点开查看并切回原窗口）";
        if (latest != null && !string.IsNullOrEmpty(latest.ArtworkBase64))
        {
            try { Art = ImageService.LoadBitmapFromBytes(Convert.FromBase64String(latest.ArtworkBase64), 56); } catch { }
            if (Art != null) ArtBrush = new ImageBrush(Art) { Stretch = Stretch.UniformToFill };
        }
    }
}

/// <summary>堆叠界面用的轻量视图项（重建时一次性生成，最多 10 个）。</summary>
public sealed class StackItemVm
{
    public MediaStackEntry Entry { get; }
    public string Key => Entry.Key;
    public string Title => Entry.Title;
    public string Artist => Entry.Artist;
    public string SourceLabel { get; }
    public string TimeLabel { get; }
    public string Badge => Entry.IsBrowser ? "视频" : "音乐";
    public bool IsCurrent { get; }
    public ImageSource? Art { get; }
    public System.Windows.Media.Brush? ArtBrush { get; }
    public string Tooltip { get; }

    public StackItemVm(MediaStackEntry entry, bool isCurrent)
    {
        Entry = entry;
        IsCurrent = isCurrent;
        SourceLabel = MediaStackStore.ShortSourceName(entry.SourceApp, entry.IsBrowser);
        TimeLabel = FormatRelative(entry.SeenAtUtc);
        Tooltip = $"{entry.Title}{(string.IsNullOrWhiteSpace(entry.Artist) ? "" : " · " + entry.Artist)} · {SourceLabel} · 点击回到原播放窗口";
        if (!string.IsNullOrEmpty(entry.ArtworkBase64))
        {
            try { Art = ImageService.LoadBitmapFromBytes(Convert.FromBase64String(entry.ArtworkBase64), 72); } catch { }
            if (Art != null) ArtBrush = new ImageBrush(Art) { Stretch = Stretch.UniformToFill };
        }
    }

    private static string FormatRelative(DateTime utc)
    {
        var span = DateTime.UtcNow - utc;
        if (span.TotalMinutes < 1) return "刚刚";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes} 分钟前";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours} 小时前";
        return utc.ToLocalTime().ToString("M/d");
    }
}