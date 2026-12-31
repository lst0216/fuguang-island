using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AuraIsland.Services;

namespace AuraIsland.Controls;

/// <summary>
/// 灵动岛最前排「屏幕使用 + 可视化 DIY + Token 账本」面板（纯代码构建，不靠 4200 行主窗口堆积字段）。
/// 只在所在 tab 可见时刷新，隐藏时停掉定时器。
/// </summary>
public class ScreenHubView : UserControl
{
    public Func<AppSettings> GetSettings { get; set; } = null!;
    public Func<ThemeSnapshot> GetTheme { get; set; } = null!;
    public Action? SaveSettings { get; set; }
    public Action<string>? OpenSettingsRequested { get; set; }
    public Action? HeightDirty { get; set; }

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _saveDebounce = new() { Interval = TimeSpan.FromMilliseconds(480) };
    private bool _visible;
    private bool _built;
    private string _period = "today";
    private string _chart = "ring";

    private StackPanel _root = null!;
    private Border _heroCard = null!, _chartCard = null!, _diyCard = null!, _profileCard = null!, _tokenCard = null!;
    private Border _subAppsCard = null!;
    private StackPanel _subAppsListPanel = null!;
    private TextBlock _txtSubAppsHint = null!;
    private Button[] _granularityBtns = Array.Empty<Button>();
    private Button[] _moduleToggleBtns = Array.Empty<Button>();
    private Button[] _presetLayoutBtns = Array.Empty<Button>();
    private TextBlock _txtTotal = null!, _txtGoalHint = null!, _txtFirst = null!, _txtLast = null!, _txtTop = null!, _txtChartHint = null!;
    private Border _goalBarFill = null!, _goalTrack = null!;
    private Button[] _periodBtns = Array.Empty<Button>();
    private Button[] _chartBtns = Array.Empty<Button>();
    private Button[] _paletteBtns = Array.Empty<Button>();
    private Button[] _goalBtns = Array.Empty<Button>();
    private Button[] _homeBtns = Array.Empty<Button>();
    private Slider _sliderGlass = null!;
    private TextBlock _lblGlassVal = null!;
    private Canvas _chartCanvas = null!;
    private Canvas _tokenMiniCanvas = null!;
    private StackPanel _catLegendPanel = null!;
    private TextBlock _txtProfileTitle = null!, _txtProfileBody = null!;
    private WrapPanel _profileTags = null!;
    private Button _btnApiProfile = null!;
    private TextBlock _txtTokenSummary = null!, _txtTokenLast = null!, _txtTokenNote = null!;
    private StackPanel _tokenRecentPanel = null!, _manualPanel = null!;
    private TextBox _manualTokens = null!, _manualCat = null!;
    private string _lastAiProfileText = "";
    private bool _profileLoading;
    private bool _loadingSlider;

    public ScreenHubView()
    {
        Loaded += (_, _) => { if (!_built) Build(); if (_visible) RefreshAll(); };
        Unloaded += (_, _) => _timer.Stop();
        _timer.Tick += (_, _) => { if (_visible && IsVisible) RefreshAll(); };
        _saveDebounce.Tick += (_, _) => { _saveDebounce.Stop(); try { SaveSettings?.Invoke(); } catch { } };
        TokenLedgerService.Shared.Changed += _ => Dispatcher.BeginInvoke(new Action(() => { if (_visible) RefreshTokenCard(); }));
    }

    public void OnShown()
    {
        _visible = true;
        if (!_built) Build();
        RefreshAll();
        _timer.Start();
    }

    public void OnHidden()
    {
        _visible = false;
        _timer.Stop();
    }

    private void Build()
    {
        _built = true;
        _root = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        Content = _root;

        var theme = GetTheme();
        var s = GetSettings();

        // ===== 顶部周期切换 =====
        var topRow = new Grid { Margin = new Thickness(1, 0, 0, 7) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var pWrap = new WrapPanel();
        _periodBtns = new[]
        {
            UiKit.Chip("今日", "today", Period_Click),
            UiKit.Chip("本周", "week", Period_Click),
            UiKit.Chip("本月", "month", Period_Click),
            UiKit.Chip("今年", "year", Period_Click)
        };
        foreach (var b in _periodBtns) { b.Padding = new Thickness(13, 5, 13, 5); pWrap.Children.Add(b); }
        topRow.Children.Add(pWrap);
        var lblLocal = UiKit.Text("本地记录 · 不截屏", 10.5, UiKit.Mute(theme));
        lblLocal.HorizontalAlignment = HorizontalAlignment.Right;
        lblLocal.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(lblLocal, 1);
        topRow.Children.Add(lblLocal);
        _root.Children.Add(topRow);

        // ===== Hero 液态玻璃卡 =====
        _heroCard = UiKit.Card(19);
        var heroStack = new StackPanel();
        _heroCard.Child = heroStack;

        var heroGrid = new Grid();
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var leftT = new StackPanel();
        leftT.Children.Add(UiKit.Text("屏幕活跃时长", 11.5, UiKit.Sub(theme)));
        _txtTotal = UiKit.Text("0 分钟", 26, UiKit.Fore(theme), FontWeights.SemiBold);
        _txtTotal.Margin = new Thickness(0, 2, 0, 0);
        leftT.Children.Add(_txtTotal);
        heroGrid.Children.Add(leftT);

        var goalRight = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        _txtGoalHint = UiKit.Text("目标 8h", 11.5, UiKit.Fore(theme), FontWeights.SemiBold);
        _txtGoalHint.HorizontalAlignment = HorizontalAlignment.Right;
        goalRight.Children.Add(_txtGoalHint);
        var glbl = UiKit.Text("今日目标进度", 10, UiKit.Mute(theme)); glbl.HorizontalAlignment = HorizontalAlignment.Right; goalRight.Children.Add(glbl);
        Grid.SetColumn(goalRight, 1);
        heroGrid.Children.Add(goalRight);
        heroStack.Children.Add(heroGrid);

        _goalTrack = new Border
        {
            Height = 7,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)),
            Margin = new Thickness(0, 10, 0, 9),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var trackGrid = new Grid();
        _goalBarFill = new Border
        {
            Height = 7,
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0,
            Background = new LinearGradientBrush(theme.Accent, UiKit.UiMix(theme.Accent, Colors.White, 0.3), 0)
        };
        trackGrid.Children.Add(_goalBarFill);
        _goalTrack.Child = trackGrid;
        heroStack.Children.Add(_goalTrack);

        var statRow = new Grid();
        statRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
        _txtFirst = MakeStatCell(statRow, 0, "首次活跃", "—");
        _txtLast = MakeStatCell(statRow, 1, "最后活跃", "—");
        _txtTop = MakeStatCell(statRow, 2, "最常做", "—");
        heroStack.Children.Add(statRow);
        _root.Children.Add(_heroCard);

        // ===== 可视化图表卡 =====
        _chartCard = UiKit.Card(19);
        var chStack = new StackPanel();
        _chartCard.Child = chStack;
        var cht = UiKit.Text("可视化图表", 12.5, UiKit.Fore(theme), FontWeights.SemiBold); cht.Margin = new Thickness(0, 0, 0, 5); chStack.Children.Add(cht);

        var cWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        _chartBtns = new[]
        {
            UiKit.Chip("星环", "ring", Chart_Click),
            UiKit.Chip("24h 曲线", "hourly", Chart_Click),
            UiKit.Chip("热力色扇", "heat", Chart_Click),
            UiKit.Chip("条形排行", "bars", Chart_Click)
        };
        foreach (var b in _chartBtns) { b.Padding = new Thickness(9, 4, 9, 4); b.Margin = new Thickness(0, 0, 5, 4); b.FontSize = 11; cWrap.Children.Add(b); }
        chStack.Children.Add(cWrap);

        var grWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        var grLbl = UiKit.Text("统计粒度：", 10.5, UiKit.Sub(theme));
        grLbl.VerticalAlignment = VerticalAlignment.Center; grLbl.Margin = new Thickness(0, 0, 6, 5); grWrap.Children.Add(grLbl);
        _granularityBtns = new[]
        {
            UiKit.Chip("具体软件与内容（B站/游戏等）", "detail", Granularity_Click),
            UiKit.Chip("应用大类", "category", Granularity_Click)
        };
        foreach (var b in _granularityBtns) { b.Padding = new Thickness(9, 3, 9, 3); b.FontSize = 10.5; grWrap.Children.Add(b); }
        chStack.Children.Add(grWrap);

        _chartCanvas = new Canvas { Width = 444, Height = 212, ClipToBounds = false, Margin = new Thickness(0, 3, 0, 0) };
        chStack.Children.Add(_chartCanvas);

        _catLegendPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        chStack.Children.Add(_catLegendPanel);

        _txtChartHint = UiKit.Text("", 10.5, UiKit.Mute(theme)); _txtChartHint.TextWrapping = TextWrapping.Wrap; _txtChartHint.Margin = new Thickness(0, 5, 0, 4);
        chStack.Children.Add(_txtChartHint);

        // ===== 图表 DIY 面板（整体框架内自动 DIY：粒度、模块显隐、一键布局、顺序微调） =====
        var diyPanelBox = new Border
        {
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 7, 9, 5),
            Margin = new Thickness(0, 4, 0, 0)
        };
        var dpStack = new StackPanel();
        var dpHead = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
        dpHead.Children.Add(UiKit.Text("图表 DIY 面板", 11, UiKit.Fore(theme), FontWeights.SemiBold));
        var dpSub = UiKit.Text("  框架内自由搭配 · 自动保存", 9.5, UiKit.Mute(theme));
        dpSub.VerticalAlignment = VerticalAlignment.Center;
        dpHead.Children.Add(dpSub);
        dpStack.Children.Add(dpHead);

