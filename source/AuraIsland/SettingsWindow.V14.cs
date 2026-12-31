using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AuraIsland.Services;
using Microsoft.Win32;

namespace AuraIsland;

// ================= 设置窗口 v1.4 新页签逻辑 =================
public partial class SettingsWindow
{
    // 由 MainWindow.OpenSettingsV14Callbacks() 注入的跨窗口能力
    public Action<string>? OnOpenIslandTab { get; set; }

    private static void CopyV14Settings(AppSettings from, AppSettings to)
    {
        foreach (var pi in typeof(AppSettings).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (!pi.CanRead || !pi.CanWrite) continue;
            if (pi.Name == "RootDir") continue; // 保留目标对象自己的根目录
            try { pi.SetValue(to, pi.GetValue(from)); } catch { }
        }
    }
    private static void SelectTag(RadioButton[] buttons, string tag)
    {
        foreach (var b in buttons)
            if (b != null) b.IsChecked = string.Equals(b.Tag as string, tag, StringComparison.Ordinal);
    }

    private static string SelectedTag(RadioButton[] buttons, string fallback)
    {
        foreach (var b in buttons)
            if (b != null && b.IsChecked == true && b.Tag is string t) return t;
        return fallback;
    }

    private void LoadV14Controls()
    {
        ChkPillShowUsage.IsChecked = _s.PillShowUsage;
        SelectTag(new[] { RbHomeUsage, RbHomeStudy, RbHomePet, RbHomeMedia, RbHomeDaily }, _s.DetailHomeTab);
        SelectTag(new[] { RbChartRing, RbChartHourly, RbChartHeat, RbChartBars }, _s.UsageDefaultChart);
        SelectTag(new[] { RbPalAurora, RbPalSunset, RbPalMint, RbPalSakura, RbPalMono }, _s.UsagePalette);
        SliderUsageGoal.Value = Math.Clamp(_s.UsageDailyGoalHours, 2, 16);
        LblUsageGoal.Text = $"每日屏幕时长目标 {SliderUsageGoal.Value:0} 小时（温和提醒，不制造焦虑）";
        SliderGlass.Value = Math.Clamp(_s.GlassTransparency, 0.1, 0.8);
        LblGlass.Text = $"玻璃通透度 {Math.Round(SliderGlass.Value * 100)}%（越高越能看到壁纸画面）";

        ChkLiveWallpaper.IsChecked = _s.LiveWallpaperEnabled;
        SliderLiveWpDim.Value = Math.Clamp(_s.LiveWallpaperDim, 0, 0.6);
        LblLiveWpDim.Text = $"实时壁纸轻遮罩 {Math.Round(SliderLiveWpDim.Value * 100)}%（默认 24%，调低人物更通透）";
        SliderLiveWpBlur.Value = Math.Clamp(_s.LiveWallpaperBlur, 0, 20);
        LblLiveWpBlur.Text = $"实时壁纸模糊 {Math.Round(SliderLiveWpBlur.Value)}（0 = 完全不糊，推荐保持 0）";
        SelectTag(new[] { RbLiveFps2, RbLiveFps4, RbLiveFps8 }, _s.LiveWallpaperFps.ToString());

        ChkPetEnabled.IsChecked = _s.PetEnabled;
        ChkPetShowInPill.IsChecked = _s.PetShowInPill;
        ChkPetAnimations.IsChecked = _s.PetAnimations;
        TxtPetNickname.Text = _s.PetNickname ?? "团子";
        SelectTag(new[] { RbPetCat, RbPetBlue, RbPetShiba, RbPetBunny, RbPetPanda, RbPetPenguin }, _s.PetSpecies);
        SelectTag(new[] { RbPetP1, RbPetP2, RbPetP3, RbPetP4 }, _s.PetPersonality);
        SelectTag(new[] { RbAccNone, RbAccBow, RbAccCrown, RbAccGlasses, RbAccBerry, RbAccStar }, _s.PetAccessory);
        SliderPetScale.Value = Math.Clamp(_s.PetScale, 0.75, 1.3);
        LblPetScale.Text = $"灵宠体型 {SliderPetScale.Value:0.00}x";
        SelectTag(new[] { RbPetModeSticker, RbPetModeBadge, RbPetModeCard }, _s.PetCustomMode);
        ChkPetUseCustom.IsChecked = _s.PetUseCustomImage;
        TxtPetCustomPath.Text = string.IsNullOrWhiteSpace(_s.PetCustomImagePath) ? "尚未导入图片（导入后会复制到本机 data\\pet 目录，不改动原图）" : "当前头像文件：" + Path.GetFileName(_s.PetCustomImagePath);

        ChkPetUseApi.IsChecked = _s.PetUseApi;
        TxtPetApiUrl.Text = _s.PetApiUrl ?? "";
        TxtPetApiKey.Text = _s.PetApiKey ?? "";
        TxtPetApiModel.Text = _s.PetApiModel ?? "";
        UpdateProviderHint();

        ChkTokenNotifyOnUse.IsChecked = _s.TokenNotifyOnUse;
        TxtTokenBudget.Text = _s.TokenDailyBudget.ToString(CultureInfo.InvariantCulture);
        TxtTokenPrice.Text = _s.TokenPricePerMillion.ToString("0.##", CultureInfo.InvariantCulture);
        UpdateTokenEstimateLabel();

        EnsureV14NewPanelsBuilt();
        RefreshV14NewPanelsFromSettings();
        SyncLegacyBoxesFromS();
    }

