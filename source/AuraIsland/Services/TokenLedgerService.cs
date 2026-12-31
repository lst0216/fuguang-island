using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AuraIsland.Services;

public class TokenRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Time { get; set; } = DateTime.Now;
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int TotalTokens { get; set; }
    public bool Estimated { get; set; }
    public string Source { get; set; } = "";     // 灵宠对话 / 屏幕周期画像 / 手动记账
    public string Category { get; set; } = "其他";
    public string Model { get; set; } = "";
    public string Note { get; set; } = "";       // 仅保存极短摘要或用户备注，绝不保存 API Key / 完整敏感正文
}

public class TokenSummary
{
    public long TodayTokens { get; set; }
    public long WeekTokens { get; set; }
    public long MonthTokens { get; set; }
    public long YearTokens { get; set; }
    public long TotalTokens { get; set; }
    public int TodayCalls { get; set; }
    public long LastTokens { get; set; }
    public bool LastEstimated { get; set; }
    public DateTime? LastTime { get; set; }
    public string LastSource { get; set; } = "";
    public List<KeyValuePair<string, long>> Last7Days { get; set; } = new();
    public List<KeyValuePair<string, long>> Categories { get; set; } = new();
    public List<TokenRecord> Recent { get; set; } = new();
}

public class TokenLedgerFile
{
    public List<TokenRecord> Records { get; set; } = new();
}

/// <summary>
/// 本机 Token 账本：只统计浮光岛自身发出的 API 调用（解析返回的 usage）与用户在本地手动记的账，
/// 不是豆包或其他云端产品的真实账单。数据仅存本机 data\token_ledger.json，绝不打进分享包。
/// </summary>
public sealed class TokenLedgerService
{
    public static TokenLedgerService Shared { get; } = new();

    private readonly object _gate = new();
    private List<TokenRecord> _records = new();
    private bool _loaded;
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private static string LedgerPath => Path.Combine(AppPaths.DataDir, "token_ledger.json");

    /// <summary>参数：(新增的记录；清空时为 null)</summary>
    public event Action<TokenRecord?>? Changed;

