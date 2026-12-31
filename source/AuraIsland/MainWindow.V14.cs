using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AuraIsland.Controls;
using AuraIsland.Services;

namespace AuraIsland;

// ================= v1.4 一体版主窗口扩展 =================
// 把 v1.2.6（媒体/字幕/小屏/应用归类堆叠）与 v1.3（屏幕使用）及 v1.4 新能力
// （屏幕前排 DIY、内嵌灵宠、WE 实时小壁纸、Token 账本提醒、轻量学习专注）合并在一个程序内。
public partial class MainWindow
{
    private bool _v14Ready;
    private string _activeDetailTab = "usage";
    private string? _pendingDetailTab;
    private IslandState _lastV14LayerState = IslandState.Off;

    // 微信 / QQ 等消息通知、收件箱与快捷回复模块已移除。

    // WE 实时小壁纸抓帧
    private WeLiveCaptureService? _weLive;
    private WriteableBitmap? _weBitmap;
    private int _weFrameBusy;
    private DateTime _weLastFrameAt = DateTime.MinValue;
    private bool _weLiveDisplayed;
    private bool _weRebuiltBmp;

    // 轻量刷新节流
    private string _lastPillPetIconKey = "";
    private string _lastPillUsageText = "";
    private DateTime _lastPillUsageCalc = DateTime.MinValue;
    private DispatcherTimer? _v14HousekeepTimer;
    private DispatcherTimer? _tokenToastTimer;
    private int _tokenToastSeq;

    private bool V14ChatBusy => (PetHub != null && PetHub.IsChatFocused) || (StudyHub != null && StudyHub.IsInputFocused);

    private void InitV14Features()
    {
        if (_v14Ready) return;
        try
        {
            _activeDetailTab = NormalizeDetailTab(_settings.DetailHomeTab);

            ScreenHub.GetSettings = () => _settings;
            ScreenHub.GetTheme = () => _theme;
            ScreenHub.SaveSettings = () =>
            {
                SettingsService.Normalize(_settings);
                SettingsService.Save(_settings);
                ApplyTheme(false);
            };
            ScreenHub.OpenSettingsRequested = focus => OpenSettings(focus);
            ScreenHub.HeightDirty = () => UpdateDetailHeightIfOpen();

            PetHub.GetSettings = () => _settings;
            PetHub.GetTheme = () => _theme;
            PetHub.GetWeather = () => _weather;
            PetHub.GetCityLabel = () => string.IsNullOrWhiteSpace(_settings.City) ? "本地" : _settings.City;
            PetHub.SaveSettings = () =>
            {
                SettingsService.Normalize(_settings);
                SettingsService.Save(_settings);
                ApplyTheme(false);
            };
            PetHub.OpenSettingsRequested = focus => OpenSettings(focus);
            PetHub.NotifyPillChanged = () =>
            {
                ApplyPillV14Extras(forceIconRefresh: true);
                PetHub.RefreshFromSettings();
            };
            PetHub.HeightDirty = () => UpdateDetailHeightIfOpen();

            StudyHub.GetSettings = () => _settings;
            StudyHub.GetTheme = () => _theme;
            StudyHub.SaveSettings = () =>
            {
                SettingsService.Normalize(_settings);
                SettingsService.Save(_settings);
            };
            StudyHub.GetQuietMode = () => _quietMode;
            StudyHub.QuietModeChanged = SetQuietMode;
            StudyHub.RequestCollapseToPill = () => _ = CollapseToPillAsync();
            StudyHub.TimerDisplayChanged = RefreshStudyPillIndicator;
            StudyHub.ToastRequested = ShowStudyToast;
            StudyHub.EncouragementRequested = ShowStudyEncouragement;
            StudyHub.HeightDirty = () => UpdateDetailHeightIfOpen();

            TokenLedgerService.Shared.Changed += TokenLedger_Changed;

            _weLive = new WeLiveCaptureService();
            _weLive.FrameReady += WeLive_FrameReady;

            SwitchDetailTab(_activeDetailTab, initial: true);
            ApplyDetailTabVisuals();
            RefreshTokenStrip();
            _v14Ready = true;
            ApplyPillV14Extras(forceIconRefresh: true);
            UpdateWeLiveActivation();
            RefreshStudyPillIndicator();

            _v14HousekeepTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            _v14HousekeepTimer.Tick += (_, _) => V14Housekeep();
            _v14HousekeepTimer.Start();
            InitV14PlusFeatures();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("InitV14Features failed: " + ex);
        }
    }

    private static string NormalizeDetailTab(string? t)
    {
        return t switch
        {
            "study" or "msg" => "study", // msg 仅为旧配置迁移，实际消息模块已不存在
            "pet" => "pet",
            "media" => "media",
            "daily" => "daily",
            _ => "usage"
        };
    }

    private void SwitchDetailTab(string tag, bool initial = false)
    {
        tag = NormalizeDetailTab(tag);
        _activeDetailTab = tag;

        UsageHubPanel.Visibility = tag == "usage" ? Visibility.Visible : Visibility.Collapsed;
        StudyHubPanel.Visibility = tag == "study" ? Visibility.Visible : Visibility.Collapsed;
        PetHubPanel.Visibility = tag == "pet" ? Visibility.Visible : Visibility.Collapsed;
        MediaHubPanel.Visibility = tag == "media" ? Visibility.Visible : Visibility.Collapsed;
        DailyHubPanel.Visibility = tag == "daily" ? Visibility.Visible : Visibility.Collapsed;

        ApplyDetailTabVisuals();
        RefreshStudyPillIndicator();
        UpdateNavGlassSlider(animate: !initial && _settings.LiquidTabBar && _state == IslandState.Detail);
        if (!initial && _state == IslandState.Detail) PlayTabContentTransition(tag);

        // 先停全部 hub 定时器，再启动当前可见页的定时器（只在屏幕页显示时计算，切走即停）
        ScreenHub.OnHidden();
        StudyHub.OnHidden();
        PetHub.OnHidden();

        if (_state == IslandState.Detail)
        {
            DetailTabScroll?.ScrollToTop();
            NotifyActiveDetailTabShown();
        }
        PetHub.SetDetailOpen(_state == IslandState.Detail && tag == "pet");

        if (!initial) UpdateDetailHeightIfOpen();
    }

