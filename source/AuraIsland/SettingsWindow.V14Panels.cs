using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AuraIsland.Services;

namespace AuraIsland;

// ================= v1.4 设置中心第二批新面板 =================
// 全部用代码构建 UI，直接读写 _s 并通过 ApplyLive() 即时下发主窗口，与原有 XAML 控件做双向同步。
public partial class SettingsWindow
{
    private bool _v14PanelsBuilt;
    private bool _syncingV14Panels;

    private readonly List<(Button Btn, Func<bool> IsSelected)> _v14Chips = new();

    // 标准 XInput 数字按键位（只读用于本地测试台亮灯，不依赖服务内部常量）
    private const uint GP_UP = 0x0001, GP_DOWN = 0x0002, GP_LEFT = 0x0004, GP_RIGHT = 0x0008;
    private const uint GP_START = 0x0010, GP_BACK = 0x0020, GP_L3 = 0x0040, GP_R3 = 0x0080;
    private const uint GP_LB = 0x0100, GP_RB = 0x0200;
    private const uint GP_A = 0x1000, GP_B = 0x2000, GP_X = 0x4000, GP_Y = 0x8000;
    private const uint GP_LT = 0x10000000u, GP_RT = 0x20000000u; // 模拟扳机哨兵标识

    public void NavigateToFocus(string? focus)
    {
        var target = focus switch
        {
            "update" => NavUpdate,
            "wallpaper" => NavWallpaper,
            "pos" or "coexist" => NavCoexist,
            "pet" => NavPet,
            "api" => NavApi,
            "gamepad" => NavGamepad,
            "behavior" => NavBehavior,
            "appearance" => NavAppearance,
            "devices" => NavDevices,
            _ => NavUsage
        };
        _ready = true;
        target.IsChecked = true;
        Nav_Checked(target, new RoutedEventArgs());
        if (!IsVisible) Show();
        Activate();
    }

    // PanelApi 控件引用
    private TextBox? _txtPasteApi;
    private TextBlock? _txtPasteFeedback;
    private TextBlock? _txtGlobalApiSummary;
    private TextBlock? _txtPetEffectiveLabel;
    private TextBlock? _txtUsageEffectiveLabel;
    private Border? _cardCustomPetFields;
    private TextBox? _txtCustPetUrl, _txtCustPetKey, _txtCustPetModel, _txtPetExtraPrompt;
    private TextBox? _txtAdvUrl, _txtAdvKey, _txtAdvModel;
    private TextBox? _txtApiBudget, _txtApiPrice;
    private TextBlock? _txtApiTodayLedger;
    private TextBlock? _txtApiTestResult;
    private CheckBox? _chkApiTokenNotify;
    private bool _apiTestRunning;
    private TextBlock? _txtPetModeCustomCheck;

    // PanelGamepad 控件引用
    private TextBlock? _txtGpConnStatus, _txtGpProtectStatus, _txtGpSelfTest, _txtGpSticks;
    private Slider? _sliderGpVib;
    private TextBlock? _lblGpVib;
    private CheckBox? _chkGpVibFb;
    private readonly List<(Border Box, TextBlock Label, uint Mask, string Key)> _gpKeyTiles = new();

    // PanelCoexist 连击/液态滑块控件
    private CheckBox? _chkLiquidTab, _chkTabSwipe, _chkMultiClick;
    private TextBlock? _txtMultiClickTip;

    // PanelWallpaper 构图
    private TextBlock? _txtLiveWpFitTip;

    // ================= 构建入口（在 LoadV14Controls 中调用） =================
    private void EnsureV14NewPanelsBuilt()
    {
        if (_v14PanelsBuilt) return;
        _v14PanelsBuilt = true;
        try
        {
            BuildApiPanelContent();
            BuildGamepadPanelContent();
            BuildCoexistInteractionCard();
            BuildWallpaperFitCard();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("EnsureV14NewPanelsBuilt: " + ex);
        }
    }

    private void RefreshV14NewPanelsFromSettings()
    {
        if (!_v14PanelsBuilt) return;
        _syncingV14Panels = true;
        try
        {
            RefreshApiPanelControlsFromS();
            RefreshCoexistControlsFromS();
            RefreshWallpaperFitTip();
        }
        finally { _syncingV14Panels = false; }
    }

    private void RefreshCoexistControlsFromS()
    {
        if (_chkLiquidTab != null) _chkLiquidTab.IsChecked = _s.LiquidTabBar;
        if (_chkTabSwipe != null) _chkTabSwipe.IsChecked = _s.TabSwipeGesture;
        if (_chkMultiClick != null) _chkMultiClick.IsChecked = _s.MultiClickCollapseEnabled;
        UpdateMultiClickTip();
    }

    private void UpdateMultiClickTip()
    {
        if (_txtMultiClickTip == null) return;
        _txtMultiClickTip.Text = _s.MultiClickCollapseEnabled
            ? $"当前：鼠标悬停拉开后，在灵动岛空白处连点 {_s.MultiClickCount} 下 → 收回到「{(_s.MultiClickTarget == "pill" ? "胶囊" : "细线 Peek") }」。双击/单击不会误收。"
            : "当前：连击快速收回已关闭，恢复单击开关与悬停自动展开。";
    }

    private void RefreshWallpaperFitTip()
    {
        if (_txtLiveWpFitTip == null) return;
        _txtLiveWpFitTip.Text = _s.LiveWallpaperFit switch
        {
            "fill" => "铺满模式：整张壁纸铺满灵动岛背景，人物/画面会被放大裁切（可能偏大偏小），但整岛都是壁纸。",
            "fit" => "完整构图：壁纸完整比例居中放在岛中间（不裁切），上下配同图模糊氛围底。",
            _ => "1:1 还原小壁纸（推荐）：展开灵动岛时，顶部就是桌面壁纸的 1:1 等比缩小动态小屏——和主屏幕一模一样、不放大不裁切不变形、实时跟着动，海浪/光效都在里面流动；页签和功能排在它下方，互不遮挡。横胶囊保持轻量氛围。游戏或全屏时自动停抓（0 帧开销），回桌面自动续上。"
        };
    }

    // ================= 通用轻量 UI 构造助手 =================
    private static Style? St(FrameworkElement owner, string key) => owner.TryFindResource(key) as Style;

    private Border NewCard(out StackPanel body)
    {
        var sp = new StackPanel { Margin = new Thickness(0) };
        body = sp;
        return new Border
        {
            Style = St(this, "CardStyle"),
            Child = sp
        };
    }