    private TokenLedgerService() { }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (File.Exists(LedgerPath))
            {
                var f = JsonSerializer.Deserialize<TokenLedgerFile>(File.ReadAllText(LedgerPath), JsonOpts);
                if (f?.Records != null) _records = f.Records.Where(r => r != null && r.TotalTokens >= 0).ToList();
            }
        }
        catch (Exception ex)
        {
            Log.Write("读取 Token 账本失败（使用空账本继续）: " + ex.Message);
            _records = new List<TokenRecord>();
        }
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            var tmp = LedgerPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new TokenLedgerFile { Records = _records }, JsonOpts));
            File.Move(tmp, LedgerPath, true);
        }
        catch (Exception ex)
        {
            Log.Write("保存 Token 账本失败: " + ex.Message);
        }
    }

    public static long EstimateTokensFromChars(int chars) => Math.Max(1, (long)Math.Ceiling(Math.Max(0, chars) / 1.6));

    /// <summary>解析 API 响应中的 usage 字段并记入本地账本；无 usage 时按字符数估算并标记「估算」。</summary>
    public TokenRecord RecordApiResponse(string responseBody, string model, string source, string category, int promptChars, int completionChars)
    {
        int pt = 0, ct = 0, tt = 0;
        bool hasUsage = false, estimated = false;
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            bool hasUsageObj = doc.RootElement.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object;
            if (!hasUsageObj) hasUsageObj = doc.RootElement.TryGetProperty("usageMetadata", out u) && u.ValueKind == JsonValueKind.Object;
            if (hasUsageObj)
            {
                bool hasP = TryReadInt(u, "prompt_tokens", out pt) || TryReadInt(u, "input_tokens", out pt) || TryReadInt(u, "promptTokenCount", out pt);
                bool hasC = TryReadInt(u, "completion_tokens", out ct) || TryReadInt(u, "output_tokens", out ct) || TryReadInt(u, "candidatesTokenCount", out ct);
                bool hasT = TryReadInt(u, "total_tokens", out tt) || TryReadInt(u, "totalTokenCount", out tt);
                if (hasP || hasC || hasT)
                {
                    hasUsage = true;
                    if (!hasT) tt = pt + ct;
                    if (!hasP && hasT && hasC) pt = Math.Max(0, tt - ct);
                    if (tt <= 0) tt = pt + ct;
                }
            }
        }
        catch { }

        if (!hasUsage)
        {
            estimated = true;
            pt = (int)Math.Min(int.MaxValue, EstimateTokensFromChars(promptChars));
            ct = (int)Math.Min(int.MaxValue, EstimateTokensFromChars(completionChars));
            tt = pt + ct;
        }

        var rec = new TokenRecord
        {
            Time = DateTime.Now,
            PromptTokens = Math.Max(0, pt),
            CompletionTokens = Math.Max(0, ct),
            TotalTokens = Math.Max(0, tt),
            Estimated = estimated,
            Source = source,
            Category = string.IsNullOrWhiteSpace(category) ? "其他" : category,
            Model = model ?? "",
            Note = estimated ? "接口未返回 usage，按字数估算" : "接口 usage 精确统计"
        };
        AddRecord(rec);
        return rec;
    }

    public TokenRecord RecordManual(long totalTokens, string category, string note)
    {
        long safe = Math.Clamp(totalTokens, 1, 2_000_000_000L);
        var rec = new TokenRecord
        {
            Time = DateTime.Now,
            TotalTokens = (int)Math.Min(int.MaxValue, safe),
            Estimated = false,
            Source = "手动记账",
            Category = string.IsNullOrWhiteSpace(category) ? "手动记录" : category.Trim(),
            Model = "手动",
            Note = string.IsNullOrWhiteSpace(note) ? "用户手动记账" : note.Trim().Substring(0, Math.Min(60, note.Trim().Length))
        };
        AddRecord(rec);
        return rec;
    }

    private void AddRecord(TokenRecord rec)
    {
        lock (_gate)
        {
            EnsureLoaded();
            _records.Add(rec);
            // 最多保留 2 万条，防止长年累月 JSON 过大
            if (_records.Count > 20000) _records.RemoveRange(0, _records.Count - 20000);
            SaveLocked();
        }
        try { Changed?.Invoke(rec); } catch { }
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            EnsureLoaded();
            _records.Clear();
            SaveLocked();
        }
        try { Changed?.Invoke(null); } catch { }
    }

    public long TodayTokens
    {
        get
        {
            lock (_gate)
            {
                EnsureLoaded();
                var d = DateTime.Today;
                return _records.Where(r => r.Time.Date == d).Sum(r => (long)r.TotalTokens);
            }
        }
    }

    public TokenSummary BuildSummary()
    {
        var s = new TokenSummary();
        var now = DateTime.Now;
        var today = now.Date;
        var weekStart = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var monthStart = new DateTime(today.Year, today.Month, 1);
        var yearStart = new DateTime(today.Year, 1, 1);

        lock (_gate)
        {
            EnsureLoaded();
            s.TotalTokens = _records.Sum(r => (long)r.TotalTokens);
            var cat = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var r in _records)
            {
                var d = r.Time.Date;
                if (d == today) { s.TodayTokens += r.TotalTokens; s.TodayCalls++; }
                if (d >= weekStart) s.WeekTokens += r.TotalTokens;
                if (d >= monthStart) s.MonthTokens += r.TotalTokens;
                if (d >= yearStart) s.YearTokens += r.TotalTokens;
                if (r.Time.Year == now.Year)
                {
                    cat.TryGetValue(r.Category, out var cv);
                    cat[r.Category] = cv + r.TotalTokens;
                }
            }
            s.Categories = cat.OrderByDescending(kv => kv.Value).Take(6).ToList();

            var last = _records.LastOrDefault(r => r.Time.Date == today) ?? _records.LastOrDefault();
            if (last != null)
            {
                s.LastTokens = last.TotalTokens;
                s.LastEstimated = last.Estimated;
                s.LastTime = last.Time;
                s.LastSource = last.Source;
            }
            s.Recent = _records.AsEnumerable().Reverse().Take(5).ToList();

            for (int i = 6; i >= 0; i--)
            {
                var day = today.AddDays(-i);
                long sum = _records.Where(r => r.Time.Date == day).Sum(r => (long)r.TotalTokens);
                string label = i == 0 ? "今天" : day.ToString("M/d");
                s.Last7Days.Add(new KeyValuePair<string, long>(label, sum));
            }
        }
        return s;
    }

    public double CostFor(AppSettings settings, long tokens)
        => settings.TokenPricePerMillion > 0 ? tokens * settings.TokenPricePerMillion / 1_000_000.0 : 0;

    /// <summary>每日预算护栏：预计超额时弹窗由用户决定是否继续；点否则返回 false（绝不偷扣 Token）。</summary>
    public static bool EnsureBudgetOrConfirm(AppSettings settings, long estimatedTokens, string purpose)
    {
        try
        {
            if (settings.TokenDailyBudget <= 0) return true;
            long today = Shared.TodayTokens;
            if (today + estimatedTokens <= settings.TokenDailyBudget) return true;

            bool ok = false;
            var app = System.Windows.Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.Invoke(() => ok = AskBudget(settings, today, estimatedTokens, purpose));
            }
            else
            {
                ok = AskBudget(settings, today, estimatedTokens, purpose);
            }
            return ok;
        }
        catch
        {
            // 弹窗失败时保守处理：不超额偷跑
            return false;
        }
    }

    private static bool AskBudget(AppSettings settings, long today, long est, string purpose)
    {
        string msg = $"「{purpose}」预计消耗约 {FormatTokens(est)} tokens。\n" +
                     $"今日已消耗 {FormatTokens(today)} tokens，本次可能超过你设置的每日预算护栏（{FormatTokens(settings.TokenDailyBudget)} tokens）。\n\n" +
                     "要继续调用 API 吗？\n· 点「是」：继续本次调用，按真实消耗记账\n· 点「否」：取消本次 API，不消耗 Token（灵宠会自动改用本地免 Key 回复）";
        var r = System.Windows.MessageBox.Show(msg, "浮光岛 · Token 预算护栏提醒",
            System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No);
        return r == System.Windows.MessageBoxResult.Yes;
    }

    public static string FormatTokens(long t)
    {
        if (t >= 1_000_000) return $"{t / 1_000_000.0:0.##}M";
        if (t >= 10_000) return $"{t / 1_000.0:0.#}k";
        return t.ToString("N0");
    }

    private static bool TryReadInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var el)) return false;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value)) return true;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out value)) return true;
        return false;
    }
}
