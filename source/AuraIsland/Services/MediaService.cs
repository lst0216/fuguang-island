using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace AuraIsland.Services;

public sealed class MediaSnapshot
{
    public bool HasMedia { get; set; }
    public bool IsPlaying { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string SourceApp { get; set; } = "";
    public TimeSpan Position { get; set; }
    public TimeSpan Duration { get; set; }
    public DateTime FetchUtc { get; set; }
    public bool TimelineReliable { get; set; }
    public byte[]? Artwork { get; set; }
    public bool IsEmpty => !HasMedia || string.IsNullOrWhiteSpace(Title);
}

public sealed class LyricLine
{
    public double Time { get; set; }
    public string Text { get; set; } = "";
}

public sealed class LyricsTrack
{
    public string Title { get; set; } = "";
    public List<LyricLine> Lines { get; } = new();
    public List<(double Start, double End)> ChorusRanges { get; } = new();
    public string? FilePath { get; set; }

    public LyricLine? LineAt(double seconds)
    {
        if (Lines.Count == 0) return null;
        LyricLine? cur = null;
        foreach (var l in Lines)
        {
            if (l.Time <= seconds + 0.15) cur = l;
            else break;
        }
        return cur ?? Lines[0];
    }

    public LyricLine? NextLine(double seconds)
    {
        foreach (var l in Lines)
            if (l.Time > seconds + 0.15) return l;
        return null;
    }

    public bool IsChorus(double seconds) => ChorusRanges.Any(r => seconds >= r.Start && seconds <= r.End);
}

public sealed class LyricsService
{
    public static string LyricsDir => Path.Combine(AppPaths.DataDir, "lyrics");
    public static string CacheDir => Path.Combine(LyricsDir, "auto_cache");

    private static DateTime _lastScan;
    private static List<(string Path, string Name)> _fileIndex = new();
    private static readonly Dictionary<string, (DateTime At, bool Found)> _onlineRecent = new();
    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        h.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AuraIsland/1.1");
        h.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://music.163.com/");
        h.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        return h;
    }

