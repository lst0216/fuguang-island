using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AuraIsland.Services;
using Microsoft.Win32;

namespace AuraIsland;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _s;
    private readonly BluetoothService? _bt;
    private readonly Action<AppSettings, bool> _onApply;
    private readonly Action<string> _onPreview;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private bool _ready;
    private bool _loading;
    private bool _checkingUpdate;
    private List<WallpaperItem> _wallpapers = new();
    private string _usagePeriod = "today";
    private bool _usageExtLoading;

    public SettingsWindow(AppSettings current, BluetoothService? bt, Action<AppSettings, bool> onApply, Action<string> onPreview, string? focus = null)
    {
        InitializeComponent();
        _s = SettingsService.Clone(current);
        _bt = bt;
        _onApply = onApply;
        _onPreview = onPreview;
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            ApplyLive();
        };

        LoadFromSettings();
        ApplyThemeToWindow();

        if (_bt != null)
        {
            DevicesPairedList.ItemsSource = _bt.Devices;
            TxtBtInfo.Text = _bt.StatusInfo;
            _bt.DevicesChanged += Bt_DevicesChanged;
            Closed += (_, _) => { _bt.DevicesChanged -= Bt_DevicesChanged; };
        }
        UpdatePairedEmpty();
        RefreshVersionsPanel();
        RefreshWallpaperCurrentLabel();
        TxtVersionSub.Text = BuildVersionSub();
        RefreshCoexistStatus();
        if (_s.AutoDetectWe || string.IsNullOrWhiteSpace(_s.WallpaperEnginePath)) _ = AutoDetectWeInitialAsync();
        _ready = true;
        NavigateToFocus(focus);
        RefreshUsageUi();
    }

    private static string BuildVersionSub()
    {
        try
        {
            var mb = Process.GetCurrentProcess().WorkingSet64 / 1024.0 / 1024.0;
            return $"原生 WPF 应用 · 当前工作集约 {mb:0} MB（系统会按需回收）· 静止时无逐帧动画";
        }
        catch { return "原生 WPF 应用 · 占用低"; }
    }

    public void ReloadFrom(AppSettings s)
    {
        var old = SettingsService.Clone(s);
        // 保留当前对象引用内容，不替换只读字段：逐个拷贝到 _s
        CopySettings(old, _s);
        _loading = true;
        try { LoadFromSettings(); } finally { _loading = false; }
        ApplyThemeToWindow();
        RefreshVersionsPanel();
        RefreshWallpaperCurrentLabel();
        if (_ready) RefreshUsageUi();
    }

    private static void CopySettings(AppSettings from, AppSettings to)
    {
        to.Enabled = from.Enabled; to.AutoStart = from.AutoStart; to.AutoHideMinutes = from.AutoHideMinutes;
        to.ShowMedia = from.ShowMedia; to.ShowLyrics = from.ShowLyrics; to.ShowWave = from.ShowWave; to.MediaVisualStyle = from.MediaVisualStyle;
        to.NotifyPort = from.NotifyPort; to.LiquidGlass = from.LiquidGlass;
        to.AllowQuickJump = from.AllowQuickJump;
        to.ThemeMode = from.ThemeMode; to.AccentMode = from.AccentMode; to.AccentHex = from.AccentHex;
        to.BackgroundOpacity = from.BackgroundOpacity; to.StartAnimation = from.StartAnimation; to.HoverExpand = from.HoverExpand;
        to.ShowWeather = from.ShowWeather; to.ShowDeviceToasts = from.ShowDeviceToasts; to.QuietMode = from.QuietMode;
        to.City = from.City; to.Latitude = from.Latitude; to.Longitude = from.Longitude;
        to.UseCustomImage = from.UseCustomImage; to.CustomImagePath = from.CustomImagePath; to.ImageBlur = from.ImageBlur; to.ImageDim = from.ImageDim;
        to.FollowWallpaper = from.FollowWallpaper; to.UseWallpaperAsIslandBg = from.UseWallpaperAsIslandBg;
        to.WallpaperEnginePath = from.WallpaperEnginePath; to.WallpaperImagePath = from.WallpaperImagePath;
        to.WallpaperTitle = from.WallpaperTitle; to.WallpaperSourceTag = from.WallpaperSourceTag;
        to.OnlineLyrics = from.OnlineLyrics; to.AutoChorus = from.AutoChorus;
        to.ArtworkStyle = from.ArtworkStyle; to.PillShowArtwork = from.PillShowArtwork;
        to.ShowMediaStack = from.ShowMediaStack; to.MediaStackMax = from.MediaStackMax;
        to.MediaStackMaxApps = from.MediaStackMaxApps; to.MediaStackMaxPerApp = from.MediaStackMaxPerApp;
        to.MediaStackLayout = from.MediaStackLayout; to.MediaStackMotion = from.MediaStackMotion; to.MediaStackScope = from.MediaStackScope;
        to.ShowVideoSubtitles = from.ShowVideoSubtitles; to.EnableMiniVideo = from.EnableMiniVideo; to.ShowInlineVideo = from.ShowInlineVideo;
        to.VideoKeepAlive = from.VideoKeepAlive; to.VideoMiniExpanded = from.VideoMiniExpanded;
        to.VideoMiniLeft = from.VideoMiniLeft; to.VideoMiniTop = from.VideoMiniTop;
        to.VideoMiniWidth = from.VideoMiniWidth; to.VideoMiniHeight = from.VideoMiniHeight;
        to.VideoMiniExpandedWidth = from.VideoMiniExpandedWidth; to.VideoMiniExpandedHeight = from.VideoMiniExpandedHeight;
        to.VideoMiniVolumeStep = from.VideoMiniVolumeStep; to.VideoViewMode = from.VideoViewMode;
        to.IslandPosition = from.IslandPosition; to.ScreenTarget = from.ScreenTarget;
        to.OffsetX = from.OffsetX; to.OffsetY = from.OffsetY;
        to.CoexistMode = from.CoexistMode; to.AvoidOtherIslands = from.AvoidOtherIslands;
        to.AutoDetectWe = from.AutoDetectWe; to.AutoApplyWeTheme = from.AutoApplyWeTheme;
        to.KeepOldVersionPolicy = from.KeepOldVersionPolicy; to.UpdateFeedUrl = from.UpdateFeedUrl;
        to.CheckUpdatesOnStart = from.CheckUpdatesOnStart; to.UpdateCheckMode = from.UpdateCheckMode;
        to.Orientation = from.Orientation; to.PillCompact = from.PillCompact; to.AutoSyncDesktopColor = from.AutoSyncDesktopColor;
        to.UseCustomPos = from.UseCustomPos; to.CustomScreenDevice = from.CustomScreenDevice;
        to.CustomOffsetFromLeft = from.CustomOffsetFromLeft; to.CustomOffsetFromTop = from.CustomOffsetFromTop;
        to.EnableScreenUsage = from.EnableScreenUsage; to.UsageApiUrl = from.UsageApiUrl;
        to.UsageApiKey = from.UsageApiKey; to.UsageApiModel = from.UsageApiModel;
        CopyV14Settings(from, to);
    }

    // ================= 主题 =================
    private void ApplyThemeToWindow()
    {
        var t = ThemeService.Build(_s);
        SetBrush("TextPrimaryBrush", t.Primary);
        SetBrush("TextSecondaryBrush", t.Secondary);
        SetBrush("TextTertiaryBrush", t.Tertiary);
        SetBrush("AccentBrush", t.Accent);
        SetBrush("AccentSoftBrush", t.AccentSoft);
        SetBrush("ChipBrush", t.ChipBg);
        SetBrush("DividerBrush", t.Divider);
        SetBrush("BorderSoftBrush", t.Border);
        SetBrush("CardBrush", t.UseLightText ? Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF) : Color.FromRgb(0xFF, 0xFF, 0xFF));
        SetBrush("InputBrush", t.UseLightText ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromRgb(0xF1, 0xF4, 0xF9));
        SetBrush("WindowBrush", t.UseLightText ? Color.FromRgb(0x0E, 0x0F, 0x13) : Color.FromRgb(0xF4, 0xF6, 0xFA));
        SetBrush("SideBrush", t.UseLightText ? Color.FromRgb(0x13, 0x15, 0x1A) : Color.FromRgb(0xEE, 0xF1, 0xF6));
        SetBrush("AccentForegroundBrush", ImageService.Luminance(t.Accent) > 0.58 ? Color.FromRgb(0x0F, 0x12, 0x1A) : Colors.White);
        Background = (Brush)Resources["WindowBrush"];
        TxtAccentHint.Text = $"● 当前主色 {ImageService.ToHex(t.Accent)}";
        TxtAccentHint.Foreground = (Brush)Resources["AccentBrush"];
        TxtContrastInfo.Text = $"可读性保护中：当前采用 {(t.UseLightText ? "浅色文字 / 深色底" : "深色文字 / 浅色底")}；若 DIY 或壁纸图片明暗变化，会自动切换文字颜色并加柔光遮罩，保持清晰可读。";
    }

    private void SetBrush(string key, Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        Resources[key] = b;
    }

    // ================= 载入 / 应用 =================
    private void LoadFromSettings()
    {
        _loading = true;
        try
        {
            RbThemeAuto.IsChecked = _s.ThemeMode == "Auto";
            RbThemeDark.IsChecked = _s.ThemeMode == "Dark";
            RbThemeLight.IsChecked = _s.ThemeMode == "Light";
            RbThemeWallpaper.IsChecked = _s.ThemeMode == "Wallpaper";

            RbAccentAuto.IsChecked = _s.AccentMode == "Auto";
            RbAccentWallpaper.IsChecked = _s.AccentMode == "Wallpaper";
            RbAccentCustom.IsChecked = _s.AccentMode == "Custom";
            if (TxtAccentHex.Text != _s.AccentHex) TxtAccentHex.Text = _s.AccentHex;

            SliderOpacity.Value = _s.BackgroundOpacity;
            LblOpacity.Text = $"背景不透明度 {Math.Round(_s.BackgroundOpacity * 100)}%";
            ChkLiquidGlass.IsChecked = _s.LiquidGlass;
            ChkPillCompact.IsChecked = _s.PillCompact;
            ChkAutoSyncDesktopColor.IsChecked = _s.AutoSyncDesktopColor;

            TxtCustomImage.Text = _s.CustomImagePath;
            ChkUseCustomImage.IsChecked = _s.UseCustomImage;
            SliderBlur.Value = _s.ImageBlur;
            LblBlur.Text = $"背景模糊 {Math.Round(_s.ImageBlur)}";
            SliderDim.Value = _s.ImageDim;
            LblDim.Text = $"柔光遮罩 {Math.Round(_s.ImageDim * 100)}%";
            UpdateCustomPreview();

            TxtWePath.Text = _s.WallpaperEnginePath;
            ChkFollowWallpaper.IsChecked = _s.FollowWallpaper;
            ChkWallpaperBg.IsChecked = _s.UseWallpaperAsIslandBg;
            ChkAutoDetectWe.IsChecked = _s.AutoDetectWe;
            ChkAutoApplyWe.IsChecked = _s.AutoApplyWeTheme;

            RbArtSquare.IsChecked = _s.ArtworkStyle == "square";
            RbArtVinyl.IsChecked = _s.ArtworkStyle == "vinyl";
            RbArtOff.IsChecked = _s.ArtworkStyle == "off";
            ChkOnlineLyrics.IsChecked = _s.OnlineLyrics;
            ChkAutoChorus.IsChecked = _s.AutoChorus;
            ChkShowVideoSubtitles.IsChecked = _s.ShowVideoSubtitles;
            ChkShowInlineVideo.IsChecked = _s.ShowInlineVideo;
            ChkEnableMiniVideo.IsChecked = _s.EnableMiniVideo;
            ChkVideoKeepAlive.IsChecked = _s.VideoKeepAlive;
            ChkShowMediaStack.IsChecked = _s.ShowMediaStack;
            RbStackLayoutRow.IsChecked = _s.MediaStackLayout == "row";
            RbStackLayoutList.IsChecked = _s.MediaStackLayout == "list";
            RbStackLayoutCompact.IsChecked = _s.MediaStackLayout == "compact";
            RbStackMotionFade.IsChecked = _s.MediaStackMotion == "fade";
            RbStackMotionSlide.IsChecked = _s.MediaStackMotion == "slide";
            RbStackMotionOff.IsChecked = _s.MediaStackMotion == "off";
            int maxApps = _s.MediaStackMaxApps > 0 ? _s.MediaStackMaxApps : _s.MediaStackMax;
            RbStackMax5.IsChecked = maxApps <= 5;
            RbStackMax8.IsChecked = maxApps > 5 && maxApps <= 8;
            RbStackMax10.IsChecked = maxApps > 8;
            RbStackScopeAll.IsChecked = _s.MediaStackScope == "all";
            RbStackScopeBrowser.IsChecked = _s.MediaStackScope == "browser";
            RbStackScopeMusic.IsChecked = _s.MediaStackScope == "music";

            RbPosLeft.IsChecked = _s.IslandPosition == "Left";
            RbPosLeftQ.IsChecked = _s.IslandPosition == "LeftQuarter";
            RbPosCenter.IsChecked = _s.IslandPosition == "Center";
            RbPosRightQ.IsChecked = _s.IslandPosition == "RightQuarter";
            RbPosRight.IsChecked = _s.IslandPosition == "Right";
            RbOrientH.IsChecked = _s.Orientation != "Vertical";
            RbOrientV.IsChecked = _s.Orientation == "Vertical";
            ChkCustomPos.IsChecked = _s.UseCustomPos;
            TxtCustomPosInfo.Text = _s.UseCustomPos
                ? $"当前为鼠标拖拽摆放位置（屏幕 {_s.CustomScreenDevice}，相对偏移 X={_s.CustomOffsetFromLeft:0.#} / Y={_s.CustomOffsetFromTop:0.#}）。直接拖动灵动岛可随时调整。"
                : "当前使用下方预设档位；直接用鼠标按住灵动岛拖动可随时自定义摆放。";
            RbScreenPrimary.IsChecked = _s.ScreenTarget == "Primary";
            RbScreenSecondary.IsChecked = _s.ScreenTarget == "Secondary";
            RbScreenCursor.IsChecked = _s.ScreenTarget == "Cursor";
            SliderOffsetX.Value = Math.Clamp(_s.OffsetX, -1600, 1600);
            SliderOffsetY.Value = Math.Clamp(_s.OffsetY, 0, 320);
            LblOffsetX.Text = $"水平微调 {Math.Round(SliderOffsetX.Value)}";
            LblOffsetY.Text = $"向下偏移 {Math.Round(SliderOffsetY.Value)}";

            RbCoexistAuto.IsChecked = _s.CoexistMode == "Auto";
            RbCoexistOnlyAura.IsChecked = _s.CoexistMode == "OnlyAura";
            RbCoexistOnlyOther.IsChecked = _s.CoexistMode == "OnlyOther";
            ChkAvoidOtherIslands.IsChecked = _s.AvoidOtherIslands;

            ChkEnabled.IsChecked = _s.Enabled;
            ChkAutoStart.IsChecked = _s.AutoStart;
            ChkStartAnim.IsChecked = _s.StartAnimation;
            ChkHoverExpand.IsChecked = _s.HoverExpand;

            RbHide1.IsChecked = _s.AutoHideMinutes == 1;
            RbHide3.IsChecked = _s.AutoHideMinutes == 3;
            RbHide5.IsChecked = _s.AutoHideMinutes == 5;
            RbHide10.IsChecked = _s.AutoHideMinutes == 10;
            RbHide0.IsChecked = _s.AutoHideMinutes is not (1 or 3 or 5 or 10);

            ChkShowWeather.IsChecked = _s.ShowWeather;
            TxtCity.Text = _s.City;
            TxtLat.Text = _s.Latitude.ToString("0.###", CultureInfo.InvariantCulture);
            TxtLon.Text = _s.Longitude.ToString("0.###", CultureInfo.InvariantCulture);
            ChkShowToast.IsChecked = _s.ShowDeviceToasts;
            ChkShowMedia.IsChecked = _s.ShowMedia;
            ChkShowLyrics.IsChecked = _s.ShowLyrics;
            ChkShowWave.IsChecked = _s.ShowWave;
            RbMediaWave.IsChecked = _s.MediaVisualStyle == "wave";
            RbMediaBars.IsChecked = _s.MediaVisualStyle == "bars";
            RbMediaDots.IsChecked = _s.MediaVisualStyle == "dots";
            RbMediaOff.IsChecked = _s.MediaVisualStyle == "off" || !_s.ShowWave;
            ChkAllowQuickJump.IsChecked = _s.AllowQuickJump;
            ChkEnableScreenUsage.IsChecked = _s.EnableScreenUsage;
            TxtUsageApiUrl.Text = _s.UsageApiUrl ?? "";
            TxtUsageApiKey.Text = _s.UsageApiKey ?? "";
            TxtUsageApiModel.Text = string.IsNullOrWhiteSpace(_s.UsageApiModel) ? "gpt-4o-mini" : _s.UsageApiModel;

            TxtFeedUrl.Text = _s.UpdateFeedUrl;
            ChkUpdateOnStart.IsChecked = _s.CheckUpdatesOnStart;
            RbUpdManual.IsChecked = _s.UpdateCheckMode != "Notify" && _s.UpdateCheckMode != "Auto";
            RbUpdNotify.IsChecked = _s.UpdateCheckMode == "Notify";
            RbUpdAuto.IsChecked = _s.UpdateCheckMode == "Auto";
            RbPolicyKeep.IsChecked = _s.KeepOldVersionPolicy != "Overwrite";
            RbPolicyOverwrite.IsChecked = _s.KeepOldVersionPolicy == "Overwrite";
            TxtCurrentVer.Text = $"当前版本 v{UpdateService.CurrentVersion}";
            TxtSideVer.Text = "v" + UpdateService.CurrentVersion;
            LoadV14Controls();
        }
        finally { _loading = false; }
    }

    private void ReadControlsToSettings()
    {
        _s.ThemeMode = RbThemeDark.IsChecked == true ? "Dark" : RbThemeLight.IsChecked == true ? "Light" : RbThemeWallpaper.IsChecked == true ? "Wallpaper" : "Auto";
        _s.AccentMode = RbAccentCustom.IsChecked == true ? "Custom" : RbAccentWallpaper.IsChecked == true ? "Wallpaper" : "Auto";
        var hex = TxtAccentHex.Text.Trim();
        if (IsValidHex(hex)) _s.AccentHex = hex.ToUpperInvariant();
        _s.BackgroundOpacity = SliderOpacity.Value;
        _s.LiquidGlass = ChkLiquidGlass.IsChecked == true;
        _s.PillCompact = ChkPillCompact.IsChecked == true;
        _s.AutoSyncDesktopColor = ChkAutoSyncDesktopColor.IsChecked == true;
        _s.UseCustomImage = ChkUseCustomImage.IsChecked == true;
        _s.ImageBlur = SliderBlur.Value;
        _s.ImageDim = SliderDim.Value;
        _s.WallpaperEnginePath = TxtWePath.Text.Trim();
        _s.FollowWallpaper = ChkFollowWallpaper.IsChecked == true;
        _s.UseWallpaperAsIslandBg = ChkWallpaperBg.IsChecked == true;
        _s.AutoDetectWe = ChkAutoDetectWe.IsChecked == true;
        _s.AutoApplyWeTheme = ChkAutoApplyWe.IsChecked == true;

        _s.ArtworkStyle = RbArtVinyl.IsChecked == true ? "vinyl" : RbArtOff.IsChecked == true ? "off" : "square";
        _s.OnlineLyrics = ChkOnlineLyrics.IsChecked == true;
        _s.AutoChorus = ChkAutoChorus.IsChecked == true;
        _s.ShowVideoSubtitles = ChkShowVideoSubtitles.IsChecked == true;
        _s.ShowInlineVideo = ChkShowInlineVideo.IsChecked == true;
        _s.EnableMiniVideo = ChkEnableMiniVideo.IsChecked == true;
        _s.VideoKeepAlive = ChkVideoKeepAlive.IsChecked == true;
        _s.ShowMediaStack = ChkShowMediaStack.IsChecked == true;
        _s.MediaStackLayout = RbStackLayoutList.IsChecked == true ? "list" : RbStackLayoutCompact.IsChecked == true ? "compact" : "row";
        _s.MediaStackMotion = RbStackMotionSlide.IsChecked == true ? "slide" : RbStackMotionOff.IsChecked == true ? "off" : "fade";
        _s.MediaStackMaxApps = RbStackMax5.IsChecked == true ? 5 : RbStackMax8.IsChecked == true ? 8 : 10;
        _s.MediaStackMaxPerApp = 10;
        _s.MediaStackMax = _s.MediaStackMaxApps;
        _s.MediaStackScope = RbStackScopeBrowser.IsChecked == true ? "browser" : RbStackScopeMusic.IsChecked == true ? "music" : "all";

        _s.IslandPosition = RbPosLeft.IsChecked == true ? "Left" : RbPosLeftQ.IsChecked == true ? "LeftQuarter" :
                            RbPosRightQ.IsChecked == true ? "RightQuarter" : RbPosRight.IsChecked == true ? "Right" : "Center";
        _s.ScreenTarget = RbScreenSecondary.IsChecked == true ? "Secondary" : RbScreenCursor.IsChecked == true ? "Cursor" : "Primary";
        _s.OffsetX = SliderOffsetX.Value;
        _s.OffsetY = SliderOffsetY.Value;
        _s.Orientation = RbOrientV.IsChecked == true ? "Vertical" : "Horizontal";
        _s.UseCustomPos = ChkCustomPos.IsChecked == true;

        _s.CoexistMode = RbCoexistOnlyAura.IsChecked == true ? "OnlyAura" : RbCoexistOnlyOther.IsChecked == true ? "OnlyOther" : "Auto";
        _s.AvoidOtherIslands = ChkAvoidOtherIslands.IsChecked == true;
        _s.Enabled = ChkEnabled.IsChecked == true;
        _s.AutoStart = ChkAutoStart.IsChecked == true;
        _s.StartAnimation = ChkStartAnim.IsChecked == true;
        _s.HoverExpand = ChkHoverExpand.IsChecked == true;
        _s.AutoHideMinutes = RbHide1.IsChecked == true ? 1 : RbHide3.IsChecked == true ? 3 : RbHide5.IsChecked == true ? 5 : RbHide10.IsChecked == true ? 10 : 0;
        _s.ShowWeather = ChkShowWeather.IsChecked == true;
        _s.City = TxtCity.Text.Trim();
        if (double.TryParse(TxtLat.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)) _s.Latitude = lat;
        if (double.TryParse(TxtLon.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)) _s.Longitude = lon;
        _s.ShowDeviceToasts = ChkShowToast.IsChecked == true;
        _s.ShowMedia = ChkShowMedia.IsChecked == true;
        _s.ShowLyrics = ChkShowLyrics.IsChecked == true;
        bool waveOn = ChkShowWave.IsChecked == true;
        string style = RbMediaBars.IsChecked == true ? "bars" : RbMediaDots.IsChecked == true ? "dots" : RbMediaOff.IsChecked == true ? "off" : "wave";
        if (!waveOn || style == "off") { _s.ShowWave = false; if (style == "off") _s.MediaVisualStyle = "off"; }
        else { _s.ShowWave = true; _s.MediaVisualStyle = style; }
        _s.AllowQuickJump = ChkAllowQuickJump.IsChecked == true;
        _s.EnableScreenUsage = ChkEnableScreenUsage.IsChecked == true;
        _s.UsageApiUrl = TxtUsageApiUrl.Text.Trim();
        _s.UsageApiKey = TxtUsageApiKey.Text.Trim();
        _s.UsageApiModel = string.IsNullOrWhiteSpace(TxtUsageApiModel.Text) ? "gpt-4o-mini" : TxtUsageApiModel.Text.Trim();
        _s.UpdateFeedUrl = TxtFeedUrl.Text.Trim();
        _s.UpdateCheckMode = RbUpdAuto.IsChecked == true ? "Auto" : RbUpdNotify.IsChecked == true ? "Notify" : "Manual";
        _s.CheckUpdatesOnStart = _s.UpdateCheckMode != "Manual" || (ChkUpdateOnStart.IsChecked == true && _s.UpdateCheckMode == "Manual");
        if (ChkUpdateOnStart.IsChecked == true && _s.UpdateCheckMode == "Manual") _s.UpdateCheckMode = "Notify";
        if (ChkUpdateOnStart.IsChecked != (_s.UpdateCheckMode != "Manual"))
        {
            _loading = true;
            try { ChkUpdateOnStart.IsChecked = _s.UpdateCheckMode != "Manual"; } finally { _loading = false; }
        }
        _s.KeepOldVersionPolicy = RbPolicyOverwrite.IsChecked == true ? "Overwrite" : "Keep";
        ReadV14Controls();
    }

    private static bool IsValidHex(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#') return false;
        for (int i = 1; i < 7; i++)
            if (!Uri.IsHexDigit(hex[i])) return false;
        return true;
    }

    private void ApplyLive()
    {
        if (_loading || !_ready) return;
        SettingsService.Normalize(_s);
        // 深拷贝一份快照交给主窗口：绝不共享可变对象引用，保证主窗口每次都能准确比较出变更字段
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(_s)) ?? _s;
        _onApply(snapshot, true);
        ApplyThemeToWindow();
    }

    private void ScheduleApply(int delay = 90)
    {
        if (_loading || !_ready) return;
        ReadControlsToSettings();
        _debounce.Stop();
        _debounce.Interval = TimeSpan.FromMilliseconds(delay);
        _debounce.Start();
    }

    private void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !_ready) return;
        ReadControlsToSettings();
        // 文本类输入留给防抖，其余控件立即生效
        if (sender is TextBox) ScheduleApply(300);
        else { _debounce.Stop(); ApplyLive(); }
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LblOpacity == null || SliderOffsetX == null || SliderOffsetY == null || LblOffsetX == null || LblOffsetY == null) return;
        LblOpacity.Text = $"背景不透明度 {Math.Round(SliderOpacity.Value * 100)}%";
        LblBlur.Text = $"背景模糊 {Math.Round(SliderBlur.Value)}";
        LblDim.Text = $"柔光遮罩 {Math.Round(SliderDim.Value * 100)}%";
        LblOffsetX.Text = $"水平微调 {Math.Round(SliderOffsetX.Value)}";
        LblOffsetY.Text = $"向下偏移 {Math.Round(SliderOffsetY.Value)}";
        if (_loading || !_ready) return;
        ScheduleApply(60);
    }

    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string tag) return;
        if (tag == "desktopwp") { BtnUseDesktop_Click(sender, e); return; }
        _s.ThemeMode = tag switch { "dark" => "Dark", "light" => "Light", _ => "Auto" };
        _s.UseCustomImage = false;
        _s.FollowWallpaper = false;
        _s.UseWallpaperAsIslandBg = false;
        _s.AccentMode = tag == "dark" ? "Auto" : "Auto";
        _s.BackgroundOpacity = 0.92;
        _s.LiquidGlass = true;
        _loading = true;
        try
        {
            RbThemeDark.IsChecked = _s.ThemeMode == "Dark";
            RbThemeLight.IsChecked = _s.ThemeMode == "Light";
            RbThemeAuto.IsChecked = _s.ThemeMode == "Auto";
            RbAccentAuto.IsChecked = true;
            ChkUseCustomImage.IsChecked = false;
            ChkFollowWallpaper.IsChecked = false;
            ChkWallpaperBg.IsChecked = false;
            SliderOpacity.Value = 0.92;
            ChkLiquidGlass.IsChecked = true;
        }
        finally { _loading = false; }
        RefreshWallpaperCurrentLabel();
        ReadControlsToSettings();
        ApplyLive();
    }
    private void Swatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string hex) return;
        _s.AccentHex = hex;
        _s.AccentMode = "Custom";
        _loading = true;
        try
        {
            TxtAccentHex.Text = hex;
            RbAccentCustom.IsChecked = true;
        }
        finally { _loading = false; }
        ReadControlsToSettings();
        ApplyLive();
    }

    private void TxtAccentHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || !_ready) return;
        var hex = TxtAccentHex.Text.Trim();
        if (!IsValidHex(hex)) return;
        _s.AccentHex = hex.ToUpperInvariant();
        _s.AccentMode = "Custom";
        _loading = true;
        try { RbAccentCustom.IsChecked = true; } finally { _loading = false; }
        ScheduleApply(180);
    }

    private void TxtFeedUrl_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || !_ready) return;
        _s.UpdateFeedUrl = TxtFeedUrl.Text.Trim();
        ScheduleApply(350);
    }

    // ================= DIY 图片 =================
    private void BtnPickImage_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = "选择 DIY 背景图",
            Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp;*.gif|所有文件|*.*"
        };
        if (ofd.ShowDialog(this) != true) return;
        try
        {
            Directory.CreateDirectory(AppPaths.CustomDir);
            foreach (var old in Directory.EnumerateFiles(AppPaths.CustomDir, "custom_bg.*")) File.Delete(old);
            var ext = Path.GetExtension(ofd.FileName).ToLowerInvariant();
            var dest = Path.Combine(AppPaths.CustomDir, "custom_bg" + ext);
            File.Copy(ofd.FileName, dest, true);
            _s.CustomImagePath = dest;
            _s.UseCustomImage = true;
            _loading = true;
            try
            {
                TxtCustomImage.Text = dest;
                ChkUseCustomImage.IsChecked = true;
            }
            finally { _loading = false; }
            UpdateCustomPreview();
            ReadControlsToSettings();
            ApplyLive();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "读取图片失败：" + ex.Message, "浮光岛", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnClearImage_Click(object sender, RoutedEventArgs e)
    {
        _s.UseCustomImage = false;
        _s.CustomImagePath = "";
        _loading = true;
        try
        {
            TxtCustomImage.Text = "";
            ChkUseCustomImage.IsChecked = false;
        }
        finally { _loading = false; }
        UpdateCustomPreview();
        ReadControlsToSettings();
        ApplyLive();
    }

    private void UpdateCustomPreview()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_s.CustomImagePath) && File.Exists(_s.CustomImagePath))
            {
                ImgCustomPreview.Source = ImageService.LoadBitmap(_s.CustomImagePath, 480);
                TxtNoPreview.Visibility = ImgCustomPreview.Source != null ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                ImgCustomPreview.Source = null;
                TxtNoPreview.Visibility = Visibility.Visible;
            }
        }
        catch { }
    }

    // ================= 壁纸联动 =================
    private async void BtnAutoFindWe_Click(object sender, RoutedEventArgs e)
    {
        BtnAutoFindWe.IsEnabled = false;
        TxtWeStatus.Text = "正在从 Steam 库自动查找 Wallpaper Engine 工坊目录…";
        try
        {
            var dirs = await Task.Run(() => WallpaperService.FindWorkshopDirectories());
            if (dirs.Count == 0)
            {
                TxtWeStatus.Text = "没有自动找到 Wallpaper Engine 工坊目录。请确认已在 Steam 购买并下载 Wallpaper Engine 壁纸；也可以手动选择 Steam 库里的 steamapps\\workshop\\content\\431960 文件夹。";
                return;
            }
            TxtWePath.Text = dirs[0];
            _s.WallpaperEnginePath = dirs[0];
            await DoScanWeAsync(dirs[0]);
        }
        finally { BtnAutoFindWe.IsEnabled = true; }
    }

    private async void BtnScanWe_Click(object sender, RoutedEventArgs e)
    {
        await DoScanWeAsync(TxtWePath.Text.Trim());
    }

    private async Task DoScanWeAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            TxtWeStatus.Text = "请先填写或选择 Wallpaper Engine 工坊目录（steamapps\\workshop\\content\\431960）。";
            return;
        }
        if (!Directory.Exists(path) && !File.Exists(path))
        {
            TxtWeStatus.Text = "这个路径不存在。请检查是否填对，或点「自动查找」。";
            return;
        }
        TxtWeStatus.Text = "正在扫描已下载壁纸的预览图…";
        BtnScanWe.IsEnabled = false;
        try
        {
            var items = await Task.Run(() => WallpaperService.Scan(path));
            _wallpapers = items;
            WeListBox.ItemsSource = null;
            WeListBox.ItemsSource = items;
            BtnApplyWallpaper.IsEnabled = false;
            if (items.Count == 0)
            {
                TxtWeStatus.Text = "没有找到可用的预览图。请确认目录是 steamapps\\workshop\\content\\431960，或其子文件夹里有 project.json / preview.jpg。";
                return;
            }
            TxtWeStatus.Text = $"已爬取到 {items.Count} 张已下载壁纸 · 点选任意一张，再按「应用到灵动岛」。只读取本地预览，不会复制或分发壁纸本体。";
            WeListBox.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            TxtWeStatus.Text = "扫描失败：" + ex.Message;
        }
        finally { BtnScanWe.IsEnabled = true; }
    }

    private void WeListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WeListBox.SelectedItem is WallpaperItem item)
        {
            BtnApplyWallpaper.IsEnabled = true;
            BtnApplyWpColor.IsEnabled = true;
            TxtWeStatus.Text = $"已选中：「{item.Title}」· 可「应用（取色+背景）」或「仅同步配色」。";
        }
        else
        {
            BtnApplyWallpaper.IsEnabled = false;
            BtnApplyWpColor.IsEnabled = false;
        }
    }

    private void BtnApplyWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (WeListBox.SelectedItem is not WallpaperItem item)
        {
            TxtWeStatus.Text = "请先在上方选一张壁纸。";
            return;
        }
        ApplyWallpaperItem(item);
    }

    private void BtnApplyWpColor_Click(object sender, RoutedEventArgs e)
    {
        if (WeListBox.SelectedItem is WallpaperItem item)
        {
            ApplyWallpaperItem(item, asBg: false);
            return;
        }
        TxtWeStatus.Text = "请先在上方画廊点选一张壁纸。";
    }

    private void BtnUseDesktop_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var item = WallpaperService.GetDesktopWallpaperItem(true);
            if (item == null)
            {
                TxtWeStatus.Text = "没有读取到当前 Windows 桌面壁纸（可能是纯色背景）。已保留当前主题配色。";
                TxtWeDetectResult.Text = "当前 Windows 桌面是纯背景色或未使用图片壁纸：浮光岛继续使用曜石黑 / 珍珠白液态玻璃主题，不影响任何功能。";
                return;
            }
            ApplyWallpaperItem(item, asBg: false);
            TxtWeDetectResult.Text = "已应用当前 Windows 桌面壁纸的主色取色（保持浮光岛干净玻璃底，不铺壁纸图；如想铺壁纸背景可点「应用」勾选背景）。";
        }
        catch (Exception ex) { TxtWeStatus.Text = "读取桌面壁纸失败：" + ex.Message; }
    }

    private void ApplyWallpaperItem(WallpaperItem item, bool asBg = true)
    {
        var palette = WallpaperService.ApplySelection(item, asBg, out var copied);
        if (string.IsNullOrEmpty(copied))
        {
            TxtWeStatus.Text = "应用失败：无法读取这张壁纸的预览图，请换一张试试。";
            return;
        }
        _s.WallpaperImagePath = copied;
        _s.WallpaperTitle = item.Title;
        _s.WallpaperSourceTag = "manual:" + (item.ProjectDir ?? item.Title);
        _s.FollowWallpaper = true;
        _s.UseWallpaperAsIslandBg = asBg;
        _s.AccentMode = "Wallpaper";
        _s.UseCustomImage = false;
        _loading = true;
        try
        {
            ChkFollowWallpaper.IsChecked = true;
            ChkWallpaperBg.IsChecked = asBg;
            RbAccentWallpaper.IsChecked = true;
            ChkUseCustomImage.IsChecked = false;
        }
        finally { _loading = false; }
        ReadControlsToSettings();
        RefreshWallpaperCurrentLabel();
        ApplyLive();
        TxtWeStatus.Text = asBg
            ? $"已应用「{item.Title}」：主色 {palette?.AccentHex}，静态预览作为灵动岛背景（自动裁切 + 深浅文字保护）。"
            : $"已同步配色「{item.Title}」：主色 {palette?.AccentHex}，保持干净液态玻璃底（未铺壁纸图）。";
    }

    private void RefreshWallpaperCurrentLabel()
    {
        if (_s.FollowWallpaper && !string.IsNullOrWhiteSpace(_s.WallpaperTitle))
            TxtCurrentWallpaper.Text = $"当前联动：{_s.WallpaperTitle}";
        else if (_s.FollowWallpaper && !string.IsNullOrWhiteSpace(_s.WallpaperImagePath))
            TxtCurrentWallpaper.Text = "当前联动：" + Path.GetFileNameWithoutExtension(_s.WallpaperImagePath);
        else
            TxtCurrentWallpaper.Text = "当前联动：未选择";
    }

    // ================= 天气 =================
    private async void BtnLocateCity_Click(object sender, RoutedEventArgs e)
    {
        var city = TxtCity.Text.Trim();
        if (string.IsNullOrWhiteSpace(city))
        {
            TxtWeatherStatus.Text = "请先输入城市名，例如：北京、上海、杭州。";
            return;
        }
        BtnLocateCity.IsEnabled = false;
        TxtWeatherStatus.Text = $"正在查询「{city}」的经纬度…";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(city)}&count=1&language=zh&format=json";
            var json = await http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            var arr = doc.RootElement.TryGetProperty("results", out var r) ? r : default;
            if (arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0)
            {
                TxtWeatherStatus.Text = $"没找到「{city}」，可以手动填写经纬度（例如北京约 39.904, 116.407）。";
                return;
            }
            var first = arr[0];
            double lat = first.GetProperty("latitude").GetDouble();
            double lon = first.GetProperty("longitude").GetDouble();
            string name = first.TryGetProperty("name", out var n) ? n.GetString() ?? city : city;
            string admin = first.TryGetProperty("admin1", out var a) ? a.GetString() ?? "" : "";
            _loading = true;
            try
            {
                TxtLat.Text = lat.ToString("0.###", CultureInfo.InvariantCulture);
                TxtLon.Text = lon.ToString("0.###", CultureInfo.InvariantCulture);
                TxtCity.Text = city;
            }
            finally { _loading = false; }
            _s.City = city;
            _s.Latitude = lat;
            _s.Longitude = lon;
            TxtWeatherStatus.Text = $"已定位：{name} {admin}（{lat:0.###}, {lon:0.###}），正在刷新天气…";
            ReadControlsToSettings();
            ApplyLive();
            if (Application.Current.MainWindow is MainWindow mw) mw.ForceRefreshWeather();
        }
        catch (Exception ex)
        {
            TxtWeatherStatus.Text = "定位失败：" + ex.Message + "。可手动填写经纬度后点「保存位置并刷新天气」。";
        }
        finally { BtnLocateCity.IsEnabled = true; }
    }

    private void BtnRefreshWeather_Click(object sender, RoutedEventArgs e)
    {
        ReadControlsToSettings();
        ApplyLive();
        if (Application.Current.MainWindow is MainWindow mw) mw.ForceRefreshWeather();
        TxtWeatherStatus.Text = "已刷新所填位置的天气；展开灵动岛查看。首次加载或联网较慢时约需 1–3 秒。";
    }

    // ================= 设备 =================
    private void Bt_DevicesChanged()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(Bt_DevicesChanged)); return; }
        if (_bt != null) TxtBtInfo.Text = _bt.StatusInfo;
        UpdatePairedEmpty();
    }

    private void UpdatePairedEmpty()
    {
        if (PairedEmpty == null) return;
        bool empty = _bt == null || _bt.Devices.Count == 0;
        PairedEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (!empty)
        {
            int conn = _bt!.Devices.Count(d => d.IsConnected);
            TxtBtInfo.Text = $"{_bt.StatusInfo} · 当前已连接 {conn} 个";
        }
    }

    private async void BtnRefreshDevices_Click(object sender, RoutedEventArgs e)
    {
        if (_bt == null) return;
        BtnRefreshDevices.IsEnabled = false;
        try
        {
            await _bt.RefreshNowAsync();
            UpdatePairedEmpty();
            TxtBtInfo.Text = $"{_bt.StatusInfo} · 已刷新 {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex) { TxtBtInfo.Text = "刷新失败：" + ex.Message; }
        finally { BtnRefreshDevices.IsEnabled = true; }
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string kind) _onPreview?.Invoke(kind);
    }

    // ================= 更新 =================
    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_checkingUpdate) return;
        _checkingUpdate = true;
        _debounce.Stop();
        ReadControlsToSettings();
        ApplyLive();
        BtnCheckUpdate.IsEnabled = false;
        TxtUpdateStatus.Text = "正在检查更新…";
        try
        {
            var (m, msg) = await UpdateService.CheckRemoteAsync(_s.UpdateFeedUrl);
            TxtUpdateStatus.Text = msg;
            if (m == null || string.Equals(m.Version, UpdateService.CurrentVersion, StringComparison.OrdinalIgnoreCase))
                return;
            var ask = MessageBox.Show(this, $"{msg}\n\n是否现在下载并安装？\n（安装策略：{(_s.KeepOldVersionPolicy == "Overwrite" ? "覆盖旧版本" : "保留旧版本")}）",
                "浮光岛 · 检查更新", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ask != MessageBoxResult.Yes) return;
            TxtUpdateStatus.Text = $"正在下载 v{m.Version}…";
            var zip = await UpdateService.DownloadAndVerifyAsync(m);
            TxtUpdateStatus.Text = "正在安装并校验更新包…";
            var res = await UpdateService.ImportPackageAsync(zip, _s.KeepOldVersionPolicy, m.Version);
            TxtUpdateStatus.Text = res.Message;
            RefreshVersionsPanel();
            if (res.Success)
            {
                if (MessageBox.Show(this, res.Message + "\n\n现在重启并切换到新版本吗？", "浮光岛", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    RestartApp();
            }
            else MessageBox.Show(this, res.Message, "浮光岛", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            TxtUpdateStatus.Text = "检查更新失败：" + ex.Message;
        }
        finally
        {
            _checkingUpdate = false;
            BtnCheckUpdate.IsEnabled = true;
        }
    }

    private async void BtnImportZip_Click(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = "选择浮光岛更新包",
            Filter = "浮光岛更新包 (*.zip)|*.zip|所有文件|*.*"
        };
        if (ofd.ShowDialog(this) != true) return;
        _debounce.Stop();
        ReadControlsToSettings();
        ApplyLive();
        var choice = MessageBox.Show(this,
            $"即将导入更新包：\n{ofd.FileName}\n\n" +
            "可以直接选择普通安装包 zip，也可以选单独的更新包 zip；跨多个版本（如 v1.2.x / v1.3 → v1.4）都能免重装升级。\n" +
            "用户数据（设置、API Key、灵宠头像、DIY 图、屏幕统计、Token 账本）不会被覆盖。\n\n" +
            "请选择安装方式：\n【是】保留旧版本（推荐：新旧并存，随时一键回退）\n【否】覆盖旧版本（节省磁盘）\n【取消】暂不升级",
            "浮光岛 · 导入更新包（可选升级）", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (choice == MessageBoxResult.Cancel) return;
        string policy = choice == MessageBoxResult.No ? "Overwrite" : "Keep";
        BtnImportZip.IsEnabled = false;
        TxtUpdateStatus.Text = "正在导入更新包…";
        try
        {
            var res = await UpdateService.ImportPackageAsync(ofd.FileName, policy);
            TxtUpdateStatus.Text = res.Message;
            RefreshVersionsPanel();
            if (res.Success)
            {
                if (MessageBox.Show(this, res.Message + "\n\n现在重启并切换到新版本吗？", "浮光岛", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    RestartApp();
            }
            else MessageBox.Show(this, res.Message, "浮光岛", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            TxtUpdateStatus.Text = "导入失败：" + ex.Message;
            MessageBox.Show(this, "导入失败：" + ex.Message, "浮光岛", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { BtnImportZip.IsEnabled = true; }
    }

    private void RestartApp()
    {
        if (Application.Current.MainWindow is MainWindow mw) mw.RestartApp();
    }

    public void RefreshVersionsPanel()
    {
        VersionsPanel.Children.Clear();
        var versions = UpdateService.ListVersions();
        var current = UpdateService.CurrentVersion;
        if (versions.Count == 0)
        {
            var tb = new TextBlock { Text = "尚未发现已安装的版本目录（开发模式直接运行）。", FontSize = 12, Margin = new Thickness(0, 4, 0, 4) };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            VersionsPanel.Children.Add(tb);
            return;
        }
        foreach (var ver in versions.OrderByDescending(v => ParseVersion(v)))
        {
            bool isCur = string.Equals(ver, current, StringComparison.OrdinalIgnoreCase);
            var border = new Border { CornerRadius = new CornerRadius(11), Padding = new Thickness(12, 9, 10, 9), Margin = new Thickness(0, 0, 0, 6) };
            border.SetResourceReference(Border.BackgroundProperty, "ChipBrush");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = "v" + ver, FontSize = 13, FontWeight = FontWeights.SemiBold };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            var sub = new TextBlock
            {
                Text = (isCur ? "当前正在使用" : "已安装，可随时切换回退") + " · " + GetDirSizeText(Path.Combine(AppPaths.VersionsDir, ver)),
                FontSize = 10.5, Margin = new Thickness(0, 2, 0, 0)
            };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            left.Children.Add(title);
            left.Children.Add(sub);
            grid.Children.Add(left);

            if (isCur)
            {
                var chip = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 4, 9, 4), VerticalAlignment = VerticalAlignment.Center };
                chip.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
                var ct = new TextBlock { Text = "当前", FontSize = 11, FontWeight = FontWeights.SemiBold };
                ct.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                chip.Child = ct;
                Grid.SetColumn(chip, 1);
                grid.Children.Add(chip);
            }
            else
            {
                var btn = new Button { Content = "切换并重启", Margin = new Thickness(0, 0, 6, 0), Height = 30, Padding = new Thickness(12, 0, 12, 0) };
                btn.SetResourceReference(StyleProperty, "GhostButton");
                string v = ver;
                btn.Click += (_, _) =>
                {
                    if (MessageBox.Show(this, $"切换到 v{v} 并重启浮光岛？\n设置与数据会保留。", "浮光岛", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    if (!UpdateService.SwitchVersion(v, out var msg)) { MessageBox.Show(this, msg, "浮光岛"); return; }
                    if (Application.Current.MainWindow is MainWindow mw) mw.RestartApp();
                };
                Grid.SetColumn(btn, 1);
                grid.Children.Add(btn);

                var del = new Button { Content = "删除", Height = 30, Padding = new Thickness(10, 0, 10, 0) };
                del.SetResourceReference(StyleProperty, "GhostButton");
                del.Click += (_, _) =>
                {
                    if (MessageBox.Show(this, $"删除旧版本 v{v}？\n只会删除该版本的程序文件，不影响当前版本与用户数据。", "浮光岛", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    try { Directory.Delete(Path.Combine(AppPaths.VersionsDir, v), true); } catch (Exception ex) { MessageBox.Show(this, "删除失败：" + ex.Message, "浮光岛"); }
                    RefreshVersionsPanel();
                };
                Grid.SetColumn(del, 2);
                grid.Children.Add(del);
            }
            border.Child = grid;
            VersionsPanel.Children.Add(border);
        }
    }

    private static Version ParseVersion(string v)
    {
        var clean = new string(v.Where(c => char.IsDigit(c) || c == '.').ToArray());
        return Version.TryParse(clean, out var ver) ? ver : new Version(0, 0);
    }

    private static string GetDirSizeText(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return "";
            long bytes = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            return $"{bytes / 1024.0 / 1024.0:0.0} MB";
        }
        catch { return ""; }
    }

    // ================= 导航与底部 =================
    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (sender is not RadioButton rb || rb.Tag is not string tag) return;
        if (!int.TryParse(tag, out int idx)) return;
        PanelAppearance.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelWallpaper.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanelBehavior.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
        PanelDevices.Visibility = idx == 3 ? Visibility.Visible : Visibility.Collapsed;
        PanelUpdate.Visibility = idx == 4 ? Visibility.Visible : Visibility.Collapsed;
        PanelCoexist.Visibility = idx == 5 ? Visibility.Visible : Visibility.Collapsed;
        PanelUsage.Visibility = idx == 6 ? Visibility.Visible : Visibility.Collapsed;
        PanelPet.Visibility = idx == 7 ? Visibility.Visible : Visibility.Collapsed;
        PanelApi.Visibility = idx == 9 ? Visibility.Visible : Visibility.Collapsed;
        PanelGamepad.Visibility = idx == 10 ? Visibility.Visible : Visibility.Collapsed;
        if (idx == 9) { try { RefreshApiPanelControlsFromS(); } catch { } }
        if (idx == 10) { try { RefreshGamepadStaticInfo(); } catch { } }
        ContentScroll.ScrollToTop();
        if (idx == 5) RefreshCoexistStatus();
        if (idx == 6) RefreshUsageUi();
        if (idx == 7) { UpdateProviderHint(); UpdateTokenEstimateLabel(); }
    }

    // ================= 位置与共存 =================
    private void PosPreset_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !_ready) return;
        // 用户主动选择预设档位 / 目标屏幕时，退出拖拽自定义位置
        _loading = true;
        try { ChkCustomPos.IsChecked = false; } finally { _loading = false; }
        Setting_Changed(sender, e);
    }

    private void CustomPos_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !_ready) return;
        Setting_Changed(sender, e);
        TxtCustomPosInfo.Text = ChkCustomPos.IsChecked == true
            ? "已启用自定义拖拽位置；直接在桌面按住灵动岛左键拖动即可微调。"
            : "已切回下方预设档位位置（选中哪个档位就放到哪）。";
    }

    private void BtnResetPos_Click(object sender, RoutedEventArgs e)
    {
        _loading = true;
        try
        {
            ChkCustomPos.IsChecked = false;
            RbPosCenter.IsChecked = true;
            RbScreenPrimary.IsChecked = true;
            SliderOffsetX.Value = 0;
            SliderOffsetY.Value = 8;
        }
        finally { _loading = false; }
        ReadControlsToSettings();
        ApplyLive();
    }

    private async void BtnSyncLiveColor_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current.MainWindow is MainWindow mw)
        {
            TxtWeDetectResult.Text = "正在读取当前桌面 / WE 壁纸并平滑同步配色…";
            bool ok = await mw.SyncWallpaperColorNowAsync(force: true);
            TxtWeDetectResult.Text = ok
                ? $"已同步当前壁纸配色（平滑过渡）：{_s.WallpaperTitle}。保持干净玻璃底；想铺壁纸图可勾选下方壁纸背景。"
                : "暂时无法读取当前桌面壁纸图片（可能是纯色背景），已保留当前主题配色。";
        }
    }

    private void BtnRefreshCoexist_Click(object sender, RoutedEventArgs e) => RefreshCoexistStatus();

    private void RefreshCoexistStatus()
    {
        if (TxtCoexistStatus == null) return;
        TxtCoexistStatus.Text = "正在检查其它软件运行与窗口状态…";
        _ = Task.Run(() =>
        {
            string text = CoexistenceService.Inspect().Summary;
            Dispatcher.BeginInvoke(new Action(() => { if (TxtCoexistStatus != null) TxtCoexistStatus.Text = text; }));
        });
    }

    private void BtnTempHideOthers_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current.MainWindow is MainWindow mw)
        {
            int n = mw.TempHideOtherIslands();
            RefreshCoexistStatus();
            TxtCoexistStatus.Text += n > 0
                ? $"\n\n本次已临时收起 {n} 个第三方悬浮灵动岛（它们的软件仍在后台正常跑，底部任务栏未动）。点「恢复其它悬浮岛」或关闭浮光岛即可自动恢复。"
                : "\n\n当前没有检测到其它软件可见的桌面顶部悬浮灵动岛需要收起。";
        }
    }

    private void BtnRestoreOthers_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current.MainWindow is MainWindow mw)
        {
            int n = mw.RestoreOtherIslands();
            RefreshCoexistStatus();
            if (n > 0) TxtCoexistStatus.Text += $"\n\n已恢复 {n} 个先前临时收起的悬浮灵动岛。";
        }
    }

    // ================= WE 自动识别 =================
    private bool _weScanning;

    private async Task AutoDetectWeInitialAsync()
    {
        if (_weScanning) return;
        _weScanning = true;
        try
        {
            var det = await Task.Run(() => WallpaperService.DetectWe());
            PopulateWeDetection(det, autoLoadGallery: false, allowAutoFallback: false);
        }
        catch (Exception ex) { TxtWeDetectResult.Text = "自动检测异常：" + ex.Message; }
        finally { _weScanning = false; }
    }

    private async void BtnWeAutoDetectNow_Click(object sender, RoutedEventArgs e)
    {
        if (_weScanning) return;
        _weScanning = true;
        BtnWeAutoDetectNow.IsEnabled = false;
        TxtWeDetectResult.Text = "正在识别 Steam 库、Wallpaper Engine 安装目录与工坊壁纸…";
        try
        {
            var det = await Task.Run(() => WallpaperService.DetectWe());
            await PopulateWeDetectionAsync(det, autoLoadGallery: true, allowAutoFallback: true);
        }
        catch (Exception ex) { TxtWeDetectResult.Text = "自动识别失败：" + ex.Message; }
        finally { _weScanning = false; BtnWeAutoDetectNow.IsEnabled = true; }
    }

    private async Task PopulateWeDetectionAsync(WeDetectionResult det, bool autoLoadGallery, bool allowAutoFallback)
    {
        PopulateWeDetection(det, autoLoadGallery, allowAutoFallback);
        if (autoLoadGallery && det.WeInstalled && !string.IsNullOrWhiteSpace(det.WorkshopDir) && Directory.Exists(det.WorkshopDir))
            await DoScanWeAsync(det.WorkshopDir);
    }

    private void PopulateWeDetection(WeDetectionResult det, bool autoLoadGallery, bool allowAutoFallback)
    {
        _ = autoLoadGallery;
        WeActiveList.Children.Clear();
        if (det.WeInstalled)
        {
            string runNote = det.WeRunning ? "Wallpaper Engine 正在运行" : "Wallpaper Engine 已安装（壁纸进程当前未运行，不影响读取已下载壁纸预览）";
            string activeNote = det.ActiveWallpapers.Count > 0
                ? "\n已读取当前桌面选用壁纸：" + string.Join("；", det.ActiveWallpapers.Select(a => $"{a.MonitorKey}「{a.Title}」"))
                : "\n未在 WE 配置中解析到各屏当前壁纸（可能尚未应用过壁纸），可直接从下方工坊图库挑选。";
            TxtWeDetectResult.Text = $"✓ 自动识别成功：检测到 Wallpaper Engine（Steam 已安装）\n{runNote}\n工坊壁纸目录：{det.WorkshopDir}\n本机已下载工坊壁纸项目：约 {det.WorkshopCount} 个{activeNote}";

            foreach (var aw in det.ActiveWallpapers)
            {
                var captured = aw;
                var row = new Border { Background = (Brush)Resources["ChipBrush"], CornerRadius = new CornerRadius(11), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6) };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var thumb = new Border { Width = 74, Height = 44, CornerRadius = new CornerRadius(7), ClipToBounds = true, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                thumb.SetResourceReference(Border.BackgroundProperty, "InputBrush");
                if (captured.PreviewPath.Length > 0)
                {
                    var bm = ImageService.LoadBitmap(captured.PreviewPath, 180);
                    if (bm != null) thumb.Background = new ImageBrush(bm) { Stretch = Stretch.UniformToFill };
                }
                g.Children.Add(thumb);

                string monLabel = captured.MonitorKey.Replace("Monitor", "屏幕 ").Replace("/", "-");
                var st = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var t1 = new TextBlock { Text = $"{monLabel} · {captured.Title}", FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
                t1.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
                var t2 = new TextBlock { Text = captured.IsRunningNow ? "当前选用（WE 运行中）" : "WE 配置选用（本机已下载）", FontSize = 10.5, Margin = new Thickness(0, 2, 0, 0) };
                t2.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
                st.Children.Add(t1); st.Children.Add(t2);
                Grid.SetColumn(st, 1);
                g.Children.Add(st);

                var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var bCol = new Button { Content = "仅取色", Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0) };
                bCol.SetResourceReference(StyleProperty, "GhostButton");
                bCol.Click += (_, _) => ApplyWallpaperItem(captured.ToItem(), false);
                var bBg = new Button { Content = "设为岛背景", Height = 28, Padding = new Thickness(10, 0, 10, 0) };
                bBg.SetResourceReference(StyleProperty, "PrimaryButton");
                bBg.Click += (_, _) => ApplyWallpaperItem(captured.ToItem(), true);
                btns.Children.Add(bCol); btns.Children.Add(bBg);
                Grid.SetColumn(btns, 2);
                g.Children.Add(btns);

                row.Child = g;
                WeActiveList.Children.Add(row);
            }
        }
        else
        {
            TxtWeDetectResult.Text = "未检测到 Wallpaper Engine（可能尚未在 Steam 购买 / 安装本软件，或 Steam 装在非标准目录）。\n\n" +
                                     "• 没有 Wallpaper Engine 时，「自动识别 / 同步 WE」不会报错，也不会假装生效。\n" +
                                     "• 浮光岛自动使用 Windows 当前桌面壁纸取色或默认液态玻璃主题，照常免费使用全部功能。\n" +
                                     "• 如果你把 Steam / Wallpaper Engine 装在了别的盘，也可以在下方手动填入 `steamapps\\workshop\\content\\431960` 目录后点「扫描壁纸」。";
            if (allowAutoFallback && _s.AutoApplyWeTheme)
            {
                var wpItem = WallpaperService.GetDesktopWallpaperItem(true);
                if (wpItem != null)
                {
                    ApplyWallpaperItem(wpItem, false);
                    TxtWeDetectResult.Text += "\n\n→ 已按「开启主题自动匹配」自动回退：匹配当前 Windows 桌面壁纸主色。";
                }
            }
        }
    }

    private async void BtnSyncWeActive_Click(object sender, RoutedEventArgs e)
    {
        TxtWeDetectResult.Text = "正在读取 Wallpaper Engine 当前主屏选用的壁纸…";
        var det = await Task.Run(() => WallpaperService.DetectWe());
        if (!det.WeInstalled)
        {
            PopulateWeDetection(det, false, allowAutoFallback: false);
            return;
        }
        var target = det.ActiveWallpapers.FirstOrDefault(a => a.MonitorKey == "Monitor0") ?? det.ActiveWallpapers.FirstOrDefault();
        if (target != null)
        {
            ApplyWallpaperItem(target.ToItem(), asBg: ChkWallpaperBg.IsChecked == true);
            TxtWeDetectResult.Text = $"✓ 已同步主屏（Monitor0）当前选用壁纸：「{target.Title}」（{(ChkWallpaperBg.IsChecked == true ? "取色 + 静态预览背景" : "仅取色")}）。下方也已列出其它屏幕的选用壁纸。";
            WeActiveList.Children.Clear();
            PopulateWeDetection(det, false, allowAutoFallback: false);
        }
        else
        {
            TxtWeDetectResult.Text = "已识别到 Wallpaper Engine，但暂时没从它的配置里解析到当前壁纸（可能还没给显示器指定壁纸）。你可以直接点「立即自动识别 WE」扫描全部已下载壁纸来挑，或点「使用 Windows 桌面壁纸」。";
            if (string.IsNullOrWhiteSpace(TxtWePath.Text)) TxtWePath.Text = det.WorkshopDir;
            await DoScanWeAsync(det.WorkshopDir);
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void BtnDone_Click(object sender, RoutedEventArgs e)
    {
        _debounce.Stop();
        ReadControlsToSettings();
        ApplyLive();
        Close();
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", AppPaths.Root) { UseShellExecute = true }); } catch { }
    }

    // ================= v1.3 屏幕使用时间 =================
    private Brush UsageBrush(string key, Color fallback)
        => TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    private Color UsageAccentColor()
        => (TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(0x7F, 0xB2, 0xFF);

    private void UsagePeriod_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || _loading || _usageExtLoading) return;
        if (sender is not RadioButton rb || rb.Tag is not string tag) return;
        _usagePeriod = tag;
        RefreshUsageUi();
    }

    private void BtnUsageRefresh_Click(object sender, RoutedEventArgs e)
    {
        ScreenUsageService.Shared.Flush();
        RefreshUsageUi();
        TxtUsageApiStatus.Text = "已刷新本地统计";
    }

    private void BtnUsageClear_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "确定清空本机所有屏幕使用时间记录吗？此操作不可撤销（不会影响设置和壁纸等其它数据）。", "浮光岛 · 清空屏幕使用记录", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        ScreenUsageService.Shared.ClearAll();
        RefreshUsageUi();
        TxtUsageApiStatus.Text = "本地屏幕使用记录已清空";
    }

    private void BtnUsageSaveApi_Click(object sender, RoutedEventArgs e)
    {
        ReadControlsToSettings();
        ApplyLive();
        UpdateUsageApiStatus();
        TxtUsageApiStatus.Text = string.IsNullOrWhiteSpace(_s.UsageApiKey)
            ? "已保存：未填写 API Key，继续使用免 Key 本地画像"
            : "API 设置已保存（只有点「用 API 生成评测」时才会联网）";
    }

    private void BtnUsageProfileLocal_Click(object sender, RoutedEventArgs e)
    {
        ReadControlsToSettings();
        RefreshUsageUi();
    }

    private async void BtnUsageProfileApi_Click(object sender, RoutedEventArgs e)
    {
        ReadControlsToSettings();
        ApplyLive();
        var key = TxtUsageApiKey.Text.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            TxtUsageApiStatus.Text = "请先填写 API Key 并点「保存 API 设置」（或直接用免 Key 本地画像）";
            return;
        }
        var summary = ScreenUsageService.Shared.BuildSummary(_usagePeriod);
        if (summary.TotalSeconds < 60)
        {
            TxtUsageApiStatus.Text = "本周期记录不足 1 分钟，先用出一点数据再生成评测会更准确";
            return;
        }
        var snapshot = SettingsService.Clone(_s);
        BtnUsageProfileApi.IsEnabled = false;
        TxtUsageApiStatus.Text = "正在请求 API 生成评测（只发送聚合分钟数）…";
        try
        {
            var text = await ScreenUsageService.BuildApiProfileAsync(snapshot, summary);
            TxtUsageProfileTitle.Text = $"{summary.PeriodLabel}画像（API 生成）";
            TxtUsageProfileText.Text = text;
            TxtUsageProfileSource.Text = "由你配置的 API 基于本机聚合分钟数生成；未发送窗口标题、网页内容或截图。";
            TxtUsageApiStatus.Text = "API 评测完成";
        }
        catch (Exception ex)
        {
            TxtUsageApiStatus.Text = "API 生成失败，已保留本地免 Key 画像：" + ex.Message;
        }
        finally
        {
            BtnUsageProfileApi.IsEnabled = true;
        }
    }

    private void UpdateUsageApiStatus()
    {
        if (!_ready) return;
        TxtUsageApiStatus.Text = string.IsNullOrWhiteSpace(_s.UsageApiKey)
            ? "当前：免 Key 本地画像"
            : "当前：已配置 API（点按钮才会联网；也可用本地画像）";
    }

    private void RefreshUsageUi()
    {
        if (!_ready || PanelUsage == null) return;
        _usageExtLoading = true;
        try
        {
            RbUsageToday.IsChecked = _usagePeriod == "today";
            RbUsageWeek.IsChecked = _usagePeriod == "week";
            RbUsageMonth.IsChecked = _usagePeriod == "month";
            RbUsageYear.IsChecked = _usagePeriod == "year";

            var svc = ScreenUsageService.Shared;
            var today = svc.BuildSummary("today");
            TxtUsageTodayTotal.Text = ScreenUsageService.FormatDuration(today.TotalSeconds);
            TxtUsageTodayFirst.Text = today.Today != null && today.Today.FirstMinute >= 0 ? ScreenUsageService.FormatClock(today.Today.FirstMinute) : "—";
            TxtUsageTodayLast.Text = today.Today != null && today.Today.LastMinute >= 0 ? ScreenUsageService.FormatClock(today.Today.LastMinute) : "—";
            TxtUsageTodayTop.Text = today.TopCategory == "暂无" ? "—" : today.TopCategory;

            if (today.TotalSeconds < 1)
            {
                TxtUsageTodayDetail.Text = _s.EnableScreenUsage
                    ? "等待采样：正常使用电脑约 5–10 秒后点「刷新统计」即可看到今日数据（空闲超过 75 秒不会计时）。"
                    : "屏幕使用统计已关闭；历史记录仍保留、可查看或清空，在上方重新勾选即可恢复记录。";
            }
            else
            {
                var topCatPct = today.TotalSeconds > 0 && today.Categories.Count > 0 ? (int)Math.Round(today.Categories[0].Value / today.TotalSeconds * 100) : 0;
                var topAppPct = today.TotalSeconds > 0 && today.Apps.Count > 0 ? (int)Math.Round(today.Apps[0].Value / today.TotalSeconds * 100) : 0;
                var stateNote = _s.EnableScreenUsage ? "" : " · 统计当前已关闭（历史保留）";
                var todayDay = today.Today;
                var clock = todayDay != null && todayDay.FirstMinute >= 0 && todayDay.LastMinute >= 0
                    ? $" · 首次活跃 {ScreenUsageService.FormatClock(todayDay.FirstMinute)} → 最后活跃 {ScreenUsageService.FormatClock(todayDay.LastMinute)}"
                    : "";
                TxtUsageTodayDetail.Text = $"分类占比：{today.TopCategory} {topCatPct}% · 最常用应用：{today.TopApp} {topAppPct}%{clock}{stateNote}";
            }

            var s = svc.BuildSummary(_usagePeriod);
            LblUsagePeriodTotal.Text = $"{s.PeriodLabel}累计活跃";
            TxtUsagePeriodTotal.Text = ScreenUsageService.FormatDuration(s.TotalSeconds);
            TxtUsagePeriodAvg.Text = s.ActiveDays > 0 ? ScreenUsageService.FormatDuration(s.AvgSeconds) : "—";
            TxtUsagePeriodDays.Text = s.ActiveDays > 1 ? $"{s.ActiveDays} / {s.CalendarDays} 天" : $"{s.ActiveDays} 天";
            if (s.PeakSeconds > 0 && DateTime.TryParse(s.PeakDate, out var pd))
                TxtUsagePeriodPeak.Text = $"{pd:M月d日} · {ScreenUsageService.FormatDuration(s.PeakSeconds)}";
            else
                TxtUsagePeriodPeak.Text = "—";

            if (s.ActiveDays == 0)
                TxtUsagePeriodSummary.Text = $"{s.PeriodLabel}暂时还没有记录。开启本地统计后正常使用电脑即可积累每日热度、应用占比和周期画像。";
            else
            {
                var avgClock = (s.AverageFirstMinute >= 0 && s.AverageLastMinute >= 0)
                    ? $" · 活跃日均约从 {ScreenUsageService.FormatClock(s.AverageFirstMinute)} 到 {ScreenUsageService.FormatClock(s.AverageLastMinute)}"
                    : "";
                var night = s.LateNightDays > 0 ? $" · 其中 {s.LateNightDays} 天活跃到 23:00 以后" : "";
                var early = s.EarlyDays > 0 ? $" · {s.EarlyDays} 天在 08:00 前开始活跃" : "";
                TxtUsagePeriodSummary.Text = $"{s.PeriodLabel}累计 {ScreenUsageService.FormatDuration(s.TotalSeconds)}，{s.CalendarDays} 天周期内有 {s.ActiveDays} 个活跃日，活跃日均 {ScreenUsageService.FormatDuration(s.AvgSeconds)}{avgClock}{night}{early}。";
            }

            BuildUsageHeatmap();
            BuildUsageBars(UsageCategoryBars, s.Categories, s.TotalSeconds);
            BuildUsageBars(UsageAppBars, s.Apps, s.TotalSeconds);

            var prof = ScreenUsageService.BuildLocalProfile(s);
            TxtUsageProfileTitle.Text = prof.Title;
            TxtUsageProfileText.Text = prof.Text;
            TxtUsageProfileSource.Text = "免 Key 本地画像：仅基于应用分类与活跃时长做趣味归纳，不是人格或心理测评；记录保存在 data\\screen_usage.json，不会自动上传。";
            UpdateUsageApiStatus();
        }
        catch (Exception ex)
        {
            TxtUsageTodayDetail.Text = "读取屏幕使用统计失败：" + ex.Message;
        }
        finally
        {
            _usageExtLoading = false;
        }
    }

    private void BuildUsageHeatmap()
    {
        UsageHeatGrid.Children.Clear();
        UsageHeatGrid.ColumnDefinitions.Clear();
        UsageHeatGrid.RowDefinitions.Clear();

        string hp = _usagePeriod == "today" ? "week" : _usagePeriod;
        var hs = ScreenUsageService.Shared.BuildSummary(hp);
        var accent = UsageAccentColor();
        var accentBrush = UsageBrush("AccentBrush", Color.FromRgb(0x7F, 0xB2, 0xFF));
        var borderBrush = UsageBrush("BorderSoftBrush", Color.FromRgb(0x3A, 0x3F, 0x4A));
        var primary = UsageBrush("TextPrimaryBrush", Colors.White);
        var secondary = UsageBrush("TextSecondaryBrush", Color.FromRgb(0xCC, 0xCC, 0xCC));
        var accentFg = UsageBrush("AccentForegroundBrush", Colors.White);

        Brush HeatBg(double sec)
        {
            if (sec < 1) return new SolidColorBrush(borderBrush is SolidColorBrush bs ? bs.Color : Color.FromRgb(0x3A, 0x3F, 0x4A)) { Opacity = 0.35 };
            double opacity = sec < 30 * 60 ? 0.22 : sec < 120 * 60 ? 0.42 : sec < 240 * 60 ? 0.68 : 0.95;
            return new SolidColorBrush(accent) { Opacity = opacity };
        }

        void AddDefs(int cols, int rows, params double[] colWidths)
        {
            for (int c = 0; c < cols; c++)
                UsageHeatGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c < colWidths.Length ? colWidths[c] : 16) });
            for (int r = 0; r < rows; r++)
                UsageHeatGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        void Place(UIElement el, int row, int col)
        {
            Grid.SetRow(el, row);
            Grid.SetColumn(el, col);
            UsageHeatGrid.Children.Add(el);
        }

        string ShortMin(double sec)
        {
            var m = (int)Math.Round(sec / 60.0);
            if (m < 1) return "";
            if (m < 60) return $"{m}m";
            return $"{m / 60}h{m % 60:00}";
        }

        if (hp == "week")
        {
            TxtUsageHeatTitle.Text = _usagePeriod == "today"
                ? "本周热力日历（含今天；颜色越深，活跃时间越长）"
                : "本周热力日历（周一到周日；颜色越深，活跃时间越长）";
            AddDefs(7, 2, 58, 58, 58, 58, 58, 58, 58);
            string[] names = { "周一", "周二", "周三", "周四", "周五", "周六", "周日" };
            for (int i = 0; i < 7; i++)
            {
                var h = new TextBlock { Text = names[i], FontSize = 10.5, Foreground = secondary, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 5) };
                Place(h, 0, i);
                var date = hs.From.AddDays(i);
                var key = date.ToString("yyyy-MM-dd");
                hs.Days.TryGetValue(key, out var day);
                double sec = day?.ActiveSeconds ?? 0;
                bool todayCell = date.Date == DateTime.Today;
                var cell = new Border
                {
                    Width = 52, Height = 46, CornerRadius = new CornerRadius(9), Margin = new Thickness(3),
                    Background = HeatBg(sec),
                    BorderBrush = todayCell ? accentBrush : borderBrush,
                    BorderThickness = new Thickness(todayCell ? 1.5 : 0.6),
                    ToolTip = $"{date:yyyy-MM-dd} · {(sec > 0 ? ScreenUsageService.FormatDuration(sec) : "无记录")}"
                };
                var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                sp.Children.Add(new TextBlock { Text = date.Day.ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = sec > 0 ? accentFg : primary, HorizontalAlignment = HorizontalAlignment.Center });
                var sm = ShortMin(sec);
                if (sm.Length > 0)
                    sp.Children.Add(new TextBlock { Text = sm, FontSize = 9.5, Foreground = sec > 0 ? accentFg : secondary, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) });
                cell.Child = sp;
                Place(cell, 1, i);
            }
        }
        else if (hp == "month")
        {
            TxtUsageHeatTitle.Text = $"本月热力日历（{hs.From:yyyy年M月}；颜色越深，活跃时间越长）";
            AddDefs(7, 7, 58, 58, 58, 58, 58, 58, 58);
            string[] names = { "一", "二", "三", "四", "五", "六", "日" };
            for (int i = 0; i < 7; i++)
                Place(new TextBlock { Text = names[i], FontSize = 10.5, Foreground = secondary, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) }, 0, i);
            int daysInMonth = DateTime.DaysInMonth(hs.From.Year, hs.From.Month);
            int offset = ((int)new DateTime(hs.From.Year, hs.From.Month, 1).DayOfWeek + 6) % 7;
            for (int d = 1; d <= daysInMonth; d++)
            {
                var date = new DateTime(hs.From.Year, hs.From.Month, d);
                var key = date.ToString("yyyy-MM-dd");
                hs.Days.TryGetValue(key, out var day);
                double sec = day?.ActiveSeconds ?? 0;
                bool todayCell = date.Date == DateTime.Today;
                int idx = offset + d - 1;
                var cell = new Border
                {
                    Width = 52, Height = 34, CornerRadius = new CornerRadius(8), Margin = new Thickness(3),
                    Background = HeatBg(sec),
                    BorderBrush = todayCell ? accentBrush : borderBrush,
                    BorderThickness = new Thickness(todayCell ? 1.5 : 0.6),
                    ToolTip = $"{date:yyyy-MM-dd} · {(sec > 0 ? ScreenUsageService.FormatDuration(sec) : "无记录")}"
                };
                var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(new TextBlock { Text = d.ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = sec > 0 ? accentFg : primary });
                var sm = ShortMin(sec);
                if (sm.Length > 0)
                    sp.Children.Add(new TextBlock { Text = " " + sm, FontSize = 9.5, Foreground = sec > 0 ? accentFg : secondary, VerticalAlignment = VerticalAlignment.Center });
                cell.Child = sp;
                Place(cell, 1 + idx / 7, idx % 7);
            }
        }
        else
        {
            TxtUsageHeatTitle.Text = $"今年热力日历（{hs.From:yyyy}年 · 12 个月 × 31 天；颜色越深，活跃时间越长）";
            var widths = new double[32];
            widths[0] = 34;
            for (int i = 1; i < 32; i++) widths[i] = 16;
            AddDefs(32, 12, widths);
            for (int m = 1; m <= 12; m++)
            {
                Place(new TextBlock { Text = $"{m}月", FontSize = 10, Foreground = secondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) }, m - 1, 0);
                int daysInMonth = DateTime.DaysInMonth(hs.From.Year, m);
                for (int d = 1; d <= daysInMonth; d++)
                {
                    var date = new DateTime(hs.From.Year, m, d);
                    var key = date.ToString("yyyy-MM-dd");
                    hs.Days.TryGetValue(key, out var day);
                    double sec = day?.ActiveSeconds ?? 0;
                    bool todayCell = date.Date == DateTime.Today;
                    var cell = new Border
                    {
                        Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Margin = new Thickness(2),
                        Background = HeatBg(sec),
                        BorderBrush = todayCell ? accentBrush : borderBrush,
                        BorderThickness = new Thickness(todayCell ? 1.4 : 0.4),
                        ToolTip = $"{date:yyyy-MM-dd} · {(sec > 0 ? ScreenUsageService.FormatDuration(sec) : "无记录")}"
                    };
                    Place(cell, m - 1, d);
                }
            }
        }
    }

    private void BuildUsageBars(StackPanel panel, List<KeyValuePair<string, double>> items, double total)
    {
        panel.Children.Clear();
        if (total < 0.5 || items.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "该周期暂无记录", FontSize = 12, Foreground = UsageBrush("TextTertiaryBrush", Color.FromRgb(0x99, 0x99, 0x99)) });
            return;
        }
        var list = items.Take(7).ToList();
        if (items.Count > 7)
        {
            double rest = items.Skip(7).Sum(x => x.Value);
            if (rest > 0.5) list.Add(new KeyValuePair<string, double>("其他", rest));
        }
        var accent = UsageBrush("AccentBrush", Color.FromRgb(0x7F, 0xB2, 0xFF));
        var track = UsageBrush("BorderSoftBrush", Color.FromRgb(0x3A, 0x3F, 0x4A));
        var txt = UsageBrush("TextSecondaryBrush", Color.FromRgb(0xCC, 0xCC, 0xCC));
        var faint = UsageBrush("TextTertiaryBrush", Color.FromRgb(0x99, 0x99, 0x99));

        foreach (var kv in list)
        {
            double pct = total > 0 ? kv.Value / total * 100 : 0;
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8), ToolTip = $"{kv.Key} · {ScreenUsageService.FormatDuration(kv.Value)}（{pct:0.#}%）" };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

            var lbl = new TextBlock { Text = kv.Key, FontSize = 12, Foreground = txt, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(lbl, 0);
            row.Children.Add(lbl);

            var bar = new Grid { Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            double filled = Math.Clamp(pct, 1.5, 100);
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(filled, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.1, 100 - filled), GridUnitType.Star) });
            var bg = new Border { Background = track, CornerRadius = new CornerRadius(4), Opacity = 0.55 };
            Grid.SetColumnSpan(bg, 2);
            bar.Children.Add(bg);
            var fill = new Border { Background = accent, CornerRadius = new CornerRadius(4) };
            Grid.SetColumn(fill, 0);
            bar.Children.Add(fill);
            Grid.SetColumn(bar, 1);
            row.Children.Add(bar);

            var pctTxt = new TextBlock { Text = $"{pct:0}%", FontSize = 11.5, Foreground = faint, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(pctTxt, 2);
            row.Children.Add(pctTxt);
            panel.Children.Add(row);
        }
    }
}