        _moduleToggleBtns = new[]
        {
            UiKit.Chip("时长总览", "hero", ModuleToggle_Click),
            UiKit.Chip("可视化图表", "chart", ModuleToggle_Click),
            UiKit.Chip("具体明细榜", "subapps", ModuleToggle_Click),
            UiKit.Chip("玻璃DIY卡", "diy", ModuleToggle_Click),
            UiKit.Chip("周期画像", "profile", ModuleToggle_Click),
            UiKit.Chip("Token账本", "token", ModuleToggle_Click)
        };
        var modWrap = new WrapPanel();
        foreach (var b in _moduleToggleBtns) { b.Padding = new Thickness(7, 3, 7, 3); b.FontSize = 10; b.Margin = new Thickness(0, 0, 4, 4); modWrap.Children.Add(b); }
        dpStack.Children.Add(modWrap);

        var preWrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
        var preLbl = UiKit.Text("一键布局：", 10, UiKit.Sub(theme));
        preLbl.VerticalAlignment = VerticalAlignment.Center; preLbl.Margin = new Thickness(0, 0, 4, 4); preWrap.Children.Add(preLbl);
        _presetLayoutBtns = new[]
        {
            UiKit.Chip("标准全景", "standard", PresetLayout_Click),
            UiKit.Chip("极简数据", "minimal", PresetLayout_Click),
            UiKit.Chip("深度复盘", "review", PresetLayout_Click)
        };
        foreach (var b in _presetLayoutBtns) { b.Padding = new Thickness(8, 3, 8, 3); b.FontSize = 10; b.Margin = new Thickness(0, 0, 4, 4); preWrap.Children.Add(b); }
        dpStack.Children.Add(preWrap);

        var ordWrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        var ordLbl = UiKit.Text("上移卡片：", 10, UiKit.Sub(theme));
        ordLbl.VerticalAlignment = VerticalAlignment.Center; ordLbl.Margin = new Thickness(0, 0, 4, 4); ordWrap.Children.Add(ordLbl);
        foreach (var (key, label) in new[] { ("hero", "↑时长"), ("chart", "↑图表"), ("subapps", "↑明细"), ("profile", "↑画像"), ("token", "↑账本") })
        {
            var ob = UiKit.Chip(label, key, MoveModuleUp_Click);
            ob.Padding = new Thickness(6, 3, 6, 3); ob.FontSize = 10; ob.Margin = new Thickness(0, 0, 4, 4);
            UiKit.StylePlainButton(ob, theme);
            ordWrap.Children.Add(ob);
        }
        dpStack.Children.Add(ordWrap);
        diyPanelBox.Child = dpStack;
        chStack.Children.Add(diyPanelBox);
        _root.Children.Add(_chartCard);

        // ===== 具体软件与内容明细榜 =====
        _subAppsCard = UiKit.Card(19);
        var subStack = new StackPanel();
        _subAppsCard.Child = subStack;
        var subHead = new Grid();
        subHead.Children.Add(UiKit.Text("具体软件与内容 · 时长明细", 12.5, UiKit.Fore(theme), FontWeights.SemiBold));
        var subTag = UiKit.Text("B站 / 腾讯视频 / Steam 游戏…", 10, UiKit.Mute(theme));
        subTag.HorizontalAlignment = HorizontalAlignment.Right;
        subHead.Children.Add(subTag);
        subStack.Children.Add(subHead);
        _subAppsListPanel = new StackPanel { Margin = new Thickness(0, 7, 0, 0) };
        subStack.Children.Add(_subAppsListPanel);
        _txtSubAppsHint = UiKit.Text("网页里 B站、腾讯视频、豆包等已单独归类；Steam 游戏按具体游戏目录/进程细分。内存里匹配关键词，只落盘归类名与时长，不存原始网页标题。", 10, UiKit.Mute(theme));
        _txtSubAppsHint.TextWrapping = TextWrapping.Wrap;
        _txtSubAppsHint.Margin = new Thickness(0, 6, 0, 0);        subStack.Children.Add(_txtSubAppsHint);
        _root.Children.Add(_subAppsCard);

        // ===== DIY 卡 =====
        _diyCard = UiKit.Card(19);
        var diyStack = new StackPanel();
        _diyCard.Child = diyStack;
        var dht = UiKit.Text("液态玻璃 & 可玩 DIY", 12.5, UiKit.Fore(theme), FontWeights.SemiBold); dht.Margin = new Thickness(0, 0, 0, 6); diyStack.Children.Add(dht);

        var plbl = UiKit.Text("配色主题", 11, UiKit.Sub(theme)); plbl.Margin = new Thickness(0, 0, 0, 4); diyStack.Children.Add(plbl);
        var palWrap = new WrapPanel();
        _paletteBtns = new[]
        {
            UiKit.Chip("极光蓝", "aurora", Palette_Click),
            UiKit.Chip("晚霞橙", "sunset", Palette_Click),
            UiKit.Chip("薄荷森", "mint", Palette_Click),
            UiKit.Chip("樱粉紫", "sakura", Palette_Click),
            UiKit.Chip("同主色", "mono", Palette_Click)
        };
        foreach (var b in _paletteBtns) { b.Padding = new Thickness(9, 4, 9, 4); b.FontSize = 11; palWrap.Children.Add(b); }
        diyStack.Children.Add(palWrap);

        var goalLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var glb2 = UiKit.Text("每日目标 ", 11, UiKit.Sub(theme)); glb2.VerticalAlignment = VerticalAlignment.Center; glb2.Margin = new Thickness(0, 0, 8, 5); goalLine.Children.Add(glb2);
        var goalWrap = new WrapPanel();
        _goalBtns = new[] { 4.0, 6.0, 8.0, 10.0, 12.0 }.Select(h =>
        {
            var b = UiKit.Chip($"{h:0}h", h, Goal_Click);
            b.Padding = new Thickness(10, 4, 10, 4);
            b.FontSize = 11;
            return b;
        }).ToArray();
        foreach (var b in _goalBtns) goalWrap.Children.Add(b);
        goalLine.Children.Add(goalWrap);
        diyStack.Children.Add(goalLine);

        // 玻璃通透度滑条
        var glassHead = new Grid { Margin = new Thickness(0, 5, 0, 2) };
        glassHead.Children.Add(UiKit.Text("玻璃通透度（越高越透、越能看见后面的壁纸）", 11, UiKit.Sub(theme)));
        _lblGlassVal = UiKit.Text("35%", 11, new SolidColorBrush(theme.Accent), FontWeights.SemiBold);
        _lblGlassVal.HorizontalAlignment = HorizontalAlignment.Right;
        glassHead.Children.Add(_lblGlassVal);
        diyStack.Children.Add(glassHead);
        _sliderGlass = new Slider { Minimum = 0.1, Maximum = 0.8, SmallChange = 0.05, LargeChange = 0.1, Value = 0.35, Height = 22, Foreground = new SolidColorBrush(theme.Accent) };
        _sliderGlass.ValueChanged += (_, e) =>
        {
            if (_loadingSlider || !_built) return;
            GetSettings().GlassTransparency = e.NewValue;
            _lblGlassVal.Text = $"{(int)Math.Round(e.NewValue * 100)}%";
            ApplyGlassAll();
            _saveDebounce.Stop();
            _saveDebounce.Start();
        };
        diyStack.Children.Add(_sliderGlass);