    public static LyricsTrack? Find(string title, string artist)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            RefreshIndex();
            string t = Normalize(title);
            string tBase = Normalize(CleanTitle(title));
            string a = Normalize(artist);
            if (string.IsNullOrEmpty(tBase)) return null;
            LyricsTrack? best = null;
            int bestScore = 0;
            foreach (var (path, name) in _fileIndex)
            {
                int score = 0;
                if (name == t) score = 100;
                else if (name == tBase) score = 95;
                else if (name.Contains(tBase) && (string.IsNullOrEmpty(a) || name.Contains(a) || tBase.Length >= 3)) score = 70 + Math.Min(20, tBase.Length);
                else if (name.StartsWith(tBase, StringComparison.Ordinal)) score = 60;
                if (score <= bestScore) continue;
                var tr = ParseFile(path);
                if (tr.Lines.Count == 0) continue;
                if (tr.Title.Length > 0)
                {
                    string tt = Normalize(CleanTitle(tr.Title));
                    if (tt == tBase) score += 25;
                    else if (tt == t) score += 30;
                }
                bestScore = score;
                best = tr;
            }
            return best;
        }
        catch { return null; }
    }

    /// <summary>本地找不到时，联网匹配歌词（先 LRCLIB，再网易云公开接口），并缓存到 data\lyrics\auto_cache。</summary>
    public static async Task<LyricsTrack?> FindOnlineAsync(string title, string artist, double durationSec, bool allowNetwork)
    {
        if (!allowNetwork || string.IsNullOrWhiteSpace(title)) return null;
        string cleanT = CleanTitle(title);
        string cleanA = CleanArtist(artist);
        string key = Normalize(cleanT) + "|" + Normalize(cleanA);
        lock (_onlineRecent)
        {
            if (_onlineRecent.TryGetValue(key, out var rec) && (DateTime.UtcNow - rec.At).TotalMinutes < 30) return null;
        }
        try
        {
            // 1) 酷狗公开歌词接口（中文曲库及翻唱/原版覆盖准，支持歌名+歌手+时长匹配，自动跳过试听片段歌词）
            string? lrc = await TryKugouAsync(cleanT, cleanA, durationSec).ConfigureAwait(false);
            // 2) LRCLIB（带时长优先精确匹配，英文与国际曲目覆盖好）
            if (string.IsNullOrWhiteSpace(lrc))
                lrc = await TryLrclibAsync(cleanT, cleanA, durationSec).ConfigureAwait(false);
            // 3) 网易云公开歌词接口（多候选逐个尝试，避开无歌词空壳条目）
            if (string.IsNullOrWhiteSpace(lrc))
                lrc = await TryNetEaseAsync(cleanT, cleanA, durationSec).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(lrc) && !IsUsableLyrics(lrc, durationSec))
            {
                Log.Write($"歌词候选不完整（疑似试听片段），已拒绝缓存：{cleanT}");
                lrc = null;
            }

            bool found = false;
            LyricsTrack? result = null;
            if (!string.IsNullOrWhiteSpace(lrc))
            {
                try
                {
                    Directory.CreateDirectory(CacheDir);
                    string safeName = string.Concat(cleanT.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                    string path = Path.Combine(CacheDir, safeName + ".lrc");
                    File.WriteAllText(path, lrc, Encoding.UTF8);
                    result = ParseText(lrc, path, cleanT);
                    found = result.Lines.Count > 0;
                    if (found)
                    {
                        _lastScan = DateTime.MinValue; // 让本地索引立即能看到新缓存
                        Log.Write($"在线歌词匹配成功：{cleanT}（{result.Lines.Count} 行），已缓存到 data\\lyrics\\auto_cache");
                    }
                }
                catch { }
            }
            lock (_onlineRecent)
            {
                _onlineRecent[key] = (DateTime.UtcNow, found);
                if (_onlineRecent.Count > 120) _onlineRecent.Clear();
            }
            return found ? result : null;
        }
        catch (Exception ex)
        {
            Log.Write("在线歌词查询失败: " + ex.Message);
            lock (_onlineRecent) _onlineRecent[key] = (DateTime.UtcNow, false);
            return null;
        }
    }

    private static async Task<string?> TryLrclibAsync(string title, string artist, double durationSec)
    {
        try
        {
            string q = $"track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
            if (durationSec > 10) q += $"&duration={(int)Math.Round(durationSec)}";
            using var doc = await GetJsonWithTimeoutAsync("https://lrclib.net/api/get?" + q, 4500).ConfigureAwait(false);
            if (doc != null && doc.RootElement.TryGetProperty("syncedLyrics", out var sl) && sl.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var v = sl.GetString();
                if (!string.IsNullOrWhiteSpace(v)) return v;
            }
        }
        catch { }
        try
        {
            string q = $"track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
            using var doc = await GetJsonWithTimeoutAsync("https://lrclib.net/api/search?" + q, 4500).ConfigureAwait(false);
            if (doc != null && doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                string tBase = Normalize(CleanTitle(title));
                string aBase = Normalize(CleanArtist(artist));
                foreach (var item in doc.RootElement.EnumerateArray().Take(6))
                {
                    if (!item.TryGetProperty("syncedLyrics", out var sl) || sl.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                    string v = sl.GetString() ?? "";
                    if (string.IsNullOrWhiteSpace(v)) continue;
                    string rt = item.TryGetProperty("trackName", out var tn) ? tn.GetString() ?? "" : "";
                    string ra = item.TryGetProperty("artistName", out var an) ? an.GetString() ?? "" : "";
                    if (Normalize(CleanTitle(rt)) == tBase || (!string.IsNullOrEmpty(aBase) && Normalize(ra).Contains(aBase)))
                        return v;
                }
            }
        }
        catch { }
        return null;
    }

    private static (int Lines, double LastSec) InspectLyrics(string text)
    {
        int n = 0; double last = 0;
        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            var ms = TimeRx.Matches(line);
            if (ms.Count == 0) continue;
            string body = InlineWordTimeRx.Replace(TimeRx.Replace(line, ""), "").Trim();
            if (body.Length == 0) continue;
            double sec = int.Parse(ms[0].Groups[1].Value) * 60 + int.Parse(ms[0].Groups[2].Value) + Frac(ms[0].Groups[3].Value);
            n++;
            if (sec > last) last = sec;
        }
        return (n, last);
    }

    /// <summary>判断歌词是否可用：排除 30~60 秒试听/片段歌词（行数少且时间轴只覆盖歌曲前段）。</summary>
    private static bool IsUsableLyrics(string text, double durationSec)
    {
        if (string.IsNullOrWhiteSpace(text) || !TimeRx.IsMatch(text)) return false;
        var (lines, last) = InspectLyrics(text);
        if (lines == 0) return false;
        if (durationSec > 90 && (lines < 12 || last < durationSec * 0.55)) return false;
        if (durationSec > 30 && durationSec <= 90 && last < durationSec * 0.35) return false;
        return true;
    }

    private static int DurationScore(double candSec, double durationSec)
    {
        if (candSec <= 0 || durationSec <= 1) return 0;
        double diff = Math.Abs(candSec - durationSec);
        if (diff <= 4) return 70;
        if (diff <= 12) return 35;
        if (diff <= 30) return 10;
        if (diff > 45) return -20;
        return 0;
    }

    private static bool LooksLikePreview(double candSec, double durationSec) =>
        candSec > 0 && candSec < 100 && (durationSec <= 1 || durationSec > candSec + 40);

    private static async Task<string?> TryKugouAsync(string title, string artist, double durationSec)
    {
        try
        {
            string kw = string.IsNullOrWhiteSpace(artist) ? title : (title + " " + artist);
            string url = "https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&keyword=" + Uri.EscapeDataString(kw);
            using var doc = await GetJsonWithTimeoutAsync(url, 5000).ConfigureAwait(false);
            if (doc == null || !doc.RootElement.TryGetProperty("candidates", out var cands) || cands.ValueKind != System.Text.Json.JsonValueKind.Array)
                return null;
            string tBase = Normalize(CleanTitle(title));
            string aBase = Normalize(CleanArtist(artist));
            var list = new List<(long Id, string Key, int Score)>();
            foreach (var cand in cands.EnumerateArray().Take(16))
            {
                string song = cand.TryGetProperty("song", out var sp) && sp.ValueKind == System.Text.Json.JsonValueKind.String ? sp.GetString() ?? "" : "";
                string singer = cand.TryGetProperty("singer", out var gp) && gp.ValueKind == System.Text.Json.JsonValueKind.String ? gp.GetString() ?? "" : "";
                string idStr = cand.TryGetProperty("id", out var ip)
                    ? (ip.ValueKind == System.Text.Json.JsonValueKind.String ? ip.GetString() ?? "" : ip.GetRawText())
                    : "";
                string key = cand.TryGetProperty("accesskey", out var kp) && kp.ValueKind == System.Text.Json.JsonValueKind.String ? kp.GetString() ?? "" : "";
                if (!long.TryParse(idStr, out long id) || string.IsNullOrWhiteSpace(key)) continue;
                double candSec = 0;
                try
                {
                    if (cand.TryGetProperty("duration", out var dp))
                    {
                        if (dp.ValueKind == System.Text.Json.JsonValueKind.Number && dp.TryGetDouble(out double dv)) candSec = dv / 1000.0;
                        else if (dp.ValueKind == System.Text.Json.JsonValueKind.String && double.TryParse(dp.GetString(), out double dv2)) candSec = dv2 / 1000.0;
                    }
                }
                catch { }
                if (LooksLikePreview(candSec, durationSec)) continue;
                string ns = Normalize(CleanTitle(song));
                string na = Normalize(singer);
                int score = 0;
                if (!string.IsNullOrEmpty(tBase) && ns == tBase) score += 60;
                else if (!string.IsNullOrEmpty(tBase) && (ns.StartsWith(tBase, StringComparison.Ordinal) || tBase.StartsWith(ns, StringComparison.Ordinal))) score += 35;
                if (!string.IsNullOrEmpty(aBase) && (na.Contains(aBase, StringComparison.Ordinal) || aBase.Contains(na, StringComparison.Ordinal))) score += 40;
                score += DurationScore(candSec, durationSec);
                // 歌名必须沾边才考虑，避免把别的歌的歌词贴上来
                if (score >= 60 && (ns == tBase || ns.StartsWith(tBase, StringComparison.Ordinal)))
                    list.Add((id, key, score));
            }
            foreach (var item in list.OrderByDescending(x => x.Score).Take(5))
            {
                try
                {
                    string durl = $"https://lyrics.kugou.com/download?ver=1&client=pc&id={item.Id}&accesskey={Uri.EscapeDataString(item.Key)}&fmt=lrc&charset=utf8";
                    using var ddoc = await GetJsonWithTimeoutAsync(durl, 5000).ConfigureAwait(false);
                    if (ddoc == null || !ddoc.RootElement.TryGetProperty("content", out var cp) || cp.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                    string b64 = cp.GetString() ?? "";
                    if (string.IsNullOrWhiteSpace(b64)) continue;
                    string text = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                    if (IsUsableLyrics(text, durationSec)) return text;
                }
                catch { }
            }
        }
        catch (Exception ex) { Log.Write("酷狗歌词源查询异常: " + ex.Message); }
        return null;
    }

    private static async Task<string?> TryNetEaseAsync(string title, string artist, double durationSec)
    {
        try
        {
            string tBase = Normalize(CleanTitle(title));
            string aBase = Normalize(CleanArtist(artist));
            // 先「歌名+歌手」，找不到带词曲再补一次纯歌名搜索（仍严格校验歌名，不贴无关歌曲歌词）
            var kws = new List<string>();
            kws.Add(string.IsNullOrWhiteSpace(artist) ? title : (title + " " + artist));
            if (!string.IsNullOrWhiteSpace(artist)) kws.Add(title);

            var candidates = new List<(long Id, int Score)>();
            var seen = new HashSet<long>();
            foreach (var kw in kws)
            {
                string url = "https://music.163.com/api/search/get/web?s=" + Uri.EscapeDataString(kw) + "&type=1&limit=10&offset=0";
                using var doc = await GetJsonWithTimeoutAsync(url, 5000).ConfigureAwait(false);
                if (doc == null || !doc.RootElement.TryGetProperty("result", out var res) || !res.TryGetProperty("songs", out var songs) || songs.ValueKind != System.Text.Json.JsonValueKind.Array)
                    continue;
                foreach (var s in songs.EnumerateArray())
                {
                    string name = s.TryGetProperty("name", out var nm) && nm.ValueKind == System.Text.Json.JsonValueKind.String ? nm.GetString() ?? "" : "";
                    string ns = Normalize(CleanTitle(name));
                    bool titleHit = !string.IsNullOrEmpty(tBase) && (ns == tBase || ns.StartsWith(tBase, StringComparison.Ordinal));
                    if (!titleHit) continue;
                    double candSec = s.TryGetProperty("duration", out var dp) && dp.TryGetDouble(out double dsv) ? dsv / 1000.0 : 0;
                    if (LooksLikePreview(candSec, durationSec)) continue;
                    string arts = "";
                    if (s.TryGetProperty("artists", out var arr) && arr.ValueKind == System.Text.Json.JsonValueKind.Array)
                        arts = string.Join(" ", arr.EnumerateArray().Select(a => a.TryGetProperty("name", out var an) && an.ValueKind == System.Text.Json.JsonValueKind.String ? an.GetString() : "").Where(x => !string.IsNullOrEmpty(x)));
                    string na = Normalize(arts);
                    int score = 60 + (ns == tBase ? 20 : 0);
                    if (!string.IsNullOrEmpty(aBase) && (na.Contains(aBase, StringComparison.Ordinal) || aBase.Contains(na, StringComparison.Ordinal))) score += 40;
                    score += DurationScore(candSec, durationSec);
                    if (s.TryGetProperty("id", out var idProp) && idProp.TryGetInt64(out var id) && seen.Add(id))
                        candidates.Add((id, score));
                }
                if (candidates.Count >= 4) break;
            }

            foreach (var cand in candidates.OrderByDescending(x => x.Score).Take(6))
            {
                try
                {
                    using var ldoc = await GetJsonWithTimeoutAsync($"https://music.163.com/api/song/lyric?id={cand.Id}&lv=1&kv=1&tv=-1", 5000).ConfigureAwait(false);
                    if (ldoc != null && ldoc.RootElement.TryGetProperty("lrc", out var lrcObj) && lrcObj.TryGetProperty("lyric", out var ly) && ly.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        var text = ly.GetString();
                        if (IsUsableLyrics(text ?? "", durationSec)) return text;
                    }
                }
                catch { }
            }
        }
        catch (Exception ex) { Log.Write("网易云歌词源查询异常: " + ex.Message); }
        return null;
    }
    private static async Task<System.Text.Json.JsonDocument?> GetJsonWithTimeoutAsync(string url, int ms)
    {
        try
        {
            using var cts = new CancellationTokenSource(ms);
            using var resp = await Http.GetAsync(url, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            await using var s = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            return await System.Text.Json.JsonDocument.ParseAsync(s, cancellationToken: cts.Token).ConfigureAwait(false);
        }
        catch { return null; }
    }

    public static string CleanArtist(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = s.Trim();
        // SMTC 有时把艺术家拼成「邓紫棋 — 自由的你 - Single」，取分隔符前半段更准
        int idx = s.IndexOf(" — ", StringComparison.Ordinal);
        if (idx > 0) s = s.Substring(0, idx);
        idx = s.IndexOf(" - ", StringComparison.Ordinal);
        if (idx > 0 && s.Length - idx < 26) s = s.Substring(0, idx);
        int feat = s.IndexOf(" feat.", StringComparison.OrdinalIgnoreCase);
        if (feat > 0) s = s.Substring(0, feat);
        int slash = s.IndexOf('/');
        if (slash > 0) s = s.Substring(0, slash);
        return s.Trim();
    }

    private static string CleanTitle(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*[\(（\[【][^\)）\]】]*[\)）\]】]", "");
        int idx = s.IndexOf(" - feat", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) s = s.Substring(0, idx);
        idx = s.IndexOf(" (feat", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) s = s.Substring(0, idx);
        return s.Trim();
    }

    private static void RefreshIndex()
    {
        if ((DateTime.Now - _lastScan).TotalSeconds < 20) return;
        _lastScan = DateTime.Now;
        var list = new List<(string, string)>();
        void Collect(string dir, bool recursive)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.EnumerateFiles(dir, "*.lrc", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
                    list.Add((f, Normalize(Path.GetFileNameWithoutExtension(f))));
            }
            catch { }
        }
        Collect(LyricsDir, true);
        try
        {
            string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            Collect(music, false);
            if (Directory.Exists(music))
                foreach (var sub in Directory.EnumerateDirectories(music).Take(20)) Collect(sub, false);
        }
        catch { }
        _fileIndex = list;
    }

    private static string Normalize(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder();
        foreach (var c in s.ToLowerInvariant())
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        return sb.ToString();
    }

    private static readonly Regex TimeRx = new(@"\[(\d{1,3}):(\d{1,2})(?:[\.:](\d{1,3}))?\]", RegexOptions.Compiled);
    private static readonly Regex InlineWordTimeRx = new(@"<\d{1,3}:\d{1,2}(?:[\.:]\d{1,3})?>", RegexOptions.Compiled);
    private static readonly Regex ChorusRx = new(@"\[chorus:\s*(\d{1,3}):(\d{1,2})(?:\.(\d{1,3}))?\s*-\s*(\d{1,3}):(\d{1,2})(?:\.(\d{1,3}))?\]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static LyricsTrack ParseFile(string path)
    {
        try { return ParseText(File.ReadAllText(path, Encoding.UTF8), path, Path.GetFileNameWithoutExtension(path)); }
        catch { return new LyricsTrack { FilePath = path }; }
    }

    public static LyricsTrack ParseText(string content, string? path, string defaultTitle)
    {
        var track = new LyricsTrack { FilePath = path, Title = defaultTitle };
        try
        {
            double offsetSec = 0;
            var rawLines = (content ?? "").Replace("\r\n", "\n").Split('\n');
            foreach (var ol in rawLines) { var oi = ol.IndexOf("[offset:", StringComparison.OrdinalIgnoreCase); if (oi >= 0) { double.TryParse(ol.Substring(oi + 8).Trim().TrimEnd(']'), out double ms); offsetSec = ms / 1000.0; break; } }
            foreach (var raw in rawLines)
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("[ti:", StringComparison.OrdinalIgnoreCase))
                {
                    track.Title = line.Substring(4).TrimEnd(']').Trim();
                    continue;
                }
                if (line.StartsWith("[ar:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("[al:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("[by:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("[offset:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("[la:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("[length:", StringComparison.OrdinalIgnoreCase))
                    continue;
                var cm = ChorusRx.Match(line);
                if (cm.Success)
                {
                    double s = int.Parse(cm.Groups[1].Value) * 60 + int.Parse(cm.Groups[2].Value) + Frac(cm.Groups[3].Value);
                    double e = int.Parse(cm.Groups[4].Value) * 60 + int.Parse(cm.Groups[5].Value) + Frac(cm.Groups[6].Value);
                    if (e > s) track.ChorusRanges.Add((s, e));
                    continue;
                }
                var matches = TimeRx.Matches(line);
                if (matches.Count == 0) continue;
                string text = InlineWordTimeRx.Replace(TimeRx.Replace(line, ""), "").Trim();
                // 去掉尾部残留的元数据括号，如「制作发行：xxx」纯文字行没有时间戳会被跳过
                foreach (Match m in matches)
                {
                    double sec = int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value) + Frac(m.Groups[3].Value);
                    track.Lines.Add(new LyricLine { Time = Math.Max(0, sec + offsetSec), Text = text });
                }
            }
            track.Lines.Sort((a, b) => a.Time.CompareTo(b.Time));
            var dedup = new List<LyricLine>();
            foreach (var l in track.Lines)
                if (dedup.Count == 0 || Math.Abs(dedup[^1].Time - l.Time) > 0.01) dedup.Add(l);
            track.Lines.Clear();
            track.Lines.AddRange(dedup);
        }
        catch { }
        return track;
    }

    /// <summary>智能识别副歌（高潮）：若用户未写 [chorus:]，按歌词中多次重复出现的核心句所在连续段落推断高潮区间。</summary>
    public static void ApplyAutoChorus(LyricsTrack track, double durationSec)
    {
        if (track.ChorusRanges.Count > 0 || track.Lines.Count < 8) return;
        // 统计归一化歌词句出现次数（忽略过短的语气词）
        var groups = new Dictionary<string, List<int>>();
        for (int i = 0; i < track.Lines.Count; i++)
        {
            string n = Normalize(track.Lines[i].Text);
            if (n.Length < 4) continue;
            if (!groups.TryGetValue(n, out var g)) { g = new List<int>(); groups[n] = g; }
            g.Add(i);
        }
        var repeated = groups.Where(kv => kv.Value.Count >= 3).ToList();
        if (repeated.Count == 0) return;

        // 找到重复句集中出现的簇（相邻歌词间隔 < 7.5s 视为同一段落）
        var blocks = new List<List<int>>();
        foreach (var kv in repeated)
        {
            foreach (int idx in kv.Value) blocks.Add(new List<int> { idx });
        }
        // 以重复句为锚点向前后扩展成完整乐段，合并重叠区间
        var ranges = new List<(double S, double E)>();
        var seeds = new List<double>();
        foreach (var kv in repeated)
            foreach (int i in kv.Value)
                if (track.Lines[i].Time >= 15 && (durationSec <= 0 || track.Lines[i].Time < durationSec - 20))
                    seeds.Add(track.Lines[i].Time);
        seeds.Sort();
        var merged = new List<(double S, double E)>();
        foreach (var t in seeds)
        {
            if (merged.Count == 0 || t - merged[^1].E > 32)
                merged.Add((Math.Max(0, t - 18), t + 26));
            else
                merged[merged.Count - 1] = (merged[^1].S, Math.Max(merged[^1].E, t + 26));
        }
        // 把每个粗略区间对齐到最近的非空歌词行边界（区间长度限制在 16~52 秒）
        foreach (var (s0, e0) in merged)
        {
            double s = s0, e = e0;
            LyricLine? firstL = track.Lines.FirstOrDefault(l => l.Time >= s0 - 6);
            if (firstL != null) s = Math.Max(0, firstL.Time - 1.0);
            var inside = track.Lines.Where(l => l.Time >= s && l.Time <= e0 + 8).ToList();
            if (inside.Count >= 4)
                e = Math.Min(inside.Last().Time + 7.0, s + 52);
            if (e - s >= 16) ranges.Add((s, e));
        }
        foreach (var r in ranges) track.ChorusRanges.Add(r);
    }

    private static double Frac(string f)
    {
        if (string.IsNullOrEmpty(f)) return 0;
        return int.Parse(f) / Math.Pow(10, f.Length);
    }
}

/// <summary>
/// 通过 Windows 系统媒体控制（SMTC）读取任意播放器（Apple Music、Spotify、浏览器、QQ 音乐等）的曲目信息与控制。
/// 只在需要时轮询（折叠时放慢），不录屏、不抓音频，占用极低。
/// </summary>
public sealed class MediaService : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _enabled = true;
    private bool _disposed;
    private bool _polling;
    private bool _pollQueued;
    private string _lastKey = "";
    private MediaSnapshot _last = new();
    private GlobalSystemMediaTransportControlsSession? _watchedSession;
    private string _watchedSourceId = "";

    public event Action<MediaSnapshot>? Updated;

    public MediaService(System.Windows.Threading.Dispatcher dispatcher)
    {
        _timer.Tick += (_, _) => _ = PollAsync();
    }

    public bool Available => _manager != null;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += OnSessionChanged;
            _timer.Start();
            await PollAsync();
        }
        catch (Exception ex)
        {
            Log.Write("媒体服务启动失败: " + ex.Message);
        }
    }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        if (enabled) { _timer.Start(); _ = PollAsync(); }
        else { _timer.Stop(); }
    }

    public void SetVisible(bool visible)
    {
        // 展开时 1 秒刷新（歌词同步更准）；折叠时 1.5 秒（1.2.5 提速：网页视频开始/切页时更快识别，同时保持低频省电）
        _timer.Interval = TimeSpan.FromSeconds(visible ? 1 : 1.5);
    }

    public static string FriendlyPlayerName(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return "媒体播放";
        string browser = BrowserSupport.FriendlyName(appId);
        if (browser.Length > 0) return browser;
        string s = appId.ToLowerInvariant();
        if (s.Contains("applemusic") || s.Contains("apple.music") || s.Contains("appleinc.applemusic")) return "Apple Music";
        if (s.Contains("kugou") || s.Contains("kgmusic")) return "酷狗音乐";
        if (s.Contains("netease") || s.Contains("cloudmusic") || s.Contains("163")) return "网易云音乐";
        if (s.Contains("qqmusic") || s.Contains("qq")) return "QQ音乐";
        if (s.Contains("spotify")) return "Spotify";
        if (s.Contains("potplayer")) return "PotPlayer";
        if (s.Length > 22 && s.Contains('.')) s = s.Split('.').Last();
        return s.Length > 20 ? s.Substring(0, 20) : s;
    }

    public async Task<bool> TogglePlayPauseAsync()
    {
        try { if (_manager?.GetCurrentSession() is { } s) return await s.TryTogglePlayPauseAsync(); } catch { }
        return false;
    }

    public async Task<bool> SkipNextAsync()
    {
        try { if (_manager?.GetCurrentSession() is { } s) return await s.TrySkipNextAsync(); } catch { }
        return false;
    }

    public async Task<bool> SkipPreviousAsync()
    {
        try { if (_manager?.GetCurrentSession() is { } s) return await s.TrySkipPreviousAsync(); } catch { }
        return false;
    }

    /// <summary>
    /// 停止当前视频/音乐：优先调用系统媒体控制的 Stop（Edge / 浏览器视频、部分播放器支持）；
    /// 若播放器不支持 Stop 或停止后仍在播放，则自动降级为 Pause，确保「不看视频」真的停下来。
    /// 返回 "stopped" / "paused" / "failed"。
    /// </summary>
    public async Task<string> StopAsync()
    {
        try
        {
            if (_manager?.GetCurrentSession() is not { } s) return "failed";
            bool stopped = false;
            try { stopped = await s.TryStopAsync(); } catch { stopped = false; }
            if (stopped)
            {
                try
                {
                    await Task.Delay(180);
                    if (s.GetPlaybackInfo().PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    {
                        _ = PollAsync();
                        return "stopped";
                    }
                }
                catch { _ = PollAsync(); return "stopped"; }
            }
            // 播放器不支持 Stop：降级为暂停，并确认状态
            bool paused = false;
            try { paused = await s.TryPauseAsync(); } catch { paused = false; }
            if (!paused)
            {
                try { paused = await s.TryTogglePlayPauseAsync(); } catch { paused = false; }
            }
            await Task.Delay(160);
            try
            {
                bool stillPlaying = s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                if (stillPlaying) { try { await s.TryPauseAsync(); } catch { } }
            }
            catch { }
            _ = PollAsync();
            return paused || stopped ? "paused" : "failed";
        }
        catch { return "failed"; }
    }

    /// <summary>立即刷新一次媒体状态（手动点击播放/暂停/停止后让 UI 立刻跟上）。</summary>
    public Task RefreshNowAsync() => PollAsync();

    private void QueuePoll(int delayMs = 25)
    {
        if (_disposed) return;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs).ConfigureAwait(false);
                await PollAsync().ConfigureAwait(false);
            }
            catch { }
        });
    }

    private void WatchSession(GlobalSystemMediaTransportControlsSession? session)
    {
        if (session == null)
        {
            UnwatchSession();
            return;
        }
        string sid = "";
        try { sid = session.SourceAppUserModelId ?? ""; } catch { }
        if (ReferenceEquals(_watchedSession, session)) return;
        if (_watchedSession != null && sid.Length > 0 && sid == _watchedSourceId) { _watchedSession = session; return; }
        UnwatchSession();
        _watchedSession = session;
        _watchedSourceId = sid;
        try
        {
            // 1.2.5：订阅媒体属性 / 播放状态 / 进度变化，视频开始或切页时 100ms 级响应，不再干等定时轮询
            session.MediaPropertiesChanged += OnMediaPropertiesChanged;
            session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            session.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
        }
        catch { }
    }

    private void UnwatchSession()
    {
        var s = _watchedSession;
        _watchedSession = null;
        _watchedSourceId = "";
        if (s == null) return;
        try { s.MediaPropertiesChanged -= OnMediaPropertiesChanged; } catch { }
        try { s.PlaybackInfoChanged -= OnPlaybackInfoChanged; } catch { }
        try { s.TimelinePropertiesChanged -= OnTimelinePropertiesChanged; } catch { }
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => QueuePoll(25);
    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => QueuePoll(20);
    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => QueuePoll(45);

    private async Task PollAsync()
    {
        if (_disposed || !_enabled || _manager == null) return;
        if (_polling) { _pollQueued = true; return; }
        _polling = true;
        try
        {
            var session = _manager.GetCurrentSession();
            WatchSession(session);
            if (session == null)
            {
                var empty = new MediaSnapshot();
                if (!_last.IsEmpty || _last.HasMedia) { _last = empty; _lastKey = ""; Updated?.Invoke(empty); }
                else _last = empty;
                return;
            }
            var props = await session.TryGetMediaPropertiesAsync();
            var info = session.GetPlaybackInfo();
            var tl = session.GetTimelineProperties();
            bool playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string title = props?.Title ?? "";
            string artist = props?.Artist ?? "";
            string album = props?.AlbumTitle ?? "";
            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(artist))
            {
                if (_last.HasMedia) { _last = new MediaSnapshot(); _lastKey = ""; Updated?.Invoke(_last); }
                return;
            }
            string sourceApp = session.SourceAppUserModelId ?? "";
            string key = title + "|" + artist + "|" + album;
            byte[]? art = _last.Artwork;
            if (key != _lastKey || (sourceApp.Length > 0 && sourceApp != _last.SourceApp && _last.Artwork == null))
            {
                art = await ReadArtworkAsync(props);
                _lastKey = key;
            }
            var pos = tl.Position < TimeSpan.Zero ? TimeSpan.Zero : tl.Position;
            double durSec = tl.EndTime > tl.StartTime ? (tl.EndTime - tl.StartTime).TotalSeconds : 0;
            // 时间轴可信判定：部分播放器（如部分版本酷狗）EndTime 恒为 0、Position 恒为 0 或 LastUpdatedTime 为 1601 零值。
            // 注意：暂停时间久了 LastUpdatedTime 也会变旧，但此时 Position 是准确的冻结位置，不能因为时间戳旧就丢弃。
            double tsAge = (DateTimeOffset.UtcNow - tl.LastUpdatedTime).TotalSeconds;
            bool tsFresh = tsAge >= -5 && tsAge < 120;
            bool posInRange = durSec > 1 && pos.TotalSeconds >= Math.Max(0, tl.StartTime.TotalSeconds - 0.5) && pos.TotalSeconds <= durSec + 0.5;
            bool hasRealPosition = posInRange && pos.TotalSeconds > 0.3;
            bool tlReliable = durSec > 1 && (tsFresh || hasRealPosition);
            var snap = new MediaSnapshot
            {
                HasMedia = true,
                IsPlaying = playing,
                Title = title,
                Artist = artist,
                Album = album,
                SourceApp = sourceApp,
                Position = pos,
                Duration = TimeSpan.FromSeconds(durSec),
                FetchUtc = DateTime.UtcNow,
                TimelineReliable = tlReliable,
                Artwork = art
            };
            bool changed = _last == null || _last.HasMedia != snap.HasMedia || _last.IsPlaying != snap.IsPlaying ||
                           _last.Title != snap.Title || _last.Artist != snap.Artist || _last.SourceApp != snap.SourceApp ||
                           (snap.TimelineReliable && Math.Abs((_last.Position - snap.Position).TotalSeconds) >= 2.0);
            _last = snap;
            // 平滑时钟在 UI 层按真实时间推进；这里仅在曲目/播放状态/可信进度跳变时推送事件，后台闲置与折叠态更省电
            if (changed) Updated?.Invoke(snap);
        }
        catch { }
        finally
        {
            _polling = false;
            if (_pollQueued && !_disposed) { _pollQueued = false; QueuePoll(70); }
        }
    }

    private async Task<byte[]?> ReadArtworkAsync(GlobalSystemMediaTransportControlsSessionMediaProperties? props)
    {
        try
        {
            var thumb = props?.Thumbnail;
            if (thumb == null) return null;
            using var stream = await thumb.OpenReadAsync();
            if (stream == null || stream.Size == 0 || stream.Size > 5 * 1024 * 1024) return null;
            var buffer = new byte[(int)stream.Size];
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync((uint)buffer.Length);
            reader.ReadBytes(buffer);
            return buffer;
        }
        catch { return null; }
    }

    public void Dispose()
    {
        _disposed = true;
        try { _timer.Stop(); } catch { }
        try { if (_manager != null) _manager.CurrentSessionChanged -= OnSessionChanged; } catch { }
        UnwatchSession();
        _manager = null;
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) => QueuePoll(15);
}