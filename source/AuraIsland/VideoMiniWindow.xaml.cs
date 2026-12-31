using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AuraIsland.Services;

namespace AuraIsland;

/// <summary>小窗每次抓帧前从主窗口取一份最新上下文。</summary>
public sealed class VideoMiniContext
{
    public MediaSnapshot? Snapshot { get; init; }
    public IntPtr Hwnd { get; init; }
    public Int32Rect? VideoRect { get; init; }
    public string Subtitle { get; init; } = "";
    public bool ShowSubtitles { get; init; } = true;
    public string SourceLabel { get; init; } = "";
    public string SiteName { get; init; } = "";
    public bool IsPlaying { get; init; }
    public int VolumePercent { get; init; } = 50;
    public bool Muted { get; init; }
    public bool BackgroundKept { get; init; }
    public bool AllowKeepAlive { get; init; } = true;
    public int VolumeStep { get; init; } = 5;
}

/// <summary>小窗尺寸/位置记忆（写入 settings.json，下次打开还原上次的样子）。</summary>
public sealed class VideoMiniLayout
{
    public bool Expanded { get; set; }
    public double Left { get; set; } = -1;
    public double Top { get; set; } = -1;
    public double Width { get; set; } = 380;
    public double Height { get; set; } = 264;
    public double ExpandedWidth { get; set; } = 600;
    public double ExpandedHeight { get; set; } = 386;
}

/// <summary>独立顶层「视频小窗」：WGC 实时画面 + 字幕 + 播放/音量/静音/字幕开关/回浏览器/放大/收起/拖拽缩放/位置记忆。</summary>
public partial class VideoMiniWindow : Window
{
    private const double MinW = 340, MinH = 230, MaxW = 960, MaxH = 620;

    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _saveTimer;
    private readonly VideoCaptureSession _capture = new();
    private WriteableBitmap? _bitmap;
    private int _bitmapW, _bitmapH;
    private bool _expanded;
    private bool _capturing;
    private bool _hasFrame;
    private bool _positioned;
    private int _failStreak;
    private int _epoch;
    private bool _allowClose;
    private bool _layoutReady;
    private double _compactW = 380, _compactH = 264, _expandedW = 600, _expandedH = 386;
    private VideoMiniContext? _lastCtx;
    private string _subtitle = "";
    private int _lastVolume = -1;
    private bool _lastMuted;
    private long _pipRequestTicks;

    public Func<VideoMiniContext?>? ContextProvider { get; set; }
    public Action? PlayToggleRequested { get; set; }
    public Action<int>? VolumeDeltaRequested { get; set; }
    public Action? MuteToggleRequested { get; set; }
    public Action<bool>? SubtitleToggleRequested { get; set; }
    public Action? JumpRequested { get; set; }
    /// <summary>小窗收起/隐藏后请主窗口判断是否还要保留后台画中画中继（岛内小屏仍可见时保留）。</summary>
    public Action? PipReleaseRequested { get; set; }
    public Action<VideoMiniLayout>? LayoutChanged { get; set; }
    public bool IsOpen => IsVisible;