    private void ReadV14Controls()
    {
        _s.PillShowUsage = ChkPillShowUsage.IsChecked == true;
        _s.DetailHomeTab = SelectedTag(new[] { RbHomeUsage, RbHomeStudy, RbHomePet, RbHomeMedia, RbHomeDaily }, "usage");
        _s.UsageDefaultChart = SelectedTag(new[] { RbChartRing, RbChartHourly, RbChartHeat, RbChartBars }, "ring");
        _s.UsagePalette = SelectedTag(new[] { RbPalAurora, RbPalSunset, RbPalMint, RbPalSakura, RbPalMono }, "aurora");
        _s.UsageDailyGoalHours = Math.Clamp(SliderUsageGoal.Value, 2, 16);
        _s.GlassTransparency = Math.Clamp(SliderGlass.Value, 0.1, 0.8);

        _s.LiveWallpaperEnabled = ChkLiveWallpaper.IsChecked == true;
        _s.LiveWallpaperDim = Math.Clamp(SliderLiveWpDim.Value, 0, 0.6);
        _s.LiveWallpaperBlur = Math.Clamp(SliderLiveWpBlur.Value, 0, 20);
        if (int.TryParse(SelectedTag(new[] { RbLiveFps2, RbLiveFps4, RbLiveFps8 }, "4"), out int fps)) _s.LiveWallpaperFps = fps;

        _s.PetEnabled = ChkPetEnabled.IsChecked == true;
        _s.PetShowInPill = ChkPetShowInPill.IsChecked == true;
        _s.PetAnimations = ChkPetAnimations.IsChecked == true;
        string nn = TxtPetNickname.Text.Trim();
        if (nn.Length > 12) nn = nn[..12];
        _s.PetNickname = string.IsNullOrWhiteSpace(nn) ? "团子" : nn;
        _s.PetSpecies = SelectedTag(new[] { RbPetCat, RbPetBlue, RbPetShiba, RbPetBunny, RbPetPanda, RbPetPenguin }, "cat");
        _s.PetPersonality = SelectedTag(new[] { RbPetP1, RbPetP2, RbPetP3, RbPetP4 }, "软萌");
        _s.PetAccessory = SelectedTag(new[] { RbAccNone, RbAccBow, RbAccCrown, RbAccGlasses, RbAccBerry, RbAccStar }, "none");
        _s.PetScale = Math.Clamp(SliderPetScale.Value, 0.75, 1.3);
        _s.PetCustomMode = SelectedTag(new[] { RbPetModeSticker, RbPetModeBadge, RbPetModeCard }, "sticker");
        _s.PetUseCustomImage = ChkPetUseCustom.IsChecked == true && !string.IsNullOrWhiteSpace(_s.PetCustomImagePath) && File.Exists(_s.PetCustomImagePath);

        _s.PetUseApi = ChkPetUseApi.IsChecked == true;
        _s.PetApiUrl = TxtPetApiUrl.Text.Trim();
        _s.PetApiKey = TxtPetApiKey.Text.Trim();
        _s.PetApiModel = TxtPetApiModel.Text.Trim();
        // 与「AI 与 API」统一面板协同：local 强制本地免 Key，global 有全局 Key 也可对话
        if (_s.PetApiMode == "local") _s.PetUseApi = false;
        else if (_s.PetApiMode == "global" && !string.IsNullOrWhiteSpace(_s.UsageApiKey)) _s.PetUseApi = true;

        _s.TokenNotifyOnUse = ChkTokenNotifyOnUse.IsChecked == true;
        if (long.TryParse(TxtTokenBudget.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long bud)) _s.TokenDailyBudget = Math.Max(0, bud);
        if (double.TryParse(TxtTokenPrice.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double pr)) _s.TokenPricePerMillion = Math.Max(0, pr);

    }

