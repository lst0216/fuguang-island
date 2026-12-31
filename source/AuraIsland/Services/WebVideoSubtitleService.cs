using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;

namespace AuraIsland.Services;

/// <summary>从网页播放器读取到的视频信息（字幕 + 视频区域屏幕物理像素坐标）。</summary>
public sealed class WebVideoInfo
{
    public IntPtr Hwnd { get; init; }
    public string Text { get; init; } = "";
    public bool HasVideoRect { get; init; }
    public Int32Rect VideoRect { get; init; }
    public bool IsMinimized { get; init; }
    public string SiteName { get; init; } = "";
    public DateTime UpdatedUtc { get; init; } = DateTime.UtcNow;

    public bool IsEmpty => string.IsNullOrEmpty(Text) && Hwnd == IntPtr.Zero && !HasVideoRect;

    public bool SameAs(WebVideoInfo? o)
    {
        if (o == null) return false;
        if (Text != o.Text) return false;
        if (Hwnd != o.Hwnd) return false;
        if (SiteName != o.SiteName) return false;
        if (HasVideoRect != o.HasVideoRect) return false;
        if (IsMinimized != o.IsMinimized) return false;
        if (!HasVideoRect) return true;
        return Math.Abs(VideoRect.X - o.VideoRect.X) <= 2 && Math.Abs(VideoRect.Y - o.VideoRect.Y) <= 2 &&
               Math.Abs(VideoRect.Width - o.VideoRect.Width) <= 2 && Math.Abs(VideoRect.Height - o.VideoRect.Height) <= 2;
    }
}

/// <summary>
/// 轻量网页视频字幕同步：只读取浏览器无障碍树里「网页播放器已经渲染出来的字幕文本」。
/// 不录音、不抓屏 OCR，也不主动打开网页；台标/按钮文字会被过滤。
/// </summary>
public sealed class WebVideoSubtitleService : IDisposable
{
    private sealed class UiaCache
    {
        public IntPtr Hwnd;
        public DateTime HwndFoundUtc = DateTime.MinValue;
        public AutomationElement? Doc;
        public Rect VideoRect = Rect.Empty;
        public DateTime GeoUtc = DateTime.MinValue;
        public readonly List<AutomationElement> CaptionEls = new();
        public DateTime CaptionFindUtc = DateTime.MinValue;

        public bool HasVideo => Doc != null && !VideoRect.IsEmpty && VideoRect.Width > 40 && VideoRect.Height > 30;

        public void Reset()
        {
            Doc = null; VideoRect = Rect.Empty; GeoUtc = DateTime.MinValue;
            CaptionEls.Clear(); CaptionFindUtc = DateTime.MinValue;
        }
    }

    private sealed class Cand
    {
        public AutomationElement Element = null!;
        public string Name = "";
        public Rect Rect;
        public double CenterY => Rect.Top + Rect.Height / 2;
        public double Left => Rect.Left;
        public double Right => Rect.Right;
        public double Top => Rect.Top;
        public double Bottom => Rect.Bottom;
        public double H => Rect.Height;
    }

    private readonly object _gate = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private MediaSnapshot? _target;
    private bool _enabled;
    private bool _readSubtitles = true;
    private bool _disposed;
    private CancellationTokenSource? _runCts;
    private int _generation;
    private volatile WebVideoInfo _current = new();
    private DateTime _lastErrorLogUtc = DateTime.MinValue;
    private IntPtr _lastLoggedHwnd;
    private bool _lastLoggedMin;
    private bool _lastLoggedHasText;

    public WebVideoInfo Current => _current;
    public event Action<WebVideoInfo>? Changed;

