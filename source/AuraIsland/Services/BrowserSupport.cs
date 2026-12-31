using System.IO;

namespace AuraIsland.Services;

/// <summary>一个受支持的浏览器（含 Chromium 系与 Firefox 系）。</summary>
public sealed class BrowserProfile
{
    public string Name { get; init; } = "浏览器";
    public string ShortName { get; init; } = "浏览器";
    public string[] Processes { get; init; } = Array.Empty<string>();
    public string[] Tokens { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 常见第三方浏览器识别与窗口定位（1.2.5）：
/// 不绑定某一家浏览器，统一识别 Edge / Chrome / 夸克 / 火狐 / 豆包 / 360 / QQ / 搜狗 / UC / Brave / Opera / Vivaldi 等。
/// 只做进程名、窗口标题与 UIA 读取，不开网页、不注入浏览器、不读取 Cookie。
/// </summary>
public static class BrowserSupport
{
    public static readonly string[] VideoSiteHints =
    {
        "哔哩哔哩", "bilibili", "B站", "YouTube", "腾讯视频", "爱奇艺", "优酷", "芒果TV", "西瓜视频",
        "抖音", "快手", "AcFun", "A站", "网页全屏", "视频播放"
    };

    // 顺序很重要：先匹配专属浏览器，再回退到通用 Chrome/Chromium
    private static readonly BrowserProfile[] Profiles =
    {
        new()
        {
            Name = "360 浏览器", ShortName = "360",
            Processes = new[] { "360se", "360chrome", "360Chromex", "360browser" },
            Tokens = new[] { "360se", "360chrome", "360chromex", "360browser", "360极速", "360安全浏览器", "360浏览器" }
        },
        new()
        {
            Name = "QQ 浏览器", ShortName = "QQ浏览器",
            Processes = new[] { "QQBrowser", "QQBrowserMOA" },
            Tokens = new[] { "qqbrowser", "qq浏览器" }
        },
        new()
        {
            Name = "夸克", ShortName = "夸克",
            Processes = new[] { "quark", "QuarkPC", "QuarkBrowser", "quark_pc" },
            Tokens = new[] { "quark", "夸克" }
        },
        new()
        {
            Name = "火狐 Firefox", ShortName = "火狐",
            Processes = new[] { "firefox" },
            Tokens = new[] { "firefox", "火狐" }
        },
        new()
        {
            Name = "豆包浏览器", ShortName = "豆包",
            Processes = new[] { "Doubao", "msedgewebview2" },
            Tokens = new[] { "doubao", "豆包" }
        },
        new()
        {
            Name = "Brave", ShortName = "Brave",
            Processes = new[] { "brave" },
            Tokens = new[] { "brave.exe", "brave browser", "bravesoftware" }
        },
        new()
        {
            Name = "Vivaldi", ShortName = "Vivaldi",
            Processes = new[] { "vivaldi" },
            Tokens = new[] { "vivaldi" }
        },
        new()
        {
            Name = "Opera", ShortName = "Opera",
            Processes = new[] { "opera", "opera_gx" },
            Tokens = new[] { "opera.exe", "opera gx", "operagx", "opera software" }
        },
        new()
        {
            Name = "搜狗浏览器", ShortName = "搜狗",
            Processes = new[] { "SogouExplorer" },
            Tokens = new[] { "sogouexplorer", "sogou browser", "搜狗浏览器", "搜狗高速" }
        },
        new()
        {
            Name = "UC 浏览器", ShortName = "UC",
            Processes = new[] { "UCBrowser" },
            Tokens = new[] { "ucbrowser", "uc浏览器", "uc browser" }
        },
        new()
        {
            Name = "百度浏览器", ShortName = "百度",
            Processes = new[] { "BaiduBrowser", "baidubrowser" },
            Tokens = new[] { "baidubrowser", "百度浏览器" }
        },
        new()
        {
            Name = "2345 浏览器", ShortName = "2345",
            Processes = new[] { "2345Explorer" },
            Tokens = new[] { "2345explorer", "2345浏览器" }
        },
        new()
        {
            Name = "应用内浏览器", ShortName = "应用",
            Processes = new[] { "msedgewebview2", "Doubao" },
            Tokens = new[] { "msedgewebview2" }
        },
        new()
        {
            Name = "Edge", ShortName = "Edge",
            Processes = new[] { "msedge", "MicrosoftEdge" },
            Tokens = new[] { "msedge", "microsoftedge", "microsoft.microsoftedge" }
        },
        new()
        {
            Name = "Chrome", ShortName = "Chrome",
            Processes = new[] { "chrome", "chromium" },
            Tokens = new[] { "chrome", "chromium" }
        }
    };

    private static BrowserProfile? Match(string? sourceApp)
    {
        if (string.IsNullOrWhiteSpace(sourceApp)) return null;
        string s = sourceApp.ToLowerInvariant();
        foreach (var p in Profiles)
        {
            foreach (var t in p.Tokens)
                if (s.Contains(t, StringComparison.Ordinal)) return p;
        }
        return null;
    }

    public static bool IsBrowserApp(string? sourceApp) => Match(sourceApp) != null;

    public static string FriendlyName(string? sourceApp)
    {
        var p = Match(sourceApp);
        return p?.Name ?? "";
    }

    public static string ShortName(string? sourceApp)
    {
        var p = Match(sourceApp);
        return p?.ShortName ?? "浏览器";
    }

    public static string[] ProcessNames(string? sourceApp)
    {
        var list = new List<string>();
        var p = Match(sourceApp);
        if (p != null) list.AddRange(p.Processes);
        // 兜底：如果 SMTC 直接给了可执行文件名（如 QuarkPC.exe），也加入候选
        string raw = (sourceApp ?? "").Trim();
        try
        {
            string exe = Path.GetFileName(raw.Replace('/', '\\'));
            if (exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && exe.Length > 4)
                list.Add(exe.Substring(0, exe.Length - 4));
        }
        catch { }
        return list.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string[] TitleHints(string? sourceApp)
    {
        var list = new List<string>(VideoSiteHints);
        string name = FriendlyName(sourceApp);
        if (!string.IsNullOrEmpty(name))
        {
            list.Add(name);
            if (name.Contains("夸克")) list.Add("夸克");
            if (name.Contains("豆包")) list.Add("豆包");
            if (name.Contains("火狐")) { list.Add("Firefox"); list.Add("火狐"); }
            if (name.Contains("Chrome")) list.Add("Google Chrome");
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}