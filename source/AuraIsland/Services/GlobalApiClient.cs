using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AuraIsland.Services;

public sealed class ApiPresetInfo
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string ApiUrl { get; set; } = "";
    public string Model { get; set; } = "";
    public string Protocol { get; set; } = "openai"; // openai / anthropic / gemini
    public double DefaultPricePerMillion { get; set; } = 2.0;
    public string Hint { get; set; } = "";

    public ApiPresetInfo Clone() => (ApiPresetInfo)MemberwiseClone();
}

/// <summary>
/// v1.4 全局统一 API 客户端：全系统（灵宠、屏幕 AI 画像、连接测试）共用一套调用与自动 Token 记账。
/// 支持 OpenAI 兼容 / Anthropic Claude 原生 Messages / Google Gemini 原生 generateContent 三种协议。
/// 粘贴 Key 或整段配置文字即可自动识别服务商、接口地址与模型，无需手动逐项填写。
/// </summary>
public static class GlobalApiClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

    public static readonly List<ApiPresetInfo> Presets = new()
    {
        new ApiPresetInfo
        {
            Key = "deepseek", Name = "DeepSeek", ApiUrl = "https://api.deepseek.com/chat/completions",
            Model = "deepseek-chat", Protocol = "openai", DefaultPricePerMillion = 2,
            Hint = "国内直连 · sk- 开头 · 粘贴即识别"
        },
        new ApiPresetInfo
        {
            Key = "openai", Name = "OpenAI GPT", ApiUrl = "https://api.openai.com/v1/chat/completions",
            Model = "gpt-4o-mini", Protocol = "openai", DefaultPricePerMillion = 10,
            Hint = "sk- 或 sk-proj- 开头"
        },
        new ApiPresetInfo
        {
            Key = "anthropic", Name = "Claude", ApiUrl = "https://api.anthropic.com/v1/messages",
            Model = "claude-3-5-haiku-20241022", Protocol = "anthropic", DefaultPricePerMillion = 6,
            Hint = "sk-ant- 开头 · 原生 Messages 协议"
        },
        new ApiPresetInfo
        {
            Key = "gemini", Name = "Google Gemini", ApiUrl = "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.0-flash:generateContent",
            Model = "gemini-2.0-flash", Protocol = "gemini", DefaultPricePerMillion = 1,
            Hint = "AIza 开头 · 原生协议"
        },
        new ApiPresetInfo
        {
            Key = "kimi", Name = "Kimi（月之暗面）", ApiUrl = "https://api.moonshot.cn/v1/chat/completions",
            Model = "moonshot-v1-8k", Protocol = "openai", DefaultPricePerMillion = 12,
            Hint = "api.moonshot.cn"
        },
        new ApiPresetInfo
        {
            Key = "qwen", Name = "通义千问", ApiUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions",
            Model = "qwen-plus", Protocol = "openai", DefaultPricePerMillion = 2,
            Hint = "阿里云百炼 DashScope"
        },
        new ApiPresetInfo
        {
            Key = "zhipu", Name = "智谱 GLM", ApiUrl = "https://open.bigmodel.cn/api/paas/v4/chat/completions",
            Model = "glm-4-flash", Protocol = "openai", DefaultPricePerMillion = 0,
            Hint = "glm-4-flash 通常免费 · Key 形如 xxxx.yyyy"
        },
        new ApiPresetInfo
        {
            Key = "siliconflow", Name = "硅基流动", ApiUrl = "https://api.siliconflow.cn/v1/chat/completions",
            Model = "deepseek-ai/DeepSeek-V3", Protocol = "openai", DefaultPricePerMillion = 2,
            Hint = "聚合多家开源模型"
        },
        new ApiPresetInfo
        {
            Key = "openrouter", Name = "OpenRouter", ApiUrl = "https://openrouter.ai/api/v1/chat/completions",
            Model = "deepseek/deepseek-chat", Protocol = "openai", DefaultPricePerMillion = 2,
            Hint = "sk-or- 开头"
        }
    };

    public static ApiPresetInfo FindPreset(string key)
        => Presets.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Clone() ?? Presets[0].Clone();

    public static string DetectProtocol(string url, string key = "", string preset = "")
    {
        string u = url ?? "";
        string k = key ?? "";
        if (preset == "anthropic" || k.StartsWith("sk-ant-", StringComparison.OrdinalIgnoreCase) || u.Contains("anthropic.com", StringComparison.OrdinalIgnoreCase) || u.TrimEnd('/').EndsWith("/messages", StringComparison.OrdinalIgnoreCase))
            return "anthropic";
        if (preset == "gemini" || k.StartsWith("AIza", StringComparison.Ordinal) || u.Contains("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase) || u.Contains(":generateContent", StringComparison.OrdinalIgnoreCase))
            return "gemini";
        return "openai";
    }

    public static string NormalizeEndpoint(string url, string protocol)
    {
        string u = (url ?? "").Trim().TrimEnd('/');
        if (protocol == "anthropic")
        {
            if (string.IsNullOrWhiteSpace(u)) return "https://api.anthropic.com/v1/messages";
            if (u.EndsWith("/v1/messages", StringComparison.OrdinalIgnoreCase)) return u;
            if (u.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return u + "/messages";
            return u + "/v1/messages";
        }
        if (protocol == "gemini")
        {
            if (string.IsNullOrWhiteSpace(u)) return "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.0-flash:generateContent";
            if (u.Contains(":generateContent", StringComparison.OrdinalIgnoreCase)) return u;
            return u.TrimEnd('/') + "/models/gemini-2.0-flash:generateContent";
        }
        if (string.IsNullOrWhiteSpace(u)) return "https://api.deepseek.com/chat/completions";
        if (u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return u;
        if (u.Contains("/v1", StringComparison.OrdinalIgnoreCase) || u.Contains("/paas/v4", StringComparison.OrdinalIgnoreCase) || u.Contains("/compatible-mode", StringComparison.OrdinalIgnoreCase))
            return u + "/chat/completions";
        if (u.EndsWith("deepseek.com", StringComparison.OrdinalIgnoreCase)) return u + "/chat/completions";
        return u + "/chat/completions";
    }

    /// <summary>
    /// 从用户粘贴的内容里自动提取 Key、URL、模型并推断服务商。支持只粘一串 sk-...、带前缀的 JSON/env 文本、或别人给的完整三件套。
    /// </summary>
    public static bool TryDetectFromPastedText(string pasted, out ApiPresetInfo detected, out string message)
    {
        detected = new ApiPresetInfo();
        message = "";
        string raw = (pasted ?? "").Trim();
        if (raw.Length < 8) { message = "请粘贴完整的 API Key（一般长度在 20 位以上）。"; return false; }

        string foundKey = "";
        string[] patterns =
        {
            @"sk-ant-[A-Za-z0-9_-]{15,}",
            @"sk-or-v1-[A-Za-z0-9_-]{15,}",
            @"sk-proj-[A-Za-z0-9_-]{20,}",
            @"AIza[A-Za-z0-9_-]{30,45}",
            @"\b[a-fA-F0-9]{32}\.[A-Za-z0-9]{10,}\b",
            @"sk-[A-Za-z0-9]{20,80}"
        };
        foreach (var pat in patterns)
        {
            var m = Regex.Match(raw, pat);
            if (m.Success) { foundKey = m.Value; break; }
        }
        if (string.IsNullOrEmpty(foundKey) && !raw.Contains(' ') && !raw.Contains('\n') && raw.Length >= 20)
            foundKey = raw.Trim();

        if (string.IsNullOrEmpty(foundKey))
        {
            message = "没在这段文字里识别出 Key，请确认复制了完整的 API Key（如 sk-xxxxxxxx）。";
            return false;
        }

        // 文本里若同时带了 base_url / api_url / 模型名，也一起识别
        string foundUrl = "";
        var um = Regex.Match(raw, @"https?://[^\s""'，。）)\]}<>，；]+");
        if (um.Success) foundUrl = um.Value.TrimEnd(')', ']', '}', ',', '"', '\'', '.', '，');
        string foundModel = "";
        var mm = Regex.Match(raw, @"\b(deepseek-[a-zA-Z0-9-]+|gpt-[a-zA-Z0-9.-]+|claude-[a-zA-Z0-9.-]+|gemini-[a-zA-Z0-9.-]+|moonshot-v1-[a-zA-Z0-9]+|qwen-[a-zA-Z0-9-]+|glm-[a-zA-Z0-9-]+|deepseek-ai/[A-Za-z0-9.-]+)\b", RegexOptions.IgnoreCase);
        if (mm.Success) foundModel = mm.Value;

        ApiPresetInfo preset;
        string presetKey = "";
        if (!string.IsNullOrEmpty(foundUrl))
        {
            string fu = foundUrl.ToLowerInvariant();
            if (fu.Contains("deepseek.com")) presetKey = "deepseek";
            else if (fu.Contains("openai.com")) presetKey = "openai";
            else if (fu.Contains("anthropic.com")) presetKey = "anthropic";
            else if (fu.Contains("generativelanguage.googleapis.com")) presetKey = "gemini";
            else if (fu.Contains("moonshot.")) presetKey = "kimi";
            else if (fu.Contains("aliyuncs.com")) presetKey = "qwen";
            else if (fu.Contains("bigmodel.cn")) presetKey = "zhipu";
            else if (fu.Contains("siliconflow.cn")) presetKey = "siliconflow";
            else if (fu.Contains("openrouter.ai")) presetKey = "openrouter";
        }

        if (string.IsNullOrEmpty(presetKey))
        {
            if (foundKey.StartsWith("sk-ant-", StringComparison.OrdinalIgnoreCase)) presetKey = "anthropic";
            else if (foundKey.StartsWith("AIza", StringComparison.Ordinal)) presetKey = "gemini";
            else if (foundKey.StartsWith("sk-or-", StringComparison.OrdinalIgnoreCase)) presetKey = "openrouter";
            else if (foundKey.StartsWith("sk-proj-", StringComparison.OrdinalIgnoreCase)) presetKey = "openai";
            else if (Regex.IsMatch(foundKey, @"^[a-fA-F0-9]{32}\.")) presetKey = "zhipu";
            else presetKey = "deepseek"; // 裸 sk- 优先按国内最常用的 DeepSeek 识别，并给一键切换按钮
        }

        preset = Presets.FirstOrDefault(p => p.Key == presetKey)?.Clone()
            ?? new ApiPresetInfo { Key = "custom", Name = "自定义接口", Protocol = DetectProtocol(foundUrl, foundKey), ApiUrl = foundUrl };

        if (preset.Key == "custom") preset.Name = "自定义接口";
        if (!string.IsNullOrEmpty(foundUrl)) preset.ApiUrl = foundUrl;
        if (!string.IsNullOrEmpty(foundModel) && preset.Key != "anthropic") preset.Model = foundModel;
        preset.ApiUrl = NormalizeEndpoint(preset.ApiUrl, preset.Protocol);

        // 将检测到的 Key 放进返回值的临时 Hint? 不放 Hint——调用方直接取 foundKey，避免泄露或序列化意外
        detected = preset;
        string extra = preset.Key == "deepseek" && !Regex.IsMatch(foundKey, @"^sk-[0-9a-fA-F]{32}$")
            ? "（若你粘的是 OpenAI 的 sk- 密钥，点上方 OpenAI 按钮即可一键切换接口，Key 不变）"
            : "";
        message = $"已识别为 {preset.Name} · 模型 {preset.Model}（{ProtocolLabel(preset.Protocol)}）{extra}";

        // 把提取出的 Key 通过静态临时字段传给调用方？改用明确的解析方法更安全——此处存到 Key 字段之外不存！
        LastDetectedKeyInCall = foundKey;
        return true;
    }

    [ThreadStatic]
    private static string? LastDetectedKeyInCall;

    public static string ConsumeDetectedKey()
    {
        string k = LastDetectedKeyInCall ?? "";
        LastDetectedKeyInCall = null;
        return k;
    }

    public static string ProtocolLabel(string p) => p switch
    {
        "anthropic" => "Claude Messages",
        "gemini" => "Gemini 原生",
        _ => "OpenAI 兼容"
    };

    /// <summary>
    /// 解析某个功能域实际使用的 (Key, Url, Model, Protocol, 服务商名)。scope = "pet" / "usage" / "global"。
    /// </summary>
    public static (string Key, string Url, string Model, string Protocol, string Label) ResolveScope(AppSettings s, string scope)
    {
        string gUrl = string.IsNullOrWhiteSpace(s.UsageApiUrl) ? "https://api.deepseek.com/chat/completions" : s.UsageApiUrl.Trim();
        string gModel = string.IsNullOrWhiteSpace(s.UsageApiModel) ? "deepseek-chat" : s.UsageApiModel.Trim();
        string gKey = s.UsageApiKey ?? "";

        if (scope == "pet")
        {
            if (s.PetApiMode == "local") return ("", "", "", "local", "本地免 Key");
            if (s.PetApiMode == "custom")
            {
                string ck = (s.PetApiKey ?? "").Trim();
                string cu = string.IsNullOrWhiteSpace(s.PetApiUrl) ? gUrl : s.PetApiUrl.Trim();
                string cm = string.IsNullOrWhiteSpace(s.PetApiModel) ? "deepseek-chat" : s.PetApiModel.Trim();
                if (!string.IsNullOrEmpty(ck))
                {
                    string proto = DetectProtocol(cu, ck);
                    return (ck, NormalizeEndpoint(cu, proto), cm, proto, "灵宠专属 " + ShortModelLabel(cu, cm));
                }
            }
        }
        // 学习鼓励 AI 文案由用户在学习页显式选择「AI 生成」，直接复用全局 Key/接口/模型；未填 Key 时由上层本地文案兜底。
        if (scope == "usage" && s.UsageApiMode == "local")
            return ("", "", "", "local", "本地免 Key");

        string protoG = DetectProtocol(gUrl, gKey, s.GlobalApiPreset);
        string label = MatchPresetLabel(gUrl, s.GlobalApiPreset) ?? ShortModelLabel(gUrl, gModel);
        return (gKey, NormalizeEndpoint(gUrl, protoG), gModel, protoG, label);
    }

    private static string? MatchPresetLabel(string url, string preset)
    {
        string u = (url ?? "").ToLowerInvariant();
        foreach (var p in Presets)
            if (u.Contains(new Uri(p.ApiUrl).Host, StringComparison.OrdinalIgnoreCase)) return p.Name;
        return preset switch
        {
            "deepseek" => "DeepSeek",
            "openai" => "OpenAI",
            "anthropic" => "Claude",
            "gemini" => "Gemini",
            "kimi" => "Kimi",
            "qwen" => "通义千问",
            "zhipu" => "智谱 GLM",
            "siliconflow" => "硅基流动",
            _ => null
        };
    }

    private static string ShortModelLabel(string url, string model)
        => string.IsNullOrWhiteSpace(model) ? new Uri(url).Host : model;

    /// <summary>
    /// 统一聊天补全调用（自动处理 OpenAI / Anthropic / Gemini 协议，自动预算护栏与 Token 记账）。
    /// </summary>
    public static async Task<string> CompleteAsync(AppSettings s, string scope, string? systemPrompt, string userPrompt, List<(string Role, string Text)>? history = null, CancellationToken ct = default)
    {
        var (key, url, model, protocol, label) = ResolveScope(s, scope);
        if (protocol == "local") throw new OperationCanceledException("当前设置为本地免 Key 模式，不会发起网络请求。");
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("还没填 API Key：到「AI 与 API」里粘贴 Key 会自动识别填好；不想耗 Token 就用本地免 Key 模式。");

        int promptChars = (systemPrompt?.Length ?? 0) + userPrompt.Length;
        long estTokens = Math.Max(800, TokenLedgerService.EstimateTokensFromChars(promptChars + 600));
        string purpose = scope switch
        {
            "pet" => $"灵宠 AI 对话（{label}）",
            "study" => $"学习鼓励文案（{label}）",
            _ => $"屏幕 AI 画像（{label}）"
        };
        if (!TokenLedgerService.EnsureBudgetOrConfirm(s, estTokens, purpose))
            throw new OperationCanceledException("本次 Token 预算确认已取消，未发起请求（0 消耗）。");

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        object bodyObj;
        if (protocol == "anthropic")
        {
            req.Headers.TryAddWithoutValidation("x-api-key", key);
            req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
            var anthMsgs = new List<object>();
            if (history != null)
                foreach (var h in history)
                    anthMsgs.Add(new { role = h.Role == "user" ? "user" : "assistant", content = h.Text });
            anthMsgs.Add(new { role = "user", content = userPrompt });
            var body = new Dictionary<string, object>
            {
                ["model"] = model,
                ["max_tokens"] = 900,
                ["messages"] = anthMsgs
            };
            if (!string.IsNullOrWhiteSpace(systemPrompt)) body["system"] = systemPrompt;
            bodyObj = body;
        }
        else if (protocol == "gemini")
        {
            req.Headers.TryAddWithoutValidation("x-goog-api-key", key);
            var gContents = new List<object>();
            if (history != null)
                foreach (var h in history)
                    gContents.Add(new { role = h.Role == "user" ? "user" : "model", parts = new[] { new { text = h.Text } } });
            gContents.Add(new { role = "user", parts = new[] { new { text = userPrompt } } });
            var body = new Dictionary<string, object>
            {
                ["contents"] = gContents,
                ["generationConfig"] = new { temperature = 0.7, maxOutputTokens = 1200 }
            };
            if (!string.IsNullOrWhiteSpace(systemPrompt))
                body["systemInstruction"] = new { parts = new[] { new { text = systemPrompt } } };
            bodyObj = body;
        }
        else
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            var msgs = new List<object>();
            if (!string.IsNullOrWhiteSpace(systemPrompt)) msgs.Add(new { role = "system", content = systemPrompt });
            if (history != null)
                foreach (var h in history)
                    msgs.Add(new { role = h.Role == "user" ? "user" : "assistant", content = h.Text });
            msgs.Add(new { role = "user", content = userPrompt });
            bodyObj = new { model, messages = msgs, temperature = 0.7 };
        }

        req.Content = new StringContent(JsonSerializer.Serialize(bodyObj), Encoding.UTF8, "application/json");
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            string detail = ExtractErrorMessage(json);
            if (detail.Length > 200) detail = detail.Substring(0, 200);
            detail = detail.Replace(key, "***", StringComparison.Ordinal);
            throw new InvalidOperationException($"API 返回 {(int)resp.StatusCode}：{detail}");
        }

        string reply = protocol == "anthropic" ? ParseAnthropicText(json)
            : protocol == "gemini" ? ParseGeminiText(json)
            : ParseOpenAiText(json);

        // 自动记账：不论用户是否手动记账，API 一成功就自动写入账本并触发浮标提醒
        string sourceLabel = scope switch { "pet" => "灵宠对话", "study" => "学习鼓励文案", _ => "屏幕周期画像" };
        string category = scope switch { "pet" => "灵宠陪伴", "study" => "学习专注", _ => "屏幕与效率" };
        TokenLedgerService.Shared.RecordApiResponse(json, model, sourceLabel, category, promptChars, reply.Length);

        if (string.IsNullOrWhiteSpace(reply))
            throw new InvalidOperationException($"模型（{model}）这次返回了空内容，可换 deepseek-chat 等标准对话模型重试（本次仍已自动记账）。");
        return reply.Trim();
    }

    private static string ParseOpenAiText(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            throw new InvalidOperationException("接口响应里没有 choices 内容，请检查接口地址与模型名是否匹配。");
        var first = choices[0];
        if (!first.TryGetProperty("message", out var msg)) return "";
        if (msg.TryGetProperty("content", out var c))
        {
            if (c.ValueKind == JsonValueKind.String) return c.GetString() ?? "";
            if (c.ValueKind == JsonValueKind.Array)
            {
                var sb = new StringBuilder();
                foreach (var part in c.EnumerateArray())
                    if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                        sb.Append(t.GetString());
                return sb.ToString();
            }
        }
        return "";
    }

    private static string ParseAnthropicText(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var sb = new StringBuilder();
        if (doc.RootElement.TryGetProperty("content", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in arr.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object) continue;
                string type = block.TryGetProperty("type", out var t) ? (t.GetString() ?? "") : "";
                if (type == "text" && block.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
                    sb.Append(tx.GetString());
            }
        }
        return sb.ToString();
    }

    private static string ParseGeminiText(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var sb = new StringBuilder();
        if (doc.RootElement.TryGetProperty("candidates", out var cands) && cands.ValueKind == JsonValueKind.Array && cands.GetArrayLength() > 0
            && cands[0].TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in parts.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object) continue;
                if (part.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True) continue;
                if (part.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
                    sb.Append(tx.GetString());
            }
        }
        return sb.ToString();
    }

    private static string ExtractErrorMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                    return m.GetString() ?? json;
                if (err.ValueKind == JsonValueKind.String) return err.GetString() ?? json;
            }
            if (doc.RootElement.TryGetProperty("message", out var topMsg) && topMsg.ValueKind == JsonValueKind.String)
                return topMsg.GetString() ?? json;
        }
        catch { }
        return json;
    }

    public static string MaskKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "未填写";
        string k = key.Trim();
        if (k.Length <= 10) return k.Substring(0, Math.Min(3, k.Length)) + "***";
        return k.Substring(0, 6) + "…" + k.Substring(k.Length - 4);
    }
}