        // 默认展开落点
        var homeWrap = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        var hlbl = UiKit.Text("展开岛默认停在：", 11, UiKit.Sub(theme)); hlbl.VerticalAlignment = VerticalAlignment.Center; hlbl.Margin = new Thickness(0, 0, 4, 5); homeWrap.Children.Add(hlbl);
        _homeBtns = new[]
        {
            UiKit.Chip("屏幕", "usage", Home_Click),
            UiKit.Chip("消息", "msg", Home_Click),
            UiKit.Chip("灵宠", "pet", Home_Click),
            UiKit.Chip("媒体", "media", Home_Click),
            UiKit.Chip("日常", "daily", Home_Click)
        };
        foreach (var b in _homeBtns) { b.Padding = new Thickness(10, 4, 10, 4); b.FontSize = 11; homeWrap.Children.Add(b); }
        diyStack.Children.Add(homeWrap);
        _root.Children.Add(_diyCard);

        // ===== 屏幕画像卡 =====
        _profileCard = UiKit.Card(19);
        var pfStack = new StackPanel();
        _profileCard.Child = pfStack;
        var pfHead = new Grid();
        pfHead.Children.Add(UiKit.Text("我的屏幕画像", 12.5, UiKit.Fore(theme), FontWeights.SemiBold));
        var pfBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var btnLocalPf = UiKit.ActionButton("本地刷新", () => LoadLocalProfile(), false);
        pfBtns.Children.Add(btnLocalPf);
        _btnApiProfile = UiKit.ActionButton("AI 深度画像 · 耗 Token", async () => await RunApiProfileAsync(), true, theme.Accent);
        pfBtns.Children.Add(_btnApiProfile);
        pfHead.Children.Add(pfBtns);
        pfStack.Children.Add(pfHead);

        _profileTags = new WrapPanel { Margin = new Thickness(0, 7, 0, 2) };
        pfStack.Children.Add(_profileTags);
        _txtProfileTitle = UiKit.Text("", 12, new SolidColorBrush(theme.Accent), FontWeights.SemiBold); _txtProfileTitle.TextWrapping = TextWrapping.Wrap; _txtProfileTitle.Margin = new Thickness(0, 2, 0, 4);
        pfStack.Children.Add(_txtProfileTitle);
        _txtProfileBody = UiKit.Text("", 11.5, UiKit.Sub(theme)); _txtProfileBody.TextWrapping = TextWrapping.Wrap; _txtProfileBody.LineHeight = 18;
        pfStack.Children.Add(_txtProfileBody);
        _root.Children.Add(_profileCard);

        // ===== Token 账本卡 =====
        _tokenCard = UiKit.Card(19, null, new Thickness(12, 10, 12, 9));
        var tkStack = new StackPanel();
        _tokenCard.Child = tkStack;
        var tkHead = new Grid();
        tkHead.Children.Add(UiKit.Text("Token 消费小账本", 12.5, UiKit.Fore(theme), FontWeights.SemiBold));
        var tkBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var btnExtManual = UiKit.ActionButton("外部补记", ToggleManualPanel, false);
        btnExtManual.ToolTip = "浮光岛自己的 API 已全自动记账；这里只在你在软件外用了模型想补记时才点开，预填数值后一键确认";
        tkBtns.Children.Add(btnExtManual);
        tkBtns.Children.Add(UiKit.ActionButton("预算/单价", () => OpenSettingsRequested?.Invoke("api"), false));
        tkHead.Children.Add(tkBtns);
        tkStack.Children.Add(tkHead);

        _txtTokenSummary = UiKit.Text("", 11.5, UiKit.Fore(theme)); _txtTokenSummary.TextWrapping = TextWrapping.Wrap; _txtTokenSummary.Margin = new Thickness(0, 6, 0, 4);
        tkStack.Children.Add(_txtTokenSummary);
        _txtTokenLast = UiKit.Text("", 11, new SolidColorBrush(theme.Accent)); _txtTokenLast.TextWrapping = TextWrapping.Wrap; _txtTokenLast.Margin = new Thickness(0, 0, 0, 4);
        tkStack.Children.Add(_txtTokenLast);

        _tokenMiniCanvas = new Canvas { Width = 444, Height = 62, Margin = new Thickness(0, 2, 0, 0) };
        tkStack.Children.Add(_tokenMiniCanvas);

        _tokenRecentPanel = new StackPanel { Margin = new Thickness(0, 5, 0, 0) };
        tkStack.Children.Add(_tokenRecentPanel);

        // 内嵌手动记账行（无需额外界面）
        _manualPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        var mRow = new Grid();
        mRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
        mRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _manualTokens = UiKit.Input("消耗了多少 tokens（如 2500）");
        _manualTokens.Margin = new Thickness(0, 0, 6, 0);
        _manualCat = UiKit.Input("分类（如 灵宠/学习/其他）");
        _manualCat.Margin = new Thickness(0, 0, 6, 0);
        Grid.SetColumn(_manualCat, 1);
        var btnAddManual = UiKit.ActionButton("确认记上", AddManualToken, true, theme.Accent);
        btnAddManual.Margin = new Thickness(0, 0, 0, 0);
        Grid.SetColumn(btnAddManual, 2);
        mRow.Children.Add(_manualTokens);
        mRow.Children.Add(_manualCat);
        mRow.Children.Add(btnAddManual);
        _manualPanel.Children.Add(mRow);
        var mnote = UiKit.Text("记一笔非浮光岛本体的额度消耗（例如自己在网页用模型的估算）", 10, UiKit.Mute(theme)); mnote.Margin = new Thickness(0, 4, 0, 0); _manualPanel.Children.Add(mnote);
        tkStack.Children.Add(_manualPanel);