    private static readonly HashSet<string> UiLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "播放", "暂停", "静音", "取消静音", "全屏", "退出全屏", "网页全屏", "退出网页全屏", "剧场模式", "宽屏",
        "画中画", "设置", "倍速", "清晰度", "字幕", "音量", "进入全屏", "进入网页全屏", "自动", "高清", "超清",
        "标清", "1080p", "720p", "480p", "360p", "自动播放", "发送", "展开", "收起", "更多", "分享", "收藏", "点赞",
        "投币", "关注", "已关注", "播放/暂停", "下一个", "上一个", "循环播放", "随机播放", "画质", "cc", "字幕设置",
        "音轨", "加载中", "播放失败", "了解详情", "访问网站", "不再显示", "允许", "关闭", "停止", "刷新", "重试", "反馈",
        "广告", "跳过广告", "自动连播", "连播", "清屏", "弹幕", "发送弹幕", "倍速播放", "原画", "蓝光", "超高清", "选集"
    };

    // 网页播放器底栏、登录浮层、弹幕栏里的固定界面文案：不是字幕，不能同步到灵动岛
    private static readonly HashSet<string> UiNoiseExact = new(StringComparer.OrdinalIgnoreCase)
    {
        "登录", "注册", "请先", "请使用", "或", "和", "发送", "弹幕礼仪", "免费享高清视频", "免费享高清", "人正在看",
        "扫码登录", "扫码下载", "请扫码登录", "密码登录", "短信登录", "其他方式登录", "微信登录", "微博登录", "QQ登录",
        "哔哩哔哩客户端", "用户协议", "隐私协议", "隐私政策", "立即登录", "登录后观看", "登录后免费看", "登录免费享高清视频",
        "打开APP", "下载APP", "下载客户端", "稍后再看", "自动连播", "连播", "弹幕", "弹幕列表", "弹幕显示隐藏",
        "发送弹幕", "点我发弹幕", "开启弹幕", "关闭弹幕", "已关闭弹幕", "展开", "收起", "更多", "收藏", "分享", "点赞",
        "投币", "充电", "关注", "已关注", "稿件投诉", "稿件举报", "记笔记", "笔记", "订阅合集", "订阅", "已订阅", "不感兴趣",
        "播放/暂停", "下一个", "上一个", "全屏", "网页全屏", "宽屏", "剧场模式", "画中画", "清晰度", "倍速", "字幕", "音量",
        "字幕设置", "字幕大小", "字幕颜色", "原始字幕", "关闭字幕", "中文字幕", "英文字幕", "自动", "自动生成", "中文", "英文",
        "其它设置", "其他设置", "恢复默认设置", "字幕大小", "字幕颜色", "字幕背景", "字幕位置", "字幕样式", "画面设置",
        "播放设置", "弹幕设置", "高级设置", "更多设置", "设置", "播放失败", "加载中", "正在加载", "缓冲中", "重试", "刷新",
        "了解详情", "跳过广告", "广告", "关闭",
        // 腾讯视频 / 爱奇艺 / 优酷等常见播放器界面文案
        "腾讯视频", "爱奇艺", "优酷", "芒果TV", "西瓜视频", "开通VIP", "开通会员", "立即开通", "立即登录", "加入会员", "续费会员",
        "会员", "VIP", "免费试看", "试看结束", "观看完整版", "登录后观看", "登录后播放", "跳过片头", "跳过片尾", "跳过片头片尾",
        "下一集", "上一集", "小窗播放", "后台播放", "缓存", "下载", "客户端", "打开客户端", "打开APP", "观看历史", "会员中心",
        "预告", "抢先看", "购买", "付费", "蓝光", "4K", "HDR", "杜比", "音效", "只看TA", "清屏", "网页全屏", "退出全屏", "退出网页全屏",
        "恢复默认", "恢复默认设置", "智能", "超清", "高清", "标清", "1080P", "720P", "流畅", "原画", "自动连播", "连播", "自动播放"
    };

    private static readonly Regex UiNoiseRegex = new(
        @"(人正在看|免费享高清|试看\s*\d+\s*秒|未注册过|自动帮你注册|扫码登录|扫码下载|用户协议|隐私政策|哔哩哔哩客户端|" +
        @"其他方式登录|微信登录|微博登录|QQ登录|登录或完成注册|密码登录|短信登录|打开APP|下载APP|下载客户端|同意.*协议|" +
        @"(开通|加入|续费|立即开通).{0,4}(VIP|会员)|试看(结束|中|后)|登录后(观看|播放)|观看完整版|免费试看|会员(专享|抢先看)|" +
        @"跳过片[头尾]|腾讯视频|爱奇艺|优酷视频|芒果TV|VIP专享|付费(影片|内容|观看)|抢先看|蓝光|4K|HDR|杜比)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ViewersRegex = new(@"^\d+(\.\d+)?\s*[万wW+]?\s*人(正在)?看$", RegexOptions.Compiled);
    private static readonly Regex ReadableRegex = new(@"[A-Za-z\u4e00-\u9fff\u3040-\u30ff\uac00-\ud7af]", RegexOptions.Compiled);
    private static readonly Regex TimeMetaRegex = new(@"^\s*\d{1,2}(:\d{2}){1,2}(\s*/\s*\d{1,2}(:\d{2}){1,2})?\s*$", RegexOptions.Compiled);
    private static readonly Regex UrlRegex = new(@"https?://", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    /// <summary>设置当前要跟随的媒体。非浏览器来源、未开启字幕或停止播放时不会轮询 UIA。</summary>
    public void SetTarget(MediaSnapshot? snap, bool enabled)
    {
        if (_disposed) return;
        WebVideoInfo? cleared = null;
        lock (_gate)
        {
            bool want = enabled && snap != null && !snap.IsEmpty && BrowserSupport.IsBrowserApp(snap.SourceApp);
            if (!want)
            {
                if (_enabled || _target != null)
                {
                    _generation++;
                    _enabled = false; _target = null;
                    StopLoopLocked();
                    if (!_current.IsEmpty)
                    {
                        cleared = new WebVideoInfo();
                        _current = cleared;
                    }
                }
            }
            else
            {
                string newKey = (snap!.SourceApp ?? "") + "|" + (snap.Title ?? "");
                string oldKey = _target == null ? "" : (_target.SourceApp ?? "") + "|" + (_target.Title ?? "");
                bool keyChanged = _target == null || newKey != oldKey;
                _target = snap;
                _enabled = true;
                if (keyChanged)
                {
                    _generation++;
                    if (!_current.IsEmpty)
                    {
                        cleared = new WebVideoInfo();
                        _current = cleared;
                    }
                }
                if (_runCts == null)
                {
                    _runCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
                    var ct = _runCts.Token;
                    _ = Task.Run(() => RunLoopAsync(ct));
                }
            }
        }
        if (cleared != null) RaiseChanged(cleared);
    }

    /// <summary>字幕总开关：关闭后仍识别播放窗口与视频区域（小窗/抓帧继续工作），但不再扫描或输出任何字幕文字。</summary>
    public void SetReadSubtitles(bool read)
    {
        if (_disposed) return;
        WebVideoInfo? cleared = null;
        lock (_gate)
        {
            if (_readSubtitles == read) return;
            _readSubtitles = read;
            if (!read && !_current.IsEmpty)
            {
                // 立即清掉已显示的字幕，但保留窗口/区域信息
                var cur = _current;
                cleared = new WebVideoInfo
                {
                    Hwnd = cur.Hwnd, Text = "", HasVideoRect = cur.HasVideoRect, VideoRect = cur.VideoRect,
                    IsMinimized = cur.IsMinimized, SiteName = cur.SiteName
                };
                _current = cleared;
            }
        }
        if (cleared != null) RaiseChanged(cleared);
    }

    /// <summary>按网页标题识别视频站点（用于堆叠按应用归类与字幕适配）。</summary>
    public static string DetectSite(string? docTitle, string? mediaTitle)
    {
        string t = (docTitle ?? "") + " " + (mediaTitle ?? "");
        if (t.Length == 0) return "";
        if (t.Contains("bilibili", StringComparison.OrdinalIgnoreCase) || t.Contains("哔哩哔哩") || t.Contains("b23.tv")) return "B站";
        if (t.Contains("腾讯视频") || t.Contains("v.qq.com", StringComparison.OrdinalIgnoreCase) || t.Contains("Tencent Video", StringComparison.OrdinalIgnoreCase)) return "腾讯视频";
        if (t.Contains("爱奇艺", StringComparison.OrdinalIgnoreCase) || t.Contains("iqiyi", StringComparison.OrdinalIgnoreCase)) return "爱奇艺";
        if (t.Contains("优酷", StringComparison.OrdinalIgnoreCase) || t.Contains("youku", StringComparison.OrdinalIgnoreCase)) return "优酷";
        if (t.Contains("西瓜视频")) return "西瓜视频";
        if (t.Contains("芒果TV", StringComparison.OrdinalIgnoreCase) || t.Contains("mgtv", StringComparison.OrdinalIgnoreCase)) return "芒果TV";
        if (t.Contains("抖音", StringComparison.OrdinalIgnoreCase) || t.Contains("douyin", StringComparison.OrdinalIgnoreCase)) return "抖音";
        if (t.Contains("YouTube", StringComparison.OrdinalIgnoreCase)) return "YouTube";
        if (t.Contains("Netflix", StringComparison.OrdinalIgnoreCase)) return "Netflix";
        return "";
    }

    public void Stop() => SetTarget(null, false);

    private void StopLoopLocked()
    {
        if (_runCts == null) return;
        try { _runCts.Cancel(); } catch { }
        try { _runCts.Dispose(); } catch { }
        _runCts = null;
    }

    private void RaiseChanged(WebVideoInfo info)
    {
        try { Changed?.Invoke(info); } catch { }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var cache = new UiaCache();
        int gen = -1;
        int emptyCount = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                MediaSnapshot? snap;
                bool enabled;
                bool readSubs;
                int curGen;
                lock (_gate) { snap = _target; enabled = _enabled; readSubs = _readSubtitles; curGen = _generation; }
                if (!enabled || snap == null || snap.IsEmpty)
                {
                    await Task.Delay(400, ct).ConfigureAwait(false);
                    continue;
                }
                if (curGen != gen) { gen = curGen; cache = new UiaCache(); emptyCount = 0; }
                if (!snap.IsPlaying)
                {
                    await Task.Delay(450, ct).ConfigureAwait(false);
                    continue;
                }

                WebVideoInfo info;
                try
                {
                    info = ScanOnce(snap, cache, ct, readSubs);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    LogErrorThrottled("网页视频字幕扫描异常: " + ex.Message);
                    info = new WebVideoInfo { Hwnd = cache.Hwnd, Text = "", HasVideoRect = false, IsMinimized = cache.Hwnd != IntPtr.Zero && IsIconic(cache.Hwnd) };
                }

                lock (_gate) { if (_generation != gen) continue; }
                if (!info.SameAs(_current))
                {
                    _current = info;
                    RaiseChanged(info);
                }

                bool hasText = info.Text.Length > 0;
                // 只在状态变化时写一行诊断日志，方便排查“最小化后为什么没识别 / 没字幕”，不刷屏
                if (info.Hwnd != _lastLoggedHwnd)
                {
                    _lastLoggedHwnd = info.Hwnd;
                    Log.Write(info.Hwnd != IntPtr.Zero
                        ? $"网页视频识别：已找到播放窗口（{BrowserSupport.FriendlyName(snap.SourceApp)}，{snap.Title}）"
                        : $"网页视频识别：暂未找到播放窗口（{BrowserSupport.FriendlyName(snap.SourceApp)}），继续快速重试");
                }
                if (info.Hwnd != IntPtr.Zero && info.IsMinimized != _lastLoggedMin)
                {
                    _lastLoggedMin = info.IsMinimized;
                    if (info.IsMinimized) Log.Write("网页视频识别：浏览器已最小化 / 挂后台，继续读取字幕与抓帧");
                }
                if (hasText != _lastLoggedHasText && info.HasVideoRect)
                {
                    _lastLoggedHasText = hasText;
                    Log.Write(hasText ? "网页视频识别：字幕已同步（若视频未开 CC 字幕，请在播放器里打开字幕）" : "网页视频识别：播放器区域已定位，等待网页渲染字幕（需在播放器打开 CC / 字幕）");
                }

                if (hasText) emptyCount = 0; else emptyCount++;
                // 1.2.5 提速：无窗口时快速重试（300→650ms），有窗口但无字幕时适度退避；有字幕 600ms 跟进换行
                int delay = hasText ? 600 : (info.Hwnd == IntPtr.Zero ? (emptyCount <= 3 ? 300 : 650) : (emptyCount <= 3 ? 850 : 1400));
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { LogErrorThrottled("网页视频字幕循环异常: " + ex.Message); }
    }

    private WebVideoInfo ScanOnce(MediaSnapshot snap, UiaCache cache, CancellationToken ct, bool readSubtitles)
    {
        ct.ThrowIfCancellationRequested();
        var now = DateTime.UtcNow;
        IntPtr hwnd = cache.Hwnd;
        bool needFindHwnd = hwnd == IntPtr.Zero || !IsWindow(hwnd) || (now - cache.HwndFoundUtc).TotalSeconds > 4;
        if (needFindHwnd)
        {
            hwnd = VolumeService.TryGetMediaWindowHandle(snap.SourceApp, snap.Title);
            if (hwnd == IntPtr.Zero)
            {
                if (cache.Hwnd != IntPtr.Zero) cache.Reset();
                cache.Hwnd = IntPtr.Zero; cache.HwndFoundUtc = now;
                return new WebVideoInfo { Hwnd = IntPtr.Zero, Text = "" };
            }
            if (hwnd != cache.Hwnd) { cache.Reset(); cache.Hwnd = hwnd; }
            cache.Hwnd = hwnd; cache.HwndFoundUtc = now;
        }
        if (!GetWindowRect(hwnd, out _)) return new WebVideoInfo { Hwnd = hwnd, Text = "" };
        bool iconic = IsIconic(hwnd);

        bool needGeo = cache.Doc == null || !cache.HasVideo || (now - cache.GeoUtc).TotalSeconds > 4;
        if (needGeo)
        {
            try
            {
                var root = AutomationElement.FromHandle(hwnd);
                FindDocAndVideo(root, out var doc, out var videoRect);
                if (videoRect.IsEmpty && iconic && cache.HasVideo)
                {
                    // 最小化时个别浏览器会把 UIA 几何暂时清空：沿用最小化前识别到的播放器区域与标题，字幕缓存不丢
                    cache.GeoUtc = now;
                }
                else
                {
                    bool changed = cache.VideoRect != videoRect || doc != cache.Doc;
                    cache.Doc = doc; cache.VideoRect = videoRect; cache.GeoUtc = now;
                    if (changed) { cache.CaptionEls.Clear(); cache.CaptionFindUtc = DateTime.MinValue; }
                }
            }
            catch (ElementNotAvailableException) { cache.Reset(); return new WebVideoInfo { Hwnd = hwnd, IsMinimized = iconic }; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogErrorThrottled("读取网页视频区域失败: " + ex.Message);
                if (iconic && cache.HasVideo) cache.GeoUtc = now;
                else { cache.Reset(); return new WebVideoInfo { Hwnd = hwnd, IsMinimized = iconic }; }
            }
        }
        if (!cache.HasVideo || cache.Doc == null)
            return new WebVideoInfo { Hwnd = hwnd, HasVideoRect = false, Text = "", IsMinimized = iconic };

        ct.ThrowIfCancellationRequested();
        string text = "";
        string docTitle = "";
        try { docTitle = cache.Doc.Current.Name ?? ""; } catch { }
        string site = DetectSite(docTitle, snap.Title);
        var vr0 = cache.VideoRect;
        var rect0 = new Int32Rect((int)Math.Round(vr0.Left), (int)Math.Round(vr0.Top), (int)Math.Round(vr0.Width), (int)Math.Round(vr0.Height));

        // 字幕开关关闭：保留窗口/播放器区域识别（小窗抓帧照常），不读取、不输出任何字幕文字
        if (!readSubtitles)
        {
            cache.CaptionEls.Clear();
            cache.CaptionFindUtc = DateTime.MinValue;
            return new WebVideoInfo { Hwnd = hwnd, Text = "", HasVideoRect = true, VideoRect = rect0, IsMinimized = iconic, SiteName = site };
        }

        if (cache.CaptionEls.Count > 0)
        {
            try
            {
                var parts = new List<(double X, double Y, string Name)>();
                bool invalid = false;
                int idx = 0;
                foreach (var el in cache.CaptionEls)
                {
                    var br = el.Current.BoundingRectangle;
                    bool zoneOk = !br.IsEmpty && IsInCaptionZone(br, cache.VideoRect);
                    // 最小化时 UIA 可能保留布局矩形，也可能把矩形清空；已缓存的字幕元素只读文本，不再因矩形失效而丢弃
                    if (!zoneOk && !iconic) { invalid = true; break; }
                    string nm = CleanCaption(el.Current.Name);
                    // 1.2.5 修复：缓存的字幕节点可能在切换/关闭 CC 后变成播放器底栏 UI（如“人正在看”“请先登录”）
                    if (nm.Length > 0 && (IsUiLabel(nm) || !HasReadable(nm) || LooksLikeMeta(nm)))
                    {
                        invalid = true; break;
                    }
                    if (nm.Length > 0)
                    {
                        if (br.IsEmpty) parts.Add((idx, idx, nm));
                        else parts.Add((br.Left, br.Top + br.Height / 2, nm));
                    }
                    idx++;
                }
                if (invalid)
                {
                    cache.CaptionEls.Clear();
                    cache.CaptionFindUtc = DateTime.MinValue;
                }
                else if (parts.Count > 0)
                {
                    text = JoinCaptionParts(parts, 160);
                    cache.CaptionFindUtc = now;
                }
                else if ((now - cache.CaptionFindUtc).TotalSeconds > 1.4)
                {
                    cache.CaptionEls.Clear();
                }
            }
            catch
            {
                cache.CaptionEls.Clear();
                cache.CaptionFindUtc = DateTime.MinValue;
            }
        }

        if (cache.CaptionEls.Count == 0 && (now - cache.CaptionFindUtc).TotalSeconds >= 0.35)
        {
            cache.CaptionFindUtc = now;
            try { text = FindCaption(cache.Doc, cache.VideoRect, docTitle, snap.Title, cache.CaptionEls); }
            catch { cache.CaptionEls.Clear(); text = ""; }
        }
        else if (cache.CaptionEls.Count == 0)
        {
            text = "";
        }

        var rect = rect0;
        return new WebVideoInfo { Hwnd = hwnd, Text = text, HasVideoRect = true, VideoRect = rect, IsMinimized = iconic, SiteName = site };
    }

    private static void FindDocAndVideo(AutomationElement root, out AutomationElement? doc, out Rect videoRect)
    {
        doc = null; videoRect = Rect.Empty;
        AutomationElementCollection all;
        try { all = root.FindAll(TreeScope.Descendants, System.Windows.Automation.Condition.TrueCondition); }
        catch { return; }
        int n = all.Count;
        if (n == 0) return;

        AutomationElement? bestDocEl = null;
        Rect bestDocRect = root.Current.BoundingRectangle;
        double bestDocArea = 0;
        var sliders = new List<AutomationElement>();

        for (int i = 0; i < n; i++)
        {
            try
            {
                var el = all[i];
                var ct = el.Current.ControlType;
                if (ct == ControlType.Document)
                {
                    var br = el.Current.BoundingRectangle;
                    if (br.IsEmpty || br.Width < 100 || br.Height < 100) continue;
                    double a = br.Width * br.Height;
                    if (a > bestDocArea) { bestDocArea = a; bestDocRect = br; bestDocEl = el; }
                }
                else if (ct == ControlType.Slider)
                {
                    var br = el.Current.BoundingRectangle;
                    if (!br.IsEmpty && br.Width >= 120 && br.Height <= 90) sliders.Add(el);
                }
            }
            catch { }
        }
        if (bestDocEl == null) { doc = root; bestDocRect = root.Current.BoundingRectangle; }
        else doc = bestDocEl;
        if (bestDocRect.IsEmpty || bestDocRect.Width < 100 || bestDocRect.Height < 100) return;
        double docArea = Math.Max(1, bestDocRect.Width * bestDocRect.Height);

        // 视频进度条（Slider）向上几层的 16:9 容器通常就是播放器区域
        var sliderAnc = new HashSet<string>();
        var walker = TreeWalker.ControlViewWalker;
        foreach (var s in sliders)
        {
            AutomationElement cur = s;
            for (int depth = 0; depth < 8; depth++)
            {
                AutomationElement? p;
                try { p = walker.GetParent(cur); } catch { break; }
                if (p == null) break;
                try
                {
                    var pct = p.Current.ControlType;
                    if (pct == ControlType.Document) break;
                    var br = p.Current.BoundingRectangle;
                    double aspect = br.Height > 0 ? br.Width / br.Height : 0;
                    double area = br.Width * br.Height;
                    if (br.Width >= 220 && br.Height >= 120 && aspect >= 1.15 && aspect <= 2.6 && area <= docArea * 0.88)
                    {
                        string rk = RuntimeKey(p);
                        if (rk.Length > 0) sliderAnc.Add(rk);
                    }
                }
                catch { }
                cur = p;
            }
        }

        double bestScore = double.MinValue;
        Rect best = Rect.Empty;
        for (int i = 0; i < n; i++)
        {
            try
            {
                var el = all[i];
                var ct = el.Current.ControlType;
                if (ct == ControlType.Document || ct == ControlType.Button || ct == ControlType.Text || ct == ControlType.Slider ||
                    ct == ControlType.Edit || ct == ControlType.ScrollBar || ct == ControlType.ListItem || ct == ControlType.Hyperlink ||
                    ct == ControlType.CheckBox || ct == ControlType.RadioButton || ct == ControlType.ComboBox || ct == ControlType.MenuItem) continue;
                var br = el.Current.BoundingRectangle;
                if (br.IsEmpty || br.Width < 220 || br.Height < 120) continue;
                double aspect = br.Width / br.Height;
                if (aspect < 1.15 || aspect > 2.65) continue;
                double area = br.Width * br.Height;
                if (area < docArea * 0.055 || area > docArea * 0.88) continue;
                if (br.Left < bestDocRect.Left - 24 || br.Right > bestDocRect.Right + 24 ||
                    br.Top < bestDocRect.Top - 24 || br.Bottom > bestDocRect.Bottom + 24) continue;

                bool isAnc = sliderAnc.Count > 0 && sliderAnc.Contains(RuntimeKey(el));
                string nm = "";
                try { nm = el.Current.Name ?? ""; } catch { }
                bool keyword = IsVideoKeyword(nm);
                double aspectScore = 1.0 - Math.Min(1.0, Math.Abs(aspect - 16.0 / 9.0) / 1.2);
                double score = (isAnc ? 1_000_000 : 0) + (keyword ? 250_000 : 0) + aspectScore * 40_000 - (area / docArea) * 160_000;
                if (ct == ControlType.Group || ct == ControlType.Pane || ct == ControlType.Image || ct == ControlType.Custom) score += 5000;
                if (score > bestScore) { bestScore = score; best = br; }
            }
            catch { }
        }
        // 只接受真正识别出的播放器区域，不用“页面中部”乱猜，避免把普通网页文字误当字幕
        videoRect = best;
    }

    private static string FindCaption(AutomationElement doc, Rect video, string docTitle, string mediaTitle, List<AutomationElement> elsOut)
    {
        elsOut.Clear();
        AutomationElementCollection texts;
        try { texts = doc.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)); }
        catch { return ""; }
        var cands = new List<Cand>();
        int count = texts.Count;
        for (int i = 0; i < count; i++)
        {
            try
            {
                var el = texts[i];
                var br = el.Current.BoundingRectangle;
                if (br.IsEmpty || br.Width <= 2 || br.Height <= 2) continue;
                if (br.Right < video.Left - 6 || br.Left > video.Right + 6) continue;
                if (br.Top < video.Top + video.Height * 0.54 || br.Bottom > video.Bottom + 10) continue; // 只接受底部字幕带，排除顶部弹幕与标题（B站/腾讯/爱奇艺字幕都在下方）
                if (br.Width > video.Width * 0.98 || br.Height > video.Height * 0.35) continue;
                string name = CleanCaption(el.Current.Name);
                if (name.Length == 0 || name.Length > 180) continue;
                if (IsUiLabel(name) || !HasReadable(name) || LooksLikeMeta(name)) continue;
                if (!string.IsNullOrWhiteSpace(docTitle) && string.Equals(name, docTitle.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(mediaTitle) && string.Equals(name, mediaTitle.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                cands.Add(new Cand { Element = el, Name = name, Rect = br });
            }
            catch { }
        }
        if (cands.Count == 0) return "";

        var sorted = cands.OrderBy(c => c.CenterY).ThenBy(c => c.Left).ToList();
        var clusters = new List<List<Cand>>();
        foreach (var c in sorted)
        {
            List<Cand>? hit = null;
            foreach (var cl in clusters)
            {
                double minCy = cl.Min(x => x.CenterY), maxCy = cl.Max(x => x.CenterY);
                double tol = Math.Max(8, Math.Min(18, Math.Min(c.H, cl[0].H) * 0.65));
                if (c.CenterY >= minCy - tol && c.CenterY <= maxCy + tol) { hit = cl; break; }
            }
            if (hit != null) hit.Add(c); else clusters.Add(new List<Cand> { c });
        }

        List<Cand>? best = null;
        double bestBottom = -1;
        double videoCx = video.Left + video.Width / 2.0;
        foreach (var cl in clusters)
        {
            double minLeft = cl.Min(x => x.Left), maxRight = cl.Max(x => x.Right);
            double clusterW = maxRight - minLeft;
            if (clusterW > video.Width * 0.86) continue; // 整条底栏（人正在看 … 弹幕礼仪 发送）横跨全宽，不是字幕
            double clusterCx = (minLeft + maxRight) / 2.0;
            if (Math.Abs(clusterCx - videoCx) > video.Width * 0.21) continue; // 真正字幕居中显示，底栏左/右小组件直接排除
            double bottom = cl.Max(x => x.Bottom);
            if (bottom < video.Top + video.Height * 0.65) continue;
            if (bottom > bestBottom) { bestBottom = bottom; best = cl; }
        }
        if (best == null) return "";

        // 双行字幕（原文 + 翻译）在胶囊里合并成一行；只合并紧邻的一行
        var merged = new List<Cand>(best);
        double bestTop = best.Min(x => x.Top);
        double lineH = best.Max(x => x.Bottom) - bestTop;
        foreach (var cl in clusters)
        {
            if (ReferenceEquals(cl, best)) continue;
            // 只合并同样居中、宽度合理的相邻字幕行，不能把播放器菜单/底栏 UI 混进字幕
            double clMinLeft = cl.Min(x => x.Left), clMaxRight = cl.Max(x => x.Right);
            if (clMaxRight - clMinLeft > video.Width * 0.82) continue;
            double clCx = (clMinLeft + clMaxRight) / 2.0;
            if (Math.Abs(clCx - videoCx) > video.Width * 0.20) continue;
            double clBottom = cl.Max(x => x.Bottom);
            double clTop = cl.Min(x => x.Top);
            bool adjacent = (clTop >= bestBottom - 2 && clTop - bestBottom <= Math.Max(14, lineH * 0.9)) ||
                            (bestTop - clBottom >= -2 && bestTop - clBottom <= Math.Max(14, lineH * 0.9));
            if (!adjacent) continue;
            var test = new List<Cand>(merged);
            test.AddRange(cl);
            string testText = JoinCaptions(test, 160);
            if (testText.Length > 0 && testText.Length <= 160) { merged = test; }
        }

        string result = JoinCaptions(merged, 160);
        if (result.Length == 0) return "";
        foreach (var c in merged) elsOut.Add(c.Element);
        return result;
    }

    private static string JoinCaptions(List<Cand> items, int maxLen)
    {
        var parts = items.Select(c => (c.Left, c.CenterY, c.Name)).ToList();
        return JoinCaptionParts(parts, maxLen);
    }

    private static string JoinCaptionParts(List<(double X, double Y, string Name)> parts, int maxLen)
    {
        if (parts.Count == 0) return "";
        // 按 Y 聚类成行，行内按 X 排序，保持「原文行在上、翻译行在下」
        var sorted = parts.OrderBy(p => p.Y).ToList();
        var lines = new List<List<(double X, double Y, string Name)>>();
        foreach (var p in sorted)
        {
            var line = lines.FirstOrDefault(l => Math.Abs(l[0].Y - p.Y) <= 12);
            if (line != null) line.Add(p); else lines.Add(new List<(double X, double Y, string Name)> { p });
        }
        var lineTexts = lines.Select(l => CleanCaption(string.Join(" ", l.OrderBy(p => p.X).Select(p => p.Name))));
        string s = CleanCaption(string.Join(" ", lineTexts));
        if (s.Length > maxLen) s = s.Substring(0, maxLen).TrimEnd();
        return s;
    }

    private static string CleanCaption(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (char ch in raw)
        {
            if (ch == '\u200b' || ch == '\u200c' || ch == '\u200d' || ch == '\ufeff') continue;
            sb.Append(char.IsWhiteSpace(ch) ? ' ' : ch);
        }
        string s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        return s;
    }

    private static bool IsUiLabel(string name)
    {
        if (UiLabels.Contains(name) || UiNoiseExact.Contains(name)) return true;
        if (ViewersRegex.IsMatch(name)) return true;
        if (name.Length <= 24 && UiNoiseRegex.IsMatch(name)) return true;
        // “登录 / 注册”“请先 登录 或 注册”这类底栏短句
        if (name.Length <= 14 && (name == "登录" || name == "注册" || name == "请先" || name == "或" || name == "和" ||
                                  name == "发送" || name == "弹幕礼仪" || name == "试看" || name.StartsWith("试看", StringComparison.Ordinal) ||
                                  name.StartsWith("登录", StringComparison.Ordinal) || name.EndsWith("登录", StringComparison.Ordinal) ||
                                  name.StartsWith("请先", StringComparison.Ordinal)))
            return true;
        if (name.Length <= 10)
        {
            if (name.EndsWith("倍速", StringComparison.Ordinal) || name.EndsWith("清晰度", StringComparison.Ordinal) ||
                name.EndsWith("分辨率", StringComparison.Ordinal) || name.StartsWith("音量", StringComparison.Ordinal) ||
                name.Contains("自动播放", StringComparison.Ordinal) || name.Contains("画中画", StringComparison.Ordinal) ||
                name.Contains("全屏", StringComparison.Ordinal) || name.Contains("跳过广告", StringComparison.Ordinal))
                return true;
        }
        if (name.Length <= 16)
        {
            if (name.Contains("VIP", StringComparison.OrdinalIgnoreCase) || name.Contains("会员", StringComparison.Ordinal) ||
                name.Contains("试看", StringComparison.Ordinal) || name.StartsWith("登录", StringComparison.Ordinal) ||
                name.StartsWith("开通", StringComparison.Ordinal) || name.StartsWith("立即", StringComparison.Ordinal) ||
                name.Contains("客户端", StringComparison.Ordinal) || name.Contains("弹幕", StringComparison.Ordinal) ||
                name.Contains("跳过片头", StringComparison.Ordinal) || name.Contains("跳过片尾", StringComparison.Ordinal) ||
                name.Contains("下一集", StringComparison.Ordinal) || name.Contains("上一集", StringComparison.Ordinal) ||
                name.Contains("倍速", StringComparison.Ordinal) || name.Contains("清晰度", StringComparison.Ordinal) ||
                name.Contains("蓝光", StringComparison.Ordinal) || name.Contains("杜比", StringComparison.Ordinal) ||
                name.Contains("HDR", StringComparison.OrdinalIgnoreCase) || name.Equals("4K", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("打开APP", StringComparison.OrdinalIgnoreCase) || name.Contains("下载", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool HasReadable(string s) => ReadableRegex.IsMatch(s);
    private static bool LooksLikeMeta(string s) => TimeMetaRegex.IsMatch(s) || UrlRegex.IsMatch(s);
    private static bool IsVideoKeyword(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string s = name.ToLowerInvariant();
        return s.Contains("视频") || s.Contains("播放") || s.Contains("video") || s.Contains("player") ||
               s.Contains("bilibili") || s.Contains("哔哩") || s.Contains("媒体") || s.Contains("media") ||
               s.Contains("直播") || s.Contains("电影") || s.Contains("影片");
    }

    private static bool IsInCaptionZone(Rect br, Rect video)
    {
        if (br.IsEmpty || br.Width <= 1 || br.Height <= 1) return false;
        double cy = br.Top + br.Height / 2;
        if (cy < video.Top + video.Height * 0.48 || cy > video.Bottom + 12) return false;
        double cx = br.Left + br.Width / 2;
        if (cx < video.Left - 12 || cx > video.Right + 12) return false;
        return br.Width <= video.Width * 1.08 && br.Height <= video.Height * 0.55;
    }

    private static string RuntimeKey(AutomationElement el)
    {
        try
        {
            var ids = el.GetRuntimeId();
            return ids is { Length: > 0 } ? string.Join(",", ids) : "";
        }
        catch { return ""; }
    }

    private void LogErrorThrottled(string msg)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastErrorLogUtc).TotalSeconds < 20) return;
        _lastErrorLogUtc = now;
        Log.Write(msg);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate)
        {
            _target = null; _enabled = false; _generation++;
            StopLoopLocked();
            try { _disposeCts.Cancel(); } catch { }
            try { _disposeCts.Dispose(); } catch { }
        }
        _current = new WebVideoInfo();
    }
}