    public VideoMiniWindow()
    {
        InitializeComponent();
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(130) };
        _timer.Tick += (_, _) => _ = TickOnceAsync();
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); RaiseLayoutChanged(); };
        Closing += (_, e) => { if (!_allowClose) { e.Cancel = true; HideMini(); } };
        LocationChanged += (_, _) => AlignPipNow();
        SizeChanged += (_, _) => AlignPipNow();
    }

    private static double ClampW(double w) => double.IsNaN(w) || w < MinW ? MinW : Math.Min(MaxW, w);
    private static double ClampH(double h) => double.IsNaN(h) || h < MinH ? MinH : Math.Min(MaxH, h);

    public void ShowMini(VideoMiniLayout? layout = null)
    {
        layout ??= new VideoMiniLayout();
        _compactW = ClampW(layout.Width); _compactH = ClampH(layout.Height);
        _expandedW = ClampW(layout.ExpandedWidth > 0 ? layout.ExpandedWidth : 600);
        _expandedH = ClampH(layout.ExpandedHeight > 0 ? layout.ExpandedHeight : 386);
        _expanded = layout.Expanded;
        Width = _expanded ? _expandedW : _compactW;
        Height = _expanded ? _expandedH : _compactH;
        BtnScale.Content = _expanded ? "还原" : "放大";
        if (layout.Left >= 0 && layout.Top >= 0 && layout.Left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth + 200)
        {
            Left = layout.Left; Top = layout.Top;
        }
        else
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - Width - 22;
            Top = wa.Bottom - Height - 22;
        }
        _positioned = true;
        ClampToVirtualScreen();
        _layoutReady = true;

        _epoch++;
        _failStreak = 0;
        _hasFrame = false;
        PreviewImage.Source = null;
        _bitmap = null; _bitmapW = _bitmapH = 0;
        PlaceholderBg.Visibility = Visibility.Visible;
        PlaceholderTitle.Text = "正在连接视频画面…";
        PlaceholderSub.Text = "只抓取浏览器里的视频区域，不录音、不上传";
        BtnJump.Visibility = Visibility.Collapsed;
        SubtitleBg.Visibility = Visibility.Collapsed;
        StatusChip.Visibility = Visibility.Collapsed;
        _lastVolume = -1;
        _lastCtx = null;
        if (!IsVisible) Show();
        _timer.Interval = TimeSpan.FromMilliseconds(90);
        if (!_timer.IsEnabled) _timer.Start();
        _ = TickOnceAsync();
    }

    public void HideMini()
    {
        _epoch++;
        _timer.Stop();
        _saveTimer.Stop();
        if (_layoutReady) RaiseLayoutChanged();
        if (IsVisible) Hide();
        _hasFrame = false;
        _failStreak = 0;
        PreviewImage.Source = null;
        _bitmap = null; _bitmapW = _bitmapH = 0;
        SubtitleBg.Visibility = Visibility.Collapsed;
        StatusChip.Visibility = Visibility.Collapsed;
        try { _capture.ReleaseDynamicCapture(); } catch { }
        // 收起小窗：先让主窗口判断岛内小屏是否还需要画面；否则关闭后台画中画中继，把视频还给网页
        try { PipReleaseRequested?.Invoke(); } catch { }
        try { BackgroundKeepAlive.Deactivate(true); } catch { }
    }

    public void ForceClose()
    {
        _allowClose = true;
        _epoch++;
        _timer.Stop();
        _saveTimer.Stop();
        if (_layoutReady) RaiseLayoutChanged();
        try { _capture.Dispose(); } catch { }
        try { PipReleaseRequested?.Invoke(); } catch { }
        try { BrowserPipRelay.Close("关闭视频小窗"); } catch { }
        try { BackgroundKeepAlive.Deactivate(true); } catch { }
        try { Close(); } catch { }
    }

    /// <summary>小窗里实际显示视频的画面区域（屏幕物理像素）：画中画窗口会贴着它对齐在背后。
    /// 小窗整体不透明，画中画顶栏和边距被标题/控制条/圆角背景完整盖住，不会漏出浏览器的画中画地址栏。</summary>
    private Int32Rect? GetVideoTargetRect()
    {
        try
        {
            UpdateLayout();
            FrameworkElement? target = PreviewImage != null && PreviewImage.ActualWidth > 60 && PreviewImage.ActualHeight > 40
                ? PreviewImage : VideoFrame;
            if (target == null || target.ActualWidth < 40 || target.ActualHeight < 30) return null;
            var origin = target.PointToScreen(new Point(0, 0));
            var dpi = VisualTreeHelper.GetDpi(target);
            int w = (int)Math.Round(target.ActualWidth * dpi.DpiScaleX);
            int h = (int)Math.Round(target.ActualHeight * dpi.DpiScaleY);
            if (w < 80 || h < 60) return null;
            return new Int32Rect((int)Math.Round(origin.X), (int)Math.Round(origin.Y), w, h);
        }
        catch { return null; }
    }

    private void AlignPipNow()
    {
        if (!IsVisible) return;
        var ctx = _lastCtx;
        if (ctx == null || ctx.Hwnd == IntPtr.Zero) return;
        try
        {
            if (!BrowserPipRelay.TryGetSource(ctx.Hwnd, out _, out _)) return;
            if (GetVideoTargetRect() is { } target)
            {
                IntPtr host = IntPtr.Zero;
                try { host = new System.Windows.Interop.WindowInteropHelper(this).Handle; } catch { }
                BrowserPipRelay.AlignToTarget(target, host);
            }
        }
        catch { }
    }

    private void RequestPipRelay(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        long now = Environment.TickCount64;
        if (now - _pipRequestTicks < 2800) return;
        _pipRequestTicks = now;
        _ = Task.Run(() =>
        {
            try { BrowserPipRelay.TryActivate(hwnd); } catch { }
        });
    }

    /// <summary>网页自带的 CC 会随 WGC 实时画面一起显示；实时帧拿不到时（后台续播连接中/挂起）用这层字幕兜底，避免白屏无信息。</summary>
    public void UpdateSubtitle(string text)
    {
        _subtitle = (text ?? "").Trim();
        ApplySubtitleVisibility();
    }

    private void ApplySubtitleVisibility()
    {
        if (SubtitleBg == null || SubtitleText == null) return;
        bool show = _subtitle.Length > 0 && (!_hasFrame || _failStreak >= 2);
        SubtitleText.Text = show ? _subtitle : "";
        SubtitleBg.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task TickOnceAsync()
    {
        if (_capturing || !IsVisible) return;
        var ctx = ContextProvider?.Invoke();
        if (ctx?.Snapshot == null || ctx.Snapshot.IsEmpty || !MediaStackStore.IsBrowserApp(ctx.Snapshot.SourceApp))
        {
            HideMini();
            return;
        }
        _lastCtx = ctx;
        UpdateHeaderAndControls(ctx);
        UpdateSubtitle(ctx.ShowSubtitles ? ctx.Subtitle : "");
        _capturing = true;
        _capture.AllowBackgroundKeepAlive = ctx.AllowKeepAlive;
        int epoch = _epoch;
        int outW = _expanded ? 640 : 384;
        int outH = _expanded ? 360 : 216;

        IntPtr srcHwnd = ctx.Hwnd;
        Int32Rect? srcRect = ctx.VideoRect;
        bool usePip = false;
        bool browserFg = ctx.Hwnd != IntPtr.Zero && BrowserPipRelay.IsBrowserForeground(ctx.Hwnd);
        if (ctx.Hwnd != IntPtr.Zero)
        {
            // 用户点回浏览器了：退出后台画中画，让视频回网页里正常显示
            if (browserFg && BrowserPipRelay.IsActiveFor(ctx.Hwnd))
                BrowserPipRelay.Close("浏览器回到前台");
            if (BrowserPipRelay.TryGetSource(ctx.Hwnd, out var pipHwnd, out var pipRect))
            {
                var target = GetVideoTargetRect();
                if (target is { } tr)
                {
                    IntPtr host = IntPtr.Zero;
                    try { host = new System.Windows.Interop.WindowInteropHelper(this).Handle; } catch { }
                    BrowserPipRelay.AlignToTarget(tr, host);
                }
                srcHwnd = pipHwnd; srcRect = pipRect; usePip = true;
            }
        }

        var sw = Stopwatch.StartNew();
        bool ok = false;
        bool minimized = false;
        bool kept = usePip;
        try
        {
            ok = await Task.Run(() => _capture.Capture(srcHwnd, srcRect, outW, outH));
            minimized = _capture.SourceMinimized;
            if (usePip) kept = true;
        }
        catch { ok = false; }
        sw.Stop();
        _capturing = false;
        if (!IsVisible || epoch != _epoch) return;

        bool pipNow = ctx.Hwnd != IntPtr.Zero && BrowserPipRelay.IsActiveFor(ctx.Hwnd);
        if (ok)
        {
            _hasFrame = true;
            _failStreak = 0;
            PlaceholderBg.Visibility = Visibility.Collapsed;
            FitBitmap(outW, outH);
            if (_bitmap != null)
            {
                _bitmap.WritePixels(new Int32Rect(0, 0, outW, outH), _capture.Buffer, outW * 4, 0);
                if (!ReferenceEquals(PreviewImage.Source, _bitmap)) PreviewImage.Source = _bitmap;
            }
            ApplySubtitleVisibility();
            // 自适应帧率：后台画中画模式 5fps 左右，前台直抓更流畅；单帧耗时高时自动降频，保证最多占约三分之一单核
            _timer.Interval = TimeSpan.FromMilliseconds(sw.ElapsedMilliseconds > 85 ? 300 : (pipNow ? 200 : 120));
        }
        else
        {
            _failStreak++;
            ApplySubtitleVisibility();
            bool wantRelay = ctx.AllowKeepAlive && ctx.Hwnd != IntPtr.Zero && !pipNow && !browserFg;
            if (wantRelay) RequestPipRelay(ctx.Hwnd);
            bool connectingRelay = wantRelay && _failStreak <= 14;
            bool paused = ctx.Snapshot != null && !ctx.Snapshot.IsPlaying;
            bool showPlaceholder = paused || minimized || kept || connectingRelay || !_hasFrame || _failStreak >= 6;
            if (showPlaceholder)
            {
                PlaceholderBg.Visibility = Visibility.Visible;
                if (connectingRelay)
                {
                    PlaceholderTitle.Text = "正在接管后台小窗…";
                    PlaceholderSub.Text = "浏览器最小化或被遮挡也能继续看实时画面，马上就好（不抢焦点）";
                    BtnJump.Visibility = Visibility.Collapsed;
                }
                else if (paused && !pipNow && !kept)
                {
                    PlaceholderTitle.Text = "视频已暂停";
                    PlaceholderSub.Text = "点下方控制条的「播放」继续，或「回浏览器」";
                    BtnJump.Visibility = Visibility.Visible;
                }
                else if (kept && !_hasFrame)
                {
                    PlaceholderTitle.Text = "正在连接后台小窗画面…";
                    PlaceholderSub.Text = "画面马上回来；字幕会继续跟着视频更新";
                    BtnJump.Visibility = Visibility.Collapsed;
                }
                else if (minimized)
                {
                    PlaceholderTitle.Text = ctx.AllowKeepAlive ? "正在恢复后台画面…" : "浏览器已最小化 · 后台小窗已关闭";
                    PlaceholderSub.Text = ctx.AllowKeepAlive
                        ? "点下方「播放」或再等一秒，实时画面会自动接上"
                        : "到设置打开「后台续播」，最小化浏览器也能看实时小窗；或点「回到播放窗口」";
                    BtnJump.Visibility = Visibility.Visible;
                }
                else if (ctx.Hwnd == IntPtr.Zero)
                {
                    if (_failStreak < 4)
                    {
                        PlaceholderTitle.Text = "正在连接视频画面…";
                        PlaceholderSub.Text = "识别到浏览器播放后会自动显示画面";
                        BtnJump.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        PlaceholderTitle.Text = "没有找到播放窗口";
                        PlaceholderSub.Text = "可能窗口已关闭，或已切到其他播放器";
                        BtnJump.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    PlaceholderTitle.Text = "暂时拿不到视频画面";
                    PlaceholderSub.Text = "点下方「回浏览器」恢复，或先把窗口还原再试";
                    BtnJump.Visibility = Visibility.Visible;
                }
            }
            _timer.Interval = TimeSpan.FromMilliseconds(connectingRelay ? 260 : paused ? 260 : kept ? 240 : minimized ? 750 : 320);
        }
        if (kept || pipNow)
        {
            StatusChip.Visibility = Visibility.Visible;
            StatusText.Text = "后台小窗";
        }
        else
        {
            StatusChip.Visibility = Visibility.Collapsed;
        }
        UpdateHeaderAndControls(ctx);
    }

    private void FitBitmap(int w, int h)
    {
        if (_bitmap != null && _bitmapW == w && _bitmapH == h) return;
        _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
        _bitmapW = w; _bitmapH = h;
        PreviewImage.Source = _bitmap;
    }

    private void UpdateHeaderAndControls(VideoMiniContext ctx)
    {
        string title = ctx.Snapshot?.Title ?? "";
        if (TitleText.Text != title) TitleText.Text = title;
        string site = string.IsNullOrWhiteSpace(ctx.SiteName) ? "" : ctx.SiteName;
        string src = string.IsNullOrWhiteSpace(ctx.SourceLabel) ? site : (site.Length > 0 && !ctx.SourceLabel.Contains(site) ? $"· {ctx.SourceLabel} · {site}" : $"· {ctx.SourceLabel}");
        if (SourceText.Text != src) SourceText.Text = src;

        string play = ctx.IsPlaying ? "暂停" : "播放";
        if (BtnPlay.Content as string != play) BtnPlay.Content = play;
        string mute = ctx.Muted ? "已静音" : "静音";
        if (BtnMute.Content as string != mute) BtnMute.Content = mute;
        string sub = ctx.ShowSubtitles ? "字幕开" : "字幕关";
        if (BtnSub.Content as string != sub) BtnSub.Content = sub;
        BtnSub.Opacity = ctx.ShowSubtitles ? 1.0 : 0.62;
        BtnSub.ToolTip = ctx.ShowSubtitles
            ? "浮光岛字幕同步：开（胶囊与字幕层会读取网页字幕；点一下关闭）"
            : "浮光岛字幕同步：关（不再读取字幕、胶囊不显示字幕；网页自带 CC 请在播放器里关）";
        if (_lastVolume != ctx.VolumePercent)
        {
            _lastVolume = ctx.VolumePercent;
            BtnVolDown.ToolTip = $"调小音量（当前 {ctx.VolumePercent}%）";
            BtnVolUp.ToolTip = $"调大音量（当前 {ctx.VolumePercent}%）";
        }
        _lastMuted = ctx.Muted;
    }

    private void ApplyScale(bool expanded)
    {
        _expanded = expanded;
        Width = expanded ? _expandedW : _compactW;
        Height = expanded ? _expandedH : _compactH;
        BtnScale.Content = expanded ? "还原" : "放大";
        BtnScale.ToolTip = expanded ? "还原成小屏（保留你拖拽缩放过的尺寸）" : "放大视频小窗（保留你拖拽缩放过的尺寸）";
        ClampToVirtualScreen();
        _epoch++;
        _saveTimer.Stop();
        _saveTimer.Start();
        _timer.Interval = TimeSpan.FromMilliseconds(60);
    }

    private void ClampToVirtualScreen()
    {
        double vl = SystemParameters.VirtualScreenLeft;
        double vt = SystemParameters.VirtualScreenTop;
        double vw = SystemParameters.VirtualScreenWidth;
        double vh = SystemParameters.VirtualScreenHeight;
        if (double.IsNaN(Left) || double.IsNaN(Top)) return;
        Left = Math.Min(Math.Max(Left, vl + 4), Math.Max(vl + 4, vl + vw - Width - 4));
        Top = Math.Min(Math.Max(Top, vt + 4), Math.Max(vt + 4, vt + vh - Height - 4));
    }

    private void RaiseLayoutChanged()
    {
        if (!_layoutReady) return;
        var l = new VideoMiniLayout
        {
            Expanded = _expanded,
            Left = Left, Top = Top,
            Width = _compactW, Height = _compactH,
            ExpandedWidth = _expandedW, ExpandedHeight = _expandedH
        };
        try { LayoutChanged?.Invoke(l); } catch { }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleScale();
            e.Handled = true;
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
            _saveTimer.Stop();
            _saveTimer.Start();
        }
    }

    private void ResizeGrip_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        double nw = ClampW(Width + e.HorizontalChange);
        double nh = ClampH(Height + e.VerticalChange);
        Width = nw; Height = nh;
        if (_expanded) { _expandedW = nw; _expandedH = nh; }
        else { _compactW = nw; _compactH = nh; }
        _saveTimer.Stop();
        _saveTimer.Start();
        _timer.Interval = TimeSpan.FromMilliseconds(70);
    }

    private void ToggleScale()
    {
        // 先记录当前状态下的自定义尺寸
        if (_expanded) { _expandedW = ClampW(Width); _expandedH = ClampH(Height); }
        else { _compactW = ClampW(Width); _compactH = ClampH(Height); }
        ApplyScale(!_expanded);
    }

    private void BtnScale_Click(object sender, RoutedEventArgs e) => ToggleScale();

    private void BtnHide_Click(object sender, RoutedEventArgs e) => HideMini();

    private void BtnJump_Click(object sender, RoutedEventArgs e) => JumpRequested?.Invoke();

    private void BtnPlay_Click(object sender, RoutedEventArgs e)
    {
        PlayToggleRequested?.Invoke();
        _timer.Interval = TimeSpan.FromMilliseconds(160);
    }

    private void BtnVolDown_Click(object sender, RoutedEventArgs e)
    {
        int step = Math.Max(1, _lastCtx?.VolumeStep ?? 5);
        VolumeDeltaRequested?.Invoke(-step);
        _timer.Interval = TimeSpan.FromMilliseconds(120);
    }

    private void BtnVolUp_Click(object sender, RoutedEventArgs e)
    {
        int step = Math.Max(1, _lastCtx?.VolumeStep ?? 5);
        VolumeDeltaRequested?.Invoke(step);
        _timer.Interval = TimeSpan.FromMilliseconds(120);
    }

    private void BtnMute_Click(object sender, RoutedEventArgs e)
    {
        MuteToggleRequested?.Invoke();
        _timer.Interval = TimeSpan.FromMilliseconds(120);
    }

    private void BtnSub_Click(object sender, RoutedEventArgs e)
    {
        bool cur = _lastCtx?.ShowSubtitles ?? true;
        SubtitleToggleRequested?.Invoke(!cur);
        _timer.Interval = TimeSpan.FromMilliseconds(120);
    }
}