    private static TextBlock Label(string text, double size = 12, string brushKey = "TextPrimaryBrush", FontWeight? weight = null, Thickness? margin = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = size,
            TextWrapping = TextWrapping.Wrap,
            Margin = margin ?? new Thickness(0)
        };
        if (weight.HasValue) tb.FontWeight = weight.Value;
        return tb;
    }

    private void ApplyDynBrush(FrameworkElement fe, DependencyProperty prop, string key)
        => fe.SetResourceReference(prop, key);

    private Button NewActionBtn(string text, Action onClick, bool primary = false)
    {
        var b = new Button
        {
            Content = text,
            Margin = new Thickness(0, 6, 8, 6),
            Padding = new Thickness(12, 6, 12, 6)
        };
        var st = St(this, primary ? "PrimaryButton" : "GhostButton");
        if (st != null) b.Style = st;
        b.Click += (_, _) => onClick();
        return b;
    }

    private Button NewSelectableChip(string text, Func<bool> isOn, Action onSelect)
    {
        var b = new Button
        {
            Content = text,
            Margin = new Thickness(0, 4, 8, 4),
            Padding = new Thickness(11, 5, 11, 5),
            MinHeight = 30,
            Cursor = Cursors.Hand
        };
        var st = St(this, "GhostButton");
        if (st != null) b.Style = st;
        b.Click += (_, _) =>
        {
            if (_syncingV14Panels) return;
            onSelect();
            RefreshV14Chips();
        };
        _v14Chips.Add((b, isOn));
        return b;
    }

    private void RefreshV14Chips()
    {
        try
        {
            var onBg = TryFindResource("AccentSoftBrush") as Brush;
            var offBg = TryFindResource("ChipBrush") as Brush;
            var onBd = TryFindResource("AccentBrush") as Brush;
            var offBd = TryFindResource("BorderSoftBrush") as Brush;
            var onFg = TryFindResource("AccentBrush") as Brush;
            var offFg = TryFindResource("TextPrimaryBrush") as Brush;
            foreach (var (b, isOn) in _v14Chips)
            {
                bool on = isOn();
                if (onBg != null && offBg != null) b.Background = on ? onBg : offBg;
                if (onBd != null && offBd != null) b.BorderBrush = on ? onBd : offBd;
                if (onFg != null && offFg != null) b.Foreground = on ? onFg : offFg;
                b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        catch { }
    }

    private TextBox NewTextInput(string text, string tooltip, bool multiline = false)
    {
        var t = new TextBox
        {
            Text = text ?? "",
            ToolTip = tooltip,
            Margin = new Thickness(0, 4, 0, 6),
            MinHeight = multiline ? 62 : 32
        };
        var st = St(this, "InputBox");
        if (st != null) t.Style = st;
        if (multiline)
        {
            t.ClearValue(FrameworkElement.HeightProperty); // 清掉 InputBox 样式固定 Height=36，让 MinHeight=62 生效
            t.AcceptsReturn = true;
            t.TextWrapping = TextWrapping.Wrap;
            t.VerticalContentAlignment = VerticalAlignment.Top;
        }
        return t;
    }

    private CheckBox NewCheck(string text, bool initial, Action<bool> onToggle)
    {
        var c = new CheckBox
        {
            Content = text,
            IsChecked = initial,
            Margin = new Thickness(0, 8, 0, 2)
        };
        var st = St(this, "CheckStyle");
        if (st != null) c.Style = st;
        ApplyDynBrush(c, Control.ForegroundProperty, "TextPrimaryBrush");
        c.Checked += (_, _) => { if (!_syncingV14Panels && !_loading) onToggle(true); };
        c.Unchecked += (_, _) => { if (!_syncingV14Panels && !_loading) onToggle(false); };
        return c;
    }

    private void CommitNewPanelChanges(bool saveImmediate = false)
    {
        try
        {
            SyncLegacyBoxesFromS();
            SettingsService.Normalize(_s);
            if (_ready && !_loading)
            {
                if (saveImmediate)
                {
                    SettingsService.Save(_s);
                    _debounce.Stop();
                    ApplyLive();
                }
                else
                {
                    ScheduleApply(60);
                }
            }
        }
        catch { }
        RefreshV14Chips();
        RefreshApiPanelSummaryText();
        RefreshV14Chips();
    }

    // 让旧页面里的输入框与 _s 保持一致，防止后续操作旧页面时旧文本框把新配置覆盖回去
    private void SyncLegacyBoxesFromS()
    {
        try
        {
            if (TxtUsageApiUrl != null) TxtUsageApiUrl.Text = _s.UsageApiUrl ?? "";
            if (TxtUsageApiKey != null) TxtUsageApiKey.Text = _s.UsageApiKey ?? "";
            if (TxtUsageApiModel != null) TxtUsageApiModel.Text = string.IsNullOrWhiteSpace(_s.UsageApiModel) ? "deepseek-chat" : _s.UsageApiModel;
            if (TxtPetApiUrl != null) TxtPetApiUrl.Text = _s.PetApiUrl ?? "";
            if (TxtPetApiKey != null) TxtPetApiKey.Text = _s.PetApiKey ?? "";
            if (TxtPetApiModel != null) TxtPetApiModel.Text = _s.PetApiModel ?? "";
            if (ChkPetUseApi != null) ChkPetUseApi.IsChecked = _s.PetApiMode != "local" && _s.PetUseApi;
            if (TxtTokenBudget != null) TxtTokenBudget.Text = _s.TokenDailyBudget.ToString(CultureInfo.InvariantCulture);
            if (TxtTokenPrice != null) TxtTokenPrice.Text = _s.TokenPricePerMillion.ToString("0.##", CultureInfo.InvariantCulture);
            if (ChkTokenNotifyOnUse != null) ChkTokenNotifyOnUse.IsChecked = _s.TokenNotifyOnUse;
            try { UpdateProviderHint(); } catch { }
            try { UpdateUsageApiStatus(); } catch { }
            try { UpdateTokenEstimateLabel(); } catch { }
        }
        catch { }
    }

    // ================= ① AI 与全局 API 面板 =================
    private void BuildApiPanelContent()
    {
        PanelApi.Children.Clear();

        // 卡片 1：一个 API 全生态接入 + 粘贴自动识别
        var c1 = NewCard(out var b1);
        var t1 = Label("一个 API，全系统通用", 14, "TextPrimaryBrush", FontWeights.Bold);
        ApplyDynBrush(t1, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b1.Children.Add(t1);
        var h1 = Label("DeepSeek、OpenAI、Claude、Gemini、Kimi、通义、智谱等只要把 Key 粘贴进来，自动识别接口地址与模型。灵宠聊天、屏幕使用评测、每日建议共用这一个 Key；也可以让每个模块单独选纯本地免 Key（0 消耗、不花一分钱）。", 11.5, "TextSecondaryBrush", null, new Thickness(0, 6, 0, 6));
        ApplyDynBrush(h1, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b1.Children.Add(h1);

        _txtPasteApi = NewTextInput("", "直接 Ctrl+V 粘贴你的 Key 或整段配置文本，粘贴瞬间自动识别并填入；识别后此框会清空并显示脱敏后的状态。", true);
        _txtPasteApi.TextChanged += (_, _) =>
        {
            if (_syncingV14Panels || _loading || _txtPasteApi == null) return;
            string txt = _txtPasteApi.Text.Trim();
            if (txt.Length >= 10 && (txt.Contains("sk-", StringComparison.OrdinalIgnoreCase) || txt.Contains("AIza", StringComparison.Ordinal) || txt.Contains("http", StringComparison.OrdinalIgnoreCase)))
            {
                TryAutoFillKeyFromText(txt, clearBox: true);
            }
        };
        b1.Children.Add(_txtPasteApi);

        var pasteRow = new WrapPanel();
        pasteRow.Children.Add(NewActionBtn("从剪贴板粘贴并识别", () =>
        {
            string clip = "";
            try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch { }
            if (string.IsNullOrWhiteSpace(clip))
            {
                SetPasteFeedback("剪贴板里暂时没有文本，可先复制 Key 再点我。", false);
                return;
            }
            if (!TryAutoFillKeyFromText(clip, clearBox: true))
            {
                // 没识别出来则放进输入框让用户手改
                _syncingV14Panels = true;
                try { _txtPasteApi!.Text = clip; } finally { _syncingV14Panels = false; }
                SetPasteFeedback("已放进上方输入框，但没识别出标准 Key 格式，请补充服务商或手动填接口地址。", false);
            }
        }, primary: true));
        pasteRow.Children.Add(NewActionBtn("清空全部 Key（回到纯免 Key）", () =>
        {
            _s.UsageApiKey = "";
            _s.PetApiKey = "";
            _s.PetApiMode = "local";
            _s.PetUseApi = false;
            _s.UsageApiMode = "local";
            _txtPasteApi!.Text = "";
            SetPasteFeedback("已清空 Key 并切到纯本地免 Key 模式：灵宠对话和屏幕画像都 0 Token 消耗。", true);
            CommitNewPanelChanges(saveImmediate: true);
            RefreshApiPanelControlsFromS();
        }));
        b1.Children.Add(pasteRow);

        _txtPasteFeedback = Label("", 11.5, "AccentBrush", FontWeights.SemiBold, new Thickness(0, 2, 0, 4));
        ApplyDynBrush(_txtPasteFeedback, TextBlock.ForegroundProperty, "AccentBrush");
        b1.Children.Add(_txtPasteFeedback);

        _txtGlobalApiSummary = Label("", 11.5, "TextPrimaryBrush", null, new Thickness(0, 6, 0, 8));
        ApplyDynBrush(_txtGlobalApiSummary, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b1.Children.Add(_txtGlobalApiSummary);

        var sub1 = Label("切换服务商（一键换接口与模型，不改动已填的 Key）", 12, "TextPrimaryBrush", FontWeights.SemiBold, new Thickness(0, 4, 0, 2));
        ApplyDynBrush(sub1, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b1.Children.Add(sub1);

        var presetsPanel = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        foreach (var p in GlobalApiClient.Presets)
        {
            string key = p.Key;
            presetsPanel.Children.Add(NewSelectableChip(p.Name, () => string.Equals(_s.GlobalApiPreset, key, StringComparison.OrdinalIgnoreCase), () =>
            {
                var pr = GlobalApiClient.FindPreset(key);
                if (pr == null) return;
                _s.GlobalApiPreset = pr.Key;
                _s.UsageApiUrl = pr.ApiUrl;
                _s.UsageApiModel = pr.Model;
                _s.TokenPricePerMillion = pr.DefaultPricePerMillion;
                _s.UsageApiMode = "global";
                SetPasteFeedback($"已切换到 {pr.Name}（接口与模型已更新，Key 保持不变）。", true);
                CommitNewPanelChanges(saveImmediate: true);
            }));
        }
        b1.Children.Add(presetsPanel);

        // 高级手动设置 Expander
        var expAdv = new Expander { Header = "高级：手动微调接口地址 / 模型名称 / 单独改 Key", Margin = new Thickness(0, 8, 0, 0) };
        ApplyDynBrush(expAdv, Control.ForegroundProperty, "TextPrimaryBrush");
        var advSp = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var lUrl = Label("接口地址（OpenAI 兼容填到 /v1 或完整 /chat/completions；Claude / Gemini 自动补全）", 11.5, "TextSecondaryBrush");
        ApplyDynBrush(lUrl, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        advSp.Children.Add(lUrl);
        _txtAdvUrl = NewTextInput(_s.UsageApiUrl, "接口地址");
        _txtAdvUrl.LostFocus += (_, _) => { if (_syncingV14Panels || _loading) return; _s.UsageApiUrl = _txtAdvUrl.Text.Trim(); CommitNewPanelChanges(); };
        advSp.Children.Add(_txtAdvUrl);

        var lModel = Label("模型名称", 11.5, "TextSecondaryBrush");
        ApplyDynBrush(lModel, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        advSp.Children.Add(lModel);
        _txtAdvModel = NewTextInput(_s.UsageApiModel, "模型名称");
        _txtAdvModel.LostFocus += (_, _) => { if (_syncingV14Panels || _loading) return; _s.UsageApiModel = string.IsNullOrWhiteSpace(_txtAdvModel.Text) ? "deepseek-chat" : _txtAdvModel.Text.Trim(); CommitNewPanelChanges(); };
        advSp.Children.Add(_txtAdvModel);

        var lKey = Label("API Key（留空 = 不修改当前 Key；输入新值后自动保存）", 11.5, "TextSecondaryBrush");
        ApplyDynBrush(lKey, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        advSp.Children.Add(lKey);
        _txtAdvKey = NewTextInput("", "在此输入或粘贴新 Key");
        _txtAdvKey.LostFocus += (_, _) =>
        {
            if (_syncingV14Panels || _loading || _txtAdvKey == null) return;
            string nk = _txtAdvKey.Text.Trim();
            if (string.IsNullOrEmpty(nk)) return;
            _s.UsageApiKey = nk;
            _txtAdvKey.Text = "";
            TryAutoFillKeyFromText(nk, clearBox: false); // 顺便按 Key 特征校正协议（若带明显前缀）
            CommitNewPanelChanges(saveImmediate: true);
        };
        advSp.Children.Add(_txtAdvKey);
        expAdv.Content = advSp;
        b1.Children.Add(expAdv);
        PanelApi.Children.Add(c1);

        // 卡片 2：各模块用法选择
        var c2 = NewCard(out var b2);
        var t2 = Label("各模块用哪个模型（自由选择，互不绑架）", 14, "TextPrimaryBrush", FontWeights.Bold);
        ApplyDynBrush(t2, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b2.Children.Add(t2);

        var lp1 = Label("小灵宠对话方式", 12.5, "TextPrimaryBrush", FontWeights.SemiBold, new Thickness(0, 12, 0, 4));
        ApplyDynBrush(lp1, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b2.Children.Add(lp1);
        var petModeRow = new WrapPanel();
        petModeRow.Children.Add(NewSelectableChip("共用全局 API", () => _s.PetApiMode == "global", () =>
        {
            _s.PetApiMode = "global";
            _s.PetUseApi = true;
            CommitNewPanelChanges(saveImmediate: true);
            RefreshApiPanelControlsFromS();
        }));
        petModeRow.Children.Add(NewSelectableChip("灵宠单独用另一组 API", () => _s.PetApiMode == "custom", () =>
        {
            _s.PetApiMode = "custom";
            _s.PetUseApi = true;
            if (string.IsNullOrWhiteSpace(_s.PetApiUrl)) _s.PetApiUrl = "https://api.deepseek.com/v1/chat/completions";
            if (string.IsNullOrWhiteSpace(_s.PetApiModel)) _s.PetApiModel = "deepseek-chat";
            CommitNewPanelChanges(saveImmediate: true);
            RefreshApiPanelControlsFromS();
        }));
        petModeRow.Children.Add(NewSelectableChip("纯本地免 Key（0 Token）", () => _s.PetApiMode == "local", () =>
        {
            _s.PetApiMode = "local";
            _s.PetUseApi = false;
            CommitNewPanelChanges(saveImmediate: true);
            RefreshApiPanelControlsFromS();
        }));
        b2.Children.Add(petModeRow);
        _txtPetEffectiveLabel = Label("", 11.5, "TextSecondaryBrush", null, new Thickness(0, 2, 0, 4));
        ApplyDynBrush(_txtPetEffectiveLabel, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b2.Children.Add(_txtPetEffectiveLabel);

        _cardCustomPetFields = new Border { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 4), Padding = new Thickness(10), CornerRadius = new CornerRadius(10), Background = (Brush)TryFindResource("InputBrush") };
        ApplyDynBrush(_cardCustomPetFields, Border.BackgroundProperty, "InputBrush");
        var cPetSp = new StackPanel();
        cPetSp.Children.Add(Label("灵宠独立接口 / Key / 模型（留空 Key 时自动回退共用全局 Key）", 11, "TextSecondaryBrush"));
        _txtCustPetUrl = NewTextInput(_s.PetApiUrl, "灵宠独立接口地址");
        _txtCustPetKey = NewTextInput(_s.PetApiKey, "灵宠独立 API Key");
        _txtCustPetModel = NewTextInput(_s.PetApiModel, "灵宠独立模型名称");
        foreach (var tb in new[] { _txtCustPetUrl, _txtCustPetKey, _txtCustPetModel })
        {
            tb.LostFocus += (_, _) =>
            {
                if (_syncingV14Panels || _loading) return;
                _s.PetApiUrl = _txtCustPetUrl!.Text.Trim();
                _s.PetApiKey = _txtCustPetKey!.Text.Trim();
                _s.PetApiModel = _txtCustPetModel!.Text.Trim();
                CommitNewPanelChanges(saveImmediate: true);
            };
            cPetSp.Children.Add(tb);
        }
        _cardCustomPetFields.Child = cPetSp;
        b2.Children.Add(_cardCustomPetFields);

        cPetSp.Children.Add(Label("灵宠说话补充要求（可选，例如：说话更简短温柔一点、多提醒我去背单词）", 11, "TextSecondaryBrush"));
        _txtPetExtraPrompt = NewTextInput(_s.PetChatSystemExtra, "附加给 AI 的灵宠性格/说话偏好设定（本地免 Key 模式下不发送）");
        _txtPetExtraPrompt.LostFocus += (_, _) =>
        {
            if (_syncingV14Panels || _loading) return;
            _s.PetChatSystemExtra = _txtPetExtraPrompt!.Text.Trim();
            CommitNewPanelChanges();
        };
        cPetSp.Children.Add(_txtPetExtraPrompt);

        var lp2 = Label("屏幕使用画像评测方式", 12.5, "TextPrimaryBrush", FontWeights.SemiBold, new Thickness(0, 14, 0, 4));
        ApplyDynBrush(lp2, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b2.Children.Add(lp2);
        var usageModeRow = new WrapPanel();
        usageModeRow.Children.Add(NewSelectableChip("用全局 API 生成 AI 评测", () => _s.UsageApiMode == "global", () =>
        {
            _s.UsageApiMode = "global";
            CommitNewPanelChanges(saveImmediate: true);
            RefreshApiPanelControlsFromS();
        }));
        usageModeRow.Children.Add(NewSelectableChip("纯本地免 Key 画像", () => _s.UsageApiMode == "local", () =>
        {
            _s.UsageApiMode = "local";
            CommitNewPanelChanges(saveImmediate: true);
            RefreshApiPanelControlsFromS();
        }));
        b2.Children.Add(usageModeRow);
        _txtUsageEffectiveLabel = Label("", 11.5, "TextSecondaryBrush", null, new Thickness(0, 2, 0, 0));
        ApplyDynBrush(_txtUsageEffectiveLabel, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b2.Children.Add(_txtUsageEffectiveLabel);
        PanelApi.Children.Add(c2);

        // 卡片 3：Token 全自动账本与预算护栏
        var c3 = NewCard(out var b3);
        var t3 = Label("Token 全自动记账与预算护栏", 14, "TextPrimaryBrush", FontWeights.Bold);
        ApplyDynBrush(t3, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b3.Children.Add(t3);
        var h3 = Label("只要是通过本软件发出的 API 请求（灵宠聊天、AI 评测、连接测试等），每次成功后都会自动读取模型返回的真实 Token 数记入账本，并在灵动岛上方弹「本次 +xxx tokens」提醒——完全不用手动记。外部网站/App 里单独花的 Token 软件无法直接读到，可在灵动岛「屏幕」页 Token 卡底部「外部补记」里补记一笔。", 11.5, "TextSecondaryBrush", null, new Thickness(0, 6, 0, 6));
        ApplyDynBrush(h3, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b3.Children.Add(h3);

        _chkApiTokenNotify = NewCheck("每次 API 消耗后在灵动岛上方浮出 Token 气泡提醒", _s.TokenNotifyOnUse, v => { _s.TokenNotifyOnUse = v; CommitNewPanelChanges(); });
        b3.Children.Add(_chkApiTokenNotify);

        var budgetRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        budgetRow.Children.Add(Label("每日 Token 预算上限（0 = 不限）：", 12, "TextPrimaryBrush", null, new Thickness(0, 10, 8, 0)));
        ApplyDynBrush((TextBlock)budgetRow.Children[budgetRow.Children.Count - 1], TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _txtApiBudget = NewTextInput(_s.TokenDailyBudget.ToString(CultureInfo.InvariantCulture), "达到或预计超过这个额度时会弹窗让你确认是否继续");
        _txtApiBudget.Width = 110;
        _txtApiBudget.LostFocus += (_, _) =>
        {
            if (_syncingV14Panels || _loading) return;
            if (long.TryParse(_txtApiBudget!.Text.Trim(), out long v)) _s.TokenDailyBudget = Math.Max(0, v);
            CommitNewPanelChanges(saveImmediate: true);
        };
        budgetRow.Children.Add(_txtApiBudget);

        budgetRow.Children.Add(Label("   单价（元 / 百万 Token，估算花费）：", 12, "TextPrimaryBrush", null, new Thickness(0, 10, 8, 0)));
        ApplyDynBrush((TextBlock)budgetRow.Children[budgetRow.Children.Count - 1], TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _txtApiPrice = NewTextInput(_s.TokenPricePerMillion.ToString("0.##", CultureInfo.InvariantCulture), "不同模型单价不同，DeepSeek 通常约 2 元/百万 Token");
        _txtApiPrice.Width = 84;
        _txtApiPrice.LostFocus += (_, _) =>
        {
            if (_syncingV14Panels || _loading) return;
            if (double.TryParse(_txtApiPrice!.Text.Trim(), out double p)) _s.TokenPricePerMillion = Math.Max(0, p);
            CommitNewPanelChanges(saveImmediate: true);
        };
        budgetRow.Children.Add(_txtApiPrice);
        b3.Children.Add(budgetRow);

        _txtApiTodayLedger = Label("", 11.5, "AccentBrush", FontWeights.SemiBold, new Thickness(0, 8, 0, 0));
        ApplyDynBrush(_txtApiTodayLedger, TextBlock.ForegroundProperty, "AccentBrush");
        b3.Children.Add(_txtApiTodayLedger);
        PanelApi.Children.Add(c3);

        // 卡片 4：连接测试（用户主动点按才发请求）
        var c4 = NewCard(out var b4);
        var t4 = Label("连接测试与一键回退", 14, "TextPrimaryBrush", FontWeights.Bold);
        ApplyDynBrush(t4, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b4.Children.Add(t4);
        var h4 = Label("只有你自己点击「测试连接」或主动使用 AI 功能时才会调用 API，平时后台绝不偷跑 Token。测试连接会产生约几十个 Token 并自动记账，Key 与报错中敏感内容均已脱敏保护。", 11.5, "TextSecondaryBrush", null, new Thickness(0, 6, 0, 6));
        ApplyDynBrush(h4, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b4.Children.Add(h4);

        var testRow = new WrapPanel();
        testRow.Children.Add(NewActionBtn("测试连接（会记一笔少量 Token）", async () => await RunApiConnectionTestAsync(), primary: true));
        testRow.Children.Add(NewActionBtn("一键全部切回纯本地免 Key", () =>
        {
            _s.PetApiMode = "local";
            _s.PetUseApi = false;
            _s.UsageApiMode = "local";
            CommitNewPanelChanges(saveImmediate: true);
            RefreshApiPanelControlsFromS();
            SetApiTestResult("已全部切到纯本地免 Key 模式：灵宠和屏幕画像都不联网、不消耗 Token（Key 仍为你保留，想用时切回来即可）。", true);
        }));
        b4.Children.Add(testRow);
        _txtApiTestResult = Label("", 11.5, "TextSecondaryBrush", null, new Thickness(0, 4, 0, 0));
        ApplyDynBrush(_txtApiTestResult, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b4.Children.Add(_txtApiTestResult);
        PanelApi.Children.Add(c4);
    }

    private void SetPasteFeedback(string msg, bool ok)
    {
        if (_txtPasteFeedback == null) return;
        _txtPasteFeedback.Text = (ok ? "✔ " : "提示：") + msg;
    }

    private void SetApiTestResult(string msg, bool ok)
    {
        if (_txtApiTestResult == null) return;
        _txtApiTestResult.Text = (ok ? "✔ " : "⚠ ") + msg;
        ApplyDynBrush(_txtApiTestResult, TextBlock.ForegroundProperty, ok ? "AccentBrush" : "TextSecondaryBrush");
    }

    private bool TryAutoFillKeyFromText(string text, bool clearBox)
    {
        if (!GlobalApiClient.TryDetectFromPastedText(text, out var preset, out string msg))
        {
            SetPasteFeedback(msg, false);
            return false;
        }
        string key = GlobalApiClient.ConsumeDetectedKey();
        if (string.IsNullOrWhiteSpace(key))
        {
            SetPasteFeedback("提取 Key 失败，请直接复制 sk- 开头的那一串 Key 粘贴进来。", false);
            return false;
        }
        _s.UsageApiKey = key;
        if (preset != null)
        {
            _s.GlobalApiPreset = preset.Key;
            _s.UsageApiUrl = preset.ApiUrl;
            _s.UsageApiModel = preset.Model;
            _s.TokenPricePerMillion = preset.DefaultPricePerMillion;
        }
        _s.UsageApiMode = "global";
        if (clearBox && _txtPasteApi != null)
        {
            _syncingV14Panels = true;
            try { _txtPasteApi.Text = ""; } finally { _syncingV14Panels = false; }
        }
        SetPasteFeedback(msg + "（已自动填入接口与模型；想换模型可点下方服务商一键切换）", true);
        CommitNewPanelChanges(saveImmediate: true);
        return true;
    }

    private async System.Threading.Tasks.Task RunApiConnectionTestAsync()
    {
        if (_apiTestRunning) return;
        var scope = GlobalApiClient.ResolveScope(_s, "usage");
        if (scope.Protocol == "local" || string.IsNullOrWhiteSpace(scope.Key))
        {
            SetApiTestResult("当前没有可用的 API Key（或正处于纯本地免 Key 模式）。请先在上方粘贴 Key 并把模式切到全局 API，再点测试。", false);
            return;
        }
        _apiTestRunning = true;
        SetApiTestResult($"正在请求 {scope.Label} 测试连接（预计消耗几十个 Token，会自动记账）…", true);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            string reply = await GlobalApiClient.CompleteAsync(_s, "usage", "你是连接测试助手。请只回复两个字：正常", "测试连接", null, cts.Token);
            var sum = TokenLedgerService.Shared.BuildSummary();
            string shortReply = reply.Length > 60 ? reply[..60] + "…" : reply;
            SetApiTestResult($"连接成功！模型回复：「{shortReply}」。本次用量已自动记入账本（今日累计 {TokenLedgerService.FormatTokens(sum.TodayTokens)} tokens）。", true);
        }
        catch (OperationCanceledException)
        {
            SetApiTestResult("测试已取消或超时（25 秒无响应）。请检查网络、接口地址或代理。", false);
        }
        catch (Exception ex)
        {
            string key = scope.Key;
            string msg = ex.Message;
            if (!string.IsNullOrEmpty(key)) msg = msg.Replace(key, "***");
            SetApiTestResult("连接失败（未扣费/未记账）：" + msg + "。若提示 401 通常是 Key 填错或不是该平台 Key；404 通常是模型名不对。", false);
        }
        finally
        {
            _apiTestRunning = false;
            RefreshApiPanelSummaryText();
        }
    }

    private void RefreshApiPanelControlsFromS()
    {
        _syncingV14Panels = true;
        try
        {
            if (_txtAdvUrl != null) _txtAdvUrl.Text = _s.UsageApiUrl;
            if (_txtAdvModel != null) _txtAdvModel.Text = _s.UsageApiModel;
            if (_txtApiBudget != null) _txtApiBudget.Text = _s.TokenDailyBudget.ToString(CultureInfo.InvariantCulture);
            if (_txtApiPrice != null) _txtApiPrice.Text = _s.TokenPricePerMillion.ToString("0.##", CultureInfo.InvariantCulture);
            if (_chkApiTokenNotify != null) _chkApiTokenNotify.IsChecked = _s.TokenNotifyOnUse;
            if (_txtCustPetUrl != null) _txtCustPetUrl.Text = _s.PetApiUrl ?? "";
            if (_txtCustPetKey != null) _txtCustPetKey.Text = _s.PetApiKey ?? "";
            if (_txtCustPetModel != null) _txtCustPetModel.Text = _s.PetApiModel ?? "";
            if (_txtPetExtraPrompt != null) _txtPetExtraPrompt.Text = _s.PetChatSystemExtra ?? "";
            if (_cardCustomPetFields != null) _cardCustomPetFields.Visibility = _s.PetApiMode == "custom" ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _syncingV14Panels = false; }
        RefreshApiPanelSummaryText();
        RefreshV14Chips();
        SyncLegacyBoxesFromS();
    }

    private void RefreshApiPanelSummaryText()
    {
        if (_txtGlobalApiSummary != null)
        {
            string proto = GlobalApiClient.ProtocolLabel(GlobalApiClient.DetectProtocol(_s.UsageApiUrl, _s.UsageApiKey, _s.GlobalApiPreset));
            string k = string.IsNullOrWhiteSpace(_s.UsageApiKey) ? "未填写（当前纯免 Key 本地可用）" : GlobalApiClient.MaskKey(_s.UsageApiKey);
            _txtGlobalApiSummary.Text = $"当前全局配置：\n· 接口：{(_s.UsageApiUrl.Length > 46 ? _s.UsageApiUrl[..46] + "…" : _s.UsageApiUrl)}\n· 模型：{_s.UsageApiModel}（{proto}）\n· Key：{k}";
        }
        if (_txtPetEffectiveLabel != null)
        {
            var p = GlobalApiClient.ResolveScope(_s, "pet");
            _txtPetEffectiveLabel.Text = p.Protocol == "local"
                ? "灵宠实际使用：纯本地免 Key 大脑（免费用，断网也能聊，接口报错也不会影响聊天）"
                : string.IsNullOrWhiteSpace(p.Key)
                    ? "灵宠设定为 API 模式，但尚未检测到有效 Key → 会自动用本地免 Key 回复兜底，不会卡住或报错"
                    : $"灵宠实际使用：{p.Label}（{p.Model}）· 每次聊天自动记 Token 账";
        }
        if (_txtUsageEffectiveLabel != null)
        {
            var u = GlobalApiClient.ResolveScope(_s, "usage");
            _txtUsageEffectiveLabel.Text = u.Protocol == "local" || string.IsNullOrWhiteSpace(u.Key)
                ? "屏幕画像实际使用：本地免 Key 规则画像（0 Token 消耗）"
                : $"屏幕画像实际使用：{u.Label}（{u.Model}）· 仅在你点「生成 AI 评测」时请求并自动记账";
        }
        if (_txtApiTodayLedger != null)
        {
            try
            {
                var s = TokenLedgerService.Shared.BuildSummary();
                double cost = TokenLedgerService.Shared.CostFor(_s, s.TodayTokens);
                string budget = _s.TokenDailyBudget > 0 ? $" / 预算 {_s.TokenDailyBudget / 10000.0:0.#} 万（{Math.Min(999, (double)s.TodayTokens / _s.TokenDailyBudget * 100):0}%）" : "（未设上限）";
                _txtApiTodayLedger.Text = $"账本实况：今日已自动记录 {s.TodayTokens:N0} Token（{s.TodayCalls} 次调用）{budget} · 估算约 ¥{cost:0.00}；本月累计 {TokenLedgerService.FormatTokens(s.MonthTokens)} Token。";
            }
            catch { }
        }
    }

    // ================= ② Xbox 手柄面板 =================
    private void BuildGamepadPanelContent()
    {
        PanelGamepad.Children.Clear();
        _gpKeyTiles.Clear();

        var c1 = NewCard(out var b1);
        var t1 = Label("Xbox 手柄适配与游戏防干扰保护", 14, "TextPrimaryBrush", FontWeights.Bold);
        ApplyDynBrush(t1, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b1.Children.Add(t1);

        _txtGpConnStatus = Label("正在检测手柄连接状态…", 12, "TextPrimaryBrush", FontWeights.SemiBold, new Thickness(0, 8, 0, 4));
        ApplyDynBrush(_txtGpConnStatus, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b1.Children.Add(_txtGpConnStatus);

        _txtGpProtectStatus = Label("", 11.5, "TextSecondaryBrush", null, new Thickness(0, 2, 0, 8));
        ApplyDynBrush(_txtGpProtectStatus, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b1.Children.Add(_txtGpProtectStatus);

        var modePanel = new WrapPanel { Margin = new Thickness(0, 2, 0, 4) };
        modePanel.Children.Add(NewSelectableChip("推荐：展开灵动岛时才响应", () => _s.GamepadMode == "active_only", () =>
        {
            _s.GamepadMode = "active_only";
            CommitNewPanelChanges(saveImmediate: true);
        }));
        modePanel.Children.Add(NewSelectableChip("智能桌面模式（非游戏全屏时手柄可呼出灵动岛）", () => _s.GamepadMode == "smart", () =>
        {
            _s.GamepadMode = "smart";
            CommitNewPanelChanges(saveImmediate: true);
        }));
        modePanel.Children.Add(NewSelectableChip("完全关闭手柄控制（仅保留本页按键测试）", () => _s.GamepadMode == "off", () =>
        {
            _s.GamepadMode = "off";
            CommitNewPanelChanges(saveImmediate: true);
        }));
        b1.Children.Add(modePanel);

        var hIso = Label("游戏保护四重保险（玩游戏时不影响游戏、不切页不弹窗）：\n① 检测到游戏进程、Unity / Unreal 引擎窗口、Steam/Epic/XboxGames 库目录游戏或全屏覆盖画面（≥98.5% 屏幕）在前台时，所有模式一律停止派发灵动岛指令，也不触发灵动岛震动；\n② 浮光岛只「读取」手柄状态（XInput 只读），从不 Hook、拦截或注入手柄按键，游戏收到的手柄信号完全原生；\n③ 展开态切走保护：你一旦点开游戏或其他软件窗口，灵动岛立刻失去手柄响应资格（即使详情页还开着）；\n④ 安全默认「推荐：展开灵动岛时才响应」下，只有在纯桌面可按 L3 一键唤醒岛，其他软件窗口前台一律不切页不操作；Xbox 西瓜键（徽标键）归 Windows Game Bar 系统所有，应用层按系统规范不接管。", 11.5, "TextSecondaryBrush", null, new Thickness(0, 8, 0, 6));
        ApplyDynBrush(hIso, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b1.Children.Add(hIso);

        _txtGpSelfTest = Label("", 11, "AccentBrush", null, new Thickness(0, 2, 0, 0));
        ApplyDynBrush(_txtGpSelfTest, TextBlock.ForegroundProperty, "AccentBrush");
        b1.Children.Add(_txtGpSelfTest);
        PanelGamepad.Children.Add(c1);

        // 卡片 2：震动反馈
        var c2 = NewCard(out var b2);
        var t2 = Label("震动反馈（仅游戏外生效）", 14, "TextPrimaryBrush", FontWeights.Bold);
        ApplyDynBrush(t2, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b2.Children.Add(t2);

        _chkGpVibFb = NewCheck("游戏外用手柄操作灵动岛时给轻微震动反馈（游戏内强制不震）", _s.GamepadVibrateFeedback, v => { _s.GamepadVibrateFeedback = v; CommitNewPanelChanges(); });
        b2.Children.Add(_chkGpVibFb);

        _lblGpVib = Label($"震动强度 {Math.Round(_s.GamepadVibration * 100)}%", 11.5, "TextSecondaryBrush", null, new Thickness(0, 8, 0, 0));
        ApplyDynBrush(_lblGpVib, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b2.Children.Add(_lblGpVib);
        _sliderGpVib = new Slider { Minimum = 0, Maximum = 1, Value = Math.Clamp(_s.GamepadVibration, 0, 1), Width = 280, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 4) };
        _sliderGpVib.ValueChanged += (_, e) =>
        {
            if (_lblGpVib != null) _lblGpVib.Text = $"震动强度 {Math.Round(e.NewValue * 100)}%";
            if (_syncingV14Panels || _loading || e.NewValue <= 0) { CommitIfSliderIdle(e.NewValue); return; }
            _s.GamepadVibration = Math.Clamp(e.NewValue, 0, 1);
            CommitNewPanelChanges();
        };
        b2.Children.Add(_sliderGpVib);
        b2.Children.Add(NewActionBtn("试震一下（接上手柄点此测试手感）", () =>
        {
            var s = SettingsService.Clone(_s);
            s.GamepadVibrateFeedback = true;
            GamepadIslandService.Shared.TestVibration(s);
        }));
        PanelGamepad.Children.Add(c2);

        // 卡片 3：实时按键亮灯测试
        var c3 = NewCard(out var b3);
        var t3 = Label("全键实时测试台（按下哪个，哪个立刻亮灯）", 14, "TextPrimaryBrush", FontWeights.Bold);
        ApplyDynBrush(t3, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b3.Children.Add(t3);
        var h3 = Label("无论上方选择哪种控制模式（包括「完全关闭手柄控制」），手柄按下的瞬间这里都会亮灯，方便你确认 Windows 已经认到手柄。未连接手柄时全部为暗色。", 11.5, "TextSecondaryBrush", null, new Thickness(0, 4, 0, 6));
        ApplyDynBrush(h3, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b3.Children.Add(h3);

        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        for (int col = 0; col < 4; col++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var tiles = new (uint Mask, string Name)[]
        {
            (GP_A, "A · 确认/互动"),
            (GP_B, "B · 逐级收回"),
            (GP_X, "X · 打开/回复"),
            (GP_Y, "Y · 灵宠互动"),
            (GP_LB, "LB · 上一页签"),
            (GP_RB, "RB · 下一页签"),
            (GP_LT, "LT · 音量 -5%"),
            (GP_RT, "RT · 音量 +5%"),
            (GP_UP, "十字 ↑ · 上滚"),
            (GP_DOWN, "十字 ↓ · 下滚"),
            (GP_LEFT, "十字 ← · 左页签"),
            (GP_RIGHT, "十字 → · 右页签"),
            (GP_BACK, "View · 回默认页"),
            (GP_START, "Menu · 开设置"),
            (GP_L3, "按下左摇杆 · 显隐"),
            (GP_R3, "按下右摇杆 · 静音"),
        };
        for (int i = 0; i < tiles.Length; i++)
        {
            int r = i / 4, c = i % 4;
            while (grid.RowDefinitions.Count <= r) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var bd = new Border
            {
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(3),
                Padding = new Thickness(8, 8, 8, 8),
                BorderThickness = new Thickness(1),
                Background = TryFindResource("ChipBrush") as Brush,
                BorderBrush = TryFindResource("BorderSoftBrush") as Brush,
                Tag = false
            };
            var tb = Label(tiles[i].Name, 11, "TextPrimaryBrush", FontWeights.Normal);
            tb.HorizontalAlignment = HorizontalAlignment.Center;
            ApplyDynBrush(tb, TextBlock.ForegroundProperty, "TextPrimaryBrush");
            bd.Child = tb;
            Grid.SetRow(bd, r);
            Grid.SetColumn(bd, c);
            grid.Children.Add(bd);
            _gpKeyTiles.Add((bd, tb, tiles[i].Mask, tiles[i].Name));
        }
        b3.Children.Add(grid);
        _txtGpSticks = Label("左摇杆 (0, 0) · 右摇杆 (0, 0) · 右摇杆上下推可直接滚动灵动岛详情页内容", 11, "TextSecondaryBrush");
        ApplyDynBrush(_txtGpSticks, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b3.Children.Add(_txtGpSticks);
        PanelGamepad.Children.Add(c3);

        // 卡片 4：全键映射表 + 西瓜键说明
        var c4 = NewCard(out var b4);
        var t4 = Label("完整按键功能一览（灵动岛展开/响应态下生效）", 14, "TextPrimaryBrush", FontWeights.Bold);
        ApplyDynBrush(t4, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        b4.Children.Add(t4);
        string[,] map =
        {
            { "LB / RB（肩键）", "切换到上一个 / 下一个一级页签（屏幕 ↔ 学习 ↔ 灵宠 ↔ 媒体 ↔ 日常，带液态滑块动画）" },
            { "十字键 / 左摇杆 左右", "向左 / 向右切页签（每 36px 行程或方向拨动一次切一页，松手复位后可继续切）" },
            { "十字键 / 左摇杆 上下", "上下滚动当前页面内容（如看屏幕使用明细、学习 DIY、翻看灵宠聊天）" },
            { "右摇杆 上下推", "平滑滚动当前页面内容（躺着用手柄刷屏幕数据很方便）" },
            { "LT / RT（左右扳机）", "系统音量 −5% / ＋5%（与鼠标调音量同一套接口）" },
            { "A（确认）", "执行当前页主互动：屏幕页切图表；学习页开始/暂停计时；灵宠页摸头；媒体页播放/暂停；日常页刷新天气" },
            { "B（返回）", "逐级收回：详情 → 胶囊 → 细线 Peek" },
            { "X", "学习页一键学习（计时 + 勿扰 + 收起）；其他页打开当前模块对应设置" },
            { "Y", "跳到灵宠页并随机做一个可爱小动作（跳舞 / 转圈 / 玩耍 / 打瞌睡）" },
            { "按下左摇杆 L3", "一键呼出灵动岛详情，或一键收起到细线（真正的桌面效率神器）" },
            { "按下右摇杆 R3", "切换系统静音 / 恢复声音" },
            { "Menu / Start", "打开浮光岛设置中心（若已打开则切到前台）——只有非游戏状态才会触发！" },
            { "View / Back", "一键回到默认首页（默认「屏幕」页）" },
        };
        for (int i = 0; i < map.GetLength(0); i++)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var k = Label(map[i, 0], 11.5, "AccentBrush", FontWeights.SemiBold);
            ApplyDynBrush(k, TextBlock.ForegroundProperty, "AccentBrush");
            Grid.SetColumn(k, 0);
            var v = Label(map[i, 1], 11.5, "TextSecondaryBrush");
            ApplyDynBrush(v, TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetColumn(v, 1);
            row.Children.Add(k); row.Children.Add(v);
            b4.Children.Add(row);
        }
        var note = Label("关于「西瓜键」（手柄中间的 Xbox 徽标键）：Windows 驱动层把它保留给系统 Game Bar（Win+G 游戏栏/录屏）使用，普通桌面应用读不到它的按下事件。所以我们不抢占西瓜键，让 Game Bar 照常工作；其余 16 个键全部可用且已完成适配。", 11, "TextSecondaryBrush", null, new Thickness(0, 12, 0, 0));
        ApplyDynBrush(note, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        b4.Children.Add(note);
        PanelGamepad.Children.Add(c4);

        // 切到本面板时立刻刷一次最新快照与自测
        RefreshGamepadStaticInfo();
    }

    private void CommitIfSliderIdle(double v)
    {
        if (v > 0) { _s.GamepadVibration = Math.Clamp(v, 0, 1); CommitNewPanelChanges(); }
    }

    public void RefreshGamepadStaticInfo()
    {
        if (_txtGpSelfTest == null) return;
        try { _txtGpSelfTest.Text = "隔离规则自检：" + GamepadIslandService.RunSelfTest() + " · 手柄即插即识别（有线 / 蓝牙 / 2.4G 接收器均可）"; } catch { }
    }

    public void UpdateGamepadSnapshot(GamepadSnapshot snap)
    {
        if (snap == null || !IsVisible || PanelGamepad == null || PanelGamepad.Visibility != Visibility.Visible) return;
        try
        {
            string modeLabel = _s.GamepadMode switch { "smart" => "智能桌面模式", "off" => "已关闭控制（仅测试亮灯）", _ => "展开灵动岛时才响应（推荐）" };
            if (_txtGpConnStatus != null)
            {
                _txtGpConnStatus.Text = snap.Connected
                    ? $"● 已连接 Xbox 手柄（插槽 #{snap.Slot + 1}） · 当前模式：{modeLabel}"
                    : $"○ 未检测到实体手柄（当前模式：{modeLabel}）——把手柄蓝牙配对、USB 线或 2.4G 接收器插上即自动识别，无需重启。";
            }
            if (_txtGpProtectStatus != null)
            {
                if (snap.ForegroundProtected)
                    _txtGpProtectStatus.Text = $"🛡 防干扰保护生效中：{snap.ProtectionReason}。手柄信号 100% 直通游戏/当前应用，灵动岛绝不动、也不震动。";
                else if (_s.GamepadMode == "active_only" && !snap.IslandForeground)
                    _txtGpProtectStatus.Text = $"🛡 当前档位「展开灵动岛时才响应」：灵动岛未展开详情态，手柄不会切页或弹窗（本页测试台仍可看亮灯）。前台进程：{snap.ForegroundProc}";
                else
                    _txtGpProtectStatus.Text = $"当前非游戏隔离环境，可按上方按键表操控灵动岛。前台进程：{snap.ForegroundProc}";
            }
            if (_txtGpSticks != null)
            {
                string Bars(double v) => v > 14000 ? "→ 推右" : v < -14000 ? "← 推左" : "中";
                _txtGpSticks.Text = $"左摇杆 X={snap.LeftX}（{Bars(snap.LeftX)}） Y={snap.LeftY} · 右摇杆 X={snap.RightX} Y={snap.RightY}（上下推滚动内容）";
            }

            var onBg = TryFindResource("AccentSoftBrush") as Brush;
            var onBd = TryFindResource("AccentBrush") as Brush;
            var offBg = TryFindResource("ChipBrush") as Brush;
            var offBd = TryFindResource("BorderSoftBrush") as Brush;
            foreach (var (box, label, mask, name) in _gpKeyTiles)
            {
                bool pressed = (snap.Buttons & mask) != 0;
                // 把 LT/RT 模拟扳机值也映射到亮灯（LT/RT 不是数字按键位，看模拟值）
                if (mask == GP_LT) { double lt = snap.LeftTrigger; if (lt > 1.5) lt /= 255.0; pressed = lt > 0.25; }
                if (mask == GP_RT) { double rt = snap.RightTrigger; if (rt > 1.5) rt /= 255.0; pressed = rt > 0.25; }

                bool prev = box.Tag is bool b && b;
                if (prev == pressed) continue;
                box.Tag = pressed;
                box.Background = pressed ? onBg : offBg;
                box.BorderBrush = pressed ? onBd : offBd;
                box.BorderThickness = new Thickness(pressed ? 2 : 1);
                label.FontWeight = pressed ? FontWeights.Bold : FontWeights.Normal;
            }
        }
        catch { }
    }

    // ================= ③ 位置与共存：液态滑块 / 横滑 / 连击快速收回 =================
    private void BuildCoexistInteractionCard()
    {
        var card = NewCard(out var body);
        var title = Label("液态玻璃页签栏与灵动岛展开 / 收回手感", 14, "TextPrimaryBrush", FontWeights.Bold);
        ApplyDynBrush(title, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        body.Children.Add(title);

        var sub = Label("对应灵动岛顶部「屏幕 / 学习 / 灵宠 / 媒体 / 日常」五个页签，以及展开后的快速收回方式。", 11.5, "TextSecondaryBrush", null, new Thickness(0, 4, 0, 4));
        ApplyDynBrush(sub, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        body.Children.Add(sub);

        _chkLiquidTab = NewCheck("苹果式液态玻璃滑块（切页时药丸平滑滑动 + 果冻拉伸回弹，带内容滑入过渡）", _s.LiquidTabBar, v =>
        {
            _s.LiquidTabBar = v;
            CommitNewPanelChanges(saveImmediate: true);
        });
        body.Children.Add(_chkLiquidTab);

        _chkTabSwipe = NewCheck("允许在页签栏或内容空白处左右横滑切换页签（自动区分竖向滚动与按钮点击，互不冲突）", _s.TabSwipeGesture, v =>
        {
            _s.TabSwipeGesture = v;
            CommitNewPanelChanges(saveImmediate: true);
        });
        body.Children.Add(_chkTabSwipe);

        _chkMultiClick = NewCheck("开启连击快速收回（鼠标悬停拉开后，在灵动岛非按钮空白处连点快速收回）", _s.MultiClickCollapseEnabled, v =>
        {
            _s.MultiClickCollapseEnabled = v;
            CommitNewPanelChanges(saveImmediate: true);
            UpdateMultiClickTip();
        });
        body.Children.Add(_chkMultiClick);

        var cntLabel = Label("连几下收回（2 / 3 / 4 下可选，推荐 3 下）：", 11.5, "TextPrimaryBrush", null, new Thickness(0, 8, 0, 0));
        ApplyDynBrush(cntLabel, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        body.Children.Add(cntLabel);
        var cntRow = new WrapPanel();
        foreach (int n in new[] { 2, 3, 4 })
        {
            int nn = n;
            cntRow.Children.Add(NewSelectableChip($"{nn} 下收回", () => _s.MultiClickCount == nn, () =>
            {
                _s.MultiClickCount = nn;
                CommitNewPanelChanges(saveImmediate: true);
                UpdateMultiClickTip();
            }));
        }
        body.Children.Add(cntRow);

        var tgtLabel = Label("收回后变成什么形态：", 11.5, "TextPrimaryBrush", null, new Thickness(0, 8, 0, 0));
        ApplyDynBrush(tgtLabel, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        body.Children.Add(tgtLabel);
        var tgtRow = new WrapPanel();
        tgtRow.Children.Add(NewSelectableChip("细线 Peek（最干净不挡屏幕）", () => _s.MultiClickTarget == "peek", () =>
        {
            _s.MultiClickTarget = "peek";
            CommitNewPanelChanges(saveImmediate: true);
            UpdateMultiClickTip();
        }));
        tgtRow.Children.Add(NewSelectableChip("胶囊 Pill（保留媒体/歌词信息）", () => _s.MultiClickTarget == "pill", () =>
        {
            _s.MultiClickTarget = "pill";
            CommitNewPanelChanges(saveImmediate: true);
            UpdateMultiClickTip();
        }));
        body.Children.Add(tgtRow);

        _txtMultiClickTip = Label("", 11.5, "TextSecondaryBrush", null, new Thickness(0, 8, 0, 2));
        ApplyDynBrush(_txtMultiClickTip, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        body.Children.Add(_txtMultiClickTip);
        UpdateMultiClickTip();

        var hint = Label("防误触设计：连击计数只统计点击在灵动岛「非交互空白区」（顶栏空隙、标题栏空白、卡片外边距）的鼠标点击；点歌词、按钮、滑块、输入框、灵宠身体均不算连击，正常使用绝不会误收回。设置与数据均存在本机。", 11, "TextTertiaryBrush", null, new Thickness(0, 4, 0, 0));
        ApplyDynBrush(hint, TextBlock.ForegroundProperty, "TextTertiaryBrush");
        body.Children.Add(hint);

        PanelCoexist.Children.Add(card);
    }

    // ================= ④ 壁纸联动：实时壁纸构图与一键通透 =================
    private void BuildWallpaperFitCard()
    {
        var card = NewCard(out var body);
        var title = Label("实时小壁纸构图（1:1 还原桌面 · 动态同步）", 14, "TextPrimaryBrush", FontWeights.Bold);
        ApplyDynBrush(title, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        body.Children.Add(title);

        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
        row.Children.Add(NewSelectableChip("1:1 还原小壁纸（推荐）", () => _s.LiveWallpaperFit == "smart", () => { _s.LiveWallpaperFit = "smart"; CommitNewPanelChanges(saveImmediate: true); RefreshWallpaperFitTip(); }));
        row.Children.Add(NewSelectableChip("铺满裁两侧", () => _s.LiveWallpaperFit == "fill", () => { _s.LiveWallpaperFit = "fill"; CommitNewPanelChanges(saveImmediate: true); RefreshWallpaperFitTip(); }));
        row.Children.Add(NewSelectableChip("始终完整显示整张图", () => _s.LiveWallpaperFit == "fit", () => { _s.LiveWallpaperFit = "fit"; CommitNewPanelChanges(saveImmediate: true); RefreshWallpaperFitTip(); }));
        body.Children.Add(row);

        // 展开态小壁纸大小：等比缩放滑杆（40%~100%，5% 步进），拖动即时生效并保存
        var scaleTitle = Label("展开小壁纸大小（只缩放大小，永远保持原始宽高比）", 12, "TextSecondaryBrush", FontWeights.SemiBold, new Thickness(0, 10, 0, 0));
        ApplyDynBrush(scaleTitle, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        body.Children.Add(scaleTitle);
        var scaleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        var scaleVal = Label(((int)Math.Round(Math.Clamp(_s.MiniWallpaperScale, 0.4, 1.0) * 100)).ToString() + "%", 12, "TextPrimaryBrush", FontWeights.SemiBold, new Thickness(10, 0, 0, 0));
        scaleVal.VerticalAlignment = VerticalAlignment.Center;
        scaleVal.Width = 46;
        ApplyDynBrush(scaleVal, TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var scaleSlider = new Slider
        {
            Minimum = 0.4,
            Maximum = 1.0,
            Value = Math.Clamp(_s.MiniWallpaperScale, 0.4, 1.0),
            Width = 260,
            TickFrequency = 0.05,
            IsSnapToTickEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center
        };
        scaleSlider.ValueChanged += (_, e) =>
        {
            _s.MiniWallpaperScale = Math.Round(scaleSlider.Value, 2);
            scaleVal.Text = ((int)Math.Round(_s.MiniWallpaperScale * 100)).ToString() + "%";
            CommitNewPanelChanges(saveImmediate: true);
        };
        scaleRow.Children.Add(scaleSlider);
        scaleRow.Children.Add(scaleVal);
        body.Children.Add(scaleRow);
        var scaleTip = Label("觉得小壁纸太大就往左拖：宽和高会按桌面壁纸的原始比例一起缩小，不会突然变形、不会比例失调；两侧由主题玻璃底自然衔接。100% = 贴满灵动岛宽度的原始 1:1 小壁纸。", 11, "TextTertiaryBrush", null, new Thickness(0, 4, 0, 2));
        ApplyDynBrush(scaleTip, TextBlock.ForegroundProperty, "TextTertiaryBrush");
        body.Children.Add(scaleTip);

        _txtLiveWpFitTip = Label("", 11.5, "TextSecondaryBrush");
        ApplyDynBrush(_txtLiveWpFitTip, TextBlock.ForegroundProperty, "TextSecondaryBrush");
        body.Children.Add(_txtLiveWpFitTip);

        var btnRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        btnRow.Children.Add(NewActionBtn("一键人物更通透（遮罩 12% + 模糊 0）", () =>
        {
            _s.LiveWallpaperDim = 0.12;
            _s.LiveWallpaperBlur = 0;
            _s.LiveWallpaperFit = "smart";
            CommitNewPanelChanges(saveImmediate: true);
            LoadV14Controls();
            RefreshWallpaperFitTip();
        }, primary: true));
        btnRow.Children.Add(NewActionBtn("恢复均衡通透默认（遮罩 24%）", () =>
        {
            _s.LiveWallpaperDim = 0.24;
            _s.LiveWallpaperBlur = 0;
            CommitNewPanelChanges(saveImmediate: true);
            LoadV14Controls();
        }));
        body.Children.Add(btnRow);
        RefreshWallpaperFitTip();
        PanelWallpaper.Children.Add(card);
    }
}