    private void NotifyActiveDetailTabShown()
    {
        if (_state != IslandState.Detail) return;
        switch (_activeDetailTab)
        {
            case "usage": ScreenHub.OnShown(); break;
            case "study": StudyHub.OnShown(); break;
            case "pet":
                PetHub.OnShown();
                PetHub.SetDetailOpen(true);
                break;
        }
    }

    private void ApplyDetailTabVisuals()
    {
        if (TabUsageBtn == null) return;
        void StyleTab(Button b, string tag)
        {
            bool on = tag == _activeDetailTab;
            // 液态滑块开启时按钮自身背景透明，让玻璃滑块完整托底；关闭滑块则用按钮底色
            b.Background = on && !_settings.LiquidTabBar ? (Brush)Resources["AccentSoftBrush"] : Brushes.Transparent;
            Panel.SetZIndex(b, 2);
            b.Foreground = on ? (Brush)Resources["AccentBrush"] : (Brush)Resources["TextSecondaryBrush"];
            b.FontWeight = on ? FontWeights.Bold : FontWeights.SemiBold;
        }
        StyleTab(TabUsageBtn, "usage");
        StyleTab(TabStudyBtn, "study");
        StyleTab(TabPetBtn, "pet");
        StyleTab(TabMediaBtn, "media");
        StyleTab(TabDailyBtn, "daily");
        DetailNavBar.Background = (Brush)Resources["ChipBrush"];
        DetailNavBar.BorderBrush = (Brush)Resources["BorderSoftBrush"];
        TokenStripText.Foreground = (Brush)Resources["TextSecondaryBrush"];
        // 液态滑块位置由 SwitchDetailTab 统一带动画更新（避免此处先瞬移吸附导致动画失效）
    }

    private void V14OnLayerShown(IslandState s)
    {
        if (!_v14Ready) return;
        bool stateChanged = s != _lastV14LayerState;
        _lastV14LayerState = s;

        if (s == IslandState.Detail)
        {
            HideStudyEncouragementForDetail();
            string want = _pendingDetailTab != null ? NormalizeDetailTab(_pendingDetailTab) : NormalizeDetailTab(_settings.DetailHomeTab);
            _pendingDetailTab = null;
            if (want != _activeDetailTab)
            {
                SwitchDetailTab(want);
            }
            else if (stateChanged)
            {
                DetailTabScroll?.ScrollToTop();
                NotifyActiveDetailTabShown();
            }
            else
            {
                // 已经处于 Detail（例如点了小屏/Tab 按钮）
                ApplyDetailTabVisuals();
            }
            Dispatcher.BeginInvoke(new Action(() => { if (_state == IslandState.Detail) UpdateNavGlassSlider(false); }), DispatcherPriority.Loaded);
        }
        else
        {
            _pendingDetailTab = null;
            if (stateChanged || _lastV14LayerState != IslandState.Detail)
            {
                ScreenHub.OnHidden();
                StudyHub.OnHidden();
                PetHub.OnHidden();
                PetHub.SetDetailOpen(false);
            }
        }
        UpdateWeLiveActivation();
        if (IsLiveWallpaperEligible()) TryShowLiveWallpaperBackground();
        ApplyPillV14Extras();
    }

    // 统一供 ApplyTheme / 设置变更调用（不可反向调用 ApplyTheme，防递归）
    private void ApplyV14Settings()
    {
        if (!_v14Ready) return;
        try
        {
            ApplyPillV14Extras();
            RefreshTokenStrip();
            ApplyDetailTabVisuals();
            UpdateNavGlassSlider(false);
            try { GamepadIslandService.Shared.UpdateSettings(_settings); } catch { }
            UpdateWeLiveActivation();
            if (IsLiveWallpaperEligible()) TryShowLiveWallpaperBackground();
            else if (_weLiveDisplayed) { _weLiveDisplayed = false; ApplyBackgroundVisuals(false); }
        }
        catch { }
    }

    private void V14Housekeep()
    {
        if (_disposed || !_v14Ready) return;
        try
        {
            RefreshStudyPillIndicator();
            ApplyPillV14Extras();
            if (_lastPillUsageText != "" || _settings.PillShowUsage)
            {
                // 每 30 秒重算一次胶囊今日用时
                if ((DateTime.Now - _lastPillUsageCalc).TotalSeconds >= 30)
                {
                    _lastPillUsageCalc = DateTime.Now;
                    ApplyPillV14Extras();
                }
            }
            // WE 画面超过 3.5 秒未刷新（例如 WE 被暂停/切壁纸）时自动回退静态背景
            if (_weLiveDisplayed && (DateTime.UtcNow - _weLastFrameAt).TotalSeconds > 3.5)
            {
                _weLiveDisplayed = false;
                ApplyBackgroundVisuals(false);
            }
        }
        catch { }
    }

    // ================= 胶囊扩展：今日用时 / 未读消息 / 灵宠头像 =================
    private void ApplyPillV14Extras(bool forceIconRefresh = false)
    {
        if (PillExtraStack == null) return;
        bool isPill = _state == IslandState.Pill;
        bool mediaCompact = PillMediaStack != null && PillMediaStack.Visibility == Visibility.Visible;

        // 今日屏幕用时（媒体紧凑播放时不挤占歌名）
        bool showUsage = _settings.PillShowUsage && isPill && !mediaCompact;
        if (showUsage)
        {
            if (string.IsNullOrEmpty(_lastPillUsageText) || (DateTime.Now - _lastPillUsageCalc).TotalSeconds >= 30)
            {
                _lastPillUsageCalc = DateTime.Now;
                try
                {
                    var s = ScreenUsageService.Shared.BuildSummary("today");
                    double sec = s.Today?.ActiveSeconds ?? 0;
                    _lastPillUsageText = FormatCompactDuration(sec);
                }
                catch { _lastPillUsageText = "0m"; }
            }
            PillUsageText.Text = _lastPillUsageText;
        }
        PillUsageBtn.Visibility = showUsage ? Visibility.Visible : Visibility.Collapsed;

        // 学习计时芯片：取代旧消息角标，只显示真实计时状态
        var studyView = StudyHub;
        bool showStudy = isPill && studyView != null && studyView.IsSessionActive;
        PillStudyBtn.Visibility = showStudy ? Visibility.Visible : Visibility.Collapsed;
        if (showStudy && studyView != null) PillStudyText.Text = studyView.PillText;

        // 灵宠小头像
        bool showPet = _settings.PetEnabled && _settings.PetShowInPill && isPill;
        PillPetBtn.Visibility = showPet ? Visibility.Visible : Visibility.Collapsed;
        if (showPet)
        {
            string path = "";
            if (_settings.PetUseCustomImage && !string.IsNullOrWhiteSpace(_settings.PetCustomImagePath) && File.Exists(_settings.PetCustomImagePath))
                path = _settings.PetCustomImagePath;
            else
                path = PetImageService.BuiltInPath(_settings.PetSpecies, "idle");

            if (forceIconRefresh || path != _lastPillPetIconKey || PillPetImage.Source == null)
            {
                try
                {
                    var bmp = _settings.PetUseCustomImage && path == _settings.PetCustomImagePath
                        ? PetImageService.LoadRawFrozen(path, true)
                        : PetImageService.LoadFrozen(path);
                    if (bmp != null) PillPetImage.Source = bmp;
                }
                catch { }
                _lastPillPetIconKey = path;
            }
        }
        ApplyIosCapsuleExtras();
    }

