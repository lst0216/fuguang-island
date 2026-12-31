using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using AuraIsland.Controls;
using AuraIsland.Services;

namespace AuraIsland;

// ================= v1.4 第二批主窗口扩展 =================
// 苹果式液态玻璃页签滑块、横滑切页、连击快速收回、Xbox 手柄全键控制（严格游戏隔离）
public partial class MainWindow
{
    private bool _v14PlusReady;
    private TranslateTransform? _navGlassTx;
    private ScaleTransform? _navGlassScale;

    // 横滑手势状态
    private Point _swipeStart;
    private bool _swipeTracking;
    private bool _swipeDoneContent;
    private int _tabSwipeSuppressUntilMs;
    private DateTime _lastSwipeSwitchUtc = DateTime.MinValue;

    // 连击收回状态
    private int _mcCount;
    private DateTime _mcLastClickAt = DateTime.MinValue;
    private DispatcherTimer? _mcSingleTimer;

    // 手柄与悬浮提示
    private Border? _gpHintPill;
    private TextBlock? _gpHintText;
    private DispatcherTimer? _gpHintTimer;

    private void InitV14PlusFeatures()
    {
        if (_v14PlusReady) return;
        try
        {
            // 1) 液态滑块变换组
            if (NavGlassSlider != null)
            {
                _navGlassTx = new TranslateTransform(0, 0);
                _navGlassScale = new ScaleTransform(1, 1);
                var tg = new TransformGroup();
                tg.Children.Add(_navGlassScale);
                tg.Children.Add(_navGlassTx);
                NavGlassSlider.RenderTransformOrigin = new Point(0.5, 0.5);
                NavGlassSlider.RenderTransform = tg;
                NavGlassSlider.HorizontalAlignment = HorizontalAlignment.Left;
                NavGlassSlider.VerticalAlignment = VerticalAlignment.Stretch;
                NavGlassSlider.Margin = new Thickness(0);
                DetailNavBar.SizeChanged += (_, _) => UpdateNavGlassSlider(false);
                DetailNavBar.Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(() => UpdateNavGlassSlider(false)), DispatcherPriority.Loaded);
            }

            // 2) 横滑手势（页签栏 + 非交互内容区，点击与滑动共存）
            DetailNavBar.PreviewMouseLeftButtonDown += OnNavBarSwipeDown;
            DetailNavBar.PreviewMouseMove += OnNavBarSwipeMove;
            DetailNavBar.PreviewMouseLeftButtonUp += (_, _) => { _swipeTracking = false; };
            DetailNavBar.LostMouseCapture += (_, _) => { _swipeTracking = false; };

            DetailTabScroll.PreviewMouseLeftButtonDown += OnContentSwipeDown;
            DetailTabScroll.PreviewMouseMove += OnContentSwipeMove;
            DetailTabScroll.PreviewMouseLeftButtonUp += (_, _) => { _swipeTracking = false; _swipeDoneContent = false; };
            DetailTabScroll.MouseLeave += (_, _) => { if (!_swipeTracking) return; };

            DetailNavBar.PreviewTouchDown += (_, e) => { _swipeStart = e.GetTouchPoint(DetailNavBar).Position; _swipeTracking = true; };
            DetailNavBar.PreviewTouchMove += OnNavBarTouchMove;
            DetailNavBar.PreviewTouchUp += (_, _) => { _swipeTracking = false; };

            // 3) 灵动岛手柄底部悬浮提示条（不接收鼠标命中，绝不挡点击）
            if (IslandRoot != null)
            {
                _gpHintText = new TextBlock
                {
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _gpHintPill = new Border
                {
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(13, 6, 13, 6),
                    Background = new SolidColorBrush(Color.FromArgb(210, 26, 32, 50)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(95, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 12),
                    Visibility = Visibility.Collapsed,
                    Opacity = 0,
                    IsHitTestVisible = false,
                    Child = _gpHintText,
                    Effect = new DropShadowEffect { BlurRadius = 16, Opacity = 0.35, ShadowDepth = 2, Color = Colors.Black }
                };
                Panel.SetZIndex(_gpHintPill, 99);
                IslandRoot.Children.Add(_gpHintPill);
                _gpHintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
                _gpHintTimer.Tick += (_, _) =>
                {
                    _gpHintTimer.Stop();
                    if (_gpHintPill == null) return;
                    var fade = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(0.3));
                    fade.Completed += (_, __) => { if (_gpHintPill != null) _gpHintPill.Visibility = Visibility.Collapsed; };
                    _gpHintPill.BeginAnimation(OpacityProperty, fade);
                };
            }

            // 4) Xbox 手柄服务启动与订阅
            GamepadIslandService.Shared.UpdateSettings(_settings);
            GamepadIslandService.Shared.SetIslandEngagedProvider(() => _state == IslandState.Detail);
            GamepadIslandService.Shared.SnapshotChanged += snap =>
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_settingsWindow != null && _settingsWindow.IsVisible)
                            _settingsWindow.UpdateGamepadSnapshot(snap);
                    }));
                }
                catch { }
            };
            GamepadIslandService.Shared.CommandTriggered += cmd =>
            {
                try { Dispatcher.BeginInvoke(new Action(() => OnGamepadCommand(cmd))); } catch { }
            };
            GamepadIslandService.Shared.Start(_settings, () => new System.Windows.Interop.WindowInteropHelper(this).Handle);
            Log.Write(GamepadIslandService.RunSelfTest());

            _v14PlusReady = true;
            UpdateNavGlassSlider(false);
        }
        catch (Exception ex)
        {
            Log.Write("v1.4 扩展初始化异常：" + ex.Message);
        }
    }

    private void DisposeV14Plus()
    {
        try { GamepadIslandService.Shared.Stop(); } catch { }
        try { _mcSingleTimer?.Stop(); } catch { }
        try { _gpHintTimer?.Stop(); } catch { }
    }

    // ================= 液态玻璃滑块与内容过渡 =================
    private Button GetTabButton(string tag) => tag switch
    {
        "study" => TabStudyBtn,
        "pet" => TabPetBtn,
        "media" => TabMediaBtn,
        "daily" => TabDailyBtn,
        _ => TabUsageBtn
    };

    private int _navGlassRetryCount;
    private static readonly System.Windows.Media.Effects.DropShadowEffect CachedNavShadow = new System.Windows.Media.Effects.DropShadowEffect
    {
        BlurRadius = 12,
        ShadowDepth = 0,
        Opacity = 0.28
    };

    private void UpdateNavGlassSlider(bool animate)
    {
        try
        {
            if (NavGlassSlider == null || TabUsageBtn == null) return;
            // 低功耗底线：液态页签栏只在展开详情态需要显示；收起/胶囊/隐藏时直接收起，绝不自排队空转
            if (!_settings.LiquidTabBar || _state != IslandState.Detail || !IsVisible)
            {
                _navGlassRetryCount = 0;
                if (NavGlassSlider.Visibility != Visibility.Collapsed) NavGlassSlider.Visibility = Visibility.Collapsed;
                return;
            }

            var target = GetTabButton(_activeDetailTab);
            if (target == null) return;
            var parentGrid = NavGlassSlider.Parent as FrameworkElement;
            if (parentGrid == null) return;

            double gw = parentGrid.ActualWidth;
            if (gw < 30 || target.ActualWidth < 5)
            {
                // 仅详情态布局尚未完成时有限重试（最多 3 次），杜绝无限 BeginInvoke 自排队吃满单核
                if (_state == IslandState.Detail && _navGlassRetryCount < 3)
                {
                    _navGlassRetryCount++;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_state == IslandState.Detail && IsVisible) UpdateNavGlassSlider(false);
                        else _navGlassRetryCount = 0;
                    }), DispatcherPriority.Loaded);
                }
                else
                {
                    if (NavGlassSlider.Visibility != Visibility.Collapsed) NavGlassSlider.Visibility = Visibility.Collapsed;
                }
                return;
            }

            _navGlassRetryCount = 0;
            NavGlassSlider.Visibility = Visibility.Visible;

            Point pt = target.TranslatePoint(new Point(0, 0), parentGrid);
            double w = target.ActualWidth;
            double h = target.ActualHeight > 4 ? target.ActualHeight : 30;

            // 液态玻璃药丸外观
            Color ac = _theme.Accent;
            bool darkBg = _theme.UseLightText || _theme.HasImage;
            var bg = new LinearGradientBrush(
                Color.FromArgb((byte)(darkBg ? 72 : 60), ac.R, ac.G, ac.B),
                Color.FromArgb((byte)(darkBg ? 44 : 36), ac.R, ac.G, ac.B), 90);
            NavGlassSlider.Background = bg;
            NavGlassSlider.BorderBrush = new SolidColorBrush(Color.FromArgb((byte)(darkBg ? 96 : 80), ac.R, ac.G, ac.B));
            CachedNavShadow.Color = ac;
            CachedNavShadow.Opacity = darkBg ? 0.32 : 0.2;
            NavGlassSlider.Effect = CachedNavShadow;

            NavGlassSlider.Width = w;
            NavGlassSlider.Height = h;
            NavGlassSlider.VerticalAlignment = VerticalAlignment.Top;
            double topOffset = pt.Y;
            NavGlassSlider.Margin = new Thickness(0, topOffset, 0, 0);

            if (_navGlassTx == null || _navGlassScale == null) return;

            double fromX = _navGlassTx.X;
            double delta = Math.Abs(pt.X - fromX);
            _navGlassTx.BeginAnimation(TranslateTransform.XProperty, null);
            _navGlassScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);

            if (!animate || delta < 1)
            {
                _navGlassTx.X = pt.X;
                _navGlassScale.ScaleX = 1;
                return;
            }

            var dur = TimeSpan.FromMilliseconds(340);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            _navGlassTx.X = fromX;
            _navGlassTx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, pt.X, dur) { EasingFunction = ease });

            // 果冻拉伸：先沿滑动方向轻微拉长，再回弹复原
            var kf = new DoubleAnimationUsingKeyFrames { Duration = dur };
            kf.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(Math.Min(1.24, 1.04 + delta * 0.0007), KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(125)), new CubicEase { EasingMode = EasingMode.EaseOut }));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(0.97, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(250)), new SineEase { EasingMode = EasingMode.EaseInOut }));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(dur), new SineEase { EasingMode = EasingMode.EaseOut }));
            _navGlassScale.BeginAnimation(ScaleTransform.ScaleXProperty, kf);
        }
        catch { }
    }

    private void PlayTabContentTransition(string tag)
    {
        if (!_settings.LiquidTabBar) return;
        try
        {
            FrameworkElement panel = tag switch
            {
                "study" => StudyHubPanel,
                "pet" => PetHubPanel,
                "media" => MediaHubPanel,
                "daily" => DailyHubPanel,
                _ => UsageHubPanel
            };
            if (panel == null) return;

            // 依据切换方向决定从右滑入还是左滑入
            string[] order = { "usage", "study", "pet", "media", "daily" };
            int dir = 1;
            int oi = Array.IndexOf(order, tag);
            if (_lastAnimTabIndex >= 0 && oi >= 0) dir = oi >= _lastAnimTabIndex ? 1 : -1;
            if (oi >= 0) _lastAnimTabIndex = oi;

            panel.RenderTransformOrigin = new Point(0.5, 0);
            var tt = new TranslateTransform(dir * 26, 0);
            panel.RenderTransform = tt;
            panel.Opacity = 0.25;

            var dur = TimeSpan.FromMilliseconds(270);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(tt.X, 0, dur) { EasingFunction = ease });
            panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1, dur) { EasingFunction = ease });
        }
        catch { }
    }

    private int _lastAnimTabIndex = -1;

    // ================= 横滑切换手势（与点击共存） =================
    private bool TabSwipeGestureAllowed => _settings.TabSwipeGesture;

    private bool IsTabSwipeClickSuppressed()
        => Environment.TickCount < _tabSwipeSuppressUntilMs;

    private void MarkTabSwipeSuppressClick(int ms = 260)
        => _tabSwipeSuppressUntilMs = Environment.TickCount + ms;

    private void OnNavBarSwipeDown(object sender, MouseButtonEventArgs e)
    {
        if (!TabSwipeGestureAllowed || !_settings.LiquidTabBar && !TabSwipeGestureAllowed) return;
        _swipeStart = e.GetPosition(DetailNavBar);
        _swipeTracking = true;
        _swipeDoneContent = false;
    }

    private void OnNavBarSwipeMove(object sender, MouseEventArgs e)
    {
        if (!_swipeTracking || !TabSwipeGestureAllowed || e.LeftButton != MouseButtonState.Pressed) return;
        Point p = e.GetPosition(DetailNavBar);
        double dx = p.X - _swipeStart.X;
        double dy = p.Y - _swipeStart.Y;
        if (Math.Abs(dx) >= 36 && Math.Abs(dx) > Math.Abs(dy) * 1.5)
        {
            GamepadStepTab(dx < 0 ? 1 : -1, fromSwipe: true);
            _swipeStart = p; // 连续横滑可连切多页
        }
    }

    private void OnNavBarTouchMove(object sender, TouchEventArgs e)
    {
        if (!_swipeTracking || !TabSwipeGestureAllowed) return;
        Point p = e.GetTouchPoint(DetailNavBar).Position;
        double dx = p.X - _swipeStart.X;
        double dy = p.Y - _swipeStart.Y;
        if (Math.Abs(dx) >= 34 && Math.Abs(dx) > Math.Abs(dy) * 1.4)
        {
            GamepadStepTab(dx < 0 ? 1 : -1, fromSwipe: true);
            _swipeStart = p;
        }
    }

    private void OnContentSwipeDown(object sender, MouseButtonEventArgs e)
    {
        if (!TabSwipeGestureAllowed) return;
        if (_isClickOnInteractive(e.OriginalSource as DependencyObject)) return;
        _swipeStart = e.GetPosition(DetailTabScroll);
        _swipeTracking = true;
        _swipeDoneContent = false;
    }

    private void OnContentSwipeMove(object sender, MouseEventArgs e)
    {
        if (!_swipeTracking || _swipeDoneContent || !TabSwipeGestureAllowed || e.LeftButton != MouseButtonState.Pressed) return;
        Point p = e.GetPosition(DetailTabScroll);
        double dx = p.X - _swipeStart.X;
        double dy = p.Y - _swipeStart.Y;
        // 严格水平意图（|dx| > 2.2*|dy| 且 >= 60px），绝不影响竖向滚动与点击按钮
        if (Math.Abs(dx) >= 60 && Math.Abs(dx) > Math.Abs(dy) * 2.2)
        {
            _swipeDoneContent = true;
            GamepadStepTab(dx < 0 ? 1 : -1, fromSwipe: true);
        }
    }

    // ================= 连击快速收回 =================
    // 返回 true 表示本次点击已被连击计数接管（不再触发原单击展开/切换逻辑）
    private bool HandleMultiClickSequence()
    {
        var s = _settings;
        if (!s.MultiClickCollapseEnabled) return false;

        var now = DateTime.UtcNow;
        if ((now - _mcLastClickAt).TotalMilliseconds <= 700) _mcCount++;
        else _mcCount = 1;
        _mcLastClickAt = now;
        int target = Math.Clamp(s.MultiClickCount, 2, 4);

        if (_mcCount >= target)
        {
            _mcCount = 0;
            _mcSingleTimer?.Stop();
            PlayIslandNudge();
            if (s.MultiClickTarget == "pill") _ = CollapseToPillAsync();
            else _ = CollapseToPeekAsync(true);
            return true;
        }

        if (_mcCount >= 2) return true; // 连击中途的点击吞掉，避免先收起又弹开

        // 第 1 击
        if (_state == IslandState.Detail) return true; // 保持当前展开页不动，继续听连击
        if (_state == IslandState.Pill)
        {
            // 延迟 380ms 再展开：若用户是要连击收回，期间第 2/3 击会把它彻底收好，不会一闪而过
            _mcSingleTimer?.Stop();
            _mcSingleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
            _mcSingleTimer.Tick += (_, _) =>
            {
                _mcSingleTimer?.Stop();
                if ((DateTime.UtcNow - _mcLastClickAt).TotalMilliseconds >= 360)
                {
                    _mcCount = 0;
                    if (_state == IslandState.Pill) _ = SetStateAsync(IslandState.Detail, true);
                }
            };
            _mcSingleTimer.Start();
            return true;
        }
        return false; // Peek/Toast 保留原单击唤醒
    }

    private void PlayIslandNudge()
    {
        try
        {
            if (Island == null) return;
            var anim = new DoubleAnimation(1, 0.86, TimeSpan.FromMilliseconds(110)) { AutoReverse = true };
            Island.BeginAnimation(OpacityProperty, anim);
        }
        catch { }
    }

    // ================= Xbox 手柄命令处理（全键位映射） =================
    private static readonly string[] TabOrder = { "usage", "study", "pet", "media", "daily" };
    private static string TabDisplayName(string tag) => tag switch
    {
        "study" => "学习",
        "pet" => "灵宠",
        "media" => "媒体",
        "daily" => "日常",
        _ => "屏幕"
    };

    private void GamepadStepTab(int step, bool fromSwipe = false)
    {
        int idx = Array.IndexOf(TabOrder, _activeDetailTab);
        if (idx < 0) idx = 0;
        int next = ((idx + step) % TabOrder.Length + TabOrder.Length) % TabOrder.Length;
        string tag = TabOrder[next];

        if (!fromSwipe) ShowGamepadHint($"🎮 切到「{TabDisplayName(tag)}」页");
        else MarkTabSwipeSuppressClick(320);
        if (_state != IslandState.Detail && !fromSwipe)
        {
            _pendingDetailTab = tag;
            _ = SetStateAsync(IslandState.Detail, true);
            return;
        }
        if (_state == IslandState.Detail)
        {
            SwitchDetailTab(tag);
        }
    }

    private void OnGamepadCommand(string cmd)
    {
        if (_disposed || !_settings.Enabled) return;
        // UI 线程执行前再做一次隔离复查（防止后台派发瞬间用户切进了全屏游戏）
        string mode = _settings.GamepadMode;
        if (mode == "off") return;

        try
        {
            switch (cmd)
            {
                case "LB":
                    GamepadStepTab(-1); GamepadVibrateSoft(); break;
                case "RB":
                    GamepadStepTab(1); GamepadVibrateSoft(); break;
                case "LEFT":
                    GamepadStepTab(-1); GamepadVibrateSoft(); break;
                case "RIGHT":
                    GamepadStepTab(1); GamepadVibrateSoft(); break;
                case "LT":
                    AdjustVolume(-5f); ShowGamepadHint("🎮 音量 -5%"); GamepadVibrateSoft(); break;
                case "RT":
                    AdjustVolume(5f); ShowGamepadHint("🎮 音量 +5%"); GamepadVibrateSoft(); break;
                case "UP":
                    GamepadScrollDetail(3); GamepadVibrateSoft(); break;
                case "DOWN":
                    GamepadScrollDetail(-3); GamepadVibrateSoft(); break;
                case "SCROLL_UP":
                    GamepadScrollDetail(2); break;
                case "SCROLL_DOWN":
                    GamepadScrollDetail(-2); break;

                case "A":
                    HandleGamepadA(); GamepadVibrateSoft(); break;
                case "B":
                    HandleGamepadB(); GamepadVibrateSoft(); break;
                case "X":
                    HandleGamepadX(); GamepadVibrateSoft(); break;
                case "Y":
                    HandleGamepadY(); GamepadVibrateSoft(); break;

                case "L3":
                    // 一键显示 / 收回灵动岛（仅在非游戏隔离态会收到此命令）
                    if (_state == IslandState.Detail) { _ = CollapseToPeekAsync(true); ShowGamepadHint("🎮 已收起到细线（L3 再按呼出）"); }
                    else { _pendingDetailTab = _activeDetailTab; _ = SetStateAsync(IslandState.Detail, true); ShowGamepadHint("🎮 呼出灵动岛"); }
                    GamepadVibrateSoft();
                    break;
                case "R3":
                    VolumeService.ToggleMute();
                    ShowGamepadHint("🎮 切换静音：" + (VolumeService.GetMute() ? "已静音" : "已恢复声音"));
                    GamepadVibrateSoft();
                    break;

                case "START":
                    if (_settingsWindow != null && _settingsWindow.IsVisible)
                    {
                        _settingsWindow.Activate();
                        ShowGamepadHint("🎮 设置窗口已在前台");
                    }
                    else
                    {
                        OpenSettings(GetGamepadSettingsFocusForTab(_activeDetailTab));
                        ShowGamepadHint("🎮 打开浮光岛设置");
                    }
                    GamepadVibrateSoft();
                    break;

                case "BACK":
                            string home = NormalizeDetailTab(_settings.DetailHomeTab);
                    if (_state != IslandState.Detail) { _pendingDetailTab = home; _ = SetStateAsync(IslandState.Detail, true); }
                    else SwitchDetailTab(home);
                    ShowGamepadHint($"🎮 回到默认页「{TabDisplayName(home)}」");
                    GamepadVibrateSoft();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Write("手柄指令处理异常（已忽略）：" + ex.Message);
        }
    }

    private static string GetGamepadSettingsFocusForTab(string tab) => tab switch
    {
        "pet" => "pet",
        "study" => "usage",
        "usage" => "usage",
        _ => "gamepad"
    };

    private void GamepadScrollDetail(int lines)
    {
        if (DetailTabScroll == null || _state != IslandState.Detail) return;
        double step = 42 * lines;
        double target = Math.Clamp(DetailTabScroll.VerticalOffset + step, 0, Math.Max(0, DetailTabScroll.ScrollableHeight));
        // 平滑滚动（150ms 缓动）
        var sb = new ScrollViewerBehaviorHelper(DetailTabScroll);
        sb.SmoothScrollTo(target);
        ShowGamepadHint(lines > 0 ? "🎮 向上翻内容" : "🎮 向下翻内容", shortTip: true);
    }

    private void HandleGamepadA()
    {
        if (_state != IslandState.Detail)
        {
            _pendingDetailTab = _activeDetailTab;
            _ = SetStateAsync(IslandState.Detail, true);
            ShowGamepadHint("🎮 展开灵动岛");
            return;
        }

        switch (_activeDetailTab)
        {
            case "usage":
            {
                string[] charts = { "ring", "hourly", "heat", "bars" };
                string[] names = { "星环图", "24h 曲线", "热力色扇", "条形排行" };
                int i = Array.IndexOf(charts, _settings.UsageDefaultChart);
                i = (i + 1) % charts.Length;
                _settings.UsageDefaultChart = charts[i];
                ScreenHub.RefreshAll();
                try { SettingsService.Save(_settings); } catch { }
                ShowGamepadHint($"🎮 A · 切换图表：{names[i]}");
                break;
            }
            case "study":
                StudyHub.ToggleStartPause();
                ShowGamepadHint("🎮 A · 学习计时开始 / 暂停");
                break;
            case "pet":
                PetHub.TriggerAction("rub", true);
                ShowGamepadHint("🎮 A · 摸摸小灵宠头～");
                break;
            case "media":
                if (_media != null) _ = _media.TogglePlayPauseAsync();
                ShowGamepadHint("🎮 A · 播放 / 暂停");
                break;
            default:
                // 日常页：刷新天气行并提示当前今日信息
                try
                {
                    RefreshWeatherDisplaySafe();
                    ShowGamepadHint("🎮 A · 已刷新日常天气信息");
                }
                catch { ShowGamepadHint("🎮 日常页"); }
                break;
        }
    }

    private void HandleGamepadB()
    {
        if (_state == IslandState.Detail)
        {
            _ = CollapseToPillAsync();
            ShowGamepadHint("🎮 B · 收回胶囊（再按 B 收回细线）");
        }
        else if (_state == IslandState.Pill)
        {
            _ = CollapseToPeekAsync(true);
            ShowGamepadHint("🎮 B · 收回细线");
        }
    }

    private void HandleGamepadX()
    {
        if (_activeDetailTab == "study" && _state == IslandState.Detail)
        {
            StudyHub.StartOneClickStudy();
            ShowGamepadHint("🎮 X · 一键学习（计时 + 勿扰 + 收起）");
            return;
        }
        string focus = GetGamepadSettingsFocusForTab(_activeDetailTab);
        OpenSettings(focus);
        ShowGamepadHint("🎮 X · 打开对应设置面板");
    }

    private void HandleGamepadY()
    {
        if (_state != IslandState.Detail || _activeDetailTab != "pet")
        {
            _pendingDetailTab = "pet";
            if (_state != IslandState.Detail) _ = SetStateAsync(IslandState.Detail, true);
            else SwitchDetailTab("pet");
        }
        string[] acts = { "dance", "spin", "play", "sleep" };
        string[] labels = { "跳个舞～", "转个圈圈！", "一起玩球球！", "眯一会儿 Zzz" };
        int i = Random.Shared.Next(acts.Length);
        try { PetHub.TriggerAction(acts[i], true); } catch { }
        ShowGamepadHint("🎮 Y · " + labels[i]);
    }

    private void GamepadVibrateSoft()
        => GamepadIslandService.Shared.Vibrate(_settings, 0.8);

    private void ShowGamepadHint(string text, bool shortTip = false)
    {
        if (_gpHintPill == null || _gpHintText == null) return;
        _gpHintText.Text = text;
        _gpHintPill.Visibility = Visibility.Visible;
        _gpHintPill.BeginAnimation(OpacityProperty, null);
        _gpHintPill.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        _gpHintTimer?.Stop();
        _gpHintTimer!.Interval = TimeSpan.FromSeconds(shortTip ? 1.0 : 2.3);
        _gpHintTimer.Start();
    }

    private void RefreshWeatherDisplaySafe()
    {
        try
        {
            // 复用天气行文本重绘（无需重新联网，直接触发界面主题刷新）
            ApplyTheme(false);
        }
        catch { }
    }
}

// 极简平滑滚动辅助（不依赖外部库）
internal sealed class ScrollViewerBehaviorHelper
{
    private readonly ScrollViewer _sv;
    private double _from, _to;
    private readonly DispatcherTimer _t = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private DateTime _start;

    public ScrollViewerBehaviorHelper(ScrollViewer sv)
    {
        _sv = sv;
        _t.Tick += (_, _) => Tick();
    }

    public void SmoothScrollTo(double offset)
    {
        _from = _sv.VerticalOffset;
        _to = offset;
        _start = DateTime.UtcNow;
        _t.Stop();
        _t.Start();
    }

    private void Tick()
    {
        double p = (DateTime.UtcNow - _start).TotalMilliseconds / 150.0;
        if (p >= 1)
        {
            _t.Stop();
            _sv.ScrollToVerticalOffset(_to);
            return;
        }
        double e = 1 - Math.Pow(1 - p, 3);
        _sv.ScrollToVerticalOffset(_from + (_to - _from) * e);
    }
}
