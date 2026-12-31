using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AuraIsland.Services;
using AuraIsland.Ui;
using Microsoft.Win32;

namespace AuraIsland;

public partial class MainWindow : Window
{
    private enum IslandState { Off, Peek, Pill, Toast, Detail }

    private AppSettings _settings;
    private BluetoothService? _bt;
    private TrayService? _tray;
    private SettingsWindow? _settingsWindow;
    private ThemeSnapshot _theme = new();
    private WeatherData? _weather;
    private CalendarSnapshot _calendar = new();
    private readonly ObservableCollection<DeviceInfo> _connected = new();
    private List<string> _connectedIds = new();

    private IslandState _state = IslandState.Off;
    private IslandState _returnAfterToast = IslandState.Pill;
    private bool _initialized;
    private bool _isHovering;
    private bool _suppressAutoHide;
    private bool _exiting;
    private bool _disposed;
    private bool _startHidden;
    private DateTime _lastCalendarDate = DateTime.MinValue;
    private string _loadedBgPath = "";
    private DeviceInfo? _toastDevice;
    private MediaService? _media;
    private LocalStatusService? _localStatus;
    private MediaSnapshot _mediaSnap = new();
    private readonly WebVideoSubtitleService _videoSubs = new();
    private WebVideoInfo _videoInfo = new();
    private readonly List<MediaStackEntry> _stackEntries = new();
    private readonly ObservableCollection<StackItemVm> _stackItems = new();
    private readonly ObservableCollection<StackGroupVm> _stackGroups = new();
    private string _activeStackGroup = "";
    private string _stackLastCurrentKey = "\u0000";
    private VideoMiniWindow? _miniWindow;
    private string _lastVideoSubtitle = "\u0000";
    private bool _pillTwoLineState;
    // 1.2.5：岛内动态视频小窗（胶囊缩略图 + 详情卡 16:9 预览，低帧率抓帧，不录音不上传）
    private readonly DispatcherTimer _inlineVideoTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly VideoCaptureSession _inlineCapture = new();
    private WriteableBitmap? _inlineBitmap;
    private bool _inlineBusy;
    private bool _inlineHasFrame;
    private int _inlineFailStreak;
    private bool _inlinePipRelay;
    private long _inlinePipRequestTicks;
    // 自动连播/切下一首时系统媒体快照会短暂变空：给原生画中画留 2 秒宽限期，避免每次都关掉再重开导致画面丢失
    private long _browserPipEmptyAt;
    private int _browserPipEmptySeq;
    private string _inlineMediaKey = "";
    private const int InlineVideoW = 384, InlineVideoH = 216;
    private readonly DispatcherTimer _stackHintTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };
    private double _clkPos;
    private DateTime _clkWallUtc;
    private string _clkTrackKey = "";
    private bool _clkPlaying;
    private LyricsTrack? _lyrics;
    private string _lyricsKey = "";
    private string _lastLyricText = "";
    private string _lastPillLyricText = "\u0000";
    private string _lastSectionLabel = "";
    private bool _quietMode;
    private string _lastNoticeApp = "";
    private string _lastNoticeUrl = "";
    private Action? _lastNoticeAction;
    private readonly DispatcherTimer _waveTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly System.Collections.Generic.HashSet<string> _lyricsFetching = new();
    private bool _lyricsLoading;
    private string _artCacheKey = "";
    private System.Windows.Media.Imaging.BitmapImage? _artBitmap;
    private bool _vinylAnimating;
    private double _leftFrom, _leftTo, _topFrom, _topTo;
    private bool _posAnimating;
    private bool _isFirstRun;
    private bool _coexistHidden;
    private List<System.Windows.Rect> _avoidRectsPx = new();
    private DateTime _avoidScanAt = DateTime.MinValue;
    private readonly DispatcherTimer _lyricFallbackTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    // 1.2.0：拖拽摆放 / 横竖切换 / 平滑配色过渡 / 壁纸动态跟随
    private bool _isDragging;
    private bool _dragCandidate;
    private bool _dragMoved;
    private POINT _dragStartCursorPx;
    private System.Drawing.Point _dragGrabOffsetPx;
    private bool _expandUpward;
    private double _lastPillW = 360, _lastPillH = 48;
    private LinearGradientBrush? _bgGrad;
    private GradientStop? _bgGs1, _bgGs2;
    private SolidColorBrush? _borderBrush;
    private readonly DispatcherTimer _wpSyncTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private bool _wpSyncBusy;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(System.IntPtr hWnd, out RECT lpRect);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(System.IntPtr hWnd, System.IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }
    private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    private bool _suppressHoverUntilLeave;
    private double _dragWinLeftStartPx, _dragWinTopStartPx, _dragCurWDip, _dragCurHDip;
    private readonly System.Windows.Threading.DispatcherTimer _dragTickTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };

    private (double dpiX, double dpiY) GetDpiScale()
    {
        try { var d = VisualTreeHelper.GetDpi(this); return (d.DpiScaleX, d.DpiScaleY); } catch { return (1, 1); }
    }

    private static System.Windows.Forms.Screen ScreenFromDeviceOrPrimary(string? deviceName)
    {
        try
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            if (!string.IsNullOrEmpty(deviceName))
            {
                foreach (var s in screens)
                    if (string.Equals(s.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase)) return s;
            }
            return System.Windows.Forms.Screen.PrimaryScreen ?? (screens.Length > 0 ? screens[0] : null)!;
        }
        catch { return System.Windows.Forms.Screen.PrimaryScreen!; }
    }

    private System.Windows.Forms.Screen ScreenForSettings()
    {
        try
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            if (screens.Length == 0) return System.Windows.Forms.Screen.PrimaryScreen!;
            if (_settings.UseCustomPos && !string.IsNullOrEmpty(_settings.CustomScreenDevice))
                return ScreenFromDeviceOrPrimary(_settings.CustomScreenDevice);
            if (_settings.ScreenTarget == "Secondary" && screens.Length > 1) return screens[1];
            if (_settings.ScreenTarget == "Cursor")
            {
                GetCursorPos(out var pt);
                return System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
            }
            return System.Windows.Forms.Screen.PrimaryScreen ?? screens[0];
        }
        catch { return System.Windows.Forms.Screen.PrimaryScreen!; }
    }

    private readonly DispatcherTimer _autoHideTimer = new();
    private readonly DispatcherTimer _toastTimer = new();
    private readonly DispatcherTimer _collapseTimer = new();
    private readonly DispatcherTimer _weatherTimer = new();
    private readonly DispatcherTimer _toastFallbackTimer = new();
    private readonly DispatcherTimer _dateTimer = new();
    private readonly DispatcherTimer _hoverTimer = new();
    private readonly DispatcherTimer _radiusTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _mediaActionTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private double _radiusFrom, _radiusTo; private DateTime _radiusStart; private int _radiusDurMs; private bool _radiusEaseOut = true;

    public MainWindow(string[] args)
    {
        InitializeComponent();
        AppPaths.Init();
        _isFirstRun = !File.Exists(AppPaths.SettingsPath);
        _settings = SettingsService.Load();
        _coexistHidden = _settings.CoexistMode == "OnlyOther";
        _startHidden = args.Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "--hidden", StringComparison.OrdinalIgnoreCase));
        DevicesList.ItemsSource = _connected;
        StackRowList.ItemsSource = _stackItems;
        StackListList.ItemsSource = _stackItems;
        StackCompactList.ItemsSource = _stackItems;
        StackGroupRowList.ItemsSource = _stackGroups;
        StackGroupListList.ItemsSource = _stackGroups;
        StackGroupCompactList.ItemsSource = _stackGroups;
        _settings.MediaStackMaxApps = Math.Clamp(_settings.MediaStackMaxApps <= 0 ? _settings.MediaStackMax : _settings.MediaStackMaxApps, 1, 10);
        _settings.MediaStackMaxPerApp = Math.Clamp(_settings.MediaStackMaxPerApp <= 0 ? 10 : _settings.MediaStackMaxPerApp, 1, 10);
        _stackEntries.AddRange(MediaStackStore.Load(_settings.MediaStackMaxApps, _settings.MediaStackMaxPerApp));
        _videoSubs.Changed += VideoSubs_Changed;
        _inlineVideoTimer.Tick += (_, _) => _ = TickInlineVideoAsync();
        LocationChanged += (_, _) => { if (_inlinePipRelay) TryAlignPipToInline(); };
        _stackHintTimer.Tick += (_, _) => { _stackHintTimer.Stop(); StackHint.Visibility = Visibility.Collapsed; };
        RefreshStackUi(false);

        _autoHideTimer.Tick += AutoHideTimer_Tick;
        _toastTimer.Tick += ToastTimer_Tick;
        _collapseTimer.Tick += CollapseTimer_Tick;
        _weatherTimer.Tick += (_, _) => _ = RefreshWeatherAsync(false);
        _weatherTimer.Interval = TimeSpan.FromMinutes(30);
        _toastFallbackTimer.Interval = TimeSpan.FromMilliseconds(2800);
        _toastFallbackTimer.Tick += (_, _) =>
        {
            _toastFallbackTimer.Stop();
            if (_toastDevice != null && _toastDevice.Parts.Count == 0 && _state == IslandState.Toast && !_toastDevice.IsDemo)
                RefreshToastBattery("已连接 · 电量未公开");
        };
        _dateTimer.Interval = TimeSpan.FromSeconds(20);
        _dateTimer.Tick += (_, _) =>
        {
            if (DateTime.Today != _lastCalendarDate) ApplyCalendar();
            UpdatePillClockText();
            RefreshPillVisuals();
        };
        _wpSyncTimer.Tick += async (_, _) => await CheckWallpaperColorSyncAsync();
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(420);
        _hoverTimer.Tick += async (_, _) =>
        {
            _hoverTimer.Stop();
            if (!_isDragging && !_dragCandidate && !_suppressHoverUntilLeave && _isHovering && _state == IslandState.Pill && _settings.HoverExpand)
                await SetStateAsync(IslandState.Detail, true);
        };
        _dragTickTimer.Tick += (_, _) =>
        {
            if (!_isDragging || _disposed) { _dragTickTimer.Stop(); return; }
            try { GetCursorPos(out var pt); ApplyDragPositionAtCursor(pt); } catch { }
        };
        _collapseTimer.Interval = TimeSpan.FromMilliseconds(1600);
        _collapseTimer.Tick += async (_, _) =>
        {
            _collapseTimer.Stop();
            if (!_isHovering && _state == IslandState.Detail && !V14ChatBusy)
                await CollapseToPillAsync();
        };

        _radiusTimer.Tick += (_, _) =>
        {
            if (_disposed) { _radiusTimer.Stop(); return; }
            double p = Math.Clamp((DateTime.UtcNow - _radiusStart).TotalMilliseconds / Math.Max(1, _radiusDurMs), 0, 1);
            double e = _radiusEaseOut ? 1 - Math.Pow(1 - p, 3) : p * p * (3 - 2 * p);
            double r = _radiusFrom + (_radiusTo - _radiusFrom) * e;
            Island.CornerRadius = new CornerRadius(r);
            UpdateClip();
            if (_posAnimating && !_isDragging)
            {
                Left = _leftFrom + (_leftTo - _leftFrom) * e;
                Top = _topFrom + (_topTo - _topFrom) * e;
            }
            else if (_isDragging) _posAnimating = false;
            if (p >= 1) { _radiusTimer.Stop(); _posAnimating = false; }
        };
        _waveTimer.Tick += (_, _) => WaveTimer_Tick();
        _mediaActionTimer.Tick += (_, _) =>
        {
            _mediaActionTimer.Stop();
            try
            {
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(420));
                MediaActionHint.BeginAnimation(OpacityProperty, fade);
            }
            catch { }
        };
        _lyricFallbackTimer.Tick += (_, _) =>
        {
            if ((_state != IslandState.Detail && _state != IslandState.Pill) || _mediaSnap.IsEmpty) { _lyricFallbackTimer.Stop(); return; }
            UpdateMediaProgress();
            if (_state == IslandState.Detail && _mediaSnap.IsPlaying) UpdateWaveTimer();
        };
        _quietMode = _settings.QuietMode;
        _ = Task.Run(() => VolumeService.GetVolumePercent()).ContinueWith(t => Dispatcher.BeginInvoke(new Action(RefreshVolText)));
        Island.SizeChanged += (_, _) => { UpdateClip(); OnIslandSizeChangedForMini(); };
        Loaded += MainWindow_Loaded;
        Closing += (_, e) =>
        {
            if (!_exiting)
            {
                e.Cancel = true;
                _ = CollapseToPeekAsync(true);
            }
        };
        Deactivated += (_, _) =>
        {
            if (_state == IslandState.Detail && !_suppressAutoHide && !_isHovering && !_isDragging && !V14ChatBusy)
                _ = CollapseToPillAsync();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase) return;
            if (e.Key == Key.Escape)
            {
                if (_state == IslandState.Detail) _ = CollapseToPillAsync();
                else if (_state == IslandState.Toast) _ = DismissToastAsync();
            }
        };
    }

    // ================= 启动 =================
    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;
        PositionWindow();
        ApplyOrientationLayout();
        ApplyTheme();
        ApplyCalendar();
        UpdateConnectedDevices();
        var cache = WeatherService.LoadCache();
        if (cache != null) { _weather = cache; UpdateWeatherUi(); }

        if (_settings.AutoStart != AutostartService.IsEnabled()) AutostartService.SetEnabled(_settings.AutoStart);
        SettingsService.Save(_settings);
        ScreenUsageService.Shared.SetEnabled(_settings.EnableScreenUsage, Dispatcher);
        UpdateVersionUi();
        UpdateAutoHideLabel();

        _tray = new TrayService
        {
            OnShow = () => Dispatcher.BeginInvoke(new Action(() => _ = TrayShowAsync())),
            OnPeek = () => Dispatcher.BeginInvoke(new Action(() => _ = CollapseToPeekAsync(true))),
            OnSetEnabled = en => Dispatcher.BeginInvoke(new Action(() => SetEnabled(en, true))),
            OnSetAutoHide = m => Dispatcher.BeginInvoke(new Action(() => SetAutoHide(m))),
            OnSetAutoStart = b => Dispatcher.BeginInvoke(new Action(() => SetAutoStart(b))),
            OnSettings = () => Dispatcher.BeginInvoke(new Action(() => OpenSettings())),
            OnCheckUpdate = () => Dispatcher.BeginInvoke(new Action(() => OpenSettings("update"))),
            OnExit = () => Dispatcher.BeginInvoke(new Action(ExitApp))
        };
        _tray.Init();
        _tray.RefreshState(_settings.Enabled, _settings.AutoHideMinutes, AutostartService.IsEnabled());

        _bt = new BluetoothService(Dispatcher);
        _bt.DevicesChanged += Bt_DevicesChanged;
        _bt.DeviceConnected += Bt_DeviceConnected;
        _bt.DeviceDisconnected += Bt_DeviceDisconnected;

        UpdateConnectedDevices();
        _ = StartBluetoothAsync();
        _media = new MediaService(Dispatcher);
        _media.Updated += Media_Updated;
        _ = _media.StartAsync();
        _media.SetEnabled(_settings.ShowMedia);

        // 仅保留启动器所需的本机在线状态检测；微信 / QQ 通知监听与消息接收接口已移除。
        _localStatus = new LocalStatusService();
        _localStatus.Start(_settings.NotifyPort);
        InitV14Features();


        _dateTimer.Start();
        _inlineVideoTimer.Start();
        _weatherTimer.Start();
        _wpSyncTimer.Start();
        _ = RefreshWeatherAsync(false);

        if (_settings.AutoDetectWe) await AutoDetectWeOnStartupAsync();
        _ = RefreshLiveTagBaselineAsync();
        if (_settings.UpdateCheckMode != "Manual")
            _ = CheckUpdatesOnStartupAsync();

        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;

        if (!_settings.Enabled || _coexistHidden)
        {
            SetStateImmediate(IslandState.Off);
            return;
        }
        if (_startHidden)
        {
            SetStateImmediate(IslandState.Peek);
        }
        else if (_settings.StartAnimation)
        {
            SetStateImmediate(IslandState.Peek);
            await Task.Delay(380);
            if (_state == IslandState.Peek && _settings.Enabled) await SetStateAsync(IslandState.Pill, true);
        }
        else
        {
            SetStateImmediate(IslandState.Pill);
            ScheduleAutoHide();
        }
    }

    private async Task StartBluetoothAsync()
    {
        try
        {
            if (_bt == null) return;
            await _bt.StartAsync();
            if (!_settings.Enabled) _bt.SetEnabled(false);
            Bt_DevicesChanged();
        }
        catch (Exception ex) { Log.Write("蓝牙启动失败: " + ex.Message); }
    }

    private (double Left, double Top) ComputeWindowPosFor(IslandState s, bool includeAvoid = true)
    {
        var (dpiX, dpiY) = GetDpiScale();
        if (dpiX <= 0) dpiX = 1;
        if (dpiY <= 0) dpiY = 1;

        var scr = ScreenForSettings();
        var waPx = scr.WorkingArea;
        double waL = waPx.Left / dpiX, waT = waPx.Top / dpiY, waW = waPx.Width / dpiX, waH = waPx.Height / dpiY;

        var m = MetricsFor(s);
        var pillM = MetricsFor(IslandState.Pill);
        double mW = s == IslandState.Peek ? (IsVertical() ? 8 : 96) : m.W;
        double mH = s == IslandState.Peek ? (IsVertical() ? 88 : 8) : m.H;

        double centerX;
        double pillTop; // IslandHost 上沿在屏幕中的 DIP 坐标（胶囊态对应的顶部位置）
        if (_settings.UseCustomPos)
        {
            centerX = waL + _settings.CustomOffsetFromLeft;
            pillTop = waT + _settings.CustomOffsetFromTop;
        }
        else
        {
            centerX = _settings.IslandPosition switch
            {
                "Left" => waL + 14 + mW / 2,
                "LeftQuarter" => waL + waW * 0.25,
                "RightQuarter" => waL + waW * 0.75,
                "Right" => waL + waW - 14 - mW / 2,
                _ => waL + waW * 0.5
            } + _settings.OffsetX;
            pillTop = waT + _settings.OffsetY;
        }

        // 靠近屏幕底部（下方放不下详情卡）且上方空间足够时，自动向上展开，底部对齐不越界
        bool isExpandedKind = s == IslandState.Detail || s == IslandState.Toast;
        double bottomIfDown = pillTop + 14 + mH;
        double topIfUp = pillTop + pillM.H - mH;
        _expandUpward = isExpandedKind && (bottomIfDown > waT + waH - 8) && (topIfUp >= waT + 4);

        double targetTop;
        if (s == IslandState.Pill)
            targetTop = pillTop;
        else if (s == IslandState.Peek)
            targetTop = pillTop + (pillM.H - mH) / 2; // 围绕胶囊中心收束为细线，不跳动
        else
            targetTop = _expandUpward ? (pillTop + pillM.H - mH) : pillTop;

        // 横向目标位置（IslandHost 水平居中于窗口，中心点 = Left + Width/2）
        double winLeft = centerX - Width / 2;
        double winTop = targetTop - 14;

        // 自动共存避让：仅针对顶部档位且非自定义拖拽位置；用户手动摆放时不和鼠标抢位置
        if (includeAvoid && !_isDragging && !_settings.UseCustomPos && _settings.CoexistMode == "Auto" && _settings.AvoidOtherIslands && (pillTop - waT) < 80)
        {
            if ((DateTime.UtcNow - _avoidScanAt).TotalSeconds > 15)
            {
                _avoidScanAt = DateTime.UtcNow;
                _ = Task.Run(() =>
                {
                    var r = CoexistenceService.GetOccupiedRectsPx();
                    Dispatcher.BeginInvoke(new Action(() => { _avoidRectsPx = r; if (!_isHovering && !_isDragging) PositionWindowSmooth(); }));
                });
            }
            double islLeftPx = (winLeft + Width / 2 - mW / 2) * dpiX;
            double islTopPx = (winTop + 14) * dpiY;
            double islW = mW * dpiX, islH = Math.Max(8, mH) * dpiY;
            double shiftPx = 0;
            foreach (var r in _avoidRectsPx)
            {
                double overlapL = Math.Max(islLeftPx + shiftPx, r.Left);
                double overlapR = Math.Min(islLeftPx + islW + shiftPx, r.Right);
                double overlapT = Math.Max(islTopPx, r.Top);
                double overlapB = Math.Min(islTopPx + islH, r.Bottom);
                if (overlapR > overlapL + 1 && overlapB > overlapT + 1)
                {
                    double pushRight = r.Right - (islLeftPx + shiftPx) + 10;
                    double pushLeft = (islLeftPx + islW + shiftPx) - r.Left + 10;
                    double candRight = islLeftPx + shiftPx + pushRight;
                    double candLeft = islLeftPx + shiftPx - pushLeft;
                    bool rightOk = candRight <= waPx.Right - 8;
                    bool leftOk = candLeft >= waPx.Left + 8;
                    if (rightOk && (!leftOk || pushRight <= pushLeft + 40)) shiftPx += pushRight;
                    else if (leftOk) shiftPx -= pushLeft;
                }
            }
            winLeft += shiftPx / dpiX;
        }

        // 硬边界保护：保证灵动岛本体（不是 640 宽透明窗）永远完整落在当前屏幕工作区内
        double halfBody = mW / 2;
        double minCenter = waL + 6 + halfBody;
        double maxCenter = waL + waW - 6 - halfBody;
        if (maxCenter < minCenter) maxCenter = minCenter;
        double actualCenter = Math.Clamp(centerX, minCenter, maxCenter);
        if (!includeAvoid || _isDragging || _settings.UseCustomPos || Math.Abs(actualCenter - centerX) > 0.5)
            winLeft = actualCenter - Width / 2;
        else
        {
            // 避让逻辑后再次确认不越界
            double bodyLeft = winLeft + Width / 2 - halfBody;
            double clampedLeft = Math.Clamp(bodyLeft, waL + 6, Math.Max(waL + 6, waL + waW - 6 - mW));
            winLeft += clampedLeft - bodyLeft;
        }

        double minWinTop = waT + 4 - 14;
        double maxWinTop = waT + waH - 6 - 14 - mH;
        if (maxWinTop < minWinTop) maxWinTop = minWinTop;
        winTop = Math.Clamp(winTop, minWinTop, maxWinTop);

        return (Math.Round(winLeft, 1), Math.Round(winTop, 1));
    }

    private void PositionWindow()
    {
        try
        {
            var p = ComputeWindowPosFor(_state == IslandState.Off ? IslandState.Pill : _state, includeAvoid: true);
            Left = p.Left; Top = p.Top;
            _leftFrom = _leftTo = Left; _topFrom = _topTo = Top;
        }
        catch { }
    }

    private void PositionWindowSmooth()
    {
        if (_isDragging) return;
        try
        {
            var p = ComputeWindowPosFor(_state == IslandState.Off ? IslandState.Pill : _state, includeAvoid: true);
            BeginLeftTopAnim(p.Left, p.Top, 280);
        }
        catch { }
    }

    private void BeginLeftTopAnim(double toLeft, double toTop, int durHintMs)
    {
        if (_isDragging) return;
        _leftFrom = Left; _leftTo = toLeft;
        _topFrom = Top; _topTo = toTop;
        _posAnimating = true;
        _radiusFrom = Island.CornerRadius.TopLeft; _radiusTo = Island.CornerRadius.TopLeft;
        _radiusStart = DateTime.UtcNow; _radiusDurMs = Math.Max(1, durHintMs); _radiusEaseOut = true;
        _radiusTimer.Stop(); _radiusTimer.Start();
    }

    private void UpdateClip()
    {
        try
        {
            double w = Island.ActualWidth, h = Island.ActualHeight;
            if (w <= 0 || h <= 0) return;
            double r = Math.Min(Math.Min(Island.CornerRadius.TopLeft, Island.CornerRadius.TopRight), Math.Min(w, h) / 2);
            if (r <= 0.01 && _state == IslandState.Pill && !IsVertical()) r = Math.Min(w, h) / 2;
            Island.Clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
            double gr = Math.Max(0, r - 0.5);
            GlassRim.CornerRadius = new CornerRadius(gr, gr, gr, gr);
        }
        catch { }
    }

    // ================= 主题 / 背景 =================
    private static readonly TimeSpan ThemeAnimDur = TimeSpan.FromMilliseconds(620);

    private void ApplyTheme(bool animate = false)
    {
        _theme = ThemeService.Build(_settings);
        SetBrush("TextPrimaryBrush", _theme.Primary, animate);
        SetBrush("TextSecondaryBrush", _theme.Secondary, animate);
        SetBrush("TextTertiaryBrush", _theme.Tertiary, animate);
        SetBrush("AccentBrush", _theme.Accent, animate);
        SetBrush("AccentSoftBrush", _theme.AccentSoft, animate);
        SetBrush("ChipBrush", _theme.ChipBg, animate);
        SetBrush("DividerBrush", _theme.Divider, animate);
        SetBrush("BorderSoftBrush", _theme.Border, animate);
        SetBrush("CardIconBrush", _theme.UseLightText ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0C, 0x00, 0x00, 0x00), animate);
        SetBrush("AccentForegroundBrush", ImageService.Luminance(_theme.Accent) > 0.58 ? Color.FromRgb(0x0F, 0x12, 0x1A) : Colors.White, animate);
        SetBrush("PeekBrush", Color.FromArgb(0xD8, _theme.Accent.R, _theme.Accent.G, _theme.Accent.B), animate);

        PillWeatherGlyph.Dark = _theme.UseLightText;
        PillVWeatherGlyph.Dark = _theme.UseLightText;
        DetailWeatherGlyph.Dark = _theme.UseLightText;
        IslandShadow.Opacity = _theme.UseLightText ? 0.48 : 0.24;
        Sheen.Opacity = _settings.LiquidGlass ? (_theme.UseLightText ? 1.0 : 0.25) : 0;
        DetailWave.SetResourceReference(MediaWave.BarBrushProperty, "AccentBrush");
        PillWave.SetResourceReference(MediaWave.BarBrushProperty, "AccentBrush");
        PillVWave.SetResourceReference(MediaWave.BarBrushProperty, "AccentBrush");
        GlassRim.Visibility = _settings.LiquidGlass && _state != IslandState.Peek && _state != IslandState.Off ? Visibility.Visible : Visibility.Collapsed;

        if (animate && _borderBrush != null)
        {
            _borderBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(_borderBrush.Color, _theme.Border, ThemeAnimDur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        }
        else
        {
            _borderBrush = new SolidColorBrush(_theme.Border);
            Island.BorderBrush = _borderBrush;
        }

        _loadedBgPath = "";
        if (_state != IslandState.Off && _state != IslandState.Peek)
        {
            ApplyBackgroundVisuals(animate);
        }
        if (_state == IslandState.Peek) PeekBar.Background = (Brush)Resources["PeekBrush"];
        if (_state == IslandState.Detail) UpdateDetailHeightIfOpen();
        ApplyMediaChoiceStates();
        if (_v14Ready) ApplyV14Settings();
    }

    private void SetBrush(string key, Color color, bool animate = false)
    {
        if (animate && Resources[key] is SolidColorBrush existing && !existing.IsFrozen)
        {
            var cur = existing.Color;
            existing.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(cur, color, ThemeAnimDur)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            });
            return;
        }
        // 保留可动画的非冻结画刷实例，后续配色切换直接做颜色插值过渡
        Resources[key] = new SolidColorBrush(color);
    }

    private void ApplyBackgroundVisuals(bool animate = false)
    {
        if (_state != IslandState.Detail && (_liveMiniActive || LiveMiniFrame.Visibility == Visibility.Visible))
        {
            ApplyMiniBandLayout(0);
            BgScrim.Visibility = Visibility.Visible;
        }
        if (TryShowLiveWallpaperBackground()) return;
        if (_theme.HasImage)
        {
            if (_loadedBgPath != _theme.ImagePath)
            {
                var bmp = ImageService.LoadBitmap(_theme.ImagePath, 1000);
                if (bmp != null)
                {
                    BgImage.Source = bmp;
                    _loadedBgPath = _theme.ImagePath;
                }
                else
                {
                    _loadedBgPath = "";
                }
            }
            if (_loadedBgPath != "")
            {
                // v1.4.1：壁纸静态预览（WE 未运行/暂停时的备用画面）在展开态同样走「1:1 等效小壁纸」，
                // 与实时小壁纸同构图：整幅壁纸按真实比例缩到岛宽贴顶，不再整岛裁切铺满（偏大）或铺糊底（浆糊）。
                double previewBandH = 0;
                double awP = BgImageLayer.ActualWidth > 10 ? BgImageLayer.ActualWidth : (Island.ActualWidth > 10 ? Island.ActualWidth - 2 : 522);
                double ahP = Island.ActualHeight > 10 ? Island.ActualHeight : 520;
                BitmapSource? prevBmp = BgImage.Source as BitmapSource;
                if (_v14Ready && _settings.FollowWallpaper && !_settings.UseCustomImage
                    && prevBmp != null && prevBmp.PixelWidth > 0 && prevBmp.PixelHeight > 0)
                {
                    previewBandH = ComputeMiniBandHeight(_settings.LiveWallpaperFit, awP, ahP, (double)prevBmp.PixelWidth / prevBmp.PixelHeight);
                }
                if (previewBandH > 0 && prevBmp != null)
                {
                    double bandW = previewBandH * ((double)prevBmp.PixelWidth / prevBmp.PixelHeight);
                    BgImage.Margin = new Thickness(0);
                    BgImage.Stretch = Stretch.Uniform;
                    BgImage.HorizontalAlignment = HorizontalAlignment.Center;
                    BgImage.VerticalAlignment = VerticalAlignment.Top;
                    BgImage.Width = bandW;
                    BgImage.Height = previewBandH;
                    BgImage.Effect = _theme.ImageBlur > 0.5 ? new BlurEffect { Radius = _theme.ImageBlur, KernelType = KernelType.Gaussian } : null;
                    BgImageLayer.Visibility = Visibility.Visible;
                    BgImage.Visibility = Visibility.Visible;
                    BgImage.Opacity = 1;
                    if (BgLiveImage != null) BgLiveImage.Visibility = Visibility.Collapsed;
                    ApplyMiniBandLayout(previewBandH);
                    ApplyMiniChrome(previewBandH, awP, ahP);
                    return;
                }
                ApplyMiniBandLayout(0);
                BgScrim.Visibility = Visibility.Visible;
                BgImage.Margin = new Thickness(0);
                BgImage.Stretch = Stretch.UniformToFill;
                BgImage.HorizontalAlignment = HorizontalAlignment.Stretch;
                BgImage.VerticalAlignment = VerticalAlignment.Center;
                BgImage.Width = double.NaN;
                BgImage.Height = double.NaN;
                BgImage.Effect = _theme.ImageBlur > 0.5 ? new BlurEffect { Radius = _theme.ImageBlur, KernelType = KernelType.Gaussian } : null;
                bool iosCapsule = IsIosCapsuleMode();
                BgImageLayer.Visibility = Visibility.Visible;
                BgImage.Visibility = Visibility.Visible;
                BgImage.Opacity = iosCapsule ? 0.26 : 1;
                if (BgLiveImage != null) BgLiveImage.Visibility = Visibility.Collapsed;
                if (iosCapsule)
                {
                    ApplyIosCapsuleChrome();
                    ApplyIosCapsuleExtras();
                }
                else
                {
                    ApplyIosCapsuleExtras();
                    BgFallback.Visibility = Visibility.Collapsed;
                    var scrim = new SolidColorBrush(_theme.Scrim);
                    BgScrim.Background = scrim;
                    if (animate)
                    {
                        scrim.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(BgScrim.Background is SolidColorBrush sb ? sb.Color : _theme.Scrim, _theme.Scrim, ThemeAnimDur));
                        BgScrim.BeginAnimation(OpacityProperty, new DoubleAnimation(BgScrim.Opacity, _theme.ScrimOpacity, ThemeAnimDur));
                    }
                    else BgScrim.Opacity = _theme.ScrimOpacity;
                }
                return;
            }
        }
        // 渐变回退（使用持久 GradientStop 实现颜色平滑过渡，不闪烁）
        ApplyIosCapsuleExtras();
        if (_state != IslandState.Detail && BgLiveImage != null && BgLiveImage.Opacity < 0.99) BgLiveImage.Opacity = 1;
        if (BgScrim.Visibility != Visibility.Visible) BgScrim.Visibility = Visibility.Visible;
        if (_bgGrad == null || _bgGs1 == null || _bgGs2 == null)
        {
            _bgGs1 = new GradientStop(_theme.BgTop, 0);
            _bgGs2 = new GradientStop(_theme.BgBottom, 1);
            _bgGrad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.65, 1) };
            _bgGrad.GradientStops.Add(_bgGs1);
            _bgGrad.GradientStops.Add(_bgGs2);
            BgFallback.Background = _bgGrad;
        }
        // 1:1 小壁纸窗可能把玻璃底写进 BgFallback.Background，这里每次回落到渐变底时都还原
        BgFallback.Background = _bgGrad;
        if (animate)
        {
            var ea = new CubicEase { EasingMode = EasingMode.EaseInOut };
            _bgGs1.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(_bgGs1.Color, _theme.BgTop, ThemeAnimDur) { EasingFunction = ea });
            _bgGs2.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(_bgGs2.Color, _theme.BgBottom, ThemeAnimDur) { EasingFunction = ea });
            BgFallback.BeginAnimation(OpacityProperty, new DoubleAnimation(BgFallback.Opacity, Math.Clamp(_theme.BgOpacity, 0.5, 1), ThemeAnimDur) { EasingFunction = ea });
            GlowStop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(GlowStop.Color, Color.FromArgb(_theme.UseLightText ? (byte)0x44 : (byte)0x2A, _theme.Accent.R, _theme.Accent.G, _theme.Accent.B), ThemeAnimDur));
        }
        else
        {
            _bgGs1.Color = _theme.BgTop;
            _bgGs2.Color = _theme.BgBottom;
            BgFallback.Opacity = Math.Clamp(_theme.BgOpacity, 0.5, 1);
            GlowStop.Color = Color.FromArgb(_theme.UseLightText ? (byte)0x44 : (byte)0x2A, _theme.Accent.R, _theme.Accent.G, _theme.Accent.B);
        }
        BgFallback.Visibility = Visibility.Visible;
        BgImageLayer.Visibility = Visibility.Collapsed;
        if (_v14Ready) ApplyMiniBandLayout(0);
    }

    private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            Dispatcher.BeginInvoke(new Action(() => { if (_settings.ThemeMode == "Auto") ApplyTheme(animate: true); }));
        if (e.Category == UserPreferenceCategory.VisualStyle)
            Dispatcher.BeginInvoke(new Action(() => _ = RefreshLiveTagBaselineAsync()));
    }

    // ================= 状态机与动画 =================
    private bool IsVertical() => string.Equals(_settings.Orientation, "Vertical", StringComparison.OrdinalIgnoreCase);

    private (double W, double H, double R) MetricsFor(IslandState s)
    {
        return s switch
        {
            IslandState.Peek => IsVertical() ? (8, 88, 4) : (96, 8, 4),
            IslandState.Toast => (482, _toastIsStudyEncouragement ? 154 : 116, 28),
            IslandState.Detail => (524, DetailHeight(_connected.Count), 30),
            _ => PillMetrics()
        };
    }

    private (double W, double H, double R) PillMetrics()
    {
        if (IsVertical())
        {
            PillVStack.Measure(new Size(58, double.PositiveInfinity));
            double vh = Math.Clamp(Math.Ceiling(PillVStack.DesiredSize.Height) + 20, 136, 268);
            PillLayer.Height = vh;
            return (66, vh, 33);
        }
        PillLayer.Height = 46;
        if (!_settings.ShowLyrics)
        {
            double targetTrackMax = _settings.PillCompact ? 112 : 160;
            if (Math.Abs(PillTrack.MaxWidth - targetTrackMax) > 0.5) PillTrack.MaxWidth = targetTrackMax;
        }
        PillHGrid.Margin = _settings.PillCompact ? new Thickness(13, 0, 12, 0) : new Thickness(18, 0, 16, 0);
        // 先确保当前胶囊内容可见性已按当前媒体/天气/设备状态刷新，再按内容测量自适应宽度
        if (_v14Ready) ApplyPillV14Extras();
        PillHGrid.Measure(new Size(double.PositiveInfinity, 46));
        double w = Math.Ceiling(PillHGrid.DesiredSize.Width);
        double minW = _settings.PillCompact ? 172 : 260;
        double maxW = _settings.PillCompact ? 500 : 540;
        return (Math.Clamp(w, minW, maxW), 48, 24);
    }

    private void ApplyOrientationLayout()
    {
        bool vert = IsVertical();
        if (!vert) PillLayer.Height = 46;
        PillHGrid.Visibility = vert ? Visibility.Collapsed : Visibility.Visible;
        PillVStack.Visibility = vert ? Visibility.Visible : Visibility.Collapsed;
        BtnOrientationToggle.Content = vert ? "横放" : "竖放";

        bool showWeather = _settings.ShowWeather;
        PillVWeatherStack.Visibility = showWeather ? Visibility.Visible : Visibility.Collapsed;
        PillVTemp.Text = PillTemp.Text;
        PillVWeatherGlyph.Code = PillWeatherGlyph.Code;
        PillVWeatherGlyph.Dark = _theme.UseLightText;

        bool media = _settings.ShowMedia && !_mediaSnap.IsEmpty;
        PillVMediaStack.Visibility = vert && media ? Visibility.Visible : Visibility.Collapsed;
        PillVDateStack.Visibility = vert && !media ? Visibility.Visible : Visibility.Collapsed;
        PillVDivider.Visibility = showWeather && true ? Visibility.Visible : Visibility.Collapsed;
        PillVDivider.Margin = media ? new Thickness(0, 6, 0, 6) : new Thickness(0, 6, 0, 4);

        PillVDateText.Text = DateTime.Now.ToString("M/dd");
        PillVFestText.Text = _calendar.FestivalToday ?? "";
        PillVFestText.Visibility = string.IsNullOrWhiteSpace(_calendar.FestivalToday) ? Visibility.Collapsed : Visibility.Visible;
        PillVArtInner.Background = PillArtBorder.Background;
        ApplyPillVideoThumbState();
        ApplyPillLyricStyle();

        // 竖向蓝牙小点文案：连接数或电量
        if (_connected.Count == 0)
        {
            PillVDeviceText.Text = "";
            PillVDeviceDot.Margin = new Thickness(0);
            PillVDeviceDot.Opacity = 0.4;
        }
        else
        {
            var b = _connected[0].HeadlineBattery;
            PillVDeviceText.Text = !string.IsNullOrWhiteSpace(b) && b != "未连接" && b.Length <= 5 ? b : _connected.Count.ToString();
            PillVDeviceDot.Margin = new Thickness(0, 0, 4, 0);
            PillVDeviceDot.Opacity = 1;
        }

        if (vert && PeekBar.Visibility == Visibility.Visible)
        {
            PeekBar.Width = 6; PeekBar.Height = 82; PeekBar.CornerRadius = new CornerRadius(3);
        }
        else
        {
            PeekBar.Width = 86; PeekBar.Height = 6; PeekBar.CornerRadius = new CornerRadius(3);
        }
        if (_v14Ready) ApplyPillV14Extras();
    }

    private void RefreshPillVisuals()
    {
        try
        {
            ApplyOrientationLayout();
            if (_state != IslandState.Pill || !_settings.Enabled) return;
            var m = MetricsFor(IslandState.Pill);
            if (Math.Abs(m.W - _lastPillW) < 1.5 && Math.Abs(m.H - _lastPillH) < 1.5) return;
            _lastPillW = m.W; _lastPillH = m.H;
            _ = SetStateAsync(IslandState.Pill, true);
        }
        catch { }
    }

    private double DetailHeight(int deviceCount)
        => _v14Ready ? DetailHeightV14() : Math.Max(314, deviceCount * 74);

    private void UpdateDetailHeightIfOpen()
    {
        if (_state != IslandState.Detail) return;
        var m = MetricsFor(IslandState.Detail);
        CancelSizeAnimations();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(240);
        Island.BeginAnimation(WidthProperty, new DoubleAnimation(m.W, dur) { EasingFunction = ease });
        Island.BeginAnimation(HeightProperty, new DoubleAnimation(m.H, dur) { EasingFunction = ease });
    }

    private void CancelSizeAnimations()
    {
        double cw = Island.ActualWidth > 0 ? Island.ActualWidth : Island.Width;
        double ch = Island.ActualHeight > 0 ? Island.ActualHeight : Island.Height;
        Island.BeginAnimation(WidthProperty, null);
        Island.BeginAnimation(HeightProperty, null);
        _radiusTimer.Stop();
        Island.Width = cw;
        Island.Height = ch;
        IslandHost.BeginAnimation(OpacityProperty, null);
        IslandHost.Opacity = 1;
        IslandTranslate.BeginAnimation(TranslateTransform.YProperty, null);
        IslandTranslate.Y = 0;
        PeekBar.BeginAnimation(OpacityProperty, null);
    }

    private Border? LayerFor(IslandState s) => s switch
    {
        IslandState.Pill => null,
        IslandState.Toast => null,
        IslandState.Detail => null,
        _ => null
    };

    private FrameworkElement? ContentLayerFor(IslandState s) => s switch
    {
        IslandState.Pill => PillLayer,
        IslandState.Toast => ToastLayer,
        IslandState.Detail => DetailLayer,
        _ => null
    };

    private void PrepareChromeFor(IslandState s)
    {
        GlowStop.Color = Color.FromArgb(_theme.UseLightText ? (byte)0x2A : (byte)0x16, _theme.Accent.R, _theme.Accent.G, _theme.Accent.B);
        if (s == IslandState.Peek)
        {
            PeekBar.Width = IsVertical() ? 6 : 86;
            PeekBar.Height = IsVertical() ? 82 : 6;
            PeekBar.CornerRadius = new CornerRadius(3);
            BgImageLayer.Visibility = Visibility.Collapsed;
            BgFallback.Visibility = Visibility.Collapsed;
            BgGlow.Visibility = Visibility.Collapsed;
            Sheen.Visibility = Visibility.Collapsed;
            GlassRim.Visibility = Visibility.Collapsed;
            Island.BorderThickness = new Thickness(0);
            Island.Background = Brushes.Transparent;
            PeekBar.Background = (Brush)Resources["PeekBrush"];
            UpdateWaveTimer();
            UpdateVinylAnimation();
        }
        else
        {
            BgGlow.Visibility = _settings.LiquidGlass ? Visibility.Visible : Visibility.Collapsed;
            Sheen.Visibility = _settings.LiquidGlass ? Visibility.Visible : Visibility.Collapsed;
            GlassRim.Visibility = _settings.LiquidGlass ? Visibility.Visible : Visibility.Collapsed;
            Island.BorderThickness = new Thickness(1);
            Island.Background = Brushes.Transparent;
            ApplyBackgroundVisuals();
        }
    }

    private void ShowLayerForState(IslandState s, bool resetOpacity)
    {
        PillLayer.Visibility = s == IslandState.Pill ? Visibility.Visible : Visibility.Collapsed;
        ToastLayer.Visibility = s == IslandState.Toast ? Visibility.Visible : Visibility.Collapsed;
        ToastBackdrop.Visibility = s == IslandState.Toast ? Visibility.Visible : Visibility.Collapsed;
        if (s == IslandState.Toast) ApplyToastContrastPalette();
        DetailLayer.Visibility = s == IslandState.Detail ? Visibility.Visible : Visibility.Collapsed;
        PeekBar.Visibility = s == IslandState.Peek ? Visibility.Visible : Visibility.Collapsed;
        ToastProgress.Visibility = s == IslandState.Toast ? Visibility.Visible : Visibility.Collapsed;
        if (resetOpacity)
        {
            if (PillLayer.Visibility == Visibility.Visible) PillLayer.Opacity = 0;
            if (ToastLayer.Visibility == Visibility.Visible) ToastLayer.Opacity = 0;
            if (DetailLayer.Visibility == Visibility.Visible) DetailLayer.Opacity = 0;
            PeekBar.Opacity = 0;
        }
        if (s == IslandState.Peek && !resetOpacity) PeekBar.Opacity = 1;
        if (_v14Ready) { try { V14OnLayerShown(s); } catch (Exception exV14) { try { Log.Write("V14OnLayerShown 异常: " + exV14.Message); } catch { } } }
    }

    private void AnimateLayerIn(FrameworkElement layer, int delayMs)
    {
        layer.Opacity = 0;
        var tr = new TranslateTransform(0, 5);
        layer.RenderTransform = tr;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        layer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            EasingFunction = ease
        });
        tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5, 0, TimeSpan.FromMilliseconds(300))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            EasingFunction = ease
        });
    }

    private async Task SetStateAsync(IslandState next, bool animated = true)
    {
        if (_disposed) return;
        if (!_settings.Enabled && next != IslandState.Off) return;
        if (next == IslandState.Off) { SetStateImmediate(IslandState.Off); return; }
        if (_state == next && next != IslandState.Pill) return;
        if (_state == next && next == IslandState.Pill && !animated) { ScheduleAutoHide(); return; }
        if (!animated || !IsVisible)
        {
            SetStateImmediate(next);
            if (next == IslandState.Pill) ScheduleAutoHide();
            return;
        }
        if (next != IslandState.Toast) StopToastTimers();
        if (next != IslandState.Detail) _collapseTimer.Stop();
        _hoverTimer.Stop();

        var from = _state;
        bool wasPeek = from == IslandState.Peek;
        CancelSizeAnimations();
        if (!IsVisible) Show();
        PrepareChromeFor(next);
        _state = next;
        if (next != IslandState.Detail) SyncPipRelayLifetime("灵动岛收起");
        ShowLayerForState(next, true);
        _media?.SetVisible(next == IslandState.Detail);
        _bt?.SetVisible(next == IslandState.Detail);
        UpdateWaveTimer();
        UpdateVinylAnimation();
        var m = MetricsFor(next);
        if (next == IslandState.Pill) { _lastPillW = m.W; _lastPillH = m.H; }
        var targetPos = ComputeWindowPosFor(next, includeAvoid: true);
        BeginLeftTopAnim(targetPos.Left, targetPos.Top, durHintMs: next == IslandState.Pill ? 340 : 320);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        int dur = wasPeek && next == IslandState.Pill ? 420 : 340;
        var ts = TimeSpan.FromMilliseconds(dur);
        Island.BeginAnimation(WidthProperty, new DoubleAnimation(m.W, ts) { EasingFunction = ease });
        Island.BeginAnimation(HeightProperty, new DoubleAnimation(m.H, ts) { EasingFunction = ease });
        AnimateRadius(m.R, ts, true);
        if (wasPeek)
        {
            IslandHost.Opacity = 0.55;
            IslandHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(300)));
        }
        var content = ContentLayerFor(next);
        if (content != null) AnimateLayerIn(content, wasPeek ? 100 : 25);
        else if (next == IslandState.Peek) PeekBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));

        if (next == IslandState.Pill) ScheduleAutoHide();
        await Task.CompletedTask;
    }

    private void AnimateRadius(double to, TimeSpan dur, bool easeOut)
    {
        double cur = Island.CornerRadius.TopLeft;
        _radiusFrom = cur; _radiusTo = to; _radiusStart = DateTime.UtcNow; _radiusDurMs = (int)dur.TotalMilliseconds; _radiusEaseOut = easeOut;
        _radiusTimer.Stop(); _radiusTimer.Start();
    }

    private void SetStateImmediate(IslandState next)
    {
        CancelSizeAnimations();
        _state = next;
        if (_v14Ready) { try { V14OnLayerShown(next); } catch (Exception exV14) { try { Log.Write("V14OnLayerShown(next) 异常: " + exV14.Message); } catch { } } }
        if (next != IslandState.Detail) SyncPipRelayLifetime("灵动岛收起");
        if (next == IslandState.Off)
        {
            _autoHideTimer.Stop();
            _toastTimer.Stop();
            _collapseTimer.Stop();
            _hoverTimer.Stop();
            _lyricFallbackTimer.Stop();
            _waveTimer.Stop();
            StopVinylAnim();
            StopToastTimers();
            _media?.SetVisible(false);
            _bt?.SetVisible(false);
            Hide();
            return;
        }
        if (!IsVisible) Show();
        var mp = ComputeWindowPosFor(next, includeAvoid: true);
        Left = mp.Left; Top = mp.Top;
        PrepareChromeFor(next);
        ShowLayerForState(next, false);
        _media?.SetVisible(next == IslandState.Detail);
        _bt?.SetVisible(next == IslandState.Detail);
        var m = MetricsFor(next);
        if (next == IslandState.Pill) { _lastPillW = m.W; _lastPillH = m.H; }
        Island.Width = m.W;
        Island.Height = m.H;
        Island.CornerRadius = new CornerRadius(m.R);
        IslandHost.Opacity = 1;
        IslandTranslate.Y = 0;
        var content = ContentLayerFor(next);
        if (content != null) content.Opacity = 1;
        if (next == IslandState.Peek) PeekBar.Opacity = 1;
        UpdateClip();
        UpdateWaveTimer();
        UpdateVinylAnimation();
        if (next == IslandState.Pill) ScheduleAutoHide();
    }

    private async Task CollapseToPeekAsync(bool animated)
    {
        if (_state is IslandState.Peek or IslandState.Off || !_settings.Enabled) return;
        StopToastTimers();
        _autoHideTimer.Stop();
        _collapseTimer.Stop();
        _hoverTimer.Stop();
        if (!animated)
        {
            SetStateImmediate(IslandState.Peek);
            return;
        }
        var from = _state;
        _state = IslandState.Peek;
        CancelSizeAnimations();
        var content = ContentLayerFor(from);
        if (content != null)
            content.BeginAnimation(OpacityProperty, new DoubleAnimation(content.Opacity, 0, TimeSpan.FromMilliseconds(110)));
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var ts = TimeSpan.FromMilliseconds(260);
        var pp = ComputeWindowPosFor(IslandState.Peek, includeAvoid: false);
        BeginLeftTopAnim(pp.Left, pp.Top, 260);
        var mp = MetricsFor(IslandState.Peek);
        PeekBar.Width = IsVertical() ? 6 : 86;
        PeekBar.Height = IsVertical() ? 82 : 6;
        Island.BeginAnimation(WidthProperty, new DoubleAnimation(mp.W, ts) { EasingFunction = ease });
        Island.BeginAnimation(HeightProperty, new DoubleAnimation(mp.H, ts) { EasingFunction = ease });
        AnimateRadius(mp.R, ts, false);
        UpdateWaveTimer();
        UpdateVinylAnimation();
        _media?.SetVisible(false);
        _bt?.SetVisible(false);
        await Task.Delay(250);
        if (_state != IslandState.Peek) return;
        SetStateImmediate(IslandState.Peek);
    }

    private async Task CollapseToPillAsync()
    {
        if (_state is IslandState.Peek or IslandState.Off or IslandState.Pill) return;
        StopToastTimers();
        await SetStateAsync(IslandState.Pill, true);
    }

    private async Task DismissToastAsync()
    {
        if (_state != IslandState.Toast) return;
        StopToastTimers();
        var target = _returnAfterToast;
        _returnAfterToast = IslandState.Pill;
        if (target == IslandState.Peek && _settings.Enabled)
            await CollapseToPeekAsync(true);
        else
            await SetStateAsync(IslandState.Pill, true);
    }

    private async Task TrayShowAsync()
    {
        if (!_settings.Enabled)
        {
            _settings.Enabled = true;
            SettingsService.Save(_settings);
            ApplyEnabledState();
        }
        await WakeAsync(true);
    }

    private async Task WakeAsync(bool expand = false)
    {
        if (!_settings.Enabled) return;
        if (_coexistHidden)
        {
            _coexistHidden = false;
            _settings.CoexistMode = _settings.CoexistMode == "OnlyOther" ? "Auto" : _settings.CoexistMode;
            SettingsService.Save(_settings);
        }
        _bt?.SetEnabled(true);
        if (!IsVisible) Show();
        var target = expand ? IslandState.Detail : IslandState.Pill;
        if (_state == IslandState.Peek)
            await SetStateAsync(target, true);
        else if (expand && _state is IslandState.Pill or IslandState.Toast)
            await SetStateAsync(IslandState.Detail, true);
        if (expand) { var _ = Task.Run(() => VolumeService.GetVolumePercent()).ContinueWith(t => Dispatcher.BeginInvoke(new Action(RefreshVolText))); }
        ResetAutoHide();
    }

    public void WakeFromExternal()
    {
        if (_disposed) return;
        if (_coexistHidden || !_settings.Enabled)
        {
            _settings.Enabled = true;
            _coexistHidden = false;
            if (_settings.CoexistMode == "OnlyOther") _settings.CoexistMode = "Auto";
            SettingsService.Save(_settings);
            ApplyEnabledState();
        }
        if (!IsVisible) Show();
        _ = WakeAsync(true);
    }

    // ================= 计时器 =================
    private void ScheduleAutoHide()
    {
        _autoHideTimer.Stop();
        if (!_settings.Enabled || _settings.AutoHideMinutes <= 0 || _suppressAutoHide) return;
        if (_state is IslandState.Off or IslandState.Peek) return;
        _autoHideTimer.Interval = TimeSpan.FromMinutes(_settings.AutoHideMinutes);
        _autoHideTimer.Start();
    }

    private void ResetAutoHide() => ScheduleAutoHide();

    private void AutoHideTimer_Tick(object? sender, EventArgs e)
    {
        _autoHideTimer.Stop();
        if (!_settings.Enabled || _settings.AutoHideMinutes <= 0 || _suppressAutoHide || _isDragging || V14ChatBusy) return;
        if (_isHovering)
        {
            ScheduleAutoHide();
            return;
        }
        if (_state is IslandState.Pill or IslandState.Detail or IslandState.Toast)
            _ = CollapseToPeekAsync(true);
    }

    private void StopToastTimers()
    {
        _toastTimer.Stop();
        _toastFallbackTimer.Stop();
        if (_toastDevice != null)
        {
            _toastDevice.PropertyChanged -= ToastDevice_PropertyChanged;
            _toastDevice = null;
        }
        ToastProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
    }

    private void ToastTimer_Tick(object? sender, EventArgs e)
    {
        _toastTimer.Stop();
        if (_state != IslandState.Toast) return;
        if (_isHovering)
        {
            _toastTimer.Interval = TimeSpan.FromMilliseconds(1200);
            _toastTimer.Start();
            return;
        }
        _ = DismissToastAsync();
    }

    private void CollapseTimer_Tick(object? sender, EventArgs e)
    {
        _collapseTimer.Stop();
        if (_isDragging || V14ChatBusy) return;
        if (!_isHovering && _state == IslandState.Detail) _ = CollapseToPillAsync();
    }

    private void UpdateAutoHideLabel()
    {
        FooterAutoHide.Text = !_settings.Enabled ? "灵动岛已关闭"
            : _suppressAutoHide ? "已暂停自动收起"
            : _settings.AutoHideMinutes <= 0 ? "不自动收起"
            : $"{_settings.AutoHideMinutes} 分钟后自动收起";
    }

    private void UpdateVersionUi()
    {
        FooterVersion.Text = "浮光岛 v" + UpdateService.CurrentVersion;
    }

    // ================= 事件：鼠标 =================
    private bool IsCursorOverBody()
    {
        try
        {
            if (!IsVisible || !Island.IsVisible) return false;
            var topLeft = Island.PointToScreen(new Point(0, 0));
            var dpi = VisualTreeHelper.GetDpi(Island);
            double w = Island.ActualWidth * dpi.DpiScaleX, h = Island.ActualHeight * dpi.DpiScaleY;
            if (w < 2 || h < 2) return false;
            GetCursorPos(out var pt);
            return pt.X >= topLeft.X - 2 && pt.X <= topLeft.X + w + 2 && pt.Y >= topLeft.Y - 2 && pt.Y <= topLeft.Y + h + 2;
        }
        catch { return false; }
    }

    private void Island_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_isDragging || _dragCandidate) { _isHovering = false; _hoverTimer.Stop(); return; }
        if (!IsCursorOverBody()) { _isHovering = false; return; }
        // 鼠标从岛外重新进入（非设置窗口打开时）：解除「收起后防误触」的抑制，避免抑制标志卡死导致怎么放都不展开
        if (_suppressHoverUntilLeave && _settingsWindow == null)
            _suppressHoverUntilLeave = false;
        _isHovering = true;
        _collapseTimer.Stop();
        if (_state == IslandState.Peek)
        {
            if (_settings.Enabled) _ = SetStateAsync(IslandState.Pill, true);
            return;
        }
        ResetAutoHide();
        if (_state == IslandState.Pill && _settings.HoverExpand && !_suppressHoverUntilLeave) _hoverTimer.Start();
    }

    private void Island_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_isDragging || _dragCandidate) { _hoverTimer.Stop(); return; }
        if (IsCursorOverBody()) return;
        _isHovering = false;
        _suppressHoverUntilLeave = false;
        _hoverTimer.Stop();
        if (_state == IslandState.Detail) _collapseTimer.Start();
    }

    private void Island_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isDragging || _isClickOnInteractive(e.OriginalSource as DependencyObject)) return;
        if (!IsCursorOverBody()) return;

        GetCursorPos(out var pt);
        _dragCandidate = true;
        _dragMoved = false;
        _dragStartCursorPx = pt;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var rc = new RECT();
        if (hwnd != System.IntPtr.Zero && GetWindowRect(hwnd, out rc))
        {
            _dragWinLeftStartPx = rc.Left;
            _dragWinTopStartPx = rc.Top;
        }
        else
        {
            var (dx0, dy0) = GetDpiScale();
            _dragWinLeftStartPx = Left * dx0;
            _dragWinTopStartPx = Top * dy0;
        }
        _dragCurWDip = Island.ActualWidth > 0 ? Island.ActualWidth : MetricsFor(IslandState.Pill).W;
        _dragCurHDip = Island.ActualHeight > 0 ? Island.ActualHeight : MetricsFor(IslandState.Pill).H;
        _hoverTimer.Stop();
        _collapseTimer.Stop();
        try { IslandHost.CaptureMouse(); } catch { }
    }

    private static bool IsInsideNamed(DependencyObject? d, string name)
    {
        while (d != null)
        {
            if (d is FrameworkElement fe && fe.Name == name) return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    private bool _isClickOnInteractive(DependencyObject? d)
    {
        if (FindAncestor<Button>(d) != null) return true;
        if (FindAncestor<TextBox>(d) != null || FindAncestor<ComboBox>(d) != null || FindAncestor<Slider>(d) != null || FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(d) != null) return true;
        if (d is System.Windows.Controls.Primitives.TextBoxBase || d is System.Windows.Controls.Primitives.RangeBase) return true;
        if (IsInsideNamed(d, "CoverHost")) return true;
        // 胶囊里的歌词 / 字幕文字本身就是「点一下收起」的快捷开关（不额外占位显示按钮）
        if (LyricsOrSubtitleOn() && (IsInsideNamed(d, "PillLyric") || IsInsideNamed(d, "PillVLyric"))) return true;
        return false;
    }

    private void ApplyDragPositionAtCursor(POINT cursorPx)
    {
        try
        {
            var (dx, dy) = GetDpiScale();
            double newWinLeftPx = _dragWinLeftStartPx + (cursorPx.X - _dragStartCursorPx.X);
            double newWinTopPx = _dragWinTopStartPx + (cursorPx.Y - _dragStartCursorPx.Y);

            double curWpx = _dragCurWDip * dx, curHpx = _dragCurHDip * dy;
            double offsetXinWinPx = (Width * dx - curWpx) / 2.0;
            double bodyLeftPx = newWinLeftPx + offsetXinWinPx;
            double bodyTopPx = newWinTopPx + 14 * dy;
            double centerPxX = bodyLeftPx + curWpx / 2.0;
            double centerPxY = bodyTopPx + curHpx / 2.0;

            var screens = System.Windows.Forms.Screen.AllScreens;
            var scr = screens.FirstOrDefault(s => s.Bounds.Contains(new System.Drawing.Point((int)centerPxX, (int)centerPxY))) ?? ScreenForSettings();
            var wa = scr.WorkingArea;

            const int snapPx = 26;
            if (Math.Abs(bodyTopPx - wa.Top) < snapPx) newWinTopPx = (wa.Top + 8 * dy) - 14 * dy;
            else if (Math.Abs((bodyTopPx + curHpx) - wa.Bottom) < snapPx) newWinTopPx = (wa.Bottom - curHpx - 8 * dy) - 14 * dy;
            if (Math.Abs(bodyLeftPx - wa.Left) < snapPx) newWinLeftPx = (wa.Left + 8 * dx) - offsetXinWinPx;
            else if (Math.Abs((bodyLeftPx + curWpx) - wa.Right) < snapPx) newWinLeftPx = (wa.Right - curWpx - 8 * dx) - offsetXinWinPx;
            double screenMidX = wa.Left + wa.Width / 2.0;
            if (Math.Abs(centerPxX - screenMidX) < 22 * dx)
                newWinLeftPx = screenMidX - Width * dx / 2.0;

            double minWinLeft = wa.Left + 4 - offsetXinWinPx;
            double maxWinLeft = wa.Right - curWpx - 4 - offsetXinWinPx;
            double minWinTop = wa.Top + 4 - 14 * dy;
            double maxWinTop = wa.Bottom - curHpx - 4 - 14 * dy;
            newWinLeftPx = Math.Clamp(newWinLeftPx, minWinLeft, Math.Max(minWinLeft, maxWinLeft));
            newWinTopPx = Math.Clamp(newWinTopPx, minWinTop, Math.Max(minWinTop, maxWinTop));

            _posAnimating = false;
            _radiusTimer.Stop();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            bool movedByWin32 = hwnd != System.IntPtr.Zero && SetWindowPos(hwnd, System.IntPtr.Zero,
                (int)Math.Round(newWinLeftPx), (int)Math.Round(newWinTopPx), 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            if (!movedByWin32)
            {
                Left = newWinLeftPx / dx;
                Top = newWinTopPx / dy;
            }
        }
        catch { }
    }

    private void Island_MouseMove(object sender, MouseEventArgs e)
    {
        if (_suppressHoverUntilLeave && !IsCursorOverBody()) _suppressHoverUntilLeave = false;
        if (!_dragCandidate && !_isDragging)
        {
            bool over = IsCursorOverBody();
            if (over && !_isHovering)
            {
                _isHovering = true;
                _collapseTimer.Stop();
                if (_state == IslandState.Pill && _settings.HoverExpand && !_suppressHoverUntilLeave) _hoverTimer.Start();
            }
            else if (!over && _isHovering)
            {
                _isHovering = false;
                _hoverTimer.Stop();
                if (_state == IslandState.Detail) _collapseTimer.Start();
            }
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            if (_isDragging)
            {
                GetCursorPos(out var endPt);
                ApplyDragPositionAtCursor(endPt);
                try { Island.Cursor = null; } catch { }
                _dragTickTimer.Stop();
                _dragCandidate = false; _isDragging = false; _dragMoved = false;
                try { if (IslandHost.IsMouseCaptured) IslandHost.ReleaseMouseCapture(); } catch { }
                SaveCustomPositionFromCurrentScreen();
                return;
            }
            _dragCandidate = false;
            try { if (IslandHost.IsMouseCaptured) IslandHost.ReleaseMouseCapture(); } catch { }
            return;
        }
        GetCursorPos(out var pt);
        if (!_isDragging)
        {
            int distX = Math.Abs(pt.X - _dragStartCursorPx.X), distY = Math.Abs(pt.Y - _dragStartCursorPx.Y);
            if (distX < 7 && distY < 7) return;
            _isDragging = true;
            _dragMoved = true;
            _posAnimating = false;
            _radiusTimer.Stop();
            _hoverTimer.Stop();
            _collapseTimer.Stop();
            _autoHideTimer.Stop();
            _isHovering = false;
            _suppressHoverUntilLeave = true;
            Island.BeginAnimation(WidthProperty, null);
            Island.BeginAnimation(HeightProperty, null);
            _dragCurWDip = Island.ActualWidth > 0 ? Island.ActualWidth : _dragCurWDip;
            _dragCurHDip = Island.ActualHeight > 0 ? Island.ActualHeight : _dragCurHDip;
            Island.Width = _dragCurWDip;
            Island.Height = _dragCurHDip;
            try { Island.Cursor = Cursors.SizeAll; } catch { }
            _dragTickTimer.Start();
        }

        e.Handled = true;
    }

    private void IslandHost_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isDragging) return;
        try
        {
            if (Mouse.LeftButton == MouseButtonState.Released)
            {
                GetCursorPos(out var endPt);
                ApplyDragPositionAtCursor(endPt);
                _dragTickTimer.Stop();
                _dragCandidate = false; _isDragging = false; _dragMoved = false;
                try { Island.Cursor = null; } catch { }
                SaveCustomPositionFromCurrentScreen();
            }
        }
        catch { }
    }

    private void Island_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isClickOnInteractive(e.OriginalSource as DependencyObject) && !_isDragging && !_dragCandidate) { _dragCandidate = false; _dragMoved = false; return; }

        bool wasDragging = _isDragging;
        bool moved = _dragMoved;
        if (wasDragging || moved)
        {
            GetCursorPos(out var endPt);
            ApplyDragPositionAtCursor(endPt);
        }
        _dragTickTimer.Stop();
        _dragCandidate = false;
        _isDragging = false;
        _dragMoved = false;
        try { if (IslandHost.IsMouseCaptured) IslandHost.ReleaseMouseCapture(); } catch { }
        try { Island.Cursor = null; } catch { }

        if (wasDragging || moved)
        {
            SaveCustomPositionFromCurrentScreen();
            e.Handled = true;
            return;
        }

        e.Handled = true;
        _isHovering = IsCursorOverBody();
        // v1.4 连击快速收回：只在非交互空白区计数（按钮/输入框在上方已 return），连点设定次数立即收回
        if (_settings.MultiClickCollapseEnabled && HandleMultiClickSequence()) return;
        switch (_state)
        {
            case IslandState.Peek:
                _ = WakeAsync(false);
                break;
            case IslandState.Pill:
                _ = SetStateAsync(IslandState.Detail, true);
                break;
            case IslandState.Toast:
                if (_toastDevice == null) HandleToastClickV14();
                else _ = DismissToastAsync();
                break;
        }
    }

    private void SaveCustomPositionFromCurrentScreen()
    {
        try
        {
            var (dx, dy) = GetDpiScale();
            GetCursorPos(out var pt);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var rc = new RECT();
            double winLeftDip = Left, winTopDip = Top;
            if (hwnd != System.IntPtr.Zero && GetWindowRect(hwnd, out rc))
            {
                winLeftDip = rc.Left / dx;
                winTopDip = rc.Top / dy;
            }
            var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)(winLeftDip * dx + Width * dx / 2), (int)(winTopDip * dy + 40)));
            double waL = scr.WorkingArea.Left / dx, waT = scr.WorkingArea.Top / dy;
            double waW = scr.WorkingArea.Width / dx, waH = scr.WorkingArea.Height / dy;

            double curCenterX = winLeftDip + Width / 2;
            double curTop = winTopDip + 14;
            var pillM = MetricsFor(IslandState.Pill);

            double pillTopScreen = _state == IslandState.Detail && _expandUpward
                ? curTop + (Island.ActualHeight > 0 ? Island.ActualHeight : pillM.H) - pillM.H
                : curTop;
            pillTopScreen = Math.Clamp(pillTopScreen, waT + 4, Math.Max(waT + 4, waT + waH - pillM.H - 4));
            double halfBody = Math.Min(pillM.W, waW - 16) / 2;
            double centerClamped = Math.Clamp(curCenterX, waL + halfBody + 6, Math.Max(waL + halfBody + 6, waL + waW - halfBody - 6));

            _settings.UseCustomPos = true;
            _settings.CustomScreenDevice = scr.DeviceName;
            _settings.CustomOffsetFromLeft = Math.Round(centerClamped - waL, 1);
            _settings.CustomOffsetFromTop = Math.Round(pillTopScreen - waT, 1);
            _settings.OffsetX = 0;
            SettingsService.Save(_settings);
            _settingsWindow?.ReloadFrom(_settings);
            Log.Write($"拖拽自定义位置已保存：显示器 {scr.DeviceName}，相对偏移 X={_settings.CustomOffsetFromLeft:0.#}, Y={_settings.CustomOffsetFromTop:0.#}");

            _isHovering = false;
            _suppressHoverUntilLeave = true;
            _hoverTimer.Stop();

            if (_state == IslandState.Detail) _ = CollapseToPillAsync();
            else if (_state == IslandState.Peek) { _ = SetStateAsync(IslandState.Pill, true); }
            else
            {
                var p = ComputeWindowPosFor(IslandState.Pill, includeAvoid: false);
                BeginLeftTopAnim(p.Left, p.Top, 240);
                ScheduleAutoHide();
            }
        }
        catch { }
    }
    public void SetOrientation(string orientation)
    {
        _settings.Orientation = orientation == "Vertical" ? "Vertical" : "Horizontal";
        SettingsService.Save(_settings);
        _suppressHoverUntilLeave = true;
        _isHovering = false;
        _hoverTimer.Stop();
        ApplyOrientationLayout();
        _settingsWindow?.ReloadFrom(_settings);
        if (_state == IslandState.Peek) SetStateImmediate(IslandState.Peek);
        else if (_state == IslandState.Pill || _state == IslandState.Toast) _ = SetStateAsync(IslandState.Pill, true);
        else PositionWindowSmooth();
    }

    public void ApplyPositionPreset(string pos)
    {
        _settings.UseCustomPos = false;
        _settings.IslandPosition = pos;
        _settings.OffsetX = 0;
        _settings.OffsetY = 8;
        SettingsService.Save(_settings);
        _settingsWindow?.ReloadFrom(_settings);
        if (_state == IslandState.Peek) SetStateImmediate(IslandState.Peek);
        else if (_state == IslandState.Pill) _ = SetStateAsync(IslandState.Pill, true);
        else PositionWindowSmooth();
    }

    public void QuickHideToTray()
    {
        SetEnabled(false, true);
        try { _tray?.ShowTip("浮光岛已暂时隐藏", "不占桌面位置。单击屏幕右下角托盘的浮光岛图标即可随时恢复。"); } catch { }
        Log.Write("用户通过快捷开关隐藏灵动岛（保留托盘图标，单击托盘可恢复）");
    }

    private void BtnQuickHide_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        QuickHideToTray();
    }

    private void BtnToggleOrientation_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _suppressHoverUntilLeave = true;
        _isHovering = false;
        _hoverTimer.Stop();
        SetOrientation(IsVertical() ? "Horizontal" : "Vertical");
        if (_state == IslandState.Detail || _state == IslandState.Toast || _state == IslandState.Peek)
            _ = SetStateAsync(IslandState.Pill, true);
    }

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    private void Island_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        var menu = new ContextMenu { FontFamily = new FontFamily("Microsoft YaHei UI") };

        // 快捷开关放在最显眼的第一位：一键关闭隐藏到托盘
        var quickOff = new MenuItem { Header = "一键关闭灵动岛（隐藏到托盘，单击托盘图标立即恢复）", FontWeight = FontWeights.SemiBold };
        quickOff.Click += (_, _) => QuickHideToTray();
        menu.Items.Add(quickOff);

        bool browserNow = IsBrowserVideoActive();
        bool secOn = browserNow ? _settings.ShowVideoSubtitles : _settings.ShowLyrics;
        string secWord = browserNow ? "网页视频字幕" : "灵动岛歌词";
        var lyricQuick = new MenuItem
        {
            Header = secOn ? $"✓ {secWord}：开（点此直接关闭）" : $"     {secWord}：关（点此直接开启）",
            FontWeight = FontWeights.SemiBold
        };
        lyricQuick.Click += (_, _) => ToggleLyrics("右键菜单");
        menu.Items.Add(lyricQuick);
        if (browserNow && _settings.EnableMiniVideo)
        {
            var miniItem = new MenuItem
            {
                Header = _miniWindow?.IsOpen == true ? "收起视频小窗" : "打开视频小窗（实时画面 + 字幕，可放大 / 还原）",
                FontWeight = FontWeights.SemiBold
            };
            miniItem.Click += (_, _) =>
            {
                if (_miniWindow?.IsOpen == true) _miniWindow.HideMini();
                else BtnVideoMini_Click(this, new RoutedEventArgs());
            };
            menu.Items.Add(miniItem);
        }
        menu.Items.Add(new Separator());

        var detail = new MenuItem { Header = "展开详情" };
        detail.Click += (_, _) => _ = WakeAsync(true);
        menu.Items.Add(detail);
        var peek = new MenuItem { Header = "收起为细线（几乎不占位置，鼠标移上去唤醒）" };
        peek.Click += (_, _) => _ = CollapseToPeekAsync(true);
        menu.Items.Add(peek);
        menu.Items.Add(new Separator());

        var dirMenu = new MenuItem { Header = "胶囊方向（横放 / 竖放）" };
        var mH = new MenuItem { Header = (IsVertical() ? "   " : "✓ ") + "横向胶囊（经典横条）" };
        mH.Click += (_, _) => SetOrientation("Horizontal");
        var mV = new MenuItem { Header = (IsVertical() ? "✓ " : "   ") + "竖向胶囊（侧边竖条）" };
        mV.Click += (_, _) => SetOrientation("Vertical");
        dirMenu.Items.Add(mH); dirMenu.Items.Add(mV);
        menu.Items.Add(dirMenu);

        var posMenu = new MenuItem { Header = "位置选择（也可以直接按住左键拖动）" };
        var tipItem = new MenuItem { Header = "提示：按住灵动岛左键拖动可放到任意位置（自动向上/向下展开）", IsEnabled = false };
        posMenu.Items.Add(tipItem);
        posMenu.Items.Add(new Separator());
        void AddPos(string label, string val)
        {
            bool sel = !_settings.UseCustomPos && string.Equals(_settings.IslandPosition, val, StringComparison.Ordinal);
            var mi = new MenuItem { Header = (sel ? "✓ " : "   ") + label };
            mi.Click += (_, _) => ApplyPositionPreset(val);
            posMenu.Items.Add(mi);
        }
        AddPos("正中间（顶部）", "Center");
        AddPos("偏左 1/4", "LeftQuarter");
        AddPos("最左边", "Left");
        AddPos("偏右 3/4", "RightQuarter");
        AddPos("最右边", "Right");
        if (_settings.UseCustomPos)
        {
            posMenu.Items.Add(new Separator());
            var customMi = new MenuItem { Header = "✓ 当前：自定义拖拽位置（右键复位或拖动调整）", IsEnabled = false };
            posMenu.Items.Add(customMi);
        }
        var resetPos = new MenuItem { Header = "复位回主屏顶部正中间" };
        resetPos.Click += (_, _) =>
        {
            _settings.UseCustomPos = false;
            _settings.IslandPosition = "Center";
            _settings.ScreenTarget = "Primary";
            _settings.OffsetX = 0; _settings.OffsetY = 8;
            SettingsService.Save(_settings);
            _settingsWindow?.ReloadFrom(_settings);
            if (_state == IslandState.Peek) SetStateImmediate(IslandState.Pill);
            else if (_state == IslandState.Pill) _ = SetStateAsync(IslandState.Pill, true);
            else PositionWindowSmooth();
        };
        posMenu.Items.Add(resetPos);
        menu.Items.Add(posMenu);

        // 屏幕选择（主屏 / 副屏 / 鼠标所在屏）
        var scrMenu = new MenuItem { Header = "放在哪块屏幕" };
        void AddScr(string label, string val)
        {
            bool sel = !_settings.UseCustomPos && _settings.ScreenTarget == val;
            var mi = new MenuItem { Header = (sel ? "✓ " : "   ") + label };
            mi.Click += (_, _) =>
            {
                _settings.UseCustomPos = false;
                _settings.ScreenTarget = val;
                SettingsService.Save(_settings);
                _settingsWindow?.ReloadFrom(_settings);
                PositionWindowSmooth();
            };
            scrMenu.Items.Add(mi);
        }
        AddScr("主显示器", "Primary");
        AddScr("副显示器", "Secondary");
        AddScr("鼠标所在屏", "Cursor");
        menu.Items.Add(scrMenu);

        var coMenu = new MenuItem { Header = "与朝夕书架 / 其它灵动岛共存" };
        void AddCo(string label, string val)
        {
            var mi = new MenuItem { Header = (string.Equals(_settings.CoexistMode, val, StringComparison.Ordinal) ? "✓ " : "   ") + label };
            mi.Click += (_, _) => ApplyCoexistChoice(val);
            coMenu.Items.Add(mi);
        }
        AddCo("智能共存（自动错开其它顶部灵动岛）", "Auto");
        AddCo("优先浮光岛（显示桌面顶部）", "OnlyAura");
        AddCo("优先其它灵动岛（浮光岛退到托盘，随时可唤回）", "OnlyOther");
        coMenu.Items.Add(new Separator());
        var tempHideOthers = new MenuItem { Header = "暂时收起其它桌面悬浮岛（不结束进程，退出时恢复）" };
        tempHideOthers.Click += (_, _) =>
        {
            int n = CoexistenceService.HideOtherOverlayIslands();
            Log.Write($"右键操作：临时收起其它悬浮岛 {n} 个");
        };
        coMenu.Items.Add(tempHideOthers);
        var restoreOthers = new MenuItem { Header = "恢复刚才临时收起的其它悬浮岛" };
        restoreOthers.Click += (_, _) => CoexistenceService.RestoreHidden();
        coMenu.Items.Add(restoreOthers);
        menu.Items.Add(coMenu);

        var disable = new MenuItem { Header = "停用灵动岛（保留后台监听，托盘可恢复）" };
        disable.Click += (_, _) => SetEnabled(false, true);
        menu.Items.Add(disable);
        menu.Items.Add(new Separator());
        var lrcItem = new MenuItem { Header = "打开本地歌词文件夹（放入 .lrc 自动匹配）" };
        lrcItem.Click += (_, _) => BtnOpenLyrics_Click(this, new RoutedEventArgs());
        menu.Items.Add(lrcItem);
        var btItem = new MenuItem { Header = "打开 Windows 蓝牙设置" };
        btItem.Click += (_, _) => BtnOpenBluetooth_Click(this, new RoutedEventArgs());
        menu.Items.Add(btItem);
        var settings = new MenuItem { Header = "设置…" };
        settings.Click += (_, _) => OpenSettings();
        menu.Items.Add(settings);
        var exit = new MenuItem { Header = "退出浮光岛" };
        exit.Click += (_, _) => ExitApp();
        menu.Items.Add(exit);
        menu.PlacementTarget = Island;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase) return;
        if (e.Key == Key.Escape)
        {
            if (_state == IslandState.Detail) _ = CollapseToPillAsync();
            else if (_state == IslandState.Toast) _ = DismissToastAsync();
        }
    }

    // ================= 事件：详情按钮 =================
    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => _ = RefreshWeatherAsync(true);
    private void BtnSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();
    private void BtnCollapse_Click(object sender, RoutedEventArgs e) { _suppressHoverUntilLeave = true; _isHovering = false; _hoverTimer.Stop(); _ = CollapseToPillAsync(); }

    // ================= 蓝牙设备 =================
    private void Bt_DevicesChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(Bt_DevicesChanged)); return; }
        UpdateConnectedDevices();
    }

    private void Bt_DeviceConnected(DeviceInfo dev)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => Bt_DeviceConnected(dev))); return; }
        UpdateConnectedDevices();
        if (_settings.Enabled && _settings.ShowDeviceToasts && !_quietMode)
            ShowToast(dev, false);
    }

    private void Bt_DeviceDisconnected(DeviceInfo dev)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => Bt_DeviceDisconnected(dev))); return; }
        UpdateConnectedDevices();
    }

    private static int CategoryOrder(string c) => c switch
    {
        "earbuds" => 0, "headphones" => 1, "controller" => 2, "mouse" => 3, "keyboard" => 4, _ => 5
    };

    private void UpdateConnectedDevices()
    {
        if (_bt == null) return;
        var conn = _bt.Devices.Where(d => d.IsConnected)
            .OrderBy(d => CategoryOrder(d.Category))
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var ids = conn.Select(d => d.Id).ToList();
        if (!ids.SequenceEqual(_connectedIds))
        {
            _connectedIds = ids;
            _connected.Clear();
            foreach (var d in conn) _connected.Add(d);
        }
        bool empty = conn.Count == 0;
        EmptyDevices.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        DevicesScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        DevCountText.Text = conn.Count.ToString();
        DevScanText.Text = empty ? "等待设备连接" : "自动感应中";

        if (conn.Count == 0)
        {
            PillDeviceText.Text = "未连接";
            PillDeviceText.Visibility = _settings.PillCompact ? Visibility.Collapsed : Visibility.Visible;
            PillDeviceDot.Opacity = 0.38;
            PillDeviceStack.Margin = _settings.PillCompact ? new Thickness(10, 0, 2, 0) : new Thickness(10, 0, 0, 0);
        }
        else if (conn.Count == 1)
        {
            var b = conn[0].HeadlineBattery;
            PillDeviceText.Text = string.IsNullOrWhiteSpace(b) || b == "未连接" ? "已连接" : b;
            PillDeviceText.Visibility = Visibility.Visible;
            PillDeviceDot.Opacity = 1;
            PillDeviceStack.Margin = new Thickness(10, 0, 0, 0);
        }
        else
        {
            PillDeviceText.Text = $"{conn.Count} 台";
            PillDeviceText.Visibility = Visibility.Visible;
            PillDeviceDot.Opacity = 1;
            PillDeviceStack.Margin = new Thickness(10, 0, 0, 0);
        }
        UpdateTrayText(conn);
        if (_state == IslandState.Detail) UpdateDetailHeightIfOpen();
        RefreshPillVisuals();
    }

    private void UpdateTrayText(List<DeviceInfo>? conn = null)
    {
        if (_tray == null) return;
        conn ??= _connected.ToList();
        string text = conn.Count == 0
            ? "浮光岛 · 无已连接设备"
            : conn.Count == 1
                ? $"浮光岛 · {conn[0].Name} {conn[0].HeadlineBattery}"
                : $"浮光岛 · {conn.Count} 台设备已连接";
        _tray.UpdateText(text);
    }

    private void ApplyToastContrastPalette()
    {
        bool lightCard = !_theme.UseLightText;
        ToastBackdrop.Background = new SolidColorBrush(lightCard ? Color.FromArgb(0xF5, 0xF4, 0xF4, 0xF8) : Color.FromArgb(0xF5, 0x1B, 0x1C, 0x22));
        ToastName.Foreground = new SolidColorBrush(lightCard ? Color.FromRgb(0x1D, 0x1D, 0x1F) : Color.FromRgb(0xF6, 0xF6, 0xF8));
        ToastSub.Foreground = new SolidColorBrush(lightCard ? Color.FromRgb(0x5A, 0x5A, 0x62) : Color.FromRgb(0xB8, 0xB8, 0xC2));
        ToastKicker.Foreground = new SolidColorBrush(lightCard ? Color.FromRgb(0x52, 0x52, 0x5A) : Color.FromRgb(0xC6, 0xC6, 0xD0));
    }

    private void ResetToastStandardLayout()
    {
        ToastGlyph.Visibility = Visibility.Visible;
        ToastName.HorizontalAlignment = HorizontalAlignment.Left;
        ToastName.TextAlignment = TextAlignment.Left;
        ToastName.MaxWidth = 310;
        ToastSub.HorizontalAlignment = HorizontalAlignment.Left;
        if (ToastKicker.Parent is StackPanel kickerRow)
            kickerRow.HorizontalAlignment = HorizontalAlignment.Left;
    }

    private void ShowToast(DeviceInfo dev, bool preview)
    {
        if (!_settings.Enabled) return;
        _toastIsStudyEncouragement = false;
        ResetToastStandardLayout();
        if (_toastDevice != null) _toastDevice.PropertyChanged -= ToastDevice_PropertyChanged;
        _toastDevice = dev;
        _toastDevice.PropertyChanged += ToastDevice_PropertyChanged;

        if (_state != IslandState.Toast)
        {
            _returnAfterToast = _state == IslandState.Peek ? IslandState.Peek : IslandState.Pill;
            if (_state == IslandState.Detail && dev.IsDemo) _returnAfterToast = IslandState.Pill;
        }
        if ((_state == IslandState.Pill || _state == IslandState.Detail) && _returnAfterToast == IslandState.Pill)
            _returnAfterToast = IslandState.Pill;

        ToastKicker.Text = dev.IsDemo ? "动效预览" : "蓝牙设备已连接";
        ToastPreviewChip.Visibility = dev.IsDemo ? Visibility.Visible : Visibility.Collapsed;
        ToastName.FontSize = 19;
        ToastName.TextWrapping = TextWrapping.NoWrap;
        ToastName.TextTrimming = TextTrimming.CharacterEllipsis;
        ToastName.Text = dev.Name;
        ToastSub.TextWrapping = TextWrapping.NoWrap;
        ToastSub.MaxHeight = double.PositiveInfinity;
        ToastSub.Text = string.IsNullOrEmpty(dev.Source) || dev.Source == "预览" ? dev.Subtitle : $"{dev.Subtitle} · {dev.Source}";
        ToastGlyph.Category = dev.Category;
        ToastGlyph.Brand = dev.Brand;
        ToastName.ToolTip = dev.Name;
        RefreshToastBattery();

        _toastTimer.Stop();
        _toastFallbackTimer.Stop();
        _ = SetStateAsync(IslandState.Toast, true);
        ToastProgressScale.ScaleX = 1;
        double seconds = dev.IsDemo ? 5.2 : 4.6;
        var anim = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(seconds))
        {
            BeginTime = TimeSpan.FromMilliseconds(60),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        ToastProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        _toastTimer.Start();
        if (dev.Parts.Count == 0 && !dev.IsDemo) _toastFallbackTimer.Start();
        _ = Task.Delay(90).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_toastDevice == dev && _state == IslandState.Toast) ToastGlyph.Play();
        })));
    }

    private void ToastDevice_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "HasBattery" or "PrimaryPart" or "HeadlineBattery" or "ToastBattery" or "StatusText" or "Source")
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_toastDevice == sender) { RefreshToastBattery(); UpdateToastSub(); }
            }));
    }

    private void UpdateToastSub()
    {
        if (_toastDevice == null) return;
        ToastSub.Text = string.IsNullOrEmpty(_toastDevice.Source) || _toastDevice.Source == "预览"
            ? _toastDevice.Subtitle
            : $"{_toastDevice.Subtitle} · {_toastDevice.Source}";
    }

    private void RefreshToastBattery(string? fallbackText = null)
    {
        ToastBatteryRow.Children.Clear();
        var dev = _toastDevice;
        if (dev == null) return;
        var parts = dev.Parts.Where(p => p.Level.HasValue).ToList();
        if (parts.Count > 0)
        {
            foreach (var p in parts) ToastBatteryRow.Children.Add(BuildToastChip(p));
            return;
        }
        string text = fallbackText ?? (dev.IsDemo ? "已连接" : (dev.StatusText == "已连接" ? "正在读取电量…" : "正在读取电量…"));
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.9
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        ToastBatteryRow.Children.Add(tb);
    }

    private Border BuildToastChip(BatteryPart p)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 0, 6, 0)
        };
        b.SetResourceReference(Border.BackgroundProperty, "ChipBrush");
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var lb = new TextBlock { Text = p.Label + " ", FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
        lb.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var lv = new TextBlock { Text = p.LevelText, FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        lv.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        sp.Children.Add(lb);
        sp.Children.Add(lv);
        if (p.Charging)
            sp.Children.Add(new TextBlock { Text = "⚡", FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x57)), Margin = new Thickness(2, 1, 0, 0), FontFamily = new FontFamily("Segoe UI Symbol") });
        b.Child = sp;
        return b;
    }

    // ================= 天气与日历 =================
    private async Task RefreshWeatherAsync(bool manual)
    {
        if (manual)
        {
            DetailCondition.Text = "正在刷新天气…";
        }
        var w = await WeatherService.FetchAsync(_settings.Latitude, _settings.Longitude);
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => ApplyWeatherResult(w))); return; }
        ApplyWeatherResult(w);
    }

    private void ApplyWeatherResult(WeatherData? w)
    {
        if (w != null)
        {
            w.Offline = false;
            _weather = w;
            WeatherService.SaveCache(w);
            UpdateWeatherUi();
            return;
        }
        if (_weather == null)
        {
            var cache = WeatherService.LoadCache();
            if (cache != null)
            {
                cache.Offline = true;
                _weather = cache;
            }
        }
        else _weather.Offline = true;
        UpdateWeatherUi();
    }

    private void ApplyWeatherVisibility()
    {
        bool show = _settings.ShowWeather;
        PillWeatherStack.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PillDivider.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PillVWeatherStack.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PillVDivider.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PillVTemp.Text = PillTemp.Text;
        PillVWeatherGlyph.Code = PillWeatherGlyph.Code;
        PillVWeatherGlyph.Dark = _theme.UseLightText;
        DetailWeatherGlyph.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailTemp.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AdviceCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailHighLow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailCity.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        DetailHumidity.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PillWeatherGlyph.Dark = _theme.UseLightText;
        DetailWeatherGlyph.Dark = _theme.UseLightText;
        if (_v14Ready) ApplyIosCapsuleExtras();
    }

    private void UpdateWeatherUi()
    {
        ApplyWeatherVisibility();
        if (!_settings.ShowWeather)
        {
            PillTemp.Text = "";
            DetailCondition.Text = "天气提醒已关闭";
            DetailTemp.Text = "";
            DetailHumidity.Text = "";
            DetailHighLow.Text = "";
            RefreshPillVisuals();
            return;
        }
        var w = _weather;
        if (w == null)
        {
            PillTemp.Text = "—°";
            PillWeatherGlyph.Code = "cloudy";
            DetailWeatherGlyph.Code = "cloudy";
            DetailTemp.Text = "—°";
            DetailCondition.Text = "天气暂不可用";
            DetailCity.Text = _settings.City;
            DetailHumidity.Text = "";
            DetailHighLow.Text = "";
            AdviceIcon.Text = "✦";
            AdviceTitle.Text = "天气提示";
            AdviceText.Text = "暂时获取不到天气，稍后点右上角刷新";
            RefreshPillVisuals();
            return;
        }
        string glyph = WeatherService.GlyphFor(w.WeatherCode, w.IsDay == 1);
        int t = (int)Math.Round(w.Temp), feel = (int)Math.Round(w.FeelsLike);
        int hi = (int)Math.Round(w.MaxTemp), lo = (int)Math.Round(w.MinTemp);
        int hum = (int)Math.Round(w.Humidity);
        PillTemp.Text = $"{t}°";
        PillWeatherGlyph.Code = glyph;
        DetailWeatherGlyph.Code = glyph;
        DetailTemp.Text = $"{t}°";
        string suffix = w.Offline ? $" · 缓存 {w.UpdatedAt:HH:mm}" : "";
        DetailCondition.Text = $"{w.Condition} · 体感 {feel}°{suffix}";
        DetailCity.Text = string.IsNullOrWhiteSpace(_settings.City) ? "本地" : _settings.City;
        DetailHumidity.Text = $" · 湿度 {hum}%";
        DetailHighLow.Text = $"最高 {hi}° · 最低 {lo}°";
        AdviceTitle.Text = w.AdviceShort;
        AdviceText.Text = w.Advice;
        AdviceIcon.Text = w.IsRainy ? "☂" : glyph switch
        {
            "snow" => "❄",
            "sunny" => "☀",
            "fog" => "≋",
            "thunder" => "⚡",
            "night" => "☾",
            _ => "✦"
        };
        PillVTemp.Text = PillTemp.Text;
        PillVWeatherGlyph.Code = PillWeatherGlyph.Code;
        RefreshPillVisuals();
    }

    private string _lastPillClockText = "";

    /// <summary>胶囊日期前追加实时时间（HH:mm），仅分钟变化时才改文本，避免多余布局刷新。</summary>
    private void UpdatePillClockText()
    {
        string txt = DateTime.Now.ToString("HH:mm") + " " + _calendar.FullDate;
        if (txt == _lastPillClockText) return;
        _lastPillClockText = txt;
        PillDate.Text = txt;
    }

    private void ApplyCalendar()    {
        var now = DateTime.Now;
        _lastCalendarDate = now.Date;
        _calendar = CalendarService.Get(now);
        UpdatePillClockText();
        if (!string.IsNullOrEmpty(_calendar.FestivalToday))
        {
            PillFestival.Text = _calendar.FestivalToday;
            PillFestivalChip.Visibility = Visibility.Visible;
        }
        else PillFestivalChip.Visibility = Visibility.Collapsed;
        CalDate.Text = _calendar.FullDate;
        CalFestival.Text = _calendar.FestivalToday;
        CalFestival.Visibility = string.IsNullOrEmpty(_calendar.FestivalToday) ? Visibility.Collapsed : Visibility.Visible;
        CalLunar.Text = _calendar.LunarText;
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(_calendar.SolarTermNote)) parts.Add(_calendar.SolarTermNote);
        if (!string.IsNullOrEmpty(_calendar.NextSolarTermName)) parts.Add($"距{_calendar.NextSolarTermName} {_calendar.DaysToNextSolarTerm} 天");
        if (!string.IsNullOrEmpty(_calendar.NextFestivalName)) parts.Add($"距{_calendar.NextFestivalName} {_calendar.DaysToNextFestival} 天");
        CalTerms.Text = string.Join(" · ", parts);
        PillVDateText.Text = now.ToString("M/dd");
        PillVFestText.Text = _calendar.FestivalToday ?? "";
        PillVFestText.Visibility = string.IsNullOrWhiteSpace(_calendar.FestivalToday) ? Visibility.Collapsed : Visibility.Visible;
        RefreshPillVisuals();
    }

    // ================= 媒体、歌词、封面与律动 =================
    private void Media_Updated(MediaSnapshot snap)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => Media_Updated(snap))); return; }
        if (_disposed) return;
        bool wasEmpty = _mediaSnap.IsEmpty;
        _mediaSnap = snap;
        string newInlineKey = (snap.IsEmpty || !IsBrowserSource(snap.SourceApp)) ? "" : snap.SourceApp + "|" + snap.Title;
        if (newInlineKey != _inlineMediaKey)
        {
            _inlineMediaKey = newInlineKey;
            ClearInlineVideoFrame();
        }
        ReconcilePlaybackClock(snap);
        if (snap.IsEmpty)
        {
            _lyrics = null; _lyricsKey = ""; _lastLyricText = ""; _lastPillLyricText = "\u0000"; _lastSectionLabel = "";
            _lastVideoSubtitle = "\u0000";
            _artCacheKey = ""; _artBitmap = null;
            _videoInfo = new WebVideoInfo();
            if (BrowserPipRelay.AnyActive)
            {
                // 可能只是自动连播/切视频的短暂空窗：不要立刻关掉画中画，等 2 秒确认没有新视频再关
                _browserPipEmptyAt = Environment.TickCount64;
                int seq = ++_browserPipEmptySeq;
                _ = DelayCloseBrowserPipAsync(seq);
            }
            else
            {
                BrowserPipRelay.Close("浏览器视频结束");
                _inlinePipRelay = false;
                _miniWindow?.HideMini();
            }
        }
        else
        {
            _browserPipEmptySeq++;
            _browserPipEmptyAt = 0;
            string stackSite = IsBrowserSource(snap.SourceApp) ? WebVideoSubtitleService.DetectSite(snap.Title, _videoInfo.SiteName) : "";
            if (MediaStackStore.Record(_stackEntries, snap, _settings, stackSite))
            {
                MediaStackStore.Save(_stackEntries);
                RefreshStackUi(true);
            }
            string key = snap.Title + "|" + snap.Artist;
            if (key != _lyricsKey)
            {
                _lyricsKey = key;
                _lyrics = null;
                _lastLyricText = "\u0000"; _lastPillLyricText = "\u0000"; _lastSectionLabel = "\u0000"; _lastVideoSubtitle = "\u0000";
                // 网页视频用网页播放器的 CC / 字幕，不再拿视频标题去匹配音乐歌词
                if (_settings.ShowLyrics && !IsBrowserSource(snap.SourceApp))
                    _ = ResolveLyricsForCurrentAsync(key, snap.Title, snap.Artist, snap.Duration.TotalSeconds);
            }
            if (key != _artCacheKey)
            {
                _artCacheKey = key;
                _artBitmap = ImageService.LoadBitmapFromBytes(snap.Artwork, 240);
                ApplyArtworkBrushes();
            }
        }
        ApplyMediaUi();
        if (snap.IsEmpty != wasEmpty) RefreshStackUi(false);
        UpdateTrayText();
    }

    private bool IsLyricKeyActive(string key) =>
        !_mediaSnap.IsEmpty && (_mediaSnap.Title + "|" + _mediaSnap.Artist) == key;

    private async Task ResolveLyricsForCurrentAsync(string key, string title, string artist, double durationSec)
    {
        lock (_lyricsFetching) { if (!_lyricsFetching.Add(key)) return; }
        try
        {
            _lyricsLoading = true;
            _lastLyricText = "\u0000"; _lastPillLyricText = "\u0000";
            if (IsLyricKeyActive(key)) UpdateMediaProgress();
            LyricsTrack? found = null;
            try { found = await Task.Run(() => LyricsService.Find(title, artist)); } catch { }
            if (found != null && durationSec > 90 && IsIncompleteLyrics(found, durationSec))
            {
                Log.Write($"本地歌词只有 {found.Lines.Count} 行且止于 {found.Lines[^1].Time:F0}s（歌曲 {durationSec:F0}s），疑似试听片段，联网补全：{title}");
                found = null;
            }

            if (found == null && _settings.OnlineLyrics && !_disposed)
            {
                try { found = await LyricsService.FindOnlineAsync(title, artist, durationSec, true); } catch { }
            }
            if (_disposed || !IsLyricKeyActive(key)) return;
            if (found != null && found.Lines.Count > 0)
            {
                if (_settings.AutoChorus) LyricsService.ApplyAutoChorus(found, durationSec > 1 ? durationSec : (found.Lines.Count > 0 ? found.Lines[^1].Time + 15 : 0));
                _lyrics = found;
                Log.Write($"已匹配歌词：{title} -> {(string.IsNullOrEmpty(found.FilePath) ? "歌词" : Path.GetFileName(found.FilePath))}，共 {found.Lines.Count} 行");
            }
        }
        finally
        {
            _lyricsLoading = false;
            lock (_lyricsFetching) _lyricsFetching.Remove(key);
        }
        _lastLyricText = "\u0000"; _lastPillLyricText = "\u0000";
        if (!_disposed) UpdateMediaProgress();
    }

    /// <summary>开启歌词时按需补齐当前曲目的歌词（本地优先，其次联网）。</summary>
    private void EnsureLyricsForCurrent()
    {
        if (_mediaSnap.IsEmpty || IsBrowserSource(_mediaSnap.SourceApp)) return;
        _lastLyricText = "\u0000"; _lastPillLyricText = "\u0000";
        if (_lyrics != null && _lyrics.Lines.Count > 0 && !IsIncompleteLyrics(_lyrics, _mediaSnap.Duration.TotalSeconds))
        {
            if (_settings.AutoChorus) LyricsService.ApplyAutoChorus(_lyrics, LyricChorusDuration());
            return;
        }
        _lyrics = LyricsService.Find(_mediaSnap.Title, _mediaSnap.Artist);
        if (_lyrics != null && !IsIncompleteLyrics(_lyrics, _mediaSnap.Duration.TotalSeconds))
        {
            if (_settings.AutoChorus) LyricsService.ApplyAutoChorus(_lyrics, LyricChorusDuration());
            return;
        }
        _lyrics = null;
        string key = _mediaSnap.Title + "|" + _mediaSnap.Artist;
        _ = ResolveLyricsForCurrentAsync(key, _mediaSnap.Title, _mediaSnap.Artist, _mediaSnap.Duration.TotalSeconds);
    }

    /// <summary>本地/缓存歌词是否只是 30~60 秒试听片段（行数少且止于歌曲前段）。</summary>
    private static bool IsIncompleteLyrics(LyricsTrack t, double durationSec)
    {
        if (t.Lines == null || t.Lines.Count == 0) return true;
        if (durationSec > 90)
        {
            double last = t.Lines[^1].Time;
            if (t.Lines.Count < 12 && last < durationSec * 0.5) return true;
        }
        return false;
    }

    private double LyricChorusDuration()
    {
        double d = _mediaSnap.Duration.TotalSeconds;
        if (d > 1) return d;
        return _lyrics != null && _lyrics.Lines.Count > 0 ? _lyrics.Lines[^1].Time + 15 : 0;
    }

    private LyricLine? CurrentLyricLine(double pos)
    {
        if (_lyrics == null || _lyrics.Lines.Count == 0) return null;
        LyricLine? cur = null;
        foreach (var l in _lyrics.Lines)
        {
            if (l.Time <= pos + 0.15) cur = l;
            else break;
        }
        return cur;
    }

    private void ApplyArtworkBrushes()
    {
        if (_artBitmap != null)
        {
            var ab = new System.Windows.Media.ImageBrush(_artBitmap) { Stretch = Stretch.UniformToFill };
            ab.Freeze();
            ArtSquareBorder.Background = ab;
            VinylLabelEllipse.Fill = ab;
            var pb = new System.Windows.Media.ImageBrush(_artBitmap) { Stretch = Stretch.UniformToFill };
            pb.Freeze();
            PillArtBorder.Background = pb;
            PillVArtInner.Background = pb;
        }
        else
        {
            ArtSquareBorder.Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2D, 0x38));
            VinylLabelEllipse.Fill = (Brush)Resources["AccentSoftBrush"];
            PillArtBorder.Background = (Brush)Resources["AccentSoftBrush"];
            PillVArtInner.Background = (Brush)Resources["AccentSoftBrush"];
        }
    }

    private void ApplyMediaUi()
    {
        bool show = _settings.ShowMedia && !_mediaSnap.IsEmpty;
        if (!show)
        {
            MediaCard.Visibility = Visibility.Collapsed;
            PillDateStack.Visibility = Visibility.Visible;
            PillMediaStack.Visibility = Visibility.Collapsed;
            _lastPillLyricText = "\u0000";
            _inlineMediaKey = "";
            ClearInlineVideoFrame();
            InlineVideoHost.Visibility = Visibility.Collapsed;
            _videoSubs.Stop();
            BrowserPipRelay.Close("隐藏媒体卡片");
            _inlinePipRelay = false;
            _miniWindow?.HideMini();
            if (!_settings.ShowMedia) RefreshStackUi(false);
            UpdateWaveTimer();
            if (_state == IslandState.Detail) UpdateDetailHeightIfOpen();
            RefreshPillVisuals();
            return;
        }
        MediaCard.Visibility = Visibility.Visible;
        PillDateStack.Visibility = Visibility.Collapsed;
        PillMediaStack.Visibility = Visibility.Visible;
        PillTrack.Text = _mediaSnap.Title;
        PillTrack.ToolTip = _mediaSnap.Title + (string.IsNullOrWhiteSpace(_mediaSnap.Artist) ? "" : " · " + _mediaSnap.Artist);
        MediaTitle.Text = _mediaSnap.Title;
        MediaTitle.ToolTip = _mediaSnap.Title;
        string playerName = MediaService.FriendlyPlayerName(_mediaSnap.SourceApp);
        string artistText = string.IsNullOrWhiteSpace(_mediaSnap.Artist) ? "未知歌手" : _mediaSnap.Artist;
        MediaArtist.Text = playerName.Length > 0 ? artistText + " · " + playerName : artistText;
        MediaArtist.ToolTip = MediaArtist.Text;
        MediaSourceText.Text = playerName;
        string jumpTarget = MediaJumpTargetName(_mediaSnap.SourceApp);
        BtnMediaJump.Content = "回到 " + jumpTarget;
        BtnMediaJump.ToolTip = $"跳回正在播放的 {jumpTarget} 窗口（例如 Edge 里的 B 站视频），直接接着看或回复";
        MediaSourceText.ToolTip = $"点「回到 {jumpTarget}」即可跳回播放窗口";
        bool browserMedia = IsBrowserSource(_mediaSnap.SourceApp);
        bool inlineOn = browserMedia && _settings.ShowInlineVideo;
        InlineVideoHost.Visibility = inlineOn ? Visibility.Visible : Visibility.Collapsed;
        if (!inlineOn && (_inlineHasFrame || _inlineBitmap != null)) ClearInlineVideoFrame();
        if (!inlineOn) SyncPipRelayLifetime("岛内小屏关闭");
        _inlineCapture.AllowBackgroundKeepAlive = _settings.VideoKeepAlive;
        UpdateInlineVideoChrome(_videoInfo);
        UpdateInlineControls(_videoInfo);
        BtnVideoMini.Visibility = browserMedia && _settings.EnableMiniVideo ? Visibility.Visible : Visibility.Collapsed;
        if (browserMedia && !_settings.EnableMiniVideo) _miniWindow?.HideMini();
        BtnMediaStop.ToolTip = browserMedia
            ? $"停止当前视频（{jumpTarget} 不支持停止时自动暂停），不想看就一键停下"
            : "停止当前音乐 / 媒体（播放器不支持停止时自动暂停）";
        BtnMediaJump.Opacity = _settings.AllowQuickJump ? 1 : 0.45;
        MediaActionHint.Opacity = 0;
        MediaActionHint.BeginAnimation(OpacityProperty, null);
        BtnMediaPlay.Content = _mediaSnap.IsPlaying ? "\uE769" : "\uE768";
        CoverBadgeGlyph.Text = _mediaSnap.IsPlaying ? "\uE769" : "\uE768";

        string style = _settings.ShowWave ? _settings.MediaVisualStyle : "off";
        DetailWave.Mode = style;
        DetailWave.Visibility = style == "off" ? Visibility.Collapsed : Visibility.Visible;

        // 封面样式三选一：圆角方封面 / 黑胶唱片 / 不显示封面；浏览器视频内嵌动态小窗优先显示视频，不叠无意义的音符占位
        string artStyle = _settings.ArtworkStyle is "vinyl" or "off" ? _settings.ArtworkStyle : "square";
        CoverHost.Visibility = (inlineOn || artStyle == "off") ? Visibility.Collapsed : Visibility.Visible;
        ArtSquareHost.Visibility = artStyle == "square" ? Visibility.Visible : Visibility.Collapsed;
        ArtVinylHost.Visibility = artStyle == "vinyl" ? Visibility.Visible : Visibility.Collapsed;
        ArtFallbackNote.Visibility = artStyle == "square" && _artBitmap == null ? Visibility.Visible : Visibility.Collapsed;
        if (CoverBadgeGlyph.Parent is Border badgeBorder)
            badgeBorder.Visibility = (inlineOn || artStyle == "off") ? Visibility.Collapsed : Visibility.Visible;

        ApplyPillVideoThumbState();

        ApplyMediaChoiceStates();
        MediaLyrics.Visibility = LyricsVisibleNow() ? Visibility.Visible : Visibility.Collapsed;
        UpdateVideoSubtitleTarget(_mediaSnap);
        UpdateMediaProgress();
        UpdateDetailHeightIfOpen();
        UpdateWaveTimer();
        UpdateVinylAnimation();
        RefreshPillVisuals();
    }

    private void ApplyMediaChoiceStates()
    {
        StyleMiniChip(BtnArtSquare, _settings.ArtworkStyle == "square");
        StyleMiniChip(BtnArtVinyl, _settings.ArtworkStyle == "vinyl");
        StyleMiniChip(BtnArtOff, _settings.ArtworkStyle == "off");
        bool browser = IsBrowserVideoActive();
        StyleMiniChip(BtnLyricToggle, browser ? _settings.ShowVideoSubtitles : _settings.ShowLyrics);
        bool waveOn = _settings.ShowWave;
        StyleMiniChip(BtnWaveWave, waveOn && _settings.MediaVisualStyle == "wave");
        StyleMiniChip(BtnWaveBars, waveOn && _settings.MediaVisualStyle == "bars");
        StyleMiniChip(BtnWaveDots, waveOn && _settings.MediaVisualStyle == "dots");
        StyleMiniChip(BtnWaveOff, !waveOn || _settings.MediaVisualStyle == "off");
        ApplyPillLyricStyle();
    }

    /// <summary>胶囊里的两行歌词 / 网页视频字幕样式与快捷开关状态（与设置、详情卡、右键菜单保持同步；胶囊内不再显示「词」按钮）。</summary>
    private void ApplyPillLyricStyle()
    {
        bool browser = IsBrowserVideoActive();
        bool on = browser ? _settings.ShowVideoSubtitles : _settings.ShowLyrics;
        bool showSecond = on && (!browser || CurrentVideoSubtitleOrEmpty().Length > 0);
        _pillTwoLineState = showSecond;
        double lyricW = _settings.PillCompact ? 198 : 236;
        PillLyric.Visibility = showSecond ? Visibility.Visible : Visibility.Collapsed;
        PillVLyric.Visibility = showSecond ? Visibility.Visible : Visibility.Collapsed;
        if (showSecond)
        {
            PillMediaText.Width = lyricW;
            PillTrack.MaxWidth = lyricW;
            PillLyric.MaxWidth = lyricW;
            PillTrack.FontSize = 10.8;
            PillTrack.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        }
        else
        {
            PillMediaText.Width = double.NaN;
            PillTrack.FontSize = 12.5;
            PillTrack.MaxWidth = _settings.PillCompact ? 112 : 160;
            PillTrack.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        }
        string word = browser ? "字幕" : "歌词";
        string tipOn = browser ? "网页视频字幕已开启（点一下直接关闭灵动岛字幕）" : "歌词已开启（点一下直接关闭灵动岛歌词）";
        string tipOff = browser ? "网页视频字幕已关闭（点一下开启；需在视频里开启 CC / 字幕）" : "歌词已关闭（点一下直接开启灵动岛歌词）";
        PillLyric.ToolTip = on ? tipOn : "";
        PillVLyric.ToolTip = on ? tipOn : "";
        BtnLyricToggle.Content = on ? $"{word} 开" : $"{word} 关";
        BtnLyricToggle.ToolTip = on ? tipOn : tipOff;
    }

    private void SetPillLyricText(string text)
    {
        if (text == _lastPillLyricText) return;
        bool first = _lastPillLyricText.Length == 0 || _lastPillLyricText == "\u0000";
        _lastPillLyricText = text;
        if (!LyricsOrSubtitleOn() || !_pillTwoLineState)
        {
            PillLyric.Text = "";
            PillVLyric.Text = "";
            return;
        }
        PillLyric.Text = text;
        string v = text.Length > 11 ? text.Substring(0, 10) + "…" : text;
        PillVLyric.Text = v;
        if (!first && _state == IslandState.Pill && IsVisible && !string.IsNullOrEmpty(text))
        {
            try
            {
                var anim = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                PillLyric.BeginAnimation(OpacityProperty, anim);
                PillVLyric.BeginAnimation(OpacityProperty, anim);
            }
            catch { }
        }
    }

    /// <summary>胶囊歌词 / 详情卡「歌词·字幕」按钮 / 右键菜单 共用的开关；网页视频切字幕，音乐切歌词，即时持久化并同步 UI。</summary>
    private void ToggleLyrics(string source = "灵动岛快捷开关")
    {
        if (IsBrowserVideoActive())
        {
            ToggleVideoSubtitles(source);
            return;
        }
        _settings.ShowLyrics = !_settings.ShowLyrics;
        _lastLyricText = "\u0000";
        _lastPillLyricText = "\u0000";
        if (_settings.ShowLyrics) EnsureLyricsForCurrent();
        else _lyricFallbackTimer.Stop();
        SettingsService.Save(_settings);
        _settingsWindow?.ReloadFrom(_settings);
        ApplyMediaUi();
        _suppressHoverUntilLeave = true;
        _hoverTimer.Stop();
        Log.Write($"歌词显示已切换：{(_settings.ShowLyrics ? "开启" : "关闭")}（{source}）");
    }

    private void ToggleVideoSubtitles(string source = "灵动岛快捷开关")
    {
        _settings.ShowVideoSubtitles = !_settings.ShowVideoSubtitles;
        _lastVideoSubtitle = "\u0000";
        _lastPillLyricText = "\u0000";
        SettingsService.Save(_settings);
        _settingsWindow?.ReloadFrom(_settings);
        UpdateVideoSubtitleTarget(_mediaSnap);
        _miniWindow?.UpdateSubtitle(_settings.ShowVideoSubtitles ? _videoInfo.Text : "");
        ApplyMediaUi();
        _suppressHoverUntilLeave = true;
        _hoverTimer.Stop();
        Log.Write($"网页视频字幕已切换：{(_settings.ShowVideoSubtitles ? "开启" : "关闭")}（{source}）");
    }

    private void PillLyric_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!LyricsOrSubtitleOn() || _isDragging) return;
        e.Handled = true;
        ToggleLyrics("点击胶囊歌词");
    }

    private static void StyleMiniChip(Button b, bool active)
    {
        if (b == null) return;
        b.SetResourceReference(Button.BackgroundProperty, active ? "AccentSoftBrush" : "ChipBrush");
        b.SetResourceReference(Button.ForegroundProperty, active ? "AccentBrush" : "TextSecondaryBrush");
        b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private double EffectiveDurationSec()
    {
        double d = _mediaSnap.Duration.TotalSeconds;
        if (d > 1) return d;
        return _lyrics != null && _lyrics.Lines.Count > 0 ? _lyrics.Lines[^1].Time + 15 : 0;
    }

    private void ReconcilePlaybackClock(MediaSnapshot snap)
    {
        DateTime now = DateTime.UtcNow;
        if (snap.IsEmpty)
        {
            _clkPos = 0; _clkWallUtc = default; _clkTrackKey = ""; _clkPlaying = false;
            return;
        }
        string tk = snap.Title + "|" + snap.Artist;
        double rawSec = snap.Position.TotalSeconds;
        double predicted = _clkWallUtc == default ? rawSec
            : (_clkPlaying ? _clkPos + Math.Clamp((now - _clkWallUtc).TotalSeconds, 0, 3600) : _clkPos);

        if (_clkWallUtc == default || tk != _clkTrackKey)
        {
            // 新曲目：可信时间轴用播放器起始进度，不可信时间轴（如恒报 0 的播放器）从片头起平滑跟唱
            _clkPos = snap.TimelineReliable ? Math.Max(0, rawSec) : 0;
        }
        else if (snap.IsPlaying)
        {
            if (!_clkPlaying)
            {
                // 暂停恢复：默认从冻结位置继续；可信时间轴则采用播放器报告位置
                if (snap.TimelineReliable) _clkPos = Math.Max(0, rawSec);
            }
            else if (snap.TimelineReliable)
            {
                // 播放器上报进度常常几秒才刷新一次（落后于真实播放），不能一落后就回拉，否则歌词会倒退。
                // 往前跳 2.5s 以上视为拖动/切段立即校准；明显落后 6s 以上才当成向后拖动。
                double delta = rawSec - predicted;
                if (delta > 2.5 || delta < -6.0) _clkPos = Math.Max(0, rawSec);
            }
        }
        else
        {
            if (_clkPlaying) _clkPos = Math.Max(0, predicted);
            else if (snap.TimelineReliable) _clkPos = Math.Max(0, rawSec);
        }
        _clkWallUtc = now;
        _clkTrackKey = tk;
        _clkPlaying = snap.IsPlaying;
    }

    private (string Label, double Energy) ComputeSection(double pos)
    {
        double dur = EffectiveDurationSec();
        if (_lyrics != null && _lyrics.IsChorus(pos)) return ("高潮", 0.95);
        if (_lyrics != null && _lyrics.Lines.Count > 0)
        {
            var lines = _lyrics.Lines;
            if (pos < lines[0].Time - 0.6) return ("前奏", 0.14);
            double last = lines[^1].Time;
            if (dur > 0 && pos > last + 4 && pos > Math.Max(last + 6, dur - 16)) return ("尾奏", 0.14);
            LyricLine? prev = null, next = null;
            foreach (var l in lines)
            {
                if (l.Time <= pos) prev = l; else { next = l; break; }
            }
            if (prev != null && next != null && next.Time - prev.Time >= 8 && pos > prev.Time + 0.8 && pos < next.Time - 0.6)
                return ("间奏", 0.14);
            return ("", 0.56);
        }
        if (dur > 45)
        {
            if (pos < 9) return ("前奏", 0.14);
            if (pos > dur - 13) return ("尾奏", 0.14);
        }
        return ("", 0.58);
    }

    private double CurrentMediaPos()
    {
        double pos = _clkWallUtc == default ? _mediaSnap.Position.TotalSeconds
            : (_clkPlaying ? _clkPos + Math.Clamp((DateTime.UtcNow - _clkWallUtc).TotalSeconds, 0, 3600) : _clkPos);
        double dur = EffectiveDurationSec();
        if (dur > 0 && pos > dur) pos = dur;
        return Math.Max(0, pos);
    }

    private void UpdateMediaProgress()
    {
        if (_mediaSnap.IsEmpty || !_settings.ShowMedia) return;
        bool browser = IsBrowserVideoActive();
        double pos = CurrentMediaPos();
        double dur = EffectiveDurationSec();
        ProgressScale.ScaleX = dur > 1 ? Math.Clamp(pos / dur, 0, 1) : 0;
        var (label, energy) = browser ? ("", _mediaSnap.IsPlaying ? 0.62 : 0.08) : ComputeSection(pos);
        DetailWave.SetEnergy(energy, _mediaSnap.IsPlaying);
        PillWave.SetEnergy(energy, _mediaSnap.IsPlaying);
        PillVWave.SetEnergy(energy, _mediaSnap.IsPlaying);
        if (label != _lastSectionLabel)
        {
            _lastSectionLabel = label;
            MediaSectionText.Text = label;
            MediaSectionChip.Visibility = string.IsNullOrEmpty(label) ? Visibility.Collapsed : Visibility.Visible;
        }
        if (browser)
        {
            string sub = CurrentVideoSubtitleOrEmpty();
            bool wantTwo = _settings.ShowVideoSubtitles && sub.Length > 0;
            if (wantTwo != _pillTwoLineState) ApplyPillLyricStyle();
            string target = MediaJumpTargetName(_mediaSnap.SourceApp);
            string lyr;
            string pillLyric;
            if (!_settings.ShowVideoSubtitles) { lyr = ""; pillLyric = ""; }
            else if (sub.Length > 0) { lyr = sub; pillLyric = sub; }
            else if (_videoInfo.Hwnd == IntPtr.Zero)
            {
                lyr = $"未找到 {target} 播放窗口 · 点「回到 {target}」恢复";
                pillLyric = "";
            }
            else
            {
                lyr = "未检测到字幕 · 在视频里开启 CC / 字幕即可同步";
                pillLyric = "";
            }
            MediaLyrics.Visibility = _settings.ShowVideoSubtitles ? Visibility.Visible : Visibility.Collapsed;
            if (lyr != _lastVideoSubtitle)
            {
                _lastVideoSubtitle = lyr;
                MediaLyrics.Text = lyr;
                MediaLyrics.ToolTip = lyr;
            }
            SetPillLyricText(pillLyric);
            return;
        }
        string lyrMusic;
        string pillLyricMusic;
        if (!_settings.ShowLyrics) { lyrMusic = ""; pillLyricMusic = ""; }
        else if (_lyrics != null)
        {
            var line = CurrentLyricLine(pos);
            lyrMusic = line == null ? "" : (string.IsNullOrWhiteSpace(line.Text) ? "♪" : line.Text.Trim());
            if (lyrMusic.Length == 0) lyrMusic = "♪";
            pillLyricMusic = lyrMusic;
        }
        else if (_lyricsLoading)
        {
            lyrMusic = "正在联网匹配歌词…";
            pillLyricMusic = "歌词匹配中…";
        }
        else
        {
            lyrMusic = _settings.OnlineLyrics ? "暂无在线歌词 · 点底部歌词夹放入 .lrc" : "未匹配歌词 · 点歌词夹放入 .lrc（或开启联网匹配）";
            pillLyricMusic = "暂无歌词";
        }
        MediaLyrics.Visibility = _settings.ShowLyrics ? Visibility.Visible : Visibility.Collapsed;
        if (lyrMusic != _lastLyricText)
        {
            _lastLyricText = lyrMusic;
            MediaLyrics.Text = lyrMusic;
            MediaLyrics.ToolTip = lyrMusic;
        }
        SetPillLyricText(pillLyricMusic);
    }

    private bool IsBrowserVideoActive() => !_mediaSnap.IsEmpty && _settings.ShowMedia && IsBrowserSource(_mediaSnap.SourceApp);
    private bool LyricsOrSubtitleOn() => IsBrowserVideoActive() ? _settings.ShowVideoSubtitles : _settings.ShowLyrics;
    private bool LyricsVisibleNow() => IsBrowserVideoActive() ? _settings.ShowVideoSubtitles : _settings.ShowLyrics;
    private string CurrentVideoSubtitleOrEmpty() => _settings.ShowVideoSubtitles ? (_videoInfo.Text ?? "").Trim() : "";

    private void UpdateWaveTimer()
    {
        _waveTimer.Stop();
        _lyricFallbackTimer.Stop();
        bool waveActive = _settings.ShowWave && _settings.MediaVisualStyle != "off";
        PillWave.Visibility = Visibility.Collapsed;
        PillVWave.Visibility = Visibility.Collapsed;
        if (_disposed || !_settings.Enabled || !_settings.ShowMedia || _mediaSnap.IsEmpty)
        {
            RefreshPillVisuals();
            UpdateVinylAnimation();
            return;
        }

        if (_state == IslandState.Pill)
        {
            bool waveShown = false;
            if (waveActive && _mediaSnap.IsPlaying && IsVisible)
            {
                string ws = _settings.MediaVisualStyle;
                if (!IsVertical())
                {
                    PillWave.Mode = ws is "wave" or "bars" or "dots" ? ws : "bars";
                    PillWave.Visibility = Visibility.Visible;
                }
                else
                {
                    PillVWave.Mode = ws is "wave" or "bars" or "dots" ? ws : "bars";
                    PillVWave.Visibility = Visibility.Visible;
                }
                _waveTimer.Interval = TimeSpan.FromMilliseconds(85); // 胶囊里低频轻律动，省电
                _waveTimer.Start();
                waveShown = true;
            }
            // 胶囊里显示歌词 / 网页视频字幕时：即使律动关掉，也用 250ms 低频定时器刷新进度（开销几乎为零）
            if (!waveShown && LyricsOrSubtitleOn() && _mediaSnap.IsPlaying && IsVisible)
                _lyricFallbackTimer.Start();
        }
        else if (_state == IslandState.Detail && MediaCard.Visibility == Visibility.Visible)
        {
            if (_mediaSnap.IsPlaying && waveActive)
            {
                _waveTimer.Interval = TimeSpan.FromMilliseconds(33);
                _waveTimer.Start();
            }
            else if (_mediaSnap.IsPlaying)
            {
                // 律动关或暂停时也保证歌词与进度条准确更新（低频刷新几乎零开销）
                _lyricFallbackTimer.Start();
                DetailWave.SetEnergy(0.04, false);
                DetailWave.Step(0.033);
            }
            else
            {
                DetailWave.SetEnergy(0.04, false);
                DetailWave.Step(0.033);
                UpdateMediaProgress();
            }
        }
        UpdateVinylAnimation();
    }

    private void WaveTimer_Tick()
    {
        if (_disposed || !_settings.Enabled || (_state != IslandState.Detail && _state != IslandState.Pill))
        { _waveTimer.Stop(); return; }
        UpdateMediaProgress();
        double dt = Math.Clamp(_waveTimer.Interval.TotalSeconds, 0.01, 0.2);
        if (_state == IslandState.Detail) DetailWave.Step(dt);
        else if (IsVertical()) PillVWave.Step(dt);
        else PillWave.Step(dt);
        UpdateVinylAnimation();
        if (!_mediaSnap.IsPlaying) UpdateWaveTimer();
    }

    private void UpdateVinylAnimation()
    {
        try
        {
            bool shouldSpin = !_disposed && IsVisible && _state == IslandState.Detail &&
                              _settings.ShowMedia && !_mediaSnap.IsEmpty && _mediaSnap.IsPlaying &&
                              _settings.ArtworkStyle == "vinyl" && ArtVinylHost.Visibility == Visibility.Visible;
            if (shouldSpin && !_vinylAnimating)
            {
                double from = VinylRotate.Angle;
                var da = new DoubleAnimation(from, from + 360, TimeSpan.FromSeconds(14)) { RepeatBehavior = RepeatBehavior.Forever };
                VinylRotate.BeginAnimation(RotateTransform.AngleProperty, da);
                _vinylAnimating = true;
            }
            else if (!shouldSpin && _vinylAnimating)
            {
                StopVinylAnim();
            }
        }
        catch { }
    }

    private void StopVinylAnim()
    {
        try
        {
            double cur = VinylRotate.Angle;
            VinylRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            VinylRotate.Angle = cur;
        }
        catch { }
        _vinylAnimating = false;
    }

    private async void CoverHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_media != null) await _media.TogglePlayPauseAsync();
    }

    private async void BtnMediaPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_media == null) return;
        bool wasPlaying = _mediaSnap.IsPlaying;
        await _media.TogglePlayPauseAsync();
        await _media.RefreshNowAsync();
        ShowMediaActionHint(wasPlaying ? "已暂停" : "继续播放");
    }

    private async void BtnMediaPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_media == null) return;
        await _media.SkipPreviousAsync();
        await _media.RefreshNowAsync();
        ShowMediaActionHint("上一首");
    }

    private async void BtnMediaNext_Click(object sender, RoutedEventArgs e)
    {
        if (_media == null) return;
        await _media.SkipNextAsync();
        await _media.RefreshNowAsync();
        ShowMediaActionHint("下一首");
    }

    private static bool IsBrowserSource(string sourceApp) => BrowserSupport.IsBrowserApp(sourceApp);

    private static string MediaJumpTargetName(string sourceApp)
    {
        string browser = BrowserSupport.ShortName(sourceApp);
        if (BrowserSupport.IsBrowserApp(sourceApp)) return browser;
        string s = (sourceApp ?? "").ToLowerInvariant();
        if (s.Contains("applemusic") || s.Contains("apple.music") || s.Contains("itunes")) return "Apple Music";
        if (s.Contains("kugou") || s.Contains("kgmusic")) return "酷狗";
        if (s.Contains("netease") || s.Contains("cloudmusic") || s.Contains("163")) return "网易云";
        if (s.Contains("qqmusic")) return "QQ音乐";
        if (s.Contains("spotify")) return "Spotify";
        if (s.Contains("potplayer")) return "PotPlayer";
        if (s.Contains("vlc")) return "VLC";
        return "播放器";
    }

    private void ShowMediaActionHint(string text)
    {
        try
        {
            MediaActionHint.BeginAnimation(OpacityProperty, null);
            MediaActionHint.Text = text;
            MediaActionHint.Opacity = 1;
            _mediaActionTimer.Stop();
            _mediaActionTimer.Start();
        }
        catch { }
    }

    private void BtnMediaJump_Click(object sender, RoutedEventArgs e)
    {
        if (_mediaSnap.IsEmpty) return;
        if (!_settings.AllowQuickJump)
        {
            ShowMediaActionHint("快捷跳回已关闭");
            return;
        }
        string target = MediaJumpTargetName(_mediaSnap.SourceApp);
        try { BackgroundKeepAlive.Deactivate(false); } catch { } // 若后台续播正把浏览器设成不可见，先恢复可见再跳回
        try { BrowserPipRelay.Close("跳回浏览器"); } catch { }
        _inlinePipRelay = false;
        bool ok = VolumeService.BringMediaSourceToFront(_mediaSnap.SourceApp, _mediaSnap.Title);
        ShowMediaActionHint(ok ? $"已跳回 {target}" : $"没找到 {target} 窗口");
        Log.Write(ok ? $"媒体快捷跳回：{target}（{_mediaSnap.Title}）" : $"媒体快捷跳回失败：未找到 {target} 窗口（{_mediaSnap.SourceApp}）");
    }

    private void BtnMediaVolDown_Click(object sender, RoutedEventArgs e) => AdjustVolume(-5, true);
    private void BtnMediaVolUp_Click(object sender, RoutedEventArgs e) => AdjustVolume(5, true);

    private async void BtnMediaStop_Click(object sender, RoutedEventArgs e)
    {
        if (_media == null) return;
        string res = await _media.StopAsync();
        await _media.RefreshNowAsync();
        ShowMediaActionHint(res == "stopped" ? "已停止播放" : res == "paused" ? "已暂停播放" : "播放器暂不支持停止");
        Log.Write($"媒体停止：{res}（{_mediaSnap.Title}）");
    }

    private void BtnMediaChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string tag) return;
        if (tag == "lyric") { ToggleLyrics("详情卡歌词按钮"); return; }
        switch (tag)
        {
            case "art_square": _settings.ArtworkStyle = "square"; break;
            case "art_vinyl": _settings.ArtworkStyle = "vinyl"; break;
            case "art_off": _settings.ArtworkStyle = "off"; break;
            case "wave": case "bars": case "dots":
                _settings.MediaVisualStyle = tag;
                _settings.ShowWave = true;
                break;
            case "off":
                _settings.MediaVisualStyle = "off";
                _settings.ShowWave = false;
                break;
        }
        SettingsService.Save(_settings);
        _settingsWindow?.ReloadFrom(_settings);
        ApplyMediaUi();
    }

    // ================= 1.2.5：全网浏览器后台识别、岛内动态视频小窗与字幕 =================
    private static readonly Brush InlineLiveBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x5B, 0x6B));
    private static readonly Brush InlineBackBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xB4, 0x5C));

    /// <summary>胶囊缩略图状态：浏览器视频且开启岛内小窗时，用动态缩略图替代专辑封面 / 音符；其他情况保持原样。</summary>
    private void ApplyPillVideoThumbState()
    {
        if (PillVideoThumbBorder == null || PillArtBorder == null || PillMusicNote == null) return;
        bool vidThumb = IsBrowserVideoActive() && _settings.ShowInlineVideo;
        bool showArt = _settings.PillShowArtwork && _settings.ArtworkStyle != "off" && _artBitmap != null;
        PillVideoThumbBorder.Visibility = vidThumb ? Visibility.Visible : Visibility.Collapsed;
        PillVideoThumbFallback.Visibility = vidThumb && !_inlineHasFrame ? Visibility.Visible : Visibility.Collapsed;
        PillVVideoThumbBorder.Visibility = vidThumb ? Visibility.Visible : Visibility.Collapsed;
        PillVVideoThumbFallback.Visibility = vidThumb && !_inlineHasFrame ? Visibility.Visible : Visibility.Collapsed;
        if (vidThumb)
        {
            PillArtBorder.Visibility = Visibility.Collapsed;
            PillMusicNote.Visibility = Visibility.Collapsed;
            PillVArtBorder.Visibility = Visibility.Collapsed;
        }
        else
        {
            PillArtBorder.Visibility = showArt ? Visibility.Visible : Visibility.Collapsed;
            PillMusicNote.Visibility = showArt ? Visibility.Collapsed : Visibility.Visible;
            PillVArtBorder.Visibility = showArt ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ClearInlineVideoFrame()
    {
        _inlineHasFrame = false;
        _inlineFailStreak = 0;
        _inlineBitmap = null;
        try { _inlineCapture.ReleaseDynamicCapture(); } catch { }
        if (InlineVideoImage == null) return;
        InlineVideoImage.Source = null;
        PillVideoThumb.Source = null;
        PillVVideoThumb.Source = null;
        InlineVideoPlaceholder.Visibility = Visibility.Visible;
        PillVideoThumbFallback.Visibility = Visibility.Visible;
        PillVVideoThumbFallback.Visibility = Visibility.Visible;
        ApplyPillVideoThumbState();
    }

    /// <summary>当前是否存在正在显示的视频画面（岛内小屏详情卡 或 独立小窗）；只有此时才保留后台画中画中继。</summary>
    private bool HasVisibleVideoSurface =>
        _miniWindow?.IsOpen == true ||
        (IsBrowserVideoActive() && _settings.ShowMedia && _settings.ShowInlineVideo && _state == IslandState.Detail);

    private void SyncPipRelayLifetime(string reason)
    {
        try
        {
            if (HasVisibleVideoSurface) return;
            if (BrowserPipRelay.AnyActive) BrowserPipRelay.Close(reason);
            _inlinePipRelay = false;
        }
        catch { }
    }

    private void RequestInlinePipRelay(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !_settings.VideoKeepAlive) return;
        long now = Environment.TickCount64;
        if (now - _inlinePipRequestTicks < 2800) return;
        _inlinePipRequestTicks = now;
        _ = Task.Run(() =>
        {
            try { BrowserPipRelay.TryActivate(hwnd); } catch { }
        });
    }

    /// <summary>把浏览器原生画中画窗口对齐到岛内小屏的视频画面区域正后方（物理像素，按 DPI 换算）。</summary>
    private bool TryAlignPipToInline()
    {
        try
        {
            if (!IsVisible || InlineVideoArea == null) return false;
            UpdateLayout();
            if (InlineVideoArea.ActualWidth < 40 || InlineVideoArea.ActualHeight < 30) return false;
            var origin = InlineVideoArea.PointToScreen(new Point(0, 0));
            var dpi = VisualTreeHelper.GetDpi(InlineVideoArea);
            int w = (int)Math.Round(InlineVideoArea.ActualWidth * dpi.DpiScaleX);
            int h = (int)Math.Round(InlineVideoArea.ActualHeight * dpi.DpiScaleY);
            if (w < 80 || h < 60) return false;
            IntPtr host = IntPtr.Zero;
            try { host = new System.Windows.Interop.WindowInteropHelper(this).Handle; } catch { }
            return BrowserPipRelay.AlignToTarget(new Int32Rect((int)Math.Round(origin.X), (int)Math.Round(origin.Y), w, h), host);
        }
        catch { return false; }
    }

    private void UpdateInlineVideoChrome(WebVideoInfo? info)
    {
        if (InlineVideoBadgeText == null) return;
        info ??= new WebVideoInfo();
        bool pip = _inlinePipRelay && info.Hwnd != IntPtr.Zero && BrowserPipRelay.IsActiveFor(info.Hwnd);
        bool kept = pip && _inlineHasFrame && _inlineFailStreak < 3;
        bool min = info.IsMinimized && info.Hwnd != IntPtr.Zero;
        bool stale = !min && !kept && _inlineFailStreak >= 3;
        string badge = kept ? (pip ? "后台小窗 · 实时画面" : "后台续播 · 实时画面")
            : pip ? "后台小窗 · 正在接画面"
            : min ? (_settings.VideoKeepAlive ? "正在接管后台小窗…" : "已最小化 · 字幕同步")
            : (stale ? "后台播放 · 字幕同步" : "小窗预览");
        if (InlineVideoBadgeText.Text != badge)
        {
            InlineVideoBadgeText.Text = badge;
            InlineVideoDot.Fill = (min || stale || (pip && !kept)) ? InlineBackBrush : InlineLiveBrush;
        }
        if (!_inlineHasFrame)
        {
            if (info.Hwnd == IntPtr.Zero)
            {
                InlineVideoPlaceholderTitle.Text = "正在识别浏览器视频…";
                InlineVideoPlaceholderSub.Text = "找到正在播放的浏览器窗口后自动挂到灵动岛上";
            }
            else if (pip)
            {
                InlineVideoPlaceholderTitle.Text = "正在连接后台小窗画面…";
                InlineVideoPlaceholderSub.Text = "浏览器最小化或被遮挡也能继续看实时画面，马上就好";
            }
            else if (min)
            {
                if (_settings.VideoKeepAlive)
                {
                    InlineVideoPlaceholderTitle.Text = "正在接管后台小窗…";
                    InlineVideoPlaceholderSub.Text = "浏览器最小化也不停画面，马上就好（不抢焦点、不跳窗口）";
                }
                else
                {
                    InlineVideoPlaceholderTitle.Text = "浏览器已最小化 · 字幕继续同步";
                    InlineVideoPlaceholderSub.Text = "到设置打开「后台续播」，最小化浏览器也能看实时小窗";
                }
            }
            else if (stale)
            {
                InlineVideoPlaceholderTitle.Text = "后台播放中 · 正在重试画面";
                InlineVideoPlaceholderSub.Text = "正在接管后台小窗；若一直拿不到画面，可点「回浏览器」或重开视频小窗";
            }
            else
            {
                InlineVideoPlaceholderTitle.Text = "正在抓取视频画面…";
                InlineVideoPlaceholderSub.Text = "只抓取浏览器里的视频画面，不录音、不上传";
            }
        }
        UpdateInlineControls(info);
    }

    /// <summary>浏览器视频快照变空后延迟确认：自动连播切到下一条时通常几百毫秒内恢复，不必重启画中画。</summary>
    private async Task DelayCloseBrowserPipAsync(int seq)
    {
        try { await Task.Delay(2200); } catch { return; }
        try
        {
            await Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed || seq != _browserPipEmptySeq || !_mediaSnap.IsEmpty) return;
                _browserPipEmptyAt = 0;
                BrowserPipRelay.Close("浏览器视频结束");
                _inlinePipRelay = false;
                _miniWindow?.HideMini();
            }));
        }
        catch { }
    }

    /// <summary>同步岛内小屏的播放/音量/字幕/独立小窗按钮文案。</summary>
    private void UpdateInlineControls(WebVideoInfo? info = null)
    {
        if (BtnInlinePlay == null) return;
        bool playing = _mediaSnap.IsPlaying;
        BtnInlinePlay.Content = playing ? "暂停" : "播放";
        BtnInlineSub.Content = _settings.ShowVideoSubtitles ? "字幕开" : "字幕关";
        BtnInlineSub.Opacity = _settings.ShowVideoSubtitles ? 1.0 : 0.62;
        BtnInlineSub.ToolTip = _settings.ShowVideoSubtitles
            ? "浮光岛字幕同步：开（点一下关闭，胶囊不再显示字幕）"
            : "浮光岛字幕同步：关（不再读取网页字幕；网页自带 CC 请在播放器里关闭）";
        string vol = "—";
        try { vol = VolumeService.GetMute() ? "静音" : $"{(int)Math.Round(VolumeService.GetVolumePercent())}%"; } catch { }
        if (InlineVolText.Text != vol) InlineVolText.Text = vol;
        bool miniOpen = _miniWindow?.IsOpen ?? false;
        string modeText = miniOpen ? "收回岛内" : "独立小窗";
        if (BtnInlineToWindow.Content as string != modeText) BtnInlineToWindow.Content = modeText;
        if (BtnVideoMini != null)
        {
            string rowText = miniOpen ? "收回岛内" : "视频小窗";
            if (BtnVideoMini.Content as string != rowText) BtnVideoMini.Content = rowText;
        }
    }

    /// <summary>
    /// 岛内小屏抓帧（1.2.6）：
    /// 浏览器主窗口可见/前台 → WGC 直抓；最小化或被遮挡拿不到帧 → 后台接管浏览器原生画中画（沉在后面，不抢焦点）再 WGC 抓帧，
    /// 保证实时画面绝不白屏；收起详情卡/回浏览器/退出时关闭中继，把视频还给网页。独立小窗打开时让出抓帧权。
    /// </summary>
    private async Task TickInlineVideoAsync()
    {
        if (_disposed || _inlineBusy) return;
        if (_miniWindow?.IsOpen == true)
        {
            try { _inlineCapture.ReleaseDynamicCapture(); } catch { }
            _inlinePipRelay = false;
            UpdateInlineVideoChrome(_videoInfo);
            return;
        }
        if (!IsBrowserVideoActive() || !_settings.ShowInlineVideo || _state != IslandState.Detail)
        {
            // 胶囊态 / 详情收起 / 无网页视频：不抓帧、不保留后台画中画（不偷占浏览器和 GPU）
            try { _inlineCapture.ReleaseDynamicCapture(); } catch { }
            _inlinePipRelay = false;
            bool pipGrace = _mediaSnap.IsEmpty && BrowserPipRelay.AnyActive && _browserPipEmptyAt > 0
                && Environment.TickCount64 - _browserPipEmptyAt < 2600;
            if (!pipGrace) SyncPipRelayLifetime("岛内小屏不可见");
            return;
        }
        var info = _videoInfo;
        IntPtr hwnd = info.Hwnd;
        if (hwnd == IntPtr.Zero)
        {
            _inlineFailStreak++;
            UpdateInlineVideoChrome(info);
            _inlineVideoTimer.Interval = TimeSpan.FromMilliseconds(500);
            return;
        }

        bool browserFg = BrowserPipRelay.IsBrowserForeground(hwnd);
        if (browserFg && BrowserPipRelay.IsActiveFor(hwnd))
        {
            // 用户切回浏览器：退出中继，视频回网页正常渲染
            BrowserPipRelay.Close("浏览器回到前台");
            _inlinePipRelay = false;
        }
        bool usePip = BrowserPipRelay.TryGetSource(hwnd, out var pipHwnd, out var pipRect);
        if (usePip)
        {
            TryAlignPipToInline();
            _inlinePipRelay = true;
        }
        else _inlinePipRelay = false;

        if (info.IsMinimized && !usePip)
        {
            if (_settings.VideoKeepAlive && !browserFg)
            {
                // 浏览器最小化：触发/等待原生画中画中继，实时画面马上回来
                RequestInlinePipRelay(hwnd);
                _inlineFailStreak++;
                UpdateInlineVideoChrome(info);
                _inlineVideoTimer.Interval = TimeSpan.FromMilliseconds(240);
            }
            else
            {
                // 未开启后台续播：保留最后一帧 / 字幕，不反复空转、不偷占浏览器渲染
                UpdateInlineVideoChrome(info);
                _inlineVideoTimer.Interval = TimeSpan.FromMilliseconds(_inlineHasFrame ? 1100 : 800);
            }
            return;
        }
        _inlineBusy = true;
        _inlineCapture.AllowBackgroundKeepAlive = _settings.VideoKeepAlive;
        IntPtr capHwnd = usePip ? pipHwnd : hwnd;
        Int32Rect? capRect = usePip ? pipRect : (info.HasVideoRect ? (Int32Rect?)info.VideoRect : null);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool ok = false;
        bool kept = usePip;
        try { ok = await Task.Run(() => _inlineCapture.Capture(capHwnd, capRect, InlineVideoW, InlineVideoH)); }
        catch { ok = false; }
        sw.Stop();
        _inlineBusy = false;
        if (_disposed || !IsBrowserVideoActive() || !_settings.ShowInlineVideo || _state != IslandState.Detail || _miniWindow?.IsOpen == true) return;

        bool pipNow = BrowserPipRelay.IsActiveFor(hwnd);
        if (ok)
        {
            bool was = _inlineHasFrame;
            _inlineFailStreak = 0;
            if (_inlineBitmap == null || _inlineBitmap.PixelWidth != InlineVideoW || _inlineBitmap.PixelHeight != InlineVideoH)
                _inlineBitmap = new WriteableBitmap(InlineVideoW, InlineVideoH, 96, 96, PixelFormats.Bgr32, null);
            _inlineBitmap.WritePixels(new Int32Rect(0, 0, InlineVideoW, InlineVideoH), _inlineCapture.Buffer, InlineVideoW * 4, 0);
            if (!ReferenceEquals(InlineVideoImage.Source, _inlineBitmap)) InlineVideoImage.Source = _inlineBitmap;
            PillVideoThumb.Source = _inlineBitmap;
            PillVVideoThumb.Source = _inlineBitmap;
            _inlineHasFrame = true;
            InlineVideoPlaceholder.Visibility = Visibility.Collapsed;
            PillVideoThumbFallback.Visibility = Visibility.Collapsed;
            PillVVideoThumbFallback.Visibility = Visibility.Collapsed;
            if (!was) ApplyPillVideoThumbState();
            _inlinePipRelay = usePip || pipNow;
            UpdateInlineVideoChrome(info);
            long ms = sw.ElapsedMilliseconds;
            int next;
            if (kept) next = ms > 95 ? 340 : 200;
            else next = ms > 85 ? 620 : 420;
            _inlineVideoTimer.Interval = TimeSpan.FromMilliseconds(next);
        }
        else
        {
            _inlineFailStreak++;
            bool wantRelay = _settings.VideoKeepAlive && !browserFg && hwnd != IntPtr.Zero && !pipNow;
            if (wantRelay) RequestInlinePipRelay(hwnd);
            _inlinePipRelay = pipNow;
            if (pipNow && _inlineFailStreak >= 3)
            {
                // 连续拿不到帧时不要把旧帧冒充“实时画面”
                _inlineHasFrame = false;
                if (InlineVideoPlaceholder != null) InlineVideoPlaceholder.Visibility = Visibility.Visible;
            }
            UpdateInlineVideoChrome(info);
            int next = (wantRelay || pipNow) ? 240 : (_inlineHasFrame ? 900 : 550);
            _inlineVideoTimer.Interval = TimeSpan.FromMilliseconds(next);
        }
    }

    private static bool IsInsideButton(object? source)
    {
        var d = source as DependencyObject;
        while (d != null)
        {
            if (d is Button) return true;
            try { d = VisualTreeHelper.GetParent(d); } catch { break; }
        }
        return false;
    }

    private void InlineVideoHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource)) return; // 点控制条按钮时不被“点画面开小窗”抢走
        BtnVideoMini_Click(this, new RoutedEventArgs());
    }

    private void BtnInlinePlay_Click(object sender, RoutedEventArgs e) => BtnMediaPlay_Click(sender, e);
    private void BtnInlineVolDown_Click(object sender, RoutedEventArgs e) => AdjustVolume(-5, true);
    private void BtnInlineVolUp_Click(object sender, RoutedEventArgs e) => AdjustVolume(5, true);
    private void BtnInlineMute_Click(object sender, RoutedEventArgs e)
    {
        VolumeService.ToggleMute();
        RefreshVolText();
        ShowMediaActionHint(VolumeService.GetMute() ? "已静音" : "已取消静音");
        UpdateInlineControls(_videoInfo);
    }
    private void BtnInlineSub_Click(object sender, RoutedEventArgs e) => ToggleVideoSubtitles("岛内小屏");
    private void BtnInlineToWindow_Click(object sender, RoutedEventArgs e) => BtnVideoMini_Click(sender, e);
    private void BtnInlineBack_Click(object sender, RoutedEventArgs e) => BtnMediaJump_Click(sender, e);

    private void UpdateVideoSubtitleTarget(MediaSnapshot? snap)
    {
        bool browser = snap != null && !snap.IsEmpty && _settings.Enabled && !_coexistHidden && _settings.ShowMedia && IsBrowserSource(snap.SourceApp);
        bool want = browser && (_settings.ShowVideoSubtitles || _settings.EnableMiniVideo || _settings.ShowInlineVideo || (_miniWindow?.IsOpen ?? false));
        _videoSubs.SetReadSubtitles(_settings.ShowVideoSubtitles);
        _videoSubs.SetTarget(want ? snap : null, want);
    }

    private void VideoSubs_Changed(WebVideoInfo info)
    {
        if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke(new Action(() => VideoSubs_Changed(info))); return; }
        if (_disposed) return;
        _videoInfo = info;
        _inlineCapture.AllowBackgroundKeepAlive = _settings.VideoKeepAlive;
        if (!IsBrowserVideoActive()) return;
        _lastVideoSubtitle = "\u0000";
        if (IsBrowserSource(_mediaSnap.SourceApp) && !string.IsNullOrWhiteSpace(info.SiteName))
        {
            string curKey = MediaStackStore.MakeKey(_mediaSnap.SourceApp, _mediaSnap.Title, _mediaSnap.Artist);
            if (MediaStackStore.RefreshBrowserCategories(_stackEntries, curKey, info.SiteName))
            {
                MediaStackStore.ApplyLimits(_stackEntries, _settings.MediaStackMaxApps, _settings.MediaStackMaxPerApp);
                MediaStackStore.Save(_stackEntries);
                RefreshStackUi(false);
            }
        }
        UpdateMediaProgress();
        UpdateInlineVideoChrome(info);
        if (_settings.ShowInlineVideo && info.Hwnd != IntPtr.Zero && !_inlineBusy && _miniWindow?.IsOpen != true)
            _ = TickInlineVideoAsync();
        if (_miniWindow != null && _miniWindow.IsOpen)
            _miniWindow.UpdateSubtitle(_settings.ShowVideoSubtitles ? info.Text : "");
    }

    private VideoMiniContext? BuildMiniContext()
    {
        if (_mediaSnap.IsEmpty || !IsBrowserSource(_mediaSnap.SourceApp)) return null;
        int vol = 50; bool muted = false;
        try { vol = (int)Math.Round(VolumeService.GetVolumePercent()); muted = VolumeService.GetMute(); } catch { }
        return new VideoMiniContext
        {
            Snapshot = _mediaSnap,
            Hwnd = _videoInfo.Hwnd,
            VideoRect = _videoInfo.HasVideoRect ? _videoInfo.VideoRect : null,
            Subtitle = _videoInfo.Text,
            ShowSubtitles = _settings.ShowVideoSubtitles,
            SourceLabel = MediaJumpTargetName(_mediaSnap.SourceApp),
            SiteName = _videoInfo.SiteName ?? "",
            IsPlaying = _mediaSnap.IsPlaying,
            VolumePercent = vol,
            Muted = muted,
            BackgroundKept = BrowserPipRelay.IsActiveFor(_videoInfo.Hwnd),
            AllowKeepAlive = _settings.VideoKeepAlive,
            VolumeStep = (int)Math.Clamp(_settings.VideoMiniVolumeStep, 1, 20)
        };
    }

    private void BtnVideoMini_Click(object sender, RoutedEventArgs e)
    {
        if (!IsBrowserVideoActive()) { ShowMediaActionHint("当前没有网页视频"); return; }
        if (!_settings.EnableMiniVideo) { ShowMediaActionHint("视频小窗已在设置里关闭"); return; }
        try
        {
            if (_miniWindow?.IsOpen == true)
            {
                _miniWindow.HideMini();
                ShowMediaActionHint("已收回岛内小屏");
                UpdateInlineControls(_videoInfo);
                Log.Write("视频小窗已收回岛内小屏");
                return;
            }
            if (_miniWindow == null)
            {
                var w = new VideoMiniWindow { ContextProvider = BuildMiniContext };
                w.JumpRequested = () =>
                {
                    BrowserPipRelay.Close("小窗回浏览器");
                    _inlinePipRelay = false;
                    BackgroundKeepAlive.Deactivate(false);
                    if (_mediaSnap.IsEmpty) return;
                    bool ok = VolumeService.BringMediaSourceToFront(_mediaSnap.SourceApp, _mediaSnap.Title);
                    ShowMediaActionHint(ok ? "已回到播放窗口" : "没找到播放窗口");
                };
                w.PlayToggleRequested = async () =>
                {
                    if (_media == null) return;
                    await _media.TogglePlayPauseAsync();
                    await _media.RefreshNowAsync();
                };
                w.VolumeDeltaRequested = delta => AdjustVolume(delta, true);
                w.MuteToggleRequested = () =>
                {
                    VolumeService.ToggleMute();
                    RefreshVolText();
                    ShowMediaActionHint(VolumeService.GetMute() ? "已静音" : "已取消静音");
                };
                w.SubtitleToggleRequested = on =>
                {
                    if (_settings.ShowVideoSubtitles != on) ToggleVideoSubtitles("视频小窗");
                };
                w.LayoutChanged = l =>
                {
                    _settings.VideoMiniExpanded = l.Expanded;
                    _settings.VideoMiniLeft = l.Left; _settings.VideoMiniTop = l.Top;
                    _settings.VideoMiniWidth = l.Width; _settings.VideoMiniHeight = l.Height;
                    _settings.VideoMiniExpandedWidth = l.ExpandedWidth; _settings.VideoMiniExpandedHeight = l.ExpandedHeight;
                    SettingsService.Save(_settings);
                };
                w.Closed += (_, _) => { _miniWindow = null; SyncPipRelayLifetime("小窗关闭"); };
                w.PipReleaseRequested = () => SyncPipRelayLifetime("小窗收起");
                _miniWindow = w;
            }
            UpdateVideoSubtitleTarget(_mediaSnap);
            _miniWindow.ShowMini(new VideoMiniLayout
            {
                Expanded = _settings.VideoMiniExpanded,
                Left = _settings.VideoMiniLeft, Top = _settings.VideoMiniTop,
                Width = _settings.VideoMiniWidth, Height = _settings.VideoMiniHeight,
                ExpandedWidth = _settings.VideoMiniExpandedWidth, ExpandedHeight = _settings.VideoMiniExpandedHeight
            });
            _miniWindow.UpdateSubtitle(_settings.ShowVideoSubtitles ? _videoInfo.Text : "");
            UpdateInlineControls(_videoInfo);
            Log.Write($"打开视频小窗：{_mediaSnap.Title}");
        }
        catch (Exception ex)
        {
            Log.Write("打开视频小窗失败: " + ex.Message);
            ShowMediaActionHint("小窗打开失败");
        }
    }

    private void RefreshStackUi(bool animate)
    {
        if (StackCard == null) return;
        int maxApps = Math.Clamp(_settings.MediaStackMaxApps <= 0 ? _settings.MediaStackMax : _settings.MediaStackMaxApps, 1, 10);
        int maxPerApp = Math.Clamp(_settings.MediaStackMaxPerApp <= 0 ? 10 : _settings.MediaStackMaxPerApp, 1, 10);
        bool pruned = MediaStackStore.ApplyLimits(_stackEntries, maxApps, maxPerApp);
        if (pruned) MediaStackStore.Save(_stackEntries);

        bool hasActive = !_mediaSnap.IsEmpty && _settings.ShowMedia;
        string currentKey = hasActive ? MediaStackStore.MakeKey(_mediaSnap.SourceApp, _mediaSnap.Title, _mediaSnap.Artist) : "";
        var grouped = _stackEntries
            .GroupBy(e => string.IsNullOrWhiteSpace(e.Category) ? MediaStackStore.CategoryOf(e) : e.Category, StringComparer.OrdinalIgnoreCase)
            .Select(g => new { Name = g.Key, Items = g.OrderByDescending(x => x.SeenAtUtc).Take(maxPerApp).ToList(), Latest = g.Max(x => x.SeenAtUtc) })
            .OrderByDescending(g => g.Latest)
            .Take(maxApps)
            .ToList();
        string currentCategory = "";
        if (hasActive)
            currentCategory = _stackEntries.FirstOrDefault(e => string.Equals(e.Key, currentKey, StringComparison.OrdinalIgnoreCase))?.Category ?? "";

        // 当前播放内容变了 → 自动展开它所属的应用分类；用户手动点别的分类/收起则尊重用户选择
        if (!string.Equals(currentKey, _stackLastCurrentKey, StringComparison.OrdinalIgnoreCase))
        {
            _stackLastCurrentKey = currentKey;
            _activeStackGroup = !string.IsNullOrWhiteSpace(currentCategory) ? currentCategory : (grouped.FirstOrDefault()?.Name ?? "");
        }
        if (!string.IsNullOrWhiteSpace(_activeStackGroup) && !grouped.Any(g => string.Equals(g.Name, _activeStackGroup, StringComparison.OrdinalIgnoreCase)))
            _activeStackGroup = "";

        _stackGroups.Clear();
        foreach (var g in grouped)
        {
            bool isActive = !string.IsNullOrWhiteSpace(_activeStackGroup) && string.Equals(g.Name, _activeStackGroup, StringComparison.OrdinalIgnoreCase);
            bool hasCurrent = hasActive && g.Items.Any(e => string.Equals(e.Key, currentKey, StringComparison.OrdinalIgnoreCase));
            _stackGroups.Add(new StackGroupVm(g.Name, g.Items, isActive, hasCurrent));
        }
        _stackItems.Clear();
        var activeGroup = grouped.FirstOrDefault(g => string.Equals(g.Name, _activeStackGroup, StringComparison.OrdinalIgnoreCase));
        if (activeGroup != null)
        {
            foreach (var e in activeGroup.Items)
                _stackItems.Add(new StackItemVm(e, hasActive && string.Equals(e.Key, currentKey, StringComparison.OrdinalIgnoreCase)));
        }

        StackCountText.Text = $"{grouped.Count}/{maxApps} 类 · {_stackEntries.Count} 条";
        string layout = _settings.MediaStackLayout is "list" or "compact" ? _settings.MediaStackLayout : "row";
        BtnStackLayout.Content = layout == "list" ? "竖排" : layout == "compact" ? "紧凑" : "横排";
        StackGroupRowScroll.Visibility = layout == "row" ? Visibility.Visible : Visibility.Collapsed;
        StackGroupListScroll.Visibility = layout == "list" ? Visibility.Visible : Visibility.Collapsed;
        StackGroupCompactScroll.Visibility = layout == "compact" ? Visibility.Visible : Visibility.Collapsed;
        bool entriesOpen = activeGroup != null && _stackItems.Count > 0;
        StackEntriesHeader.Visibility = entriesOpen ? Visibility.Visible : Visibility.Collapsed;
        if (entriesOpen)
            StackOpenTitle.Text = $"{activeGroup!.Name} · {_stackItems.Count} 条（点一条切回原窗口）";
        StackRowScroll.Visibility = entriesOpen && layout == "row" ? Visibility.Visible : Visibility.Collapsed;
        StackListScroll.Visibility = entriesOpen && layout == "list" ? Visibility.Visible : Visibility.Collapsed;
        StackCompactScroll.Visibility = entriesOpen && layout == "compact" ? Visibility.Visible : Visibility.Collapsed;

        bool show = _settings.ShowMedia && _settings.ShowMediaStack && _stackEntries.Count > 0 && (_stackEntries.Count >= 2 || !hasActive);
        bool wasVisible = StackCard.Visibility == Visibility.Visible;
        StackCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show)
        {
            StackHint.Visibility = Visibility.Collapsed;
            StackCard.BeginAnimation(OpacityProperty, null);
            StackCard.Opacity = 1;
        }
        else if (animate && _settings.MediaStackMotion != "off") AnimateStackCard(_settings.MediaStackMotion);
        else
        {
            StackCard.BeginAnimation(OpacityProperty, null);
            StackCard.Opacity = 1;
            StackCard.RenderTransform = Transform.Identity;
        }
        if (show)
        {
            try { StackCard.Measure(new Size(476, double.PositiveInfinity)); } catch { }
        }
        if (show || wasVisible) UpdateDetailHeightIfOpen();
    }

    private void AnimateStackCard(string motion)
    {
        try
        {
            StackCard.BeginAnimation(OpacityProperty, null);
            StackCard.Opacity = 1;
            var tt = new TranslateTransform();
            StackCard.RenderTransform = tt;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            if (motion == "slide")
            {
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(230)) { EasingFunction = ease });
                StackCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            }
            else
            {
                StackCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0.18, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
            }
        }
        catch { }
    }

    private void ShowStackHint(string text)
    {
        try
        {
            StackHint.Text = text;
            StackHint.Visibility = Visibility.Visible;
            _stackHintTimer.Stop();
            _stackHintTimer.Start();
        }
        catch { }
    }

    private void NormalizeStackForSettings()
    {
        bool changed = false;
        if (_settings.MediaStackScope == "browser") changed |= _stackEntries.RemoveAll(x => !x.IsBrowser) > 0;
        else if (_settings.MediaStackScope == "music") changed |= _stackEntries.RemoveAll(x => x.IsBrowser) > 0;
        _settings.MediaStackMaxApps = Math.Clamp(_settings.MediaStackMaxApps <= 0 ? 10 : _settings.MediaStackMaxApps, 1, 10);
        _settings.MediaStackMaxPerApp = Math.Clamp(_settings.MediaStackMaxPerApp <= 0 ? 10 : _settings.MediaStackMaxPerApp, 1, 10);
        _settings.MediaStackMax = _settings.MediaStackMaxApps;
        changed |= MediaStackStore.ApplyLimits(_stackEntries, _settings.MediaStackMaxApps, _settings.MediaStackMaxPerApp);
        if (changed) MediaStackStore.Save(_stackEntries);
        RefreshStackUi(false);
    }

    /// <summary>点应用分类：展开该应用/站点下的最近 10 条；再点一次同分类则收起。</summary>
    private void StackGroup_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not StackGroupVm vm) return;
        e.Handled = true;
        if (string.Equals(_activeStackGroup, vm.Name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(_activeStackGroup))
        {
            _activeStackGroup = "";
            _stackLastCurrentKey = !_mediaSnap.IsEmpty ? MediaStackStore.MakeKey(_mediaSnap.SourceApp, _mediaSnap.Title, _mediaSnap.Artist) : "";
        }
        else
        {
            _activeStackGroup = vm.Name;
        }
        RefreshStackUi(false);
    }

    private void BtnStackEntriesClose_Click(object sender, RoutedEventArgs e)
    {
        _activeStackGroup = "";
        _stackLastCurrentKey = !_mediaSnap.IsEmpty ? MediaStackStore.MakeKey(_mediaSnap.SourceApp, _mediaSnap.Title, _mediaSnap.Artist) : "";
        RefreshStackUi(false);
    }

    private async void StackItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.DataContext is not StackItemVm vm) return;
        var entry = vm.Entry;
        string target = MediaStackStore.ShortSourceName(entry.SourceApp, entry.IsBrowser);
        try { BackgroundKeepAlive.Deactivate(false); } catch { } // 跳回前撤销“后台续播”的透明/穿透样式，窗口可见
        try { BrowserPipRelay.Close("堆叠跳回浏览器"); } catch { }
        _inlinePipRelay = false;
        bool ok = VolumeService.BringMediaSourceToFront(entry.SourceApp, entry.Title);
        if (ok)
        {
            string shortTitle = entry.Title.Length > 16 ? entry.Title.Substring(0, 16) + "…" : entry.Title;
            ShowStackHint($"已回到 {target} · {shortTitle}");
            Log.Write($"堆叠回到：{target}（{entry.Title}）");
            if (_media != null)
            {
                try { await Task.Delay(320); if (!_disposed) await _media.RefreshNowAsync(); } catch { }
            }
        }
        else
        {
            ShowStackHint($"{target} 窗口已关闭，可点「清空」整理堆叠");
            Log.Write($"堆叠回到失败：未找到 {target} 窗口（{entry.SourceApp} / {entry.Title}）");
        }
    }

    private void BtnStackLayout_Click(object sender, RoutedEventArgs e)
    {
        string[] order = { "row", "list", "compact" };
        int idx = Array.IndexOf(order, _settings.MediaStackLayout);
        _settings.MediaStackLayout = order[(idx + 1) % order.Length];
        SettingsService.Save(_settings);
        _settingsWindow?.ReloadFrom(_settings);
        RefreshStackUi(false);
        Log.Write($"媒体堆叠布局切换：{_settings.MediaStackLayout}");
    }

    private void BtnStackClear_Click(object sender, RoutedEventArgs e)
    {
        _stackEntries.Clear();
        _activeStackGroup = "";
        _stackLastCurrentKey = "\u0000";
        MediaStackStore.Save(_stackEntries);
        _stackHintTimer.Stop();
        RefreshStackUi(false);
        Log.Write("已清空媒体堆叠");
    }

    private void StackScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv) return;
        if (ReferenceEquals(sv, StackRowScroll) || ReferenceEquals(sv, StackGroupRowScroll))
            sv.ScrollToHorizontalOffset(Math.Max(0, sv.HorizontalOffset - e.Delta * 0.55));
        else
            sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset - e.Delta * 0.55));
        e.Handled = true;
    }

    // ================= 启动时 Wallpaper Engine 自动识别与联网更新 =================
    private async Task AutoDetectWeOnStartupAsync()
    {
        try
        {
            var det = await Task.Run(() => WallpaperService.DetectWe());
            if (!det.WeInstalled)
            {
                Log.Write("启动自动识别 Wallpaper Engine：未安装，回退到 Windows 桌面壁纸配色/默认主题");
                if (_settings.AutoApplyWeTheme && !_settings.UseCustomImage)
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            string tag = "desktopwp:" + (Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", null) as string ?? "");
                            if (tag == _settings.WallpaperSourceTag) return;
                            var wpItem = WallpaperService.GetDesktopWallpaperItem(true);
                            if (wpItem == null) return;
                            var pal = WallpaperService.ApplySelection(wpItem, false, out var copied);
                            if (pal != null && !string.IsNullOrEmpty(copied))
                            {
                                _settings.WallpaperImagePath = copied;
                                _settings.FollowWallpaper = true;
                                _settings.AccentMode = "Wallpaper";
                                if (_settings.LiveWallpaperEnabled != true) _settings.UseWallpaperAsIslandBg = false;
                                _settings.WallpaperTitle = wpItem.Title;
                                _settings.WallpaperSourceTag = tag;
                                SettingsService.Save(_settings);
                                ApplyTheme();
                                Log.Write("未安装 WE 回退：已匹配 Windows 桌面壁纸主色 " + pal.AccentHex);
                            }
                        }
                        catch { }
                    });
                }
                return;
            }
            if (!det.WeRunning)
                Log.Write("检测到 Wallpaper Engine 已安装（进程当前未运行，仅读取本机已下载壁纸预览）");

            if (_settings.AutoApplyWeTheme && !_settings.UseCustomImage)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        // 优先主屏当前选用壁纸；没有配置档案则取第一张工坊壁纸
                        WeActiveWallpaper? target = det.ActiveWallpapers.FirstOrDefault(w => w.MonitorKey == "Monitor0")
                            ?? det.ActiveWallpapers.FirstOrDefault();
                        string tag = target != null
                            ? $"WE:{target.ProjectDir}"
                            : det.WorkshopDirs.FirstOrDefault() != null ? $"WE_DIR:{det.WorkshopDirs[0]}" : "";
                        if (string.IsNullOrEmpty(tag) || tag == _settings.WallpaperSourceTag) return;

                        WallpaperItem? item = target?.ToItem();
                        if (item == null)
                        {
                            var list = WallpaperService.Scan(det.WorkshopDirs.First(), maxItems: 1, loadThumbnails: false);
                            item = list.FirstOrDefault();
                            if (item != null) WallpaperService.Scan(det.WorkshopDirs.First(), maxItems: 1); // 确保缓存缩略图
                        }
                        if (item == null) return;
                        var pal = WallpaperService.ApplySelection(item, false, out var copiedPreview);
                        if (pal != null)
                        {
                            _settings.WallpaperImagePath = copiedPreview;
                            _settings.FollowWallpaper = true;
                            _settings.AccentMode = "Wallpaper";
                            if (_settings.LiveWallpaperEnabled != true) _settings.UseWallpaperAsIslandBg = false; // 实时小壁纸开启时保留壁纸底图
                            _settings.WallpaperTitle = item.Title;
                            _settings.WallpaperSourceTag = tag;
                            SettingsService.Save(_settings);
                            ApplyTheme();
                            Log.Write($"WE 自动主题匹配成功：{item.Title}");
                        }
                    }
                    catch (Exception ex) { Log.Write("WE 自动主题应用失败: " + ex.Message); }
                });
            }
        }
        catch (Exception ex) { Log.Write("启动检测 WE 异常: " + ex.Message); }
    }

    private async Task CheckUpdatesOnStartupAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            if (_disposed || !_settings.Enabled) return;
            var (remote, _) = await UpdateService.CheckRemoteAsync(_settings.UpdateFeedUrl);
            if (remote == null || string.IsNullOrWhiteSpace(remote.Version)) return;
            if (!IsNewerVersion(remote.Version, UpdateService.CurrentVersion)) return;

            if (_settings.UpdateCheckMode == "Notify")
            {
                ShowUpdateToast(remote);
                return;
            }
            // Auto 模式：自动下载校验，严格遵循 Keep / Overwrite 策略
            string policy = _settings.KeepOldVersionPolicy == "Overwrite" ? "Overwrite" : "Keep";
            string zip = await UpdateService.DownloadAndVerifyAsync(remote);
            if (string.IsNullOrEmpty(zip) || _disposed) return;
            var res = await UpdateService.ImportPackageAsync(zip, policy, remote.Version);
            if (res.Success && !_disposed)
            {
                _settingsWindow?.RefreshVersionsPanel();
                Dispatcher.Invoke(() => RestartApp());
            }
        }
        catch (Exception ex) { Log.Write("启动检查更新异常: " + ex.Message); }
    }

    private static bool IsNewerVersion(string a, string b)
    {
        if (Version.TryParse(a.TrimStart('v', 'V'), out var va) && Version.TryParse(b.TrimStart('v', 'V'), out var vb))
            return va > vb;
        return false;
    }

    private void ShowUpdateToast(UpdateManifest remote)
    {
        if (_state == IslandState.Off || _state == IslandState.Peek) return;
        _toastIsStudyEncouragement = false;
        ResetToastStandardLayout();
        StopToastTimers();
        _toastDevice = null;
        _returnAfterToast = _state == IslandState.Peek ? IslandState.Peek : IslandState.Pill;
        _lastNoticeApp = "浮光岛更新";
        _lastNoticeUrl = "";
        _lastNoticeAction = () => _ = PromptInstallUpdateAsync(remote);
        ToastKicker.Text = "版本更新";
        ToastPreviewChip.Visibility = Visibility.Collapsed;
        ToastName.FontSize = 19;
        ToastName.TextWrapping = TextWrapping.NoWrap;
        ToastName.TextTrimming = TextTrimming.CharacterEllipsis;
        ToastName.Text = $"发现新版本 v{remote.Version}";
        ToastName.ToolTip = ToastName.Text;
        ToastSub.TextWrapping = TextWrapping.NoWrap;
        ToastSub.MaxHeight = double.PositiveInfinity;
        ToastSub.Text = string.IsNullOrWhiteSpace(remote.Notes) ? "点这里立即更新（自动下载并校验安装）" : remote.Notes;
        ToastSub.ToolTip = ToastSub.Text;
        ToastSub.TextTrimming = TextTrimming.CharacterEllipsis;
        ToastSub.MaxWidth = 310;
        ToastSub.HorizontalAlignment = HorizontalAlignment.Left;
        ToastGlyph.Category = "other";
        ToastGlyph.Brand = "generic";
        ToastBatteryRow.Children.Clear();
        var chip = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 4, 9, 4) };
        chip.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
        var ct = new TextBlock { Text = "点击立即更新 ›", FontSize = 10.5, FontWeight = FontWeights.SemiBold };
        ct.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        chip.Child = ct;
        ToastBatteryRow.Children.Add(chip);

        _ = SetStateAsync(IslandState.Toast, true);
        ToastProgressScale.ScaleX = 1;
        const double seconds = 5.6;
        var anim = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(seconds))
        {
            BeginTime = TimeSpan.FromMilliseconds(60),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        ToastProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        _toastTimer.Start();
        _ = Task.Delay(90).ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_state == IslandState.Toast && _toastDevice == null) ToastGlyph.Play();
        })));
    }

    /// <summary>v1.4.1 自动更新：确认后自动下载更新包 → SHA256 校验 → 按保留/覆盖策略导入 → 重启切换。</summary>
    private async Task PromptInstallUpdateAsync(UpdateManifest m)
    {
        try
        {
            string policyText = _settings.KeepOldVersionPolicy == "Overwrite" ? "覆盖旧版本" : "保留旧版本（可随时回退）";
            var ask = MessageBox.Show(
                $"发现新版本 v{m.Version}（当前 v{UpdateService.CurrentVersion}）\n" +
                (string.IsNullOrWhiteSpace(m.Notes) ? "" : m.Notes + "\n") +
                $"\n是否现在下载并安装更新？\n安装策略：{policyText}\n（可在 设置 → 更新与版本 修改）",
                "浮光岛 · 自动更新", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ask != MessageBoxResult.Yes) return;

            ShowFeedbackToast("自动更新", $"正在下载 v{m.Version} …");
            var zip = await UpdateService.DownloadAndVerifyAsync(m);
            if (string.IsNullOrEmpty(zip))
            {
                MessageBox.Show("更新包下载失败，请稍后再试。", "浮光岛 · 自动更新", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            ShowFeedbackToast("自动更新", $"正在安装 v{m.Version} …");
            var res = await UpdateService.ImportPackageAsync(zip, _settings.KeepOldVersionPolicy, m.Version);
            if (!res.Success)
            {
                MessageBox.Show(res.Message, "浮光岛 · 自动更新", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            ShowFeedbackToast("自动更新", $"v{m.Version} 已安装，即将重启");
            await Task.Delay(1200);
            RestartApp();
        }
        catch (Exception ex)
        {
            MessageBox.Show("更新失败：" + ex.Message, "浮光岛 · 自动更新", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ================= 设置与开关 =================
    private void OpenSettings(string? focus = null)
    {
        if (_settingsWindow != null)
        {
            _settingsWindow.NavigateToFocus(focus);
            return;
        }
        _suppressAutoHide = true;
        _suppressHoverUntilLeave = true;
        _autoHideTimer.Stop();
        UpdateAutoHideLabel();
        if (_state == IslandState.Detail) _ = CollapseToPillAsync();
        _settingsWindow = new SettingsWindow(_settings, _bt, ApplySettingsFromWindow, PreviewDemo, focus);
        OpenSettingsV14Callbacks();
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            _suppressAutoHide = false;
            _suppressHoverUntilLeave = false;
            UpdateAutoHideLabel();
            ScheduleAutoHide();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void PreviewDemo(string category)
    {
        if (_bt == null) return;
        if (!_settings.Enabled)
        {
            _settings.Enabled = true;
            SettingsService.Save(_settings);
            ApplyEnabledState();
        }
        var demo = _bt.MakeDemoDevice(category);
        ShowToast(demo, true);
    }

    public void ApplyCoexistChoice(string mode)
    {
        _settings.CoexistMode = mode;
        if (mode == "OnlyOther")
        {
            _coexistHidden = true;
            SettingsService.Save(_settings);
            _coexistToastShown = true;
            SetStateImmediate(IslandState.Off);
            Log.Write("共存模式：优先其它灵动岛，浮光岛已退到系统托盘（右键托盘图标可随时显示）");
        }
        else
        {
            _coexistHidden = false;
            if (!_settings.Enabled) _settings.Enabled = true;
            SettingsService.Save(_settings);
            ApplyEnabledState();
            PositionWindow();
        }
        _settingsWindow?.ReloadFrom(_settings);
    }

    private bool _coexistToastShown;

    public string GetCoexistSummary() => CoexistenceService.Inspect().Summary;

    public int TempHideOtherIslands() => CoexistenceService.HideOtherOverlayIslands();
    public int RestoreOtherIslands() => CoexistenceService.RestoreHidden();

    private void ApplySettingsFromWindow(AppSettings s, bool persist)
    {
        // 注意：调用方可能原地修改同一个 AppSettings 引用，必须先把旧值取成值类型快照再比较
        string oldOrientation = _settings.Orientation, oldIslandPos = _settings.IslandPosition, oldScreenTarget = _settings.ScreenTarget;
        string oldCustomDev = _settings.CustomScreenDevice ?? "", oldCoexist = _settings.CoexistMode, oldCity = _settings.City ?? "", oldAccent = _settings.AccentMode ?? "";
        bool oldCompact = _settings.PillCompact, oldUseCustom = _settings.UseCustomPos, oldAutoSync = _settings.AutoSyncDesktopColor;
        bool oldShowLyrics = _settings.ShowLyrics;
        double oldOffsetX = _settings.OffsetX, oldOffsetY = _settings.OffsetY, oldOffL = _settings.CustomOffsetFromLeft, oldOffT = _settings.CustomOffsetFromTop;
        double oldLat = _settings.Latitude, oldLon = _settings.Longitude;
        s.RootDir = AppPaths.Root;
        SettingsService.Normalize(s);
        _settings = s;
        if (persist) SettingsService.Save(_settings);
        bool orientChanged = oldOrientation != _settings.Orientation;
        bool compactChanged = oldCompact != _settings.PillCompact;
        AutostartService.SetEnabled(_settings.AutoStart);
        ApplyOrientationLayout();
        ApplyTheme(animate: true);
        ApplyCalendar();
        UpdateWeatherUi();
        UpdateAutoHideLabel();
        UpdateVersionUi();
        _tray?.RefreshState(_settings.Enabled, _settings.AutoHideMinutes, _settings.AutoStart);
        _bt?.SetEnabled(_settings.Enabled);
        _bt?.SetVisible(_state == IslandState.Detail);
        _media?.SetEnabled(_settings.Enabled && _settings.ShowMedia);
        _media?.SetVisible(_state == IslandState.Detail);
        _localStatus?.SetPort(_settings.NotifyPort);
        ScreenUsageService.Shared.SetEnabled(_settings.EnableScreenUsage, Dispatcher);
        if (_v14Ready)
        {
            try { PetHub.RefreshFromSettings(); ScreenHub.RefreshAll(); } catch { }
        }
        if (!oldShowLyrics && _settings.ShowLyrics) EnsureLyricsForCurrent();
        _lastVideoSubtitle = "\u0000";
        _lastPillLyricText = "\u0000";
        ApplyMediaUi();
        NormalizeStackForSettings();
        if (_miniWindow != null)
        {
            if (!_settings.EnableMiniVideo) _miniWindow.HideMini();
            else _miniWindow.UpdateSubtitle(_settings.ShowVideoSubtitles ? _videoInfo.Text : "");
        }
        _inlineCapture.AllowBackgroundKeepAlive = _settings.VideoKeepAlive;
        if (!_settings.VideoKeepAlive && !(_miniWindow?.IsOpen ?? false))
        {
            try { _inlineCapture.ReleaseDynamicCapture(); } catch { }
            try { BackgroundKeepAlive.Deactivate(true); } catch { }
        }
        if (!_settings.VideoKeepAlive)
        {
            try { BrowserPipRelay.Close("关闭后台续播"); } catch { }
            _inlinePipRelay = false;
        }
        UpdateInlineControls(_videoInfo);

        if (!oldAutoSync && _settings.AutoSyncDesktopColor && _settings.AccentMode != "Custom")
            _ = SyncWallpaperColorNowAsync(force: true);

        bool weatherChanged = oldCity != _settings.City || Math.Abs(oldLat - _settings.Latitude) > 0.0001 || Math.Abs(oldLon - _settings.Longitude) > 0.0001;
        if (weatherChanged) _ = RefreshWeatherAsync(true);

        bool posChanged = oldIslandPos != _settings.IslandPosition || oldScreenTarget != _settings.ScreenTarget ||
                          Math.Abs(oldOffsetX - _settings.OffsetX) > 0.5 || Math.Abs(oldOffsetY - _settings.OffsetY) > 0.5 ||
                          oldUseCustom != _settings.UseCustomPos ||
                          Math.Abs(oldOffL - _settings.CustomOffsetFromLeft) > 0.5 ||
                          Math.Abs(oldOffT - _settings.CustomOffsetFromTop) > 0.5 ||
                          !string.Equals(oldCustomDev, _settings.CustomScreenDevice ?? "", StringComparison.Ordinal);
        bool coChanged = oldCoexist != _settings.CoexistMode;
        if (coChanged)
        {
            ApplyCoexistChoice(_settings.CoexistMode);
            return;
        }
        if (_coexistHidden && _settings.CoexistMode == "OnlyOther")
        {
            SetStateImmediate(IslandState.Off);
            return;
        }
        _coexistHidden = false;

        if (!_settings.Enabled)
        {
            SetStateImmediate(IslandState.Off);
        }
        else if (_state == IslandState.Off || !IsVisible)
        {
            SetStateImmediate(IslandState.Pill);
            ScheduleAutoHide();
        }
        else if (_state == IslandState.Peek)
        {
            // 保持小横线，位置变化时平滑移动
            if (posChanged) PositionWindowSmooth();
        }
        else if (_state == IslandState.Detail)
        {
            if (posChanged || orientChanged || compactChanged) PositionWindowSmooth();
            else
            {
                _state = (IslandState)(-1); // 强制重新应用 detail 尺寸与内容
                _ = SetStateAsync(IslandState.Detail, true);
            }
        }
        else if (posChanged || orientChanged || compactChanged)
        {
            if (orientChanged || compactChanged) _ = SetStateAsync(IslandState.Pill, true);
            else PositionWindowSmooth();
        }
    }

    private void SetEnabled(bool enabled, bool persist)
    {
        _settings.Enabled = enabled;
        if (persist) SettingsService.Save(_settings);
        ApplyEnabledState();
    }

    private void ApplyEnabledState()
    {
        _tray?.RefreshState(_settings.Enabled, _settings.AutoHideMinutes, _settings.AutoStart);
        _bt?.SetEnabled(_settings.Enabled);
        _media?.SetEnabled(_settings.Enabled && _settings.ShowMedia);
        _media?.SetVisible(_state == IslandState.Detail);
        _localStatus?.SetPort(_settings.NotifyPort);
        ApplyMediaUi();
        if (!_settings.Enabled || _coexistHidden) _miniWindow?.HideMini();
        UpdateAutoHideLabel();
        if (!_settings.Enabled || _coexistHidden)
        {
            SetStateImmediate(IslandState.Off);
        }
        else
        {
            if (!IsVisible) Show();
            if (_state == IslandState.Off) SetStateImmediate(IslandState.Pill);
            else _ = SetStateAsync(IslandState.Pill, true);
            ScheduleAutoHide();
        }
        if (_settingsWindow != null) _settingsWindow.ReloadFrom(_settings);
    }

    private void SetAutoHide(int minutes)
    {
        _settings.AutoHideMinutes = Math.Clamp(minutes, 0, 60);
        SettingsService.Save(_settings);
        _tray?.RefreshState(_settings.Enabled, _settings.AutoHideMinutes, _settings.AutoStart);
        UpdateAutoHideLabel();
        ScheduleAutoHide();
        _settingsWindow?.ReloadFrom(_settings);
    }

    private void SetAutoStart(bool enabled)
    {
        _settings.AutoStart = enabled;
        AutostartService.SetEnabled(enabled);
        _settings.AutoStart = AutostartService.IsEnabled();
        SettingsService.Save(_settings);
        _tray?.RefreshState(_settings.Enabled, _settings.AutoHideMinutes, _settings.AutoStart);
        _settingsWindow?.ReloadFrom(_settings);
    }

    private void RefreshVolText()
    {
        float v = VolumeService.GetVolumePercent();
        bool m = VolumeService.GetMute();
        VolText.Text = m ? "静音" : $"{(int)Math.Round(v)}%";
        if (MediaVolText != null) MediaVolText.Text = m ? "静音" : $"{(int)Math.Round(v)}%";
        BtnMute.Content = m ? "取消静音" : "静音";
        BtnQuietMode.Content = _quietMode ? "勿扰开" : "勿扰关";
        BtnQuietMode.Opacity = _quietMode ? 1 : 0.6;

    }

    private void AdjustVolume(float delta, bool fromMediaCard = false)
    {
        float v = VolumeService.GetVolumePercent();
        VolumeService.SetVolumePercent(v + delta);
        RefreshVolText();
        if (fromMediaCard)
        {
            bool mute = VolumeService.GetMute();
            float nv = VolumeService.GetVolumePercent();
            ShowMediaActionHint(mute ? "已静音" : $"音量 {(int)Math.Round(nv)}%");
        }
    }

    private void BtnVolDown_Click(object sender, RoutedEventArgs e) => AdjustVolume(-5);

    private void BtnVolUp_Click(object sender, RoutedEventArgs e) => AdjustVolume(5);

    private void BtnMute_Click(object sender, RoutedEventArgs e)
    {
        VolumeService.ToggleMute();
        RefreshVolText();
    }

    private void BtnQuietMode_Click(object sender, RoutedEventArgs e) => SetQuietMode(!_quietMode);

    private void BtnOpenLyrics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(LyricsService.LyricsDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", LyricsService.LyricsDir) { UseShellExecute = true });
        }
        catch { }
    }

    private void BtnOpenBluetooth_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
    }
    // ================= 壁纸换色平滑跟随（只读静态预览取色，20s 一次轻量指纹比对） =================
    private string _liveBaselineTag = "";
    private bool _liveBaselineInit;

    private (string Tag, WallpaperItem? Item) ComputeLiveDesktopSource()
    {
        try
        {
            var det = WallpaperService.DetectWe();
            if (det.WeInstalled && det.ActiveWallpapers.Count > 0)
            {
                // 根据灵动岛所在显示器选择对应屏幕的壁纸
                string monKey = "Monitor0";
                try
                {
                    var scr = ScreenForSettings();
                    var screens = System.Windows.Forms.Screen.AllScreens;
                    int idx = Array.IndexOf(screens, scr);
                    if (idx > 0) monKey = "Monitor" + idx;
                }
                catch { }

                var target = det.ActiveWallpapers.FirstOrDefault(w => w.MonitorKey == monKey)
                    ?? det.ActiveWallpapers.FirstOrDefault(w => w.MonitorKey == "Monitor0")
                    ?? det.ActiveWallpapers.FirstOrDefault();
                if (target != null && !string.IsNullOrWhiteSpace(target.PreviewPath) && File.Exists(target.PreviewPath))
                {
                    long mt = 0; try { mt = File.GetLastWriteTimeUtc(target.PreviewPath).Ticks; } catch { }
                    return ($"WE:{target.ProjectDir}|{mt}", target.ToItem());
                }
            }

            // 无 WE（或 WE 未启用任何已下载壁纸）：回退 Windows 桌面壁纸取色
            string wp = Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop", "WallPaper", "") as string ?? "";
            string transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            string checkPath = File.Exists(transcoded) ? transcoded : wp;
            long wmt = File.Exists(checkPath) ? File.GetLastWriteTimeUtc(checkPath).Ticks : 0;
            var item = WallpaperService.GetDesktopWallpaperItem(false);
            return ($"desktopwp:{wp}:{wmt}", item);
        }
        catch { return ("", null); }
    }

    private async Task RefreshLiveTagBaselineAsync()
    {
        try
        {
            var (tag, _) = await Task.Run(ComputeLiveDesktopSource);
            if (!string.IsNullOrEmpty(tag))
            {
                _liveBaselineTag = tag;
                _liveBaselineInit = true;
            }
        }
        catch { }
    }

    private async Task CheckWallpaperColorSyncAsync()
    {
        if (_wpSyncBusy || _disposed || !_settings.Enabled) return;
        _wpSyncBusy = true;
        try
        {
            var (tag, item) = await Task.Run(ComputeLiveDesktopSource);
            if (string.IsNullOrEmpty(tag)) return;
            if (!_liveBaselineInit)
            {
                _liveBaselineTag = tag;
                _liveBaselineInit = true;
                return;
            }
            if (string.Equals(tag, _liveBaselineTag, StringComparison.Ordinal)) return; // 壁纸没变，零操作

            // 桌面壁纸确实换了：更新基线；若用户开启了自动跟随且未锁定自定义主色，则平滑过渡主题色
            _liveBaselineTag = tag;
            if (_settings.AutoSyncDesktopColor && _settings.AutoApplyWeTheme && !_settings.UseCustomImage && _settings.AccentMode != "Custom" && item != null)
            {
                await ApplyLiveDesktopColorAsync(tag, item, forceBg: _settings.UseWallpaperAsIslandBg);
            }
            else
            {
                Log.Write("检测到桌面壁纸变化（自动跟随配色未开启或已锁定自定义主色，保持当前配色）");
            }
        }
        catch { }
        finally { _wpSyncBusy = false; }
    }

    public async Task<bool> SyncWallpaperColorNowAsync(bool force = true)
    {
        if (_wpSyncBusy) return false;
        _wpSyncBusy = true;
        try
        {
            var (tag, item) = await Task.Run(ComputeLiveDesktopSource);
            _liveBaselineTag = tag;
            _liveBaselineInit = true;
            if (item == null) return false;
            return await ApplyLiveDesktopColorAsync(tag, item, forceBg: _settings.UseWallpaperAsIslandBg);
        }
        catch { return false; }
        finally { _wpSyncBusy = false; }
    }

    private async Task<bool> ApplyLiveDesktopColorAsync(string tag, WallpaperItem item, bool forceBg)
    {
        var (pal, copied) = await Task.Run(() =>
        {
            var p = WallpaperService.ApplySelection(item, forceBg, out var c);
            return (p, c);
        });
        if (pal == null || string.IsNullOrWhiteSpace(copied)) return false;

        await Dispatcher.InvokeAsync(() =>
        {
            _settings.WallpaperImagePath = copied;
            _settings.FollowWallpaper = true;
            if (_settings.AccentMode != "Custom") _settings.AccentMode = "Wallpaper";
            _settings.WallpaperTitle = item.Title;
            _settings.WallpaperSourceTag = tag;
            SettingsService.Save(_settings);
            ApplyTheme(animate: true); // 620ms 颜色平滑插值过渡，主色、光晕、描边、按钮底色同步丝滑变化
            _settingsWindow?.ReloadFrom(_settings);
            Log.Write($"壁纸配色平滑跟随完成：{item.Title} → 主色 {pal.AccentHex}");
        });
        return true;
    }

    public void ForceRefreshWeather() => _ = RefreshWeatherAsync(true);

    public void RestartApp()
    {
        _exiting = true;
        try { SettingsService.Save(_settings); } catch { }
        DisposeApp();
        (Application.Current as App)?.ReleaseInstanceLock();
        UpdateService.RestartIntoCurrent();
        Application.Current?.Shutdown();
    }

    public void ExitApp()
    {
        _exiting = true;
        try { SettingsService.Save(_settings); } catch { }
        DisposeApp();
        Application.Current.Shutdown();
    }

    public void DisposeApp()
    {
        if (_disposed) return;
        _disposed = true;
        try { SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged; } catch { }
        try { ScreenUsageService.Shared.Stop(); } catch { }
        try { _autoHideTimer.Stop(); _toastTimer.Stop(); _collapseTimer.Stop(); _weatherTimer.Stop(); _dateTimer.Stop(); _toastFallbackTimer.Stop(); _hoverTimer.Stop(); _waveTimer.Stop(); _lyricFallbackTimer.Stop(); _wpSyncTimer.Stop(); _stackHintTimer.Stop(); _mediaActionTimer.Stop(); _inlineVideoTimer.Stop(); } catch { }
        try { _miniWindow?.ForceClose(); _miniWindow = null; } catch { }
        try { BrowserPipRelay.Close("退出浮光岛"); } catch { }
        try { BackgroundKeepAlive.Deactivate(true); } catch { }
        try { _videoSubs.Dispose(); _inlineCapture.Dispose(); } catch { }
        try { _settingsWindow?.Close(); } catch { }
        try { _tray?.Dispose(); } catch { }
        try { StopVinylAnim(); _media?.Dispose(); _localStatus?.Dispose(); } catch { }
        try { CoexistenceService.RestoreHidden(); } catch { }
        try { _bt?.Dispose(); } catch { }
        DisposeV14();
    }
}