    private static string FormatCompactDuration(double seconds)
    {
        long totalMin = (long)Math.Floor(Math.Max(0, seconds) / 60);
        if (totalMin < 1) return "<1m";
        if (totalMin < 60) return totalMin + "m";
        long h = totalMin / 60, m = totalMin % 60;
        return m == 0 ? $"{h}h" : $"{h}h{m}m";
    }

    private void RefreshStudyPillIndicator()
    {
        if (PillStudyBtn == null || StudyHub == null) return;
        bool show = _state == IslandState.Pill && StudyHub.IsSessionActive;
        bool visChanged = (PillStudyBtn.Visibility == Visibility.Visible) != show;
        string wantText = show ? StudyHub.PillText : "";
        bool textChanged = show && !string.Equals(PillStudyText.Text, wantText, StringComparison.Ordinal);
        PillStudyBtn.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) PillStudyText.Text = wantText;

        // 已在胶囊态时，芯片显隐或 Ⅱ 前缀等文字变化需同步胶囊外壳宽度，避免右侧日期/灵宠被挤出边界
        if (_state == IslandState.Pill && (visChanged || textChanged))
        {
            var m = MetricsFor(IslandState.Pill);
            if (Math.Abs(m.W - _lastPillW) >= 1.5)
            {
                _lastPillW = m.W;
                _lastPillH = m.H;
                CancelSizeAnimations();
                Island.BeginAnimation(WidthProperty, new DoubleAnimation(m.W, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
        }
    }

    // ================= 详情页高度自适配 =================
    private double DetailHeightV14()
    {
        double w = Island.ActualWidth > 100 ? Island.ActualWidth : 520;
        double workH = SystemParameters.WorkArea.Height;
        try
        {
            var scr = ScreenForSettings();
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;
            if (dpi <= 0.1) dpi = 1.0;
            if (scr.WorkingArea.Height > 100) workH = Math.Min(workH <= 10 ? scr.WorkingArea.Height : workH, scr.WorkingArea.Height / dpi);
        }
        catch { }
        double capIslandH = Math.Clamp(workH - 24, 430, 980);

        // 逐个真实测量非滚动子元素（含各自 Margin），算出非滚动区精确高度
        double nonScroll = 0;
        try
        {
            foreach (System.Windows.UIElement ch in DetailLayer.Children)
            {
                if (ReferenceEquals(ch, DetailTabScroll)) continue;
                if (ch is FrameworkElement fe && fe.Visibility != Visibility.Visible) continue;
                double cw = Math.Max(220, w - 30);
                ch.Measure(new Size(cw, double.PositiveInfinity));
                nonScroll += ch.DesiredSize.Height;
            }
        }
        catch { nonScroll = 215; }

        // DetailLayer 自身 Margin 上下各 12 = 24，再加边框 2 与底部呼吸余量 10
        double outerExtra = DetailLayer.Margin.Top + DetailLayer.Margin.Bottom + 12; // 含 1:1 小壁纸带预留的上边距
        double maxScrollH = Math.Max(150, capIslandH - nonScroll - outerExtra);
        DetailTabScroll.MaxHeight = maxScrollH;
        DetailTabScroll.Margin = new Thickness(-2, 2, -4, 6);

        // 底部柔化渐隐遮罩：滚动到中间被截断的卡片自然淡出，不再出现「硬切半颗胶囊紧贴底栏」的观感
        try
        {
            var mask = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            mask.GradientStops.Add(new GradientStop(Colors.Black, 0));
            mask.GradientStops.Add(new GradientStop(Colors.Black, 0.94));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
            mask.Freeze();
            DetailTabScroll.OpacityMask = mask;
        }
        catch { }

        try
        {
            DetailLayer.Measure(new Size(Math.Max(220, w - 28), double.PositiveInfinity));
            double want = DetailLayer.DesiredSize.Height + 8;
            return Math.Clamp(want, 290, capIslandH);
        }
        catch
        {
            return Math.Clamp(480, 290, capIslandH);
        }
    }
    // ================= Token 账本一行速览 + 本次消耗浮标 =================
    private void TokenLedger_Changed(TokenRecord? r)
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed || !_v14Ready) return;
                RefreshTokenStrip();
                // 学习鼓励有自己的文字卡与页面记账提示，居中 Token 浮标会压住文案，这里只在账本与底栏同步更新。
                if (r != null && _settings.TokenNotifyOnUse && r.TotalTokens > 0 && r.Source != "学习鼓励文案")
                    ShowTokenUsageFloat(r);
            }), DispatcherPriority.Background);
        }
        catch { }
    }

    private void RefreshTokenStrip()
    {
        if (TokenStripText == null) return;
        try
        {
            var sum = TokenLedgerService.Shared.BuildSummary();
            string today = TokenLedgerService.FormatTokens(sum.TodayTokens);
            string head = _settings.TokenDailyBudget > 0
                ? $"今日 {today} / {TokenLedgerService.FormatTokens(_settings.TokenDailyBudget)}"
                : $"今日 Token {today}";
            string tail = sum.LastTime.HasValue && sum.LastTokens > 0
                ? $" · 上次 {sum.LastSource} {(sum.LastEstimated ? "约" : "+")}{TokenLedgerService.FormatTokens(sum.LastTokens)}"
                : " · 免 Key 功能 0 消耗";
            TokenStripText.Text = head + tail;
        }
        catch { TokenStripText.Text = "Token 账本 · 本地免 Key 0 消耗"; }
    }

    private void ShowTokenUsageFloat(TokenRecord r)
    {
        _tokenToastSeq++;
        int seq = _tokenToastSeq;
        _tokenToastTimer?.Stop();

        string src = string.IsNullOrWhiteSpace(r.Source) ? r.Category : r.Source;
        if (src.Length > 6) src = src[..6];
        TokenToastText.Text = $"{src} · 本次{(r.Estimated ? "约 " : " ")}+{r.TotalTokens:N0} tokens";
        TokenToastPill.Visibility = Visibility.Visible;
        TokenToastPill.BeginAnimation(OpacityProperty, null);
        TokenToastPill.Opacity = 1;

        _tokenToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        _tokenToastTimer.Tick += (_, _) =>
        {
            _tokenToastTimer?.Stop();
            if (seq != _tokenToastSeq) return;
            var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromSeconds(0.45));
            fade.Completed += (_, __) =>
            {
                if (seq == _tokenToastSeq) TokenToastPill.Visibility = Visibility.Collapsed;
            };
            TokenToastPill.BeginAnimation(OpacityProperty, fade);
        };
        _tokenToastTimer.Start();
    }

    // ================= WE 实时小壁纸（抓帧到灵动岛背景，不修改桌面壁纸本身） =================
    private bool IsLiveWallpaperEligible()
    {
        if (_settings.LiveWallpaperEnabled != true) return false;
        if (!_settings.FollowWallpaper) return false;
        if (_settings.UseCustomImage) return false; // 用户显式选择了自定义底图时不抢占
        // Peek 状态下方统一拦截不显示实时壁纸
        if (_state == IslandState.Off || _state == IslandState.Peek) return false;
        return true;
    }

    private bool _liveMiniActive;
    private double _liveMiniBandH;
    private bool _miniRelayoutQueued;
    private DateTime _lastCapFitUtc;
    private BitmapSource? _pillOrbStaticBmp;
    private bool _applyingMiniLayout;

    private void UpdateWeLiveActivation()
    {
        if (_weLive == null || !_v14Ready) return;
        try
        {
            bool eligible = IsLiveWallpaperEligible() && _settings.Enabled;
            int fps = _settings.LiveWallpaperFps <= 0 ? 4 : _settings.LiveWallpaperFps;
            if (_state == IslandState.Detail)
            {
                // 展开态（1:1 小壁纸窗可见）：至少 8fps 让海浪/光效等动态跟得上；选「2fps 省电」的用户给 4fps 折中
                int effFps = fps <= 2 ? 4 : Math.Max(8, fps);
                _weLive.SetActive(eligible, effFps, compactMode: false);
            }
            else if (_state == IslandState.Pill)
            {
                // 胶囊态（48px 窄条，只看氛围）：固定 2fps + 低分辨率，极致省电
                _weLive.SetActive(eligible, 2, compactMode: true);
            }
            else
                _weLive.SetActive(false);
        }
        catch { }
    }

    /// <summary>1:1 小壁纸带高度（0 = 不启用）。smart 构图 + 竖向展开岛时启用：宽度=岛宽、整幅按桌面比例等比缩小贴顶。</summary>
    private double ComputeMiniBandHeight(string? fitMode, double aw, double ah, double aspect)
    {
        if (_state != IslandState.Detail) return 0; // 只在详情态启用专属 1:1 小壁纸窗，胶囊/Peek/Toast 等一律不启用
        if (!string.Equals(fitMode, "smart", StringComparison.OrdinalIgnoreCase)) return 0;
        if (aw <= 10 || ah <= 10 || aspect <= 0.05) return 0;
        if (ah <= aw * 1.05) return 0; // 横胶囊等扁形态不启用
        double bandH = aw / aspect;
        if (bandH > ah * 0.62) bandH = ah * 0.62; // 竖屏壁纸保护：最多占岛高 62%，不挤掉全部内容
        bandH *= Math.Clamp(_settings.MiniWallpaperScale, 0.4, 1.0); // 用户缩放：宽高比不变，仅整体等比缩小/还原
        return bandH < 24 ? 0 : bandH;
    }

    /// <summary>给顶部 1:1 小壁纸窗留出专属位置：详情内容整体排到它下方（不压图、不被图挡），并框出小窗下缘分隔线。</summary>
    private void ApplyMiniBandLayout(double bandH)
    {
        if (_applyingMiniLayout) return;
        bool on = bandH > 0.5;
        double wantTop = on ? Math.Round(bandH) + 12 : 12;
        bool changed = Math.Abs(DetailLayer.Margin.Top - wantTop) > 0.5 || _liveMiniActive != on || (on && Math.Abs(_liveMiniBandH - bandH) > 0.75);
        if (DetailTabScroll != null) DetailTabScroll.MaxHeight = on ? Math.Max(170, (Island.ActualHeight > 10 ? Island.ActualHeight : 800) - wantTop - 224) : 540;
        _liveMiniActive = on;
        _liveMiniBandH = on ? bandH : 0;
        if (LiveMiniFrame != null)
        {
            LiveMiniFrame.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            LiveMiniFrame.Height = on ? bandH : 0;
        }
        if (!changed) return;
        _applyingMiniLayout = true;
        try
        {
            DetailLayer.Margin = new Thickness(DetailLayer.Margin.Left, wantTop, DetailLayer.Margin.Right, DetailLayer.Margin.Bottom);
            if (_state == IslandState.Detail) UpdateDetailHeightIfOpen();
        }
        catch { }
        finally { _applyingMiniLayout = false; }
    }

    // ================= iOS 灵动岛胶囊布局（未展开态） =================
    // 经典 iOS 胶囊：两端严格半圆（不方）、深色通透玻璃底（壁纸仅作极淡色彩呼吸感，不再把图案拉大铺满），
    // 左侧正圆高清小壁纸（焦点对准头肩、实时共享同一位图，零额外抓帧） + 中间天气/时间日期 + 右侧状态。
    private bool _pillIosExtrasActive;
    private bool _pillOrbClipReady;
    private string _pillOrbStaticTried = "";

    private bool IsIosCapsuleMode()
    {
        return _state == IslandState.Pill && !IsVertical()
            && _settings.FollowWallpaper && !_settings.UseCustomImage
            && string.Equals(_settings.LiveWallpaperFit, "smart", StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyIosCapsuleChrome()
    {
        try
        {
            ApplyCapsuleGlassFallback(); // 不透明深色/浅色主题玻璃底（写入 BgFallback，位于底层）
            BgScrim.Visibility = Visibility.Collapsed;
        }
        catch { }
    }

    private void ApplyIosCapsuleExtras()
    {
        if (PillWallpaperOrb == null || PillHGrid == null) return;
        try
        {
            if (!IsIosCapsuleMode())
            {
                if (_pillIosExtrasActive)
                {
                    _pillIosExtrasActive = false;
                    PillWallpaperOrb.Visibility = Visibility.Collapsed;
                    if (PillDivider != null) PillDivider.Visibility = _settings.ShowWeather ? Visibility.Visible : Visibility.Collapsed;
                    PillHGrid.Margin = _settings.PillCompact ? new Thickness(13, 0, 12, 0) : new Thickness(18, 0, 16, 0);
                    if (PillWeatherStack != null) PillWeatherStack.Margin = new Thickness(0);
                }
                return;
            }

            _pillIosExtrasActive = true;
            if (!_radiusTimer.IsEnabled)
            {
                double h = Island.ActualHeight > 10 ? Island.ActualHeight : 48;
                if (Math.Abs(Island.CornerRadius.TopLeft - h * 0.5) > 0.6)
                {
                    Island.CornerRadius = new CornerRadius(h * 0.5);
                    UpdateClip();
                }
            }

            PillHGrid.Margin = new Thickness(8, 0, 13, 0);
            if (PillWeatherStack != null) PillWeatherStack.Margin = new Thickness(0, 0, 10, 0);
            if (PillDivider != null) PillDivider.Visibility = Visibility.Collapsed;

            if (!_pillOrbClipReady)
            {
                PillWallpaperOrb.Clip = new EllipseGeometry(new Point(15, 15), 15, 15);
                PillWallpaperOrbInner.Clip = new EllipseGeometry(new Point(13, 13), 13, 13);
                _pillOrbClipReady = true;
            }

            BitmapSource? bmp = null;
            double aspect = 16.0 / 9.0;
            bool liveOk = _weBitmap != null && _weLive != null && _weLive.IsLiveActive && IsLiveWallpaperEligible();
            if (liveOk)
            {
                bmp = _weBitmap;
            }
            else
            {
                string wp = _theme.ImagePath ?? "";
                if (wp != _pillOrbStaticTried)
                {
                    _pillOrbStaticTried = wp;
                    try { _pillOrbStaticBmp = File.Exists(wp) ? ImageService.LoadBitmap(wp, 320) : null; }
                    catch { _pillOrbStaticBmp = null; }
                }
                bmp = _pillOrbStaticBmp;
            }

            if (bmp != null && bmp.PixelHeight > 0)
            {
                aspect = (double)bmp.PixelWidth / bmp.PixelHeight;
                if (aspect <= 0.05) aspect = 16.0 / 9.0;
                if (!ReferenceEquals(PillWallpaperOrbImg.Source, bmp)) PillWallpaperOrbImg.Source = bmp;

                // 正圆小窗取景：倍率锚定内圆直径，焦点落在壁纸三分点偏左（人物头部常在区域，避免居中只框到大裙摆/衣服），永不变形
                double d = 26.0;
                double renderH = d * 2.9;
                double renderW = renderH * aspect;
                if (renderW < d) { renderW = d; renderH = renderW / aspect; }
                double fx = 0.25, fy = 0.29;
                double offX = d * 0.5 - renderW * fx;
                double offY = d * 0.5 - renderH * fy;
                offX = Math.Max(d - renderW, Math.Min(0, offX));
                offY = Math.Max(d - renderH, Math.Min(0, offY));

                PillWallpaperOrbImg.Stretch = Stretch.Fill;
                PillWallpaperOrbImg.HorizontalAlignment = HorizontalAlignment.Left;
                PillWallpaperOrbImg.VerticalAlignment = VerticalAlignment.Top;
                PillWallpaperOrbImg.Width = renderW;
                PillWallpaperOrbImg.Height = renderH;
                PillWallpaperOrbImg.Margin = new Thickness(offX, offY, 0, 0);
                PillWallpaperOrb.Visibility = Visibility.Visible;
            }
            else
            {
                PillWallpaperOrb.Visibility = Visibility.Collapsed;
            }
        }
        catch { }
    }

    /// <summary>胶囊态整幅小壁纸两侧的实体玻璃底：不透明，避免两侧透出桌面/网页，颜色跟随主题深浅与强调色。</summary>
    private void ApplyCapsuleGlassFallback()
    {
        try
        {
            bool dark = _theme.UseLightText;
            Color top = dark ? Services.ImageService.Mix(Color.FromRgb(0x1B, 0x1D, 0x24), _theme.Accent, 0.10) : Services.ImageService.Mix(Color.FromRgb(0xF4, 0xF7, 0xFB), _theme.Accent, 0.08);
            Color bot = dark ? Services.ImageService.Mix(Color.FromRgb(0x12, 0x14, 0x19), _theme.Accent, 0.06) : Services.ImageService.Mix(Color.FromRgb(0xE8, 0xEE, 0xF6), _theme.Accent, 0.06);
            top = Color.FromArgb(0xF3, top.R, top.G, top.B);
            bot = Color.FromArgb(0xF6, bot.R, bot.G, bot.B);
            if (_bgGrad == null || _bgGs1 == null || _bgGs2 == null)
            {
                _bgGs1 = new GradientStop(top, 0);
                _bgGs2 = new GradientStop(bot, 1);
                _bgGrad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.65, 1) };
                _bgGrad.GradientStops.Add(_bgGs1);
                _bgGrad.GradientStops.Add(_bgGs2);
            }
            _bgGs1.BeginAnimation(GradientStop.ColorProperty, null);
            _bgGs2.BeginAnimation(GradientStop.ColorProperty, null);
            BgFallback.BeginAnimation(OpacityProperty, null);
            _bgGs1.Color = top;
            _bgGs2.Color = bot;
            BgFallback.Background = _bgGrad;
            BgFallback.Opacity = 1.0;
            BgFallback.Visibility = Visibility.Visible;
        }
        catch { }
    }

    private void ApplyMiniChrome(double bandH, double aw, double ah)
    {
        try
        {
            bool miniDark = _theme.UseLightText;
            Color topGlassColor = miniDark ? Services.ImageService.Mix(Color.FromRgb(0x1B, 0x1D, 0x24), _theme.Accent, 0.10) : Services.ImageService.Mix(Color.FromRgb(0xF4, 0xF7, 0xFB), _theme.Accent, 0.08);
            Color botGlassColor = miniDark ? Services.ImageService.Mix(Color.FromRgb(0x12, 0x14, 0x19), _theme.Accent, 0.06) : Services.ImageService.Mix(Color.FromRgb(0xE8, 0xEE, 0xF6), _theme.Accent, 0.06);
            topGlassColor = Color.FromArgb(0xF3, topGlassColor.R, topGlassColor.G, topGlassColor.B);
            botGlassColor = Color.FromArgb(0xF6, botGlassColor.R, botGlassColor.G, botGlassColor.B);
            if (_bgGrad == null || _bgGs1 == null || _bgGs2 == null)
            {
                _bgGs1 = new GradientStop(_theme.BgTop, 0);
                _bgGs2 = new GradientStop(_theme.BgBottom, 1);
                _bgGrad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.65, 1) };
                _bgGrad.GradientStops.Add(_bgGs1);
                _bgGrad.GradientStops.Add(_bgGs2);
            }
            _bgGs1.Color = topGlassColor;
            _bgGs2.Color = botGlassColor;
            BgFallback.Background = _bgGrad;
            BgFallback.Opacity = 1.0;
            // BgFallback 的 Panel.ZIndex=-1：位于 BgImageLayer 下方，小壁纸带区域被实时画面盖住、下方露出玻璃底
            BgFallback.Visibility = Visibility.Visible;

            double bandFrac = Math.Clamp(bandH / Math.Max(1, ah), 0.05, 0.95);
            double dim = Math.Clamp(_settings.LiveWallpaperDim, 0.0, 0.6);
            byte A(double v) => (byte)Math.Clamp((int)Math.Round(Math.Clamp(v, 0, 0.82) * 255), 0, 255);
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(dim * 0.45), 0, 0, 0), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(dim * 0.18), 0, 0, 0), bandFrac * 0.80));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(dim * 0.40 + 0.01), 0, 0, 0), bandFrac));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.06), 0, 0, 0), Math.Min(1.0, bandFrac + 0.03)));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(0.08), 0, 0, 0), 1.0));
            brush.Freeze();
            // v1.4.1：1:1 小壁纸窗区域保持 100% 原色还原（不叠灰黑遮罩）；下方内容区由主题玻璃底承接文字对比度
            BgScrim.Background = brush;
            BgScrim.Opacity = 0;
            BgScrim.Visibility = Visibility.Collapsed;
        }
        catch { }
    }

    /// <summary>岛的尺寸动画过程中平滑跟随 1:1 小壁纸带（Background 优先级合并刷新，不拖慢动画帧）。</summary>
    private void OnIslandSizeChangedForMini()
    {
        if (_miniRelayoutQueued || !_v14Ready || _disposed) return;
        _miniRelayoutQueued = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _miniRelayoutQueued = false;
            try
            {
                if (_disposed) return;
                if (_state != IslandState.Detail && _liveMiniActive) { ApplyMiniBandLayout(0); }
                if (_weLiveDisplayed || _liveMiniActive)
                    ApplyBackgroundVisuals(false);
            }
            catch { }
        }), DispatcherPriority.Background);
    }

    private bool TryShowLiveWallpaperBackground()
    {
        if (!_v14Ready || _weLive == null || !IsLiveWallpaperEligible() || !(_weLive?.IsLiveActive ?? false)
            || _state == IslandState.Off || _state == IslandState.Peek)
        {
            _weLiveDisplayed = false;
            if (BgLiveImage != null) BgLiveImage.Visibility = Visibility.Collapsed;
            return false;
        }

        try
        {
            int fw = _weLive.FrameW, fh = _weLive.FrameH;
            if (fw < 2 || fh < 2) { fw = 640; fh = 360; }
            if (_weBitmap == null || _weBitmap.PixelWidth != fw || _weBitmap.PixelHeight != fh)
                _weBitmap = new WriteableBitmap(fw, fh, 96, 96, PixelFormats.Bgra32, null);
            if (!ReferenceEquals(BgLiveImage.Source, _weBitmap)) BgLiveImage.Source = _weBitmap;
            BgLiveImage.Effect = _settings.LiveWallpaperBlur > 0.2 ? new BlurEffect { Radius = _settings.LiveWallpaperBlur } : null;

            double aw = BgImageLayer.ActualWidth > 10 ? BgImageLayer.ActualWidth : (Island.ActualWidth > 10 ? Island.ActualWidth - 2 : 522);
            double ah = Island.ActualHeight > 10 ? Island.ActualHeight : 520;
            double aspect = (double)fw / fh;
            string fitMode = _settings.LiveWallpaperFit ?? "smart";
            double miniBandH = ComputeMiniBandHeight(fitMode, aw, ah, aspect);

            BgImageLayer.Visibility = Visibility.Visible;
            BgLiveImage.Visibility = Visibility.Visible;

            if (miniBandH > 0)
            {
                // 展开态 1:1 动态小壁纸窗：整幅等比缩小贴顶，零裁切零变形
                double bandW = miniBandH * aspect;
                BgLiveImage.Margin = new Thickness(0);
                BgLiveImage.Stretch = Stretch.Fill;
                BgLiveImage.HorizontalAlignment = HorizontalAlignment.Center;
                BgLiveImage.VerticalAlignment = VerticalAlignment.Top;
                BgLiveImage.Width = bandW;
                BgLiveImage.Height = miniBandH;
                BgLiveImage.Opacity = 1.0;

                BgImage.Visibility = Visibility.Collapsed;
                BgImage.Effect = null;
                BgImage.Opacity = 1;
                BgImage.Width = double.NaN; BgImage.Height = double.NaN;

                ApplyMiniBandLayout(miniBandH);
                ApplyMiniChrome(miniBandH, aw, ah);
                ApplyIosCapsuleExtras();
            }
            else
            {
                ApplyMiniBandLayout(0);
                BgScrim.Visibility = Visibility.Visible;
                BgLiveImage.Margin = new Thickness(0);
                BgLiveImage.Width = double.NaN;
                BgLiveImage.Height = double.NaN;
                BgLiveImage.HorizontalAlignment = HorizontalAlignment.Stretch;
                BgLiveImage.VerticalAlignment = VerticalAlignment.Center;
                BgLiveImage.Opacity = 1.0;
                BgImage.Margin = new Thickness(0);
                BgImage.Width = double.NaN;
                BgImage.Height = double.NaN;

                bool iosCapsule = IsIosCapsuleMode();
                if (iosCapsule)
                {
                    // iOS 胶囊布局：背景壁纸只作 26% 柔和色彩呼吸感叠在深色玻璃上，主体为左侧正圆高清小壁纸，绝不再“太大/只看到衣服”
                    BgLiveImage.Stretch = Stretch.UniformToFill;
                    BgLiveImage.Opacity = 0.26;
                    BgImage.Visibility = Visibility.Collapsed;
                    BgImage.Effect = null;
                    BgImage.Opacity = 1;
                    ApplyIosCapsuleChrome();
                    ApplyIosCapsuleExtras();
                }
                else if (fitMode == "fit")
                {
                    ApplyIosCapsuleExtras();
                    bool bgLoaded = false;
                    try
                    {
                        string wp = _theme.ImagePath;
                        if (!string.IsNullOrWhiteSpace(wp) && File.Exists(wp))
                        {
                            if (_loadedBgPath != wp)
                            {
                                var bmp = ImageService.LoadBitmap(wp, 1000);
                                if (bmp != null) { BgImage.Source = bmp; _loadedBgPath = wp; }
                            }
                            bgLoaded = BgImage.Source != null;
                        }
                    }
                    catch { }
                    BgFallback.Visibility = Visibility.Collapsed;
                    if (bgLoaded)
                    {
                        BgImage.Visibility = Visibility.Visible;
                        BgImage.Stretch = Stretch.UniformToFill;
                        BgImage.Effect = new BlurEffect { Radius = 30 };
                        BgImage.Opacity = 0.68;
                    }
                    else BgImage.Visibility = Visibility.Collapsed;
                    BgLiveImage.Stretch = Stretch.Uniform;
                }
                else if (fitMode == "smart")
                {
                    ApplyIosCapsuleExtras();
                    BgImage.Visibility = Visibility.Collapsed;
                    BgImage.Effect = null;
                    BgImage.Opacity = 1;
                    BgLiveImage.Stretch = Stretch.UniformToFill;
                }
                else
                {
                    ApplyIosCapsuleExtras();
                    // 手动「铺满裁两侧」：保持铺满氛围，玻璃底不抢画面
                    BgFallback.Visibility = Visibility.Collapsed;
                    BgImage.Visibility = Visibility.Collapsed;
                    BgImage.Effect = null;
                    BgImage.Opacity = 1;
                    BgLiveImage.Stretch = Stretch.UniformToFill;
                }

                if (!iosCapsule)
                {
                    double dim = Math.Clamp(_settings.LiveWallpaperDim, 0.0, 0.6);
                    byte A(double v) => (byte)Math.Clamp((int)Math.Round(Math.Clamp(v, 0, 0.82) * 255), 0, 255);
                    var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(dim * 1.55 + 0.04), 0, 0, 0), 0.0));
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(dim * 0.55), 0, 0, 0), 0.38));
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(A(dim * 1.35 + 0.05), 0, 0, 0), 1.0));
                    brush.Freeze();
                    BgScrim.Background = brush;
                    BgScrim.Opacity = 1.0;
                }
            }

            _weLiveDisplayed = true;
            return true;
        }
        catch
        {
            BgLiveImage.Visibility = Visibility.Collapsed;
            _weLiveDisplayed = false;
            return false;
        }
    }
    private void WeLive_FrameReady(byte[] bgra)
    {
        if (_disposed || bgra == null) return;
        int fw = _weLive?.FrameW ?? 0, fh = _weLive?.FrameH ?? 0;
        if (fw < 2 || fh < 2 || bgra.Length != fw * fh * 4) return;
        // UI 正在处理上一帧时直接丢帧，绝不堆积内存
        if (Interlocked.CompareExchange(ref _weFrameBusy, 1, 0) != 0) return;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (_disposed) return;
                    _weLastFrameAt = DateTime.UtcNow;
                    if (!IsLiveWallpaperEligible() || !(_weLive?.IsLiveActive ?? false))
                    {
                        if (_weLiveDisplayed)
                        {
                            _weLiveDisplayed = false;
                            ApplyBackgroundVisuals(false);
                        }
                        return;
                    }

                    if (_weBitmap == null || _weBitmap.PixelWidth != fw || _weBitmap.PixelHeight != fh)
                    {
                        _weBitmap = new WriteableBitmap(fw, fh, 96, 96, PixelFormats.Bgra32, null);
                        _weRebuiltBmp = true;
                    }
                    _weBitmap.WritePixels(new Int32Rect(0, 0, fw, fh), bgra, fw * 4, 0);
                    if ((DateTime.UtcNow - _lastCapFitUtc).TotalSeconds >= 1.5)
                    {
                        _lastCapFitUtc = DateTime.UtcNow;
                        if (_pillIosExtrasActive || IsIosCapsuleMode()) ApplyIosCapsuleExtras();
                    }

                    // 修复 v1.4.1 动态不刷新：位图重建、Source 被改走或实时层未显示时，必须立即重绑 Source 并重算 1:1 布局
                    if (_weRebuiltBmp || !_weLiveDisplayed || BgLiveImage.Visibility != Visibility.Visible || !ReferenceEquals(BgLiveImage.Source, _weBitmap))
                    {
                        _weRebuiltBmp = false;
                        ApplyBackgroundVisuals(false);
                    }
                    if (!ReferenceEquals(BgLiveImage.Source, _weBitmap)) BgLiveImage.Source = _weBitmap;
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _weFrameBusy, 0);
                }
            }), DispatcherPriority.Render);
        }
        catch
        {
            Interlocked.Exchange(ref _weFrameBusy, 0);
        }
    }

    // ================= 轻量学习专注与胶囊外鼓励 =================
    private bool _toastIsStudyEncouragement;

    private void SetQuietMode(bool enabled)
    {
        _quietMode = enabled;
        _settings.QuietMode = enabled;
        SettingsService.Save(_settings);
        RefreshVolText();
        try { StudyHub?.RefreshQuietMode(); } catch { }
    }

    private void ShowStudyToast(string title, string body)
    {
        // 仅计时完成等重要提醒使用 Toast；分时段鼓励走下面的专用胶囊外路径。
        ShowFeedbackToast(title, body);
    }

    private void ShowStudyEncouragement(string title, string body)
    {
        // 用户要求：只在未展开胶囊外侧显示，详情态不弹、不补播。
        if (_state != IslandState.Pill || !_settings.Enabled) return;
        ShowFeedbackToast(title, body, isStudyEncouragement: true);
    }

    private void HideStudyEncouragementForDetail()
    {
        if (!_toastIsStudyEncouragement) return;
        // 此时 SetStateAsync 已切到详情，只停掉鼓励 Toast 的计时与动画，不再触发返回胶囊。
        _toastIsStudyEncouragement = false;
        StopToastTimers();
    }

    private void ShowFeedbackToast(string title, string body, bool isStudyEncouragement = false)
    {
        StopToastTimers();
        _toastDevice = null;
        _toastIsStudyEncouragement = isStudyEncouragement;
        _returnAfterToast = IslandState.Pill;
        _lastNoticeApp = "";
        _lastNoticeUrl = "";
        _lastNoticeAction = null;
        ToastKicker.Text = title;
        ToastPreviewChip.Visibility = Visibility.Collapsed;
        ResetToastStandardLayout();
        ToastName.FontWeight = FontWeights.SemiBold;
        ToastName.TextWrapping = isStudyEncouragement ? TextWrapping.Wrap : TextWrapping.NoWrap;
        ToastName.TextTrimming = isStudyEncouragement ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        ToastName.FontSize = isStudyEncouragement ? 14.5 : 19;
        ToastName.Text = body;
        ToastName.ToolTip = body;
        ToastSub.Text = isStudyEncouragement ? "来自浮光岛的轻轻提醒 · 点击可收起" : (body.Length > 24 ? body[..24] + "…" : body);
        ToastSub.ToolTip = body;
        ToastSub.TextWrapping = TextWrapping.NoWrap;
        ToastSub.MaxHeight = double.PositiveInfinity;
        ToastSub.TextTrimming = TextTrimming.CharacterEllipsis;
        if (isStudyEncouragement)
        {
            _tokenToastSeq++;
            _tokenToastTimer?.Stop();
            TokenToastPill.Visibility = Visibility.Collapsed;
            ToastGlyph.Visibility = Visibility.Collapsed;
            ToastName.MaxWidth = 424;
            ToastName.HorizontalAlignment = HorizontalAlignment.Center;
            ToastName.TextAlignment = TextAlignment.Center;
            ToastSub.HorizontalAlignment = HorizontalAlignment.Center;
            if (ToastKicker.Parent is StackPanel kickerRow)
                kickerRow.HorizontalAlignment = HorizontalAlignment.Center;
        }
        ToastGlyph.Category = "other";
        ToastGlyph.Brand = "generic";
        ToastBatteryRow.Children.Clear();
        _ = SetStateAsync(IslandState.Toast, true);
        ToastProgressScale.ScaleX = 1;
        double seconds = isStudyEncouragement ? 6.0 : 4.2;
        var anim = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(seconds)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
        ToastProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        _toastTimer.Start();
    }

    private void HandleToastClickV14()
    {
        if (_toastDevice != null) { _ = DismissToastAsync(); return; }
        if (_toastIsStudyEncouragement)
        {
            _toastIsStudyEncouragement = false;
            _ = DismissToastAsync();
            return;
        }
        StopToastTimers();
        string url = _lastNoticeUrl ?? "";
        string app = _lastNoticeApp ?? "";
        var act = _lastNoticeAction;
        _lastNoticeAction = null;
        _ = DismissToastAsync();

        // 自动更新提醒：点击进入确认、下载、校验、安装流程。
        if (act != null)
        {
            try { act(); } catch { }
            return;
        }
        if (!string.IsNullOrWhiteSpace(url) && url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            return;
        }
        if (_settings.AllowQuickJump && !string.IsNullOrEmpty(app)) VolumeService.BringSenderToFront(app);
    }

    private void DisposeV14()
    {
        try
        {
            _v14Ready = false;
            DisposeV14Plus();
            _v14HousekeepTimer?.Stop();
            _tokenToastTimer?.Stop();
            TokenLedgerService.Shared.Changed -= TokenLedger_Changed;
            ScreenHub.OnHidden();
            StudyHub.OnHidden();
            StudyHub.DisposeTimers();
            PetHub.OnHidden();
            PetHub.DisposeTimers();
            PetBrainService.Shared.Save();
            if (_weLive != null)
            {
                _weLive.FrameReady -= WeLive_FrameReady;
                _weLive.Dispose();
                _weLive = null;
            }
            _weBitmap = null;
        }
        catch { }
    }

    internal void OpenSettingsV14Callbacks()
    {
        if (_settingsWindow == null) return;
        _settingsWindow.OnOpenIslandTab = tab =>
        {
            tab = NormalizeDetailTab(tab);
            if (_state == IslandState.Detail) SwitchDetailTab(tab);
            else { _pendingDetailTab = tab; _ = SetStateAsync(IslandState.Detail, true); }
        };
    }

    // ================= XAML 事件处理（v1.4 新增） =================
    private void DetailTab_Click(object sender, RoutedEventArgs e)
    {
        if (IsTabSwipeClickSuppressed()) { e.Handled = true; return; }
        if (sender is Button b && b.Tag is string tag)
            SwitchDetailTab(tag);
    }

    private void TokenStrip_Click(object sender, RoutedEventArgs e)
    {
        SwitchDetailTab("usage");
        // 滚到屏幕页底部附近的 Token 账本卡（Token 卡在画像卡之后）
        Dispatcher.BeginInvoke(new Action(() =>
        {
            double h = ScreenHub.ActualHeight;
            if (h > 10) DetailTabScroll.ScrollToVerticalOffset(Math.Max(0, h - 260));
        }), DispatcherPriority.Background);
    }

    private void BtnTokenSettings_Click(object sender, RoutedEventArgs e) => OpenSettings("api");

    private void PillUsageBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _pendingDetailTab = "usage";
        if (_state == IslandState.Detail) SwitchDetailTab("usage");
        else _ = SetStateAsync(IslandState.Detail, true);
    }

    private void PillStudyBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _pendingDetailTab = "study";
        if (_state == IslandState.Detail) SwitchDetailTab("study");
        else _ = SetStateAsync(IslandState.Detail, true);
    }

    private void PillPetBtn_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _pendingDetailTab = "pet";
        if (_state == IslandState.Detail) SwitchDetailTab("pet");
        else _ = SetStateAsync(IslandState.Detail, true);
    }

    private void QuickFocusSettings_Click(object sender, RoutedEventArgs e)
    {
        string focus = (sender as Button)?.Tag as string ?? "";
        OpenSettings(focus);
    }
}