    private void UsageGoal_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LblUsageGoal == null) return;
        LblUsageGoal.Text = $"每日屏幕时长目标 {e.NewValue:0} 小时（温和提醒，不制造焦虑）";
        if (_loading || !_ready) return;
        ScheduleApply(60);
    }

    private void Glass_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LblGlass == null) return;
        LblGlass.Text = $"玻璃通透度 {Math.Round(e.NewValue * 100)}%（越高越能看到壁纸画面）";
        if (_loading || !_ready) return;
        ScheduleApply(60);
    }

    private void LiveWpDim_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LblLiveWpDim == null) return;
        LblLiveWpDim.Text = $"实时壁纸轻遮罩 {Math.Round(e.NewValue * 100)}%（默认 24%，调低人物更通透）";
        if (_loading || !_ready) return;
        ScheduleApply(60);
    }

    private void LiveWpBlur_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LblLiveWpBlur == null) return;
        LblLiveWpBlur.Text = $"实时壁纸模糊 {Math.Round(e.NewValue)}（0 = 完全不糊，推荐保持 0）";
        if (_loading || !_ready) return;
        ScheduleApply(60);
    }

    private void PetScale_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LblPetScale == null) return;
        LblPetScale.Text = $"灵宠体型 {e.NewValue:0.00}x";
        if (_loading || !_ready) return;
        ScheduleApply(60);
    }

    private void LiveWallpaper_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (ChkLiveWallpaper.IsChecked == true)
        {
            // 勾选实时小壁纸时自动联动开启壁纸取色与背景显示，确保一开就生效
            _loading = true;
            try
            {
                ChkWallpaperBg.IsChecked = true;
                ChkFollowWallpaper.IsChecked = true;
            }
            finally { _loading = false; }
        }
        Setting_Changed(sender, e);
    }

    private void PetCustom_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !_ready) return;
        ReadV14Controls();
        string srcCopy = Path.Combine(AppPaths.PetDir, "custom_source.png");
        if (ChkPetUseCustom.IsChecked == true && File.Exists(srcCopy))
        {
            // 切换 sticker / badge / card 时用原图副本重新处理，画质不叠加损失
            var (img, saved, err) = PetImageService.ProcessCustomImage(srcCopy, _s.PetCustomMode);
            if (img != null)
            {
                _s.PetCustomImagePath = saved;
                TxtPetCustomPath.Text = "已按「" + _s.PetCustomMode + "」模式重新生成头像";
            }
            else if (!string.IsNullOrEmpty(err))
            {
                TxtPetCustomPath.Text = "头像处理提示：" + err;
            }
        }
        ApplyLive();
    }

    private void BtnPickPetImage_Click(object sender, RoutedEventArgs e)
    {
        var notice = MessageBox.Show(this,
            "个人学习与娱乐用途说明\n\n1. 内置萌宠与自定义上传形象仅供你个人在电脑上学习、娱乐与桌面陪伴使用，不用于商业用途。\n2. 上传动漫/游戏人物、明星或他人作品图片时，版权归原权利人所有，请勿用于售卖、直播带货、商业广告或商业项目。\n3. 图片只保存在你自己电脑的 data\\pet 目录中，不会上传到我们的服务器（如自行开启 API 对话，对话文字可能发送给你配置的模型服务商）。\n\n是否继续选择图片？",
            "个人学习与娱乐用途 · 不用于商业用途",
            MessageBoxButton.OKCancel, MessageBoxImage.Information);
        if (notice != MessageBoxResult.OK) return;

        var dlg = new OpenFileDialog
        {
            Title = "选择一张图片作为小灵宠头像",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|所有文件 (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            Directory.CreateDirectory(AppPaths.PetDir);
            string srcCopy = Path.Combine(AppPaths.PetDir, "custom_source.png");
            if (!string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(srcCopy), StringComparison.OrdinalIgnoreCase))
                File.Copy(dlg.FileName, srcCopy, true);

            ReadControlsToSettings();
            string mode = string.IsNullOrWhiteSpace(_s.PetCustomMode) ? "sticker" : _s.PetCustomMode;
            var (img, saved, err) = PetImageService.ProcessCustomImage(srcCopy, mode);
            if (img != null)
            {
                _s.PetUseCustomImage = true;
                _s.PetCustomImagePath = saved;
                _loading = true;
                try { ChkPetUseCustom.IsChecked = true; } finally { _loading = false; }
                TxtPetCustomPath.Text = "已导入并应用（" + (mode == "badge" ? "圆徽章" : mode == "card" ? "圆角卡片" : "抠图贴纸") + "）：" + Path.GetFileName(dlg.FileName);
                ApplyLive();
            }
            else
            {
                TxtPetCustomPath.Text = "图片处理失败：" + err;
            }
        }
        catch (Exception ex)
        {
            TxtPetCustomPath.Text = "导入图片出错：" + ex.Message;
        }
    }

    private void PetApiText_LostFocus(object sender, RoutedEventArgs e)
    {
        UpdateProviderHint();
        Setting_Changed(sender, e);
    }

    private void UpdateProviderHint()
    {
        if (TxtPetApiStatus == null) return;
        string url = (TxtPetApiUrl.Text ?? "").Trim().ToLowerInvariant();
        string key = (TxtPetApiKey.Text ?? "").Trim();
        string provider = url.Contains("deepseek") ? "DeepSeek"
            : url.Contains("openai.com") ? "OpenAI"
            : url.Contains("googleapis.com") || url.Contains("generativelanguage") ? "Google Gemini"
            : url.Contains("anthropic") ? "Claude"
            : url.Contains("dashscope") ? "通义千问"
            : url.Contains("moonshot") ? "Kimi"
            : url.Contains("bigmodel") ? "智谱 GLM"
            : "";
        string prefix = provider.Length > 0 ? $"已识别服务商：{provider} · " : "";
        TxtPetApiStatus.Text = prefix + (_s.PetUseApi
            ? (key.Length > 0 || !string.IsNullOrWhiteSpace(_s.UsageApiKey) ? "API 对话已开启（消耗 Token 前会先检查每日预算）" : "已勾选 API 对话，但还没填 Key：会先用免 Key 本地回复")
            : "当前：免 Key 本地对话（0 Token，天气/心情/屏幕建议都在本地完成）");
    }

    private void TokenField_LostFocus(object sender, RoutedEventArgs e)
    {
        Setting_Changed(sender, e);
        UpdateTokenEstimateLabel();
    }

    private void UpdateTokenEstimateLabel()
    {
        if (LblTokenEstimate == null) return;
        try
        {
            if (double.TryParse(TxtTokenPrice.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double pr) && pr > 0)
            {
                double estDay = _s.TokenDailyBudget * pr / 1_000_000.0;
                LblTokenEstimate.Text = $"按你填的单价估算：若每天跑满预算上限，约 ¥{estDay:0.00}/天（仅估算，以服务商账单为准）";
            }
            else
            {
                LblTokenEstimate.Text = "未填写单价：只记录 Token 数与次数，不估算金额。默认预算 50,000 tokens/天，超额会先弹窗问你，绝不偷跑。";
            }
        }
        catch { }
    }

    private void BtnSavePetApi_Click(object sender, RoutedEventArgs e)
    {
        ReadControlsToSettings();
        ApplyLive();
        UpdateProviderHint();
        UpdateTokenEstimateLabel();
        TxtPetApiStatus.Text = "已保存。灵宠页也可一键在「免 Key / API 对话」之间切换。";
    }

    private void BtnOpenIslandPet_Click(object sender, RoutedEventArgs e)
    {
        Close();
        OnOpenIslandTab?.Invoke("pet");
    }
}