        _txtTokenNote = UiKit.Text("全自动记账已开启：浮光岛每次 API 调用成功后自动记在这里，你不用手动填。只统计本软件 API 消耗，不是豆包 App 等外部账单；数据只存本机。", 10, UiKit.Mute(theme));
        _txtTokenNote.TextWrapping = TextWrapping.Wrap;
        _txtTokenNote.Margin = new Thickness(0, 6, 0, 0);        tkStack.Children.Add(_txtTokenNote);
        _root.Children.Add(_tokenCard);
    }

    private TextBlock MakeStatCell(Grid parent, int col, string caption, string val)
    {
        var st = new StackPanel { Margin = new Thickness(col == 0 ? 0 : 8, 0, 0, 0) };
        st.Children.Add(UiKit.Text(caption, 10, UiKit.Mute(GetTheme())));
        var v = UiKit.Text(val, 12.5, UiKit.Fore(GetTheme()), FontWeights.SemiBold);
        v.TextTrimming = TextTrimming.CharacterEllipsis;
        v.Margin = new Thickness(0, 2, 0, 0);
        st.Children.Add(v);
        Grid.SetColumn(st, col);
        parent.Children.Add(st);
        return v;
    }

    private void ApplyGlassAll()
    {
        var theme = GetTheme(); var s = GetSettings();
        UiKit.ApplyGlass(_heroCard, theme, s, true);
        UiKit.ApplyGlass(_chartCard, theme, s);
        UiKit.ApplyGlass(_subAppsCard, theme, s);
        UiKit.ApplyGlass(_diyCard, theme, s);
        UiKit.ApplyGlass(_profileCard, theme, s);
        UiKit.ApplyGlass(_tokenCard, theme, s);

        _txtTotal.Foreground = UiKit.Fore(theme);
        _txtFirst.Foreground = _txtLast.Foreground = _txtTop.Foreground = UiKit.Fore(theme);
        _goalBarFill.Background = new LinearGradientBrush(theme.Accent, UiKit.UiMix(theme.Accent, Colors.White, 0.32), 0);
    }

    public void RefreshAll()
    {
        if (!_built || GetSettings() == null || GetTheme() == null) return;
        var s = GetSettings(); var theme = GetTheme();
        _chart = s.UsageDefaultChart;
        ApplyGlassAll();

        // 同步各 chips 选中态
        foreach (var b in _periodBtns) UiKit.StyleChip(b, (string)b.Tag == _period, theme, s);
        foreach (var b in _chartBtns) UiKit.StyleChip(b, (string)b.Tag == s.UsageDefaultChart, theme, s);
        foreach (var b in _paletteBtns) UiKit.StyleChip(b, (string)b.Tag == s.UsagePalette, theme, s);
        foreach (var b in _goalBtns) UiKit.StyleChip(b, Math.Abs((double)b.Tag - s.UsageDailyGoalHours) < 0.1, theme, s);
        foreach (var b in _homeBtns) UiKit.StyleChip(b, (string)b.Tag == s.DetailHomeTab, theme, s);
        foreach (var b in _granularityBtns) UiKit.StyleChip(b, (string)b.Tag == s.UsageGranularity, theme, s);
        foreach (var b in _moduleToggleBtns) UiKit.StyleChip(b, IsModuleVisible(s, (string)b.Tag), theme, s);
        foreach (var b in _presetLayoutBtns) UiKit.StyleChip(b, (string)b.Tag == s.UsagePresetLayout, theme, s);
        ApplyCardOrderAndVisibility();
        RenderSubAppsList();
        _loadingSlider = true;
        try { _sliderGlass.Value = s.GlassTransparency; } finally { _loadingSlider = false; }
        _lblGlassVal.Text = $"{(int)Math.Round(s.GlassTransparency * 100)}%";

        RefreshUsageNumbers();
        DrawChart();
        RefreshProfileCardDefault();
        RefreshTokenCard();
        HeightDirty?.Invoke();
    }

    private UsageSummary GetSummary()
        => ScreenUsageService.Shared.BuildSummary(_period);

    private void RefreshUsageNumbers()
    {
        var s = GetSettings();
        UsageSummary u;
        try { u = ScreenUsageService.Shared.BuildSummary(_period); } catch { return; }
        double goalHours = s.UsageDailyGoalHours;
        double goalSec = goalHours * 3600;
        double pct = goalSec > 0 ? Math.Clamp(u.TotalSeconds / goalSec, 0, 1) : 0;

        _txtTotal.Text = ScreenUsageService.FormatDuration(u.TotalSeconds);
        double remain = Math.Max(0, goalSec - u.TotalSeconds);
        _txtGoalHint.Text = u.TotalSeconds >= goalSec ? "已达成 ✓" : $"距目标还差 {ScreenUsageService.FormatDuration(remain)}";

        _goalTrack.UpdateLayout();
        double trackW = _goalTrack.ActualWidth > 10 ? _goalTrack.ActualWidth : 420;
        _goalBarFill.Width = Math.Max(6, trackW * pct);

        if (_period == "today" && u.Today != null)
        {
            _txtFirst.Text = u.Today.FirstMinute >= 0 ? ScreenUsageService.FormatClock(u.Today.FirstMinute) : "—";
            _txtLast.Text = u.Today.LastMinute >= 0 ? ScreenUsageService.FormatClock(u.Today.LastMinute) : "—";
        }
        else
        {
            _txtFirst.Text = u.AverageFirstMinute >= 0 ? ScreenUsageService.FormatClock(u.AverageFirstMinute) : "—";
            _txtLast.Text = u.AverageLastMinute >= 0 ? ScreenUsageService.FormatClock(u.AverageLastMinute) : "—";
        }
        bool detailMode = s.UsageGranularity == "detail" && u.Apps.Count > 0;
        string topName = detailMode ? u.Apps[0].Key : u.TopCategory;
        _txtTop.Text = topName == "暂无" ? "—" : topName;
        _txtTop.ToolTip = detailMode ? $"最常投入的具体内容：{topName}（{ScreenUsageService.FormatDuration(u.Apps[0].Value)}）" : $"最投入大类：{u.TopCategory}";
    }

    private Color[] PaletteColors(AppSettings s, ThemeSnapshot theme)
    {
        return s.UsagePalette switch
        {
            "sunset" => new[] { UiKit.Col("#FF7A59"), UiKit.Col("#FFB15C"), UiKit.Col("#F25C7C"), UiKit.Col("#C768E8"), UiKit.Col("#FFD36B"), UiKit.Col("#E88B7A"), UiKit.Col("#FF9E6B") },
            "mint" => new[] { UiKit.Col("#2ED3A6"), UiKit.Col("#48B8D0"), UiKit.Col("#6AD86B"), UiKit.Col("#9BE26C"), UiKit.Col("#2FA8B8"), UiKit.Col("#B5E85A"), UiKit.Col("#3AC9A8") },
            "sakura" => new[] { UiKit.Col("#FF7EB6"), UiKit.Col("#B78CFF"), UiKit.Col("#FF9E8E"), UiKit.Col("#7FA7FF"), UiKit.Col("#F7C6E0"), UiKit.Col("#C7A2FF"), UiKit.Col("#F98BB9") },
            "mono" => Enumerable.Range(0, 7).Select(i => UiKit.UiMix(theme.Accent, theme.UseLightText ? Colors.White : Colors.Black, i * 0.11)).ToArray(),
            _ => new[] { UiKit.Col("#5B8CFF"), UiKit.Col("#8B6CFF"), UiKit.Col("#39C6D6"), UiKit.Col("#42D69B"), UiKit.Col("#F2B65C"), UiKit.Col("#F27DA0"), UiKit.Col("#9FA8DA") }
        };
    }

    private void DrawChart()
    {
        _chartCanvas.Children.Clear();
        _catLegendPanel.Children.Clear();
        UsageSummary u;
        try { u = GetSummary(); } catch { return; }
        var s = GetSettings(); var theme = GetTheme();
        var pal = PaletteColors(s, theme);
        string p = s.UsageDefaultChart;

        if (p == "hourly")
        {
            DrawHourlyCurve(u, pal[0], theme);
            _txtChartHint.Text = $"{u.PeriodLabel} 0:00–24:00 每小时活跃分布曲线（横轴每 4 小时一格，曲线越高峰越集中）。";
            DrawTopCategoriesText(u, theme);
        }
        else if (p == "heat")
        {
            DrawHeatFan(u, pal, theme);
        }
        else if (p == "bars")
        {
            DrawBars(u, pal, theme);
        }
        else
        {
            DrawRing(u, pal, theme);
        }
    }

    private void DrawRing(UsageSummary u, Color[] pal, ThemeSnapshot theme)
    {
        var slices = GetChartSlices(u, GetSettings());
        double total = slices.Sum(x => x.Value);
        var center = new Point(104, 106);
        double rOuter = 92, rInner = 61;
        if (total <= 0)
        {
            var track = new System.Windows.Shapes.Path
            {
                Data = DonutSegment(center, rOuter, rInner, -90, 360),
                Fill = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255))
            };
            _chartCanvas.Children.Add(track);
            AddCanvasText(64, 95, "积累数据中", 12, UiKit.Sub(theme));
            _txtChartHint.Text = "正常使用一会儿电脑，这里就会按活动类型长出彩色星环。";
            return;
        }

        double angle = -90;
        for (int i = 0; i < slices.Count && i < 9; i++)
        {
            double share = slices[i].Value / total;
            double sweep = share * 360;
            if (sweep > 1.2)
            {
                double gap = Math.Min(1.6, sweep * 0.15);
                var seg = new System.Windows.Shapes.Path
                {
                    Data = DonutSegment(center, rOuter, rInner, angle + gap / 2, Math.Max(0.5, sweep - gap)),
                    Fill = new SolidColorBrush(pal[i % pal.Length]),
                    ToolTip = $"{slices[i].Key}：{ScreenUsageService.FormatDuration(slices[i].Value)}（{share * 100:0.#}%）",
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                _chartCanvas.Children.Add(seg);
            }
            angle += sweep;
        }

        // 中心文字
        var t1 = new TextBlock { Text = ScreenUsageService.FormatDuration(total).Replace(" ", ""), FontSize = 16, FontWeight = FontWeights.Bold, Foreground = UiKit.Fore(theme) };
        t1.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(t1, center.X - t1.DesiredSize.Width / 2);
        Canvas.SetTop(t1, center.Y - 20);
        _chartCanvas.Children.Add(t1);
        var t2 = new TextBlock { Text = u.PeriodLabel + "总计", FontSize = 10.5, Foreground = UiKit.Mute(theme) };
        t2.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(t2, center.X - t2.DesiredSize.Width / 2);
        Canvas.SetTop(t2, center.Y + 3);
        _chartCanvas.Children.Add(t2);

        // 右侧图例（前 6 名 + 其余）：按实际像素宽度省略，英文与 Steam 游戏名都能看全
        double y = 22;
        for (int i = 0; i < slices.Count && i < 6; i++)
        {
            double share = slices[i].Value / total;
            var dot = new Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(pal[i % pal.Length]) };
            Canvas.SetLeft(dot, 206); Canvas.SetTop(dot, y + 5);
            _chartCanvas.Children.Add(dot);
            string label = slices[i].Key.Replace("Steam · ", "Steam·").Trim();
            var nameTb = new TextBlock
            {
                Text = label, Width = 150, FontSize = 11.5,
                Foreground = UiKit.Fore(theme), TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = slices[i].Key
            };
            Canvas.SetLeft(nameTb, 221); Canvas.SetTop(nameTb, y);
            _chartCanvas.Children.Add(nameTb);
            AddCanvasText(376, y, $"{share * 100:0}%", 11.5, new SolidColorBrush(pal[i % pal.Length]), FontWeights.SemiBold);
            y += 27;
        }
        if (slices.Count > 6)
        {
            AddCanvasText(221, y, $"其余 {slices.Count - 6} 类合计", 10.5, UiKit.Mute(theme));
            AddCanvasText(376, y, $"{slices.Skip(6).Sum(x => x.Value) / total * 100:0}%", 11, UiKit.Mute(theme));
        }
        _txtChartHint.Text = "外圈色环 = 各活动类型占比（悬停色块看具体时长）；右列可对照你的时间主要花在哪儿。";
    }

    private void DrawHourlyCurve(UsageSummary u, Color accent, ThemeSnapshot theme)
    {
        double[] hrs = ScreenUsageService.SumHourly(u);
        const double left = 30, right = 432, top = 18, bottom = 184;
        double maxV = Math.Max(600, hrs.Max());

        // 网格线
        for (int g = 0; g <= 3; g++)
        {
            double y = top + (bottom - top) * g / 3.0;
            var line = new Line { X1 = left, X2 = right, Y1 = y, Y2 = y, Stroke = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)), StrokeThickness = 1 };
            _chartCanvas.Children.Add(line);
        }

        var pts = new List<Point>();
        for (int h = 0; h < 24; h++)
        {
            double x = left + (right - left) * h / 23.0;
            double y = bottom - (bottom - top) * (hrs[h] / maxV) * 0.95;
            pts.Add(new Point(x, y));
        }

        // 平滑面积填充
        var areaGeom = new PathGeometry();
        var fig = new PathFigure { StartPoint = new Point(pts[0].X, bottom), IsClosed = true };
        fig.Segments.Add(new LineSegment(pts[0], true));
        AddSmoothSegments(fig, pts);
        fig.Segments.Add(new LineSegment(new Point(pts.Last().X, bottom), true));
        areaGeom.Figures.Add(fig);
        var areaPath = new System.Windows.Shapes.Path
        {
            Data = areaGeom,
            Fill = new LinearGradientBrush(Color.FromArgb(150, accent.R, accent.G, accent.B), Color.FromArgb(8, accent.R, accent.G, accent.B), 90)
        };
        _chartCanvas.Children.Add(areaPath);

        var lineGeom = new PathGeometry();
        var lfig = new PathFigure { StartPoint = pts[0], IsClosed = false };
        AddSmoothSegments(lfig, pts);
        lineGeom.Figures.Add(lfig);
        _chartCanvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = lineGeom,
            Stroke = new SolidColorBrush(accent),
            StrokeThickness = 2.6,
            StrokeLineJoin = PenLineJoin.Round
        });

        // 峰值点标注
        int peakH = Array.IndexOf(hrs, hrs.Max());
        var peakDot = new Ellipse { Width = 8, Height = 8, Fill = Brushes.White, Stroke = new SolidColorBrush(accent), StrokeThickness = 2 };
        Canvas.SetLeft(peakDot, pts[peakH].X - 4); Canvas.SetTop(peakDot, pts[peakH].Y - 4);
        _chartCanvas.Children.Add(peakDot);
        if (hrs[peakH] > 0)
            AddCanvasText(Math.Clamp(pts[peakH].X - 34, 30, 340), pts[peakH].Y - 24, $"峰值 {peakH}:00", 10.5, new SolidColorBrush(accent), FontWeights.SemiBold);

        for (int h = 0; h < 24; h += 4)
            AddCanvasText(left + (right - left) * h / 23.0 - 8, bottom + 7, $"{h}时", 10, UiKit.Mute(theme));
    }

    private static void AddSmoothSegments(PathFigure fig, List<Point> pts)
    {
        for (int i = 0; i < pts.Count - 1; i++)
        {
            Point p0 = i > 0 ? pts[i - 1] : pts[i];
            Point p1 = pts[i], p2 = pts[i + 1], p3 = i + 2 < pts.Count ? pts[i + 2] : pts[i + 1];
            Point c1 = new Point(p1.X + (p2.X - p0.X) / 6.0, p1.Y + (p2.Y - p0.Y) / 6.0);
            Point c2 = new Point(p2.X - (p3.X - p1.X) / 6.0, p2.Y - (p3.Y - p1.Y) / 6.0);
            fig.Segments.Add(new BezierSegment(c1, c2, p2, true));
        }
    }

    private void DrawHeatFan(UsageSummary u, Color[] pal, ThemeSnapshot theme)
    {
        // 极坐标热力色扇：每一环是一天（越靠外越新，最外环是今天/最近一天），每一小扇是 1 小时（12 点方向起顺时针）
        var days = u.Days.OrderBy(d => d.Key, StringComparer.Ordinal).TakeLast(28).ToList();
        var center = new Point(104, 106);
        double innerR = 26, maxOuterR = 98;
        Color baseHeat = pal[0];

        // 背景淡环
        var ringBg = new Ellipse { Width = maxOuterR * 2, Height = maxOuterR * 2, Fill = new SolidColorBrush(Color.FromArgb(16, 255, 255, 255)), Stroke = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), StrokeThickness = 1 };
        Canvas.SetLeft(ringBg, center.X - maxOuterR); Canvas.SetTop(ringBg, center.Y - maxOuterR);
        _chartCanvas.Children.Add(ringBg);

        int dayCount = Math.Max(1, days.Count);
        double pitch = (maxOuterR - innerR) / dayCount;
        double thickness = Math.Max(2.2, pitch * 0.72);

        double maxCell = 1;
        foreach (var kv in days)
            if (kv.Value.HourlySeconds != null)
                maxCell = Math.Max(maxCell, kv.Value.HourlySeconds.Count == 24 ? kv.Value.HourlySeconds.Max() : 1);

        if (days.Count == 0)
        {
            AddCanvasText(62, 99, "暂无记录", 11, UiKit.Sub(theme));
        }
        else
        {
            for (int d = 0; d < days.Count; d++)
            {
                double r0 = innerR + d * pitch;
                double r1 = r0 + thickness;
                var hrs = days[d].Value.HourlySeconds;
                string dateStr = days[d].Key.Length >= 10 ? days[d].Key.Substring(5).Replace('-', '/') : days[d].Key;
                for (int h = 0; h < 24; h++)
                {
                    double sec = hrs != null && h < hrs.Count ? hrs[h] : 0;
                    double intensity = Math.Clamp(sec / Math.Max(1, Math.Min(maxCell, 3600)), 0, 1);
                    Color c = intensity < 0.01
                        ? Color.FromArgb(20, 255, 255, 255)
                        : UiKit.UiMix(baseHeat, Colors.White, intensity * 0.28);
                    byte alpha = (byte)(intensity < 0.01 ? 20 : Math.Clamp((int)(45 + intensity * 210), 45, 255));
                    var seg = new System.Windows.Shapes.Path
                    {
                        Data = DonutSegment(center, r1, r0, -90 + h * 15 + 1.2, 12.6),
                        Fill = intensity < 0.01 ? new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255)) : new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)),
                        ToolTip = $"{dateStr} · {h}:00–{h + 1}:00 活跃 {sec / 60.0:0} 分钟"
                    };
                    _chartCanvas.Children.Add(seg);
                }
            }
        }

        // 内圈标签
        AddCanvasText(74, 101, days.Count > 0 ? $"{days.Count}天" : "0天", 12, UiKit.Fore(theme), FontWeights.SemiBold);
        // 刻度
        AddCanvasText(center.X - 10, 4, "0时", 9.5, UiKit.Mute(theme));
        AddCanvasText(center.X - 9, 200, "12时", 9.5, UiKit.Mute(theme));
        AddCanvasText(206, center.Y - 6, "6时", 9.5, UiKit.Mute(theme));
        AddCanvasText(2, center.Y - 6, "18时", 9.5, UiKit.Mute(theme));

        // 右侧色阶说明 + 近 7 天峰值
        AddCanvasText(236, 22, "每一环 = 一天（外圈最新）", 11, UiKit.Fore(theme), FontWeights.SemiBold);
        AddCanvasText(236, 41, "每一扇 = 1 小时（越亮越忙）", 10.5, UiKit.Sub(theme));
        for (int i = 0; i < 5; i++)
        {
            var sq = new Rectangle { Width = 18, Height = 10, RadiusX = 3, RadiusY = 3, Fill = new SolidColorBrush(Color.FromArgb((byte)(40 + i * 52), baseHeat.R, baseHeat.G, baseHeat.B)), Margin = new Thickness(0) };
            Canvas.SetLeft(sq, 236 + i * 23); Canvas.SetTop(sq, 65);
            _chartCanvas.Children.Add(sq);
        }
        AddCanvasText(236, 80, "空闲/离屏", 9.5, UiKit.Mute(theme));
        AddCanvasText(332, 80, "高强度活跃", 9.5, UiKit.Mute(theme));

        // 深夜时段高亮提示
        int lateMinutes = 0;
        foreach (var kv in days)
            if (kv.Value.HourlySeconds != null && kv.Value.HourlySeconds.Count == 24)
                for (int h = 23; h <= 23; h++) lateMinutes += (int)(kv.Value.HourlySeconds[h] / 60);

        _txtChartHint.Text = days.Count > 1
            ? $"共展示最近 {days.Count} 个活跃日。最外圈是最近一天，鼠标移到扇叶上可查看那一天那一小时具体活跃多少分钟；横排角度对应 0–24 点，方便看自己的「生物钟」与夜间使用。"
            : "今天的小时热力扇：鼠标悬停在扇叶上，就能看到对应小时活跃了多少分钟。多积累几天后会变成一圈圈时间年轮。";
        DrawTopCategoriesText(u, theme);
        _ = lateMinutes;
    }

    private void DrawBars(UsageSummary u, Color[] pal, ThemeSnapshot theme)
    {
        var top = GetChartSlices(u, GetSettings()).Take(6).ToList();
        if (top.Count == 0)
        {
            AddCanvasText(20, 90, "还没有应用排行数据，先用一会儿电脑吧～", 11.5, UiKit.Sub(theme));
            return;
        }
        double maxVal = top.Max(x => x.Value);
        double y = 10;
        for (int i = 0; i < top.Count; i++)
        {
            double share = top[i].Value / Math.Max(1, u.TotalSeconds);
            var nameTb = new TextBlock
            {
                Text = top[i].Key.Replace("Steam · ", "Steam·"), Width = 134, FontSize = 11,
                Foreground = UiKit.Fore(theme), TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = top[i].Key
            };
            Canvas.SetLeft(nameTb, 4); Canvas.SetTop(nameTb, y + 3);
            _chartCanvas.Children.Add(nameTb);
            // 背景轨道（与名称、时长、占比互不重叠的独立分区）
            var track = new Border { Width = 168, Height = 16, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)) };
            Canvas.SetLeft(track, 144); Canvas.SetTop(track, y + 1);
            _chartCanvas.Children.Add(track);
            var bar = new Border { Width = Math.Max(10, 168 * top[i].Value / maxVal), Height = 16, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(pal[i % pal.Length]), HorizontalAlignment = HorizontalAlignment.Left };
            Canvas.SetLeft(bar, 144); Canvas.SetTop(bar, y + 1);
            bar.ToolTip = $"{top[i].Key}：{ScreenUsageService.FormatDuration(top[i].Value)}（占全部活跃 {share * 100:0.#}%）";
            _chartCanvas.Children.Add(bar);

            AddCanvasText(318, y + 3, ScreenUsageService.FormatDuration(top[i].Value).Replace("小时", "h").Replace("分钟", "m"), 10.5, UiKit.Fore(theme));
            AddCanvasText(398, y + 3, $"{share * 100:0}%", 10.5, UiKit.Mute(theme));
            y += 31.5;
        }
        _txtChartHint.Text = GetSettings().UsageGranularity == "detail"
            ? "按细分内容排行：直观看到哔哩哔哩、腾讯视频、豆包、Steam 里哪款游戏各花了多少时间。"
            : "按应用大类排行：把浏览器、音乐、游戏等同类合并看总量。";
    }

    private void DrawTopCategoriesText(UsageSummary u, ThemeSnapshot theme)
    {
        var pal = PaletteColors(GetSettings(), theme);
        double total = Math.Max(1, u.TotalSeconds);
        var wrap = new WrapPanel();
        for (int i = 0; i < u.Categories.Count && i < 5; i++)
        {
            var item = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 2, 6, 2)
            };
            var st = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(pal[i % pal.Length]), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
            st.Children.Add(dot);
            st.Children.Add(UiKit.Text($"{u.Categories[i].Key} {u.Categories[i].Value / total * 100:0}%", 10.5, UiKit.Sub(theme)));
            item.Child = st;
            wrap.Children.Add(item);
        }
        _catLegendPanel.Children.Add(wrap);
    }

    private void AddCanvasText(double x, double y, string text, double size, Brush fg, FontWeight? fw = null)
    {
        var tb = new TextBlock { Text = text, FontSize = size, Foreground = fg, FontWeight = fw ?? FontWeights.Normal };
        Canvas.SetLeft(tb, x); Canvas.SetTop(tb, y);
        _chartCanvas.Children.Add(tb);
    }

    private static Point Polar(Point c, double r, double deg)
    {
        double rad = deg * Math.PI / 180.0;
        return new Point(c.X + r * Math.Cos(rad), c.Y + r * Math.Sin(rad));
    }

    private static Geometry DonutSegment(Point c, double rOuter, double rInner, double startDeg, double sweepDeg)
    {
        if (sweepDeg <= 0.05) return Geometry.Empty;
        if (sweepDeg >= 359.8) sweepDeg = 359.8;
        var fig = new PathFigure { IsClosed = true, StartPoint = Polar(c, rOuter, startDeg) };
        fig.Segments.Add(new ArcSegment(Polar(c, rOuter, startDeg + sweepDeg), new Size(rOuter, rOuter), 0, sweepDeg > 180, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(Polar(c, rInner, startDeg + sweepDeg), true));
        fig.Segments.Add(new ArcSegment(Polar(c, rInner, startDeg), new Size(rInner, rInner), 0, sweepDeg > 180, SweepDirection.Counterclockwise, true));
        return new PathGeometry(new[] { fig });
    }

    // ================= 画像 =================
    private void LoadLocalProfile()
    {
        if (_profileLoading) return;
        var u = GetSummary();
        var p = ScreenUsageService.BuildLocalProfile(u);
        _lastAiProfileText = "";
        _txtProfileTitle.Text = p.Title;
        _txtProfileBody.Text = p.Text;
        RenderProfileTags(p.Tags);
    }

    private void RefreshProfileCardDefault()
    {
        if (_profileLoading || !string.IsNullOrEmpty(_lastAiProfileText))
        {
            if (!string.IsNullOrEmpty(_lastAiProfileText)) RenderProfileTags(new List<string> { "AI 生成" });
            return;
        }
        LoadLocalProfile();
    }

    private void RenderProfileTags(List<string> tags)
    {
        _profileTags.Children.Clear();
        var theme = GetTheme();
        foreach (var t in tags.Take(4))
        {
            var chip = new Border
            {
                Background = new SolidColorBrush(theme.AccentSoft),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 6, 4)
            };
            chip.Child = UiKit.Text(t, 10.5, new SolidColorBrush(theme.Accent), FontWeights.SemiBold);
            _profileTags.Children.Add(chip);
        }
    }

    private async Task RunApiProfileAsync()
    {
        if (_profileLoading) return;
        var s = GetSettings();
        if (string.IsNullOrWhiteSpace(s.UsageApiKey))
        {
            _txtProfileBody.Text = "还没配置 API Key。日常看本地免 Key 画像已经够用（不花一分钱）；想试 AI 深度画像，点右下角「预算/单价」旁边的设置或「更多设置」填入 Key 后再来。";
            OpenSettingsRequested?.Invoke("usage");
            return;
        }
        _profileLoading = true;
        _btnApiProfile.IsEnabled = false;
        _txtProfileTitle.Text = "AI 正在整理你的周期画像…";
        _txtProfileBody.Text = "只发送匿名聚合时长与应用分类统计（不含窗口标题、网址或聊天内容）。若超过每日 Token 预算会先弹窗问你。";
        try
        {
            var u = GetSummary();
            string text = await ScreenUsageService.BuildApiProfileAsync(s, u);
            _lastAiProfileText = text;
            _txtProfileTitle.Text = "AI 周期画像";
            _txtProfileBody.Text = text;
            RenderProfileTags(new List<string> { "AI 生成", "已记入 Token 账本" });
        }
        catch (OperationCanceledException ex)
        {
            _txtProfileBody.Text = ex.Message + "\n\n" + ScreenUsageService.BuildLocalProfile(GetSummary()).Text;
            _txtProfileTitle.Text = ScreenUsageService.BuildLocalProfile(GetSummary()).Title;
            RenderProfileTags(ScreenUsageService.BuildLocalProfile(GetSummary()).Tags);
        }
        catch (Exception ex)
        {
            _txtProfileTitle.Text = "AI 画像暂时没成功（未产生有效回复）";
            _txtProfileBody.Text = ex.Message.Length > 160 ? ex.Message.Substring(0, 160) : ex.Message;
        }
        finally
        {
            _profileLoading = false;
            _btnApiProfile.IsEnabled = true;
        }
    }

    // ================= Token 卡片 =================
    private void RefreshTokenCard()
    {
        if (!_built) return;
        var theme = GetTheme(); var s = GetSettings();
        var sum = TokenLedgerService.Shared.BuildSummary();
        string cost = s.TokenPricePerMillion > 0 ? $" · 今日约 ¥{(sum.TodayTokens * s.TokenPricePerMillion / 1_000_000.0):0.###}" : "";
        _txtTokenSummary.Text = $"今日 {TokenLedgerService.FormatTokens(sum.TodayTokens)}（{sum.TodayCalls} 次）  ·  本周 {TokenLedgerService.FormatTokens(sum.WeekTokens)}  ·  本月 {TokenLedgerService.FormatTokens(sum.MonthTokens)}{cost}";
        _txtTokenLast.Text = sum.LastTokens > 0
            ? $"最近自动记账：{sum.LastSource} {(sum.LastEstimated ? "约 " : "+")}{sum.LastTokens:N0} tokens ✓ 已自动入账"
            : "最近一笔：暂无消耗记录（本地免 Key 功能不花 Token）";

        // 7 日迷你柱图
        _tokenMiniCanvas.Children.Clear();
        long maxV = Math.Max(1000, sum.Last7Days.Max(x => x.Value));
        double colW = 444 / 7.0;
        for (int i = 0; i < sum.Last7Days.Count; i++)
        {
            double v = sum.Last7Days[i].Value;
            double h = v <= 0 ? 3 : Math.Max(4, 40 * v / maxV);
            var bar = new Border
            {
                Width = 28,
                Height = h,
                CornerRadius = new CornerRadius(5),
                Background = i == 6 ? new SolidColorBrush(theme.Accent) : new SolidColorBrush(Color.FromArgb(75, theme.Accent.R, theme.Accent.G, theme.Accent.B)),
                ToolTip = $"{sum.Last7Days[i].Key}：{v:N0} tokens"
            };
            Canvas.SetLeft(bar, colW * i + (colW - 28) / 2 - 8);
            Canvas.SetTop(bar, 42 - h);
            _tokenMiniCanvas.Children.Add(bar);
            var lbl = new TextBlock { Text = sum.Last7Days[i].Key, FontSize = 9.5, Foreground = UiKit.Mute(theme) };
            Canvas.SetLeft(lbl, colW * i + 4);
            Canvas.SetTop(lbl, 45);
            _tokenMiniCanvas.Children.Add(lbl);
        }

        _tokenRecentPanel.Children.Clear();
        foreach (var r in sum.Recent.Take(4))
        {
            string modelShort = string.IsNullOrWhiteSpace(r.Model) ? "" : $" · {r.Model}";
            string line = $"{r.Time:MM-dd HH:mm} · {r.Source}{modelShort}  →  {r.TotalTokens:N0} tokens" + (r.Estimated ? "（字数估算）" : "（自动）");
            var rtb = UiKit.Text(line, 10.5, UiKit.Sub(theme)); rtb.Margin = new Thickness(0, 1, 0, 1); rtb.TextTrimming = TextTrimming.CharacterEllipsis; rtb.ToolTip = line; _tokenRecentPanel.Children.Add(rtb);
        }
    }

    private void ToggleManualPanel()
    {
        bool open = _manualPanel.Visibility != Visibility.Visible;
        _manualPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (open && string.IsNullOrWhiteSpace(_manualTokens.Text)) _manualTokens.Text = "2000";
        HeightDirty?.Invoke();
    }

    private void AddManualToken()
    {
        if (!long.TryParse(_manualTokens.Text.Trim(), out long tokens) || tokens <= 0 || tokens > 2_000_000_000)
        {
            _txtTokenLast.Text = "请输入一个有效正整数 Token 数（例如 2500）";
            return;
        }
        string cat = string.IsNullOrWhiteSpace(_manualCat.Text) ? "手动记录" : _manualCat.Text.Trim();
        TokenLedgerService.Shared.RecordManual(tokens, cat, "用户在屏幕面板手动记一笔");
        _manualTokens.Text = "";
        _manualPanel.Visibility = Visibility.Collapsed;
        RefreshTokenCard();
        HeightDirty?.Invoke();
    }

    // ================= 粒度、DIY 面板与明细榜 =================
    private List<KeyValuePair<string, double>> GetChartSlices(UsageSummary u, AppSettings s)
    {
        if (s.UsageGranularity == "category") return u.Categories.ToList();
        // 细粒度：合并前 8 名，剩余合并为「其余细分」
        var list = new List<KeyValuePair<string, double>>();
        var top = u.Apps.Take(8).ToList();
        list.AddRange(top);
        if (u.Apps.Count > 8)
            list.Add(new KeyValuePair<string, double>($"其余 {u.Apps.Count - 8} 项合计", u.Apps.Skip(8).Sum(x => x.Value)));
        return list;
    }

    private static bool IsModuleVisible(AppSettings s, string key) => key switch
    {
        "hero" => s.UsageShowHero,
        "chart" => s.UsageShowChart,
        "subapps" => s.UsageShowSubApps,
        "diy" => s.UsageShowDiy,
        "profile" => s.UsageShowProfile,
        "token" => s.UsageShowToken,
        _ => true
    };

    private static void SetModuleVisible(AppSettings s, string key, bool val)
    {
        switch (key)
        {
            case "hero": s.UsageShowHero = val; break;
            case "chart": s.UsageShowChart = val; break;
            case "subapps": s.UsageShowSubApps = val; break;
            case "diy": s.UsageShowDiy = val; break;
            case "profile": s.UsageShowProfile = val; break;
            case "token": s.UsageShowToken = val; break;
        }
    }

    private void ApplyCardOrderAndVisibility()
    {
        var s = GetSettings();
        if (_root == null) return;
        var map = new Dictionary<string, UIElement>
        {
            ["hero"] = _heroCard,
            ["chart"] = _chartCard,
            ["subapps"] = _subAppsCard,
            ["diy"] = _diyCard,
            ["profile"] = _profileCard,
            ["token"] = _tokenCard
        };
        var keys = (s.UsageCardOrder ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(k => k.Trim()).ToList();
        foreach (var def in new[] { "hero", "chart", "subapps", "diy", "profile", "token" })
            if (!keys.Contains(def)) keys.Add(def);

        _heroCard.Visibility = s.UsageShowHero ? Visibility.Visible : Visibility.Collapsed;
        // 顶部周期 chips 行保留：确保它始终在最上方（_root.Children[0] 是 topRow）
        _chartCard.Visibility = s.UsageShowChart ? Visibility.Visible : Visibility.Collapsed;
        _subAppsCard.Visibility = s.UsageShowSubApps ? Visibility.Visible : Visibility.Collapsed;
        _diyCard.Visibility = s.UsageShowDiy ? Visibility.Visible : Visibility.Collapsed;
        _profileCard.Visibility = s.UsageShowProfile ? Visibility.Visible : Visibility.Collapsed;
        _tokenCard.Visibility = s.UsageShowToken ? Visibility.Visible : Visibility.Collapsed;

        var desired = new List<UIElement>();
        if (_root.Children.Count > 0) desired.Add(_root.Children[0]); // 周期切换行固定在顶部
        foreach (var k in keys)
            if (map.TryGetValue(k, out var el) && !desired.Contains(el)) desired.Add(el);

        bool same = desired.Count == _root.Children.Count;
        if (same)
            for (int i = 0; i < desired.Count; i++)
                if (!ReferenceEquals(_root.Children[i], desired[i])) { same = false; break; }
        if (same) return;

        _root.Children.Clear();
        foreach (var el in desired) _root.Children.Add(el);
    }

    private void RenderSubAppsList()
    {
        if (_subAppsListPanel == null) return;
        var theme = GetTheme(); var s = GetSettings();
        _subAppsListPanel.Children.Clear();
        UsageSummary u;
        try { u = GetSummary(); } catch { return; }

        var top = u.Apps.Where(x => x.Value >= 1).Take(8).ToList();
        if (top.Count == 0)
        {
            _subAppsListPanel.Children.Add(UiKit.Text("先用一会儿电脑（或开个网页/B站），这里会自动长出具体软件与内容的时长排行～", 11, UiKit.Mute(theme)));
            return;
        }
        var pal = PaletteColors(s, theme);
        double maxV = Math.Max(1, top.Max(x => x.Value));
        double total = Math.Max(1, u.TotalSeconds);

        for (int i = 0; i < top.Count; i++)
        {
            var kv = top[i];
            var rowBorder = new Border { Margin = new Thickness(0, 0, 0, 6) };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24, GridUnitType.Pixel) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badge = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(7),
                Background = UiKit.Alpha(pal[i % pal.Length], 0.24),
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0)
            };
            badge.Child = new TextBlock { Text = (i + 1).ToString(), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(pal[i % pal.Length]), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(badge);

            var mid = new StackPanel();
            var nm = UiKit.Text(kv.Key, 11.5, UiKit.Fore(theme), FontWeights.Medium);
            nm.TextTrimming = TextTrimming.CharacterEllipsis;
            mid.Children.Add(nm);
            var track = new Border { Height = 5, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)), Margin = new Thickness(0, 4, 8, 0) };
            var barGrid = new Grid();
            var fill = new Border
            {
                Height = 5, CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(pal[i % pal.Length]),
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = new ScaleTransform(Math.Clamp(kv.Value / maxV, 0.02, 1.0), 1)
            };
            barGrid.Children.Add(fill);
            track.Child = barGrid;
            mid.Children.Add(track);
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);

            var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(UiKit.Text(ScreenUsageService.FormatDuration(kv.Value), 11, UiKit.Fore(theme), FontWeights.SemiBold));
            right.Children.Add(UiKit.Text($"{kv.Value / total * 100:0.#}% 占比", 9.5, UiKit.Mute(theme)));
            Grid.SetColumn(right, 2);
            g.Children.Add(right);

            rowBorder.Child = g;
            rowBorder.ToolTip = $"{kv.Key}：{ScreenUsageService.FormatDuration(kv.Value)}（占本周期活跃 {kv.Value / total * 100:0.0}%）";
            _subAppsListPanel.Children.Add(rowBorder);
        }
        HeightDirty?.Invoke();
    }

    private void Granularity_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string tag) return;
        var s = GetSettings();
        s.UsageGranularity = tag;
        foreach (var gb in _granularityBtns) UiKit.StyleChip(gb, (string)gb.Tag == tag, GetTheme(), s);
        s.UsagePresetLayout = s.UsagePresetLayout; // 粒度独立记忆
        DrawChart();
        RefreshUsageNumbers();
        RenderSubAppsList();
        try { SaveSettings?.Invoke(); } catch { }
    }

    private void ModuleToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string key) return;
        var s = GetSettings();
        // 至少保留一个可视化主体：如果关掉最后一个模块，允许但提示用户可用一键布局恢复（保持极简自由）
        bool next = !IsModuleVisible(s, key);
        SetModuleVisible(s, key, next);
        s.UsagePresetLayout = "custom";
        foreach (var mb in _moduleToggleBtns) UiKit.StyleChip(mb, IsModuleVisible(s, (string)mb.Tag), GetTheme(), s);
        foreach (var pb in _presetLayoutBtns) UiKit.StyleChip(pb, false, GetTheme(), s);
        ApplyCardOrderAndVisibility();
        try { SaveSettings?.Invoke(); } catch { }
        HeightDirty?.Invoke();
    }

    private void PresetLayout_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string preset) return;
        var s = GetSettings();
        switch (preset)
        {
            case "minimal":
                // 极简数据：只看时长总览 + 可视化图表，其余折叠起来，一屏清爽
                s.UsageShowHero = true; s.UsageShowChart = true; s.UsageShowSubApps = false;
                s.UsageShowDiy = false; s.UsageShowProfile = false; s.UsageShowToken = false;
                s.UsageCardOrder = "hero,chart,subapps,diy,profile,token";
                s.UsageDefaultChart = "ring";
                s.UsageGranularity = "detail";
                break;
            case "review":
                // 深度复盘：画像与 Token 放前面，具体明细紧跟其后
                s.UsageShowHero = true; s.UsageShowChart = true; s.UsageShowSubApps = true;
                s.UsageShowDiy = true; s.UsageShowProfile = true; s.UsageShowToken = true;
                s.UsageCardOrder = "hero,profile,subapps,chart,token,diy";
                s.UsageGranularity = "detail";
                break;
            default:
                s.UsageShowHero = true; s.UsageShowChart = true; s.UsageShowSubApps = true;
                s.UsageShowDiy = true; s.UsageShowProfile = true; s.UsageShowToken = true;
                s.UsageCardOrder = "hero,chart,subapps,diy,profile,token";
                s.UsageDefaultChart = "ring";
                s.UsageGranularity = "detail";
                break;
        }
        s.UsagePresetLayout = preset;
        RefreshAll();
        try { SaveSettings?.Invoke(); } catch { }
    }

    private void MoveModuleUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string key) return;
        var s = GetSettings();
        var keys = (s.UsageCardOrder ?? "hero,chart,subapps,diy,profile,token").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(k => k.Trim()).ToList();
        foreach (var def in new[] { "hero", "chart", "subapps", "diy", "profile", "token" })
            if (!keys.Contains(def)) keys.Add(def);
        int idx = keys.IndexOf(key);
        if (idx > 0)
        {
            keys.RemoveAt(idx);
            keys.Insert(idx - 1, key);
            s.UsageCardOrder = string.Join(",", keys);
            s.UsagePresetLayout = "custom";
            ApplyCardOrderAndVisibility();
            foreach (var pb in _presetLayoutBtns) UiKit.StyleChip(pb, false, GetTheme(), s);
            try { SaveSettings?.Invoke(); } catch { }
        }
    }

    // ================= 事件 =================
    private void Period_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string tag) { _period = tag; RefreshUsageNumbers(); DrawChart(); LoadLocalProfile(); foreach (var pb in _periodBtns) UiKit.StyleChip(pb, (string)pb.Tag == _period, GetTheme(), GetSettings()); }
    }

    private void Chart_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string tag)
        {
            GetSettings().UsageDefaultChart = tag;
            _chart = tag;
            foreach (var cb in _chartBtns) UiKit.StyleChip(cb, (string)cb.Tag == tag, GetTheme(), GetSettings());
            DrawChart();
            try { SaveSettings?.Invoke(); } catch { }
        }
    }

    private void Palette_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string tag)
        {
            GetSettings().UsagePalette = tag;
            foreach (var pb in _paletteBtns) UiKit.StyleChip(pb, (string)pb.Tag == tag, GetTheme(), GetSettings());
            DrawChart();
            try { SaveSettings?.Invoke(); } catch { }
        }
    }

    private void Goal_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is double h)
        {
            GetSettings().UsageDailyGoalHours = h;
            foreach (var gb in _goalBtns) UiKit.StyleChip(gb, Math.Abs((double)gb.Tag - h) < 0.1, GetTheme(), GetSettings());
            RefreshUsageNumbers();
            try { SaveSettings?.Invoke(); } catch { }
        }
    }

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string tag)
        {
            GetSettings().DetailHomeTab = tag;
            foreach (var hb in _homeBtns) UiKit.StyleChip(hb, (string)hb.Tag == tag, GetTheme(), GetSettings());
            try { SaveSettings?.Invoke(); } catch { }
        }
    }
}
