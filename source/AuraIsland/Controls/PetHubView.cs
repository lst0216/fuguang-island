using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AuraIsland.Services;
using Microsoft.Win32;
using PathShape = System.Windows.Shapes.Path;
using Path = System.IO.Path;

namespace AuraIsland.Controls;

/// <summary>
/// 灵动岛内嵌小灵宠面板：内置萌宠 + 自定义图片 DIY 头像 + 可爱动作 + 养成 + 免 Key / 可选 API 对话。
/// 仅当「灵宠」tab 在展开的详情页可见时才跑动画帧定时器；收起/切走立即停止。
/// </summary>
public class PetHubView : UserControl
{
    public Func<AppSettings> GetSettings { get; set; } = null!;
    public Func<ThemeSnapshot> GetTheme { get; set; } = null!;
    public Func<WeatherData?> GetWeather { get; set; } = null!;
    public Func<string> GetCityLabel { get; set; } = () => "";
    public Action? SaveSettings { get; set; }
    public Action<string>? OpenSettingsRequested { get; set; }
    public Action? NotifyPillChanged { get; set; }
    public Action? HeightDirty { get; set; }

    public bool IsChatFocused => _input != null && _input.IsKeyboardFocused;

    private readonly DispatcherTimer _animTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private bool _tabShown;
    private bool _detailOpen = true;
    private bool _built;

    private TextBlock _txtBubble = null!, _txtLv = null!, _txtMode = null!;
    private Grid _stageViewport = null!, _spriteBox = null!;
    private Image _petSprite = null!;
    private Canvas _accCanvas = null!, _fxCanvas = null!;
    private TranslateTransform _tt = null!;
    private ScaleTransform _st = null!;
    private RotateTransform _rt = null!;
    private BitmapImage? _idleImg, _joyImg, _currentCustomImg;

    private Border[] _statFillBars = Array.Empty<Border>();
    private TextBlock[] _statVals = Array.Empty<TextBlock>();
    private Button[] _speciesBtns = Array.Empty<Button>();
    private Button[] _modeBtns = Array.Empty<Button>();
    private Button[] _persBtns = Array.Empty<Button>();
    private Button[] _accBtns = Array.Empty<Button>();
    private Button[] _sizeBtns = Array.Empty<Button>();
    private Button _btnCustomBadge = null!;
    private Button _btnPillToggle = null!;
    private TextBox _nickInput = null!, _input = null!;
    private StackPanel _chatListPanel = null!;
    private ScrollViewer _chatScroll = null!;
    private Button _btnSendChat = null!, _btnApiToggle = null!, _btnGoApiKey = null!;
    private bool _sending;

    private string _animState = "idle";
    private DateTime _actionStart = DateTime.Now, _actionUntil = DateTime.Now;
    private DateTime _animClockStart = DateTime.Now;
    private double _lastSpawn = 0;
    private readonly List<Particle> _particles = new();
    private sealed class Particle
    {
        public TextBlock Tb = new();
        public double X, Y, Vx, Vy, Born, Life;
    }

    public PetHubView()
    {
        Loaded += (_, _) => { if (!_built) Build(); UpdateStageTimer(); };
        Unloaded += (_, _) => _animTimer.Stop();
        _animTimer.Tick += AnimTick;
    }

    public void OnShown()
    {
        _tabShown = true;
        if (!_built) Build();
        ReloadPetSprites();
        RefreshDiyChips();
        RenderStats();
        RenderChatHistory();
        UpdateStageTimer();
        // 刚打开灵宠页给一个小跳欢迎（免 Key、静音）
        TriggerAction("tap", playLine: false);
    }

    public void OnHidden()
    {
        _tabShown = false;
        _animTimer.Stop();
    }

    public void SetDetailOpen(bool open)
    {
        _detailOpen = open;
        if (!open) _animTimer.Stop();
        else UpdateStageTimer();
    }

    public void DisposeTimers()
    {
        _animTimer.Stop();
        PetBrainService.Shared.Save();
    }

    public void RefreshFromSettings()
    {
        if (!_built) return;
        ReloadPetSprites();
        RefreshDiyChips();
        RenderStats();
        ApplyCardGlass();
        UpdateStageTimer();
        bool nickSynced = false;
        if (_nickInput != null) { var s = GetSettings(); if (!_nickInput.IsKeyboardFocused && _nickInput.Text != s.PetNickname) { _nickInput.Text = s.PetNickname; nickSynced = true; } }
        if (nickSynced && _txtBubble != null)
            _txtBubble.Text = $"嗨～我是「{GetSettings().PetNickname}」，点我一下或摸摸头吧！";
    }

    private void UpdateStageTimer()
    {
        bool run = _built && _tabShown && _detailOpen && IsVisible && GetSettings().PetAnimations;
        if (run)
        {
            if (!_animTimer.IsEnabled) { _animClockStart = DateTime.Now; _animTimer.Start(); }
        }
        else
        {
            _animTimer.Stop();
            if (_built)
            {
                // 静止态直接摆好居中姿势，不做任何逐帧计算
                _tt.X = 0; _tt.Y = 0;
                _st.ScaleX = GetSettings().PetScale; _st.ScaleY = GetSettings().PetScale;
                _rt.Angle = 0;
                _petSprite.Source = _idleImg ?? _currentCustomImg;
            }
        }
    }

    private void Build()
    {
        _built = true;
        var s = GetSettings();
        var root = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        Content = root;

        // ===== 舞台卡 =====
        var stageCard = UiKit.Card(20, null, new Thickness(8, 8, 8, 8));
        _stageViewport = new Grid { Height = 206, ClipToBounds = false };
        stageCard.Child = _stageViewport;
        root.Children.Add(stageCard);

        // 柔光圆晕背景
        var glow = new Ellipse
        {
            Width = 210,
            Height = 128,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
            IsHitTestVisible = false,
            Fill = new RadialGradientBrush(new GradientStopCollection
            {
                new GradientStop(UiKit.Col("#445E8CFF"), 0),
                new GradientStop(UiKit.Col("#005E8CFF"), 1)
            })
        };
        _stageViewport.Children.Add(glow);
        // 地面浅阴影
        var shadow = new Ellipse
        {
            Width = 96,
            Height = 14,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 5),
            Fill = new RadialGradientBrush(UiKit.Col("#38101520"), UiKit.Col("#00101520")),
            IsHitTestVisible = false
        };
        _stageViewport.Children.Add(shadow);

        // 气泡文本（舞台顶部独立浮层，不推挤高度）
        var bubbleBd = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(88, 20, 26, 44)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12, 12, 12, 4),
            Padding = new Thickness(10, 5, 10, 5),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6, 6, 6, 0),
            MaxWidth = 414
        };
        _txtBubble = new TextBlock
        {
            Text = $"嗨～我是「{s.PetNickname}」，点我一下或摸摸头吧！",
            FontSize = 11,
            LineHeight = 15.5,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Foreground = Brushes.White,
            MaxHeight = 34
        };
        bubbleBd.Child = _txtBubble;
        _stageViewport.Children.Add(bubbleBd);

        // 灵宠精灵（带 3 个变换通道：位移、缩放、旋转）
        _petSprite = new Image
        {
            Width = 128,
            Height = 128,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(_petSprite, BitmapScalingMode.HighQuality);

        _accCanvas = new Canvas { Width = 128, Height = 128, IsHitTestVisible = false, Background = Brushes.Transparent };

        _spriteBox = new Grid
        {
            Width = 128,
            Height = 128,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        _tt = new TranslateTransform(0, 0);
        _st = new ScaleTransform(1, 1);
        _rt = new RotateTransform(0);
        var tg = new TransformGroup();
        tg.Children.Add(_tt); tg.Children.Add(_st); tg.Children.Add(_rt);
        _spriteBox.RenderTransform = tg;
        _spriteBox.Children.Add(_petSprite);
        _spriteBox.Children.Add(_accCanvas);

        var tapBtn = new Button
        {
            Width = 132,
            Height = 128,
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 10),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            ToolTip = "点我互动一下～",
            Content = _spriteBox,
            Template = MakeTransparentBtnTemplate()
        };
        tapBtn.Click += (_, _) => TriggerAction("tap", true);
        _stageViewport.Children.Add(tapBtn);

        // 浮动粒子层
        _fxCanvas = new Canvas { IsHitTestVisible = false, Width = 444, Height = 206, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch };
        _stageViewport.Children.Add(_fxCanvas);

        _txtLv = UiKit.Text("Lv 1", 10.5, Brushes.White, FontWeights.SemiBold);
        var lvBd = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(110, 92, 108, 255)),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(10, 0, 0, 8)
        };
        lvBd.Child = _txtLv;
        _stageViewport.Children.Add(lvBd);

        // ===== 养成数值条 =====
        var statCard = UiKit.Card(16, new Thickness(0, 8, 0, 8), new Thickness(12, 8, 12, 8));
        var statRow = new Grid();
        string[] names = { "心情", "饱食", "亲密", "精力" };
        _statFillBars = new Border[4];
        _statVals = new TextBlock[4];
        for (int i = 0; i < 4; i++)
        {
            statRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var col = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 12, 0, 0, 0) };
            var hd = new StackPanel { Orientation = Orientation.Horizontal };
            var lbl = UiKit.Text(names[i], 10.5, UiKit.Sub(GetTheme()));
            hd.Children.Add(lbl);
            _statVals[i] = UiKit.Text("80", 10.5, UiKit.Fore(GetTheme()), FontWeights.SemiBold);
            _statVals[i].Margin = new Thickness(6, 0, 0, 0);
            _statVals[i].VerticalAlignment = VerticalAlignment.Center;
            hd.Children.Add(_statVals[i]);
            col.Children.Add(hd);
            var track = new Border { Height = 5, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), Margin = new Thickness(0, 4, 0, 0) };
            var gridTrack = new Grid();
            var fill = new Border
            {
                Height = 5, CornerRadius = new CornerRadius(3),
                Background = new SolidColorBrush(GetTheme().Accent),
                RenderTransformOrigin = new Point(0, 0.5),
                RenderTransform = new ScaleTransform(1, 1)
            };
            gridTrack.Children.Add(fill);
            track.Child = gridTrack;
            _statFillBars[i] = fill;
            col.Children.Add(track);
            Grid.SetColumn(col, i);
            statRow.Children.Add(col);
        }
        statCard.Child = statRow;
        root.Children.Add(statCard);

        // ===== 互动按钮卡 =====
        var actCard = UiKit.Card(18, new Thickness(0, 0, 0, 8), new Thickness(12, 10, 12, 8));
        var actStack = new StackPanel();
        var actWrap = new WrapPanel();
        (string label, string key)[] acts =
        {
            ("摸头", "rub"), ("投喂", "feed"), ("逗玩", "play"),
            ("跳舞", "dance"), ("转圈", "spin"), ("睡觉", "sleep")
        };
        foreach (var (label, key) in acts)
        {
            string k = key;
            var b = UiKit.ActionButton(label, () => TriggerAction(k, true), key is "rub" or "dance", GetTheme().Accent);
            b.MinWidth = 60;
            actWrap.Children.Add(b);
        }
        actStack.Children.Add(actWrap);
        actCard.Child = actStack;
        root.Children.Add(actCard);

        // ===== DIY / 角色切换卡 =====
        var diyCard = UiKit.Card(19);
        var diyStack = new StackPanel();
        diyCard.Child = diyStack;
        diyStack.Children.Add(SecTitle("角色与 DIY 头像"));

        var spWrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
        _speciesBtns = PetImageService.BuiltInSpecies.Select(sp =>
        {
            string k = sp.Key;
            string shortName = sp.Key switch { "cat" => "奶油橘猫", "blue" => "蓝色圆宝", "shiba" => "柴犬团子", "bunny" => "草莓兔", "panda" => "小熊猫", _ => "企鹅嘟嘟" };
            var b = UiKit.Chip(shortName, k, Species_Click);
            b.Padding = new Thickness(9, 4, 9, 4);
            b.FontSize = 11;
            return b;
        }).ToArray();
        foreach (var b in _speciesBtns) spWrap.Children.Add(b);
        diyStack.Children.Add(spWrap);

        // 自定义图片按钮 + 3 种模式
        var customRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        _btnCustomBadge = UiKit.ActionButton("导入图片做头像", ImportCustomImage, true, GetTheme().Accent);
        customRow.Children.Add(_btnCustomBadge);
        _modeBtns = new[]
        {
            ModeBtn("抠图贴纸", "sticker"),
            ModeBtn("圆徽章", "badge"),
            ModeBtn("圆角卡片", "card")
        };
        foreach (var b in _modeBtns) { b.FontSize = 11; b.Padding = new Thickness(9, 4, 9, 4); customRow.Children.Add(b); }
        diyStack.Children.Add(customRow);

        // 昵称 + 性格
        var namePersRow = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        var nickBd = new Border { Width = 108, Margin = new Thickness(0, 0, 8, 5) };
        _nickInput = UiKit.Input("灵宠昵称（最长 12 字）", 30);
        _nickInput.Text = s.PetNickname;
        _nickInput.LostFocus += (_, _) => ApplyNickname();
        _nickInput.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; ApplyNickname(); } };
        nickBd.Child = _nickInput;
        namePersRow.Children.Add(nickBd);

        _persBtns = new[] { "软萌", "元气", "傲娇", "理智" }.Select(p =>
        {
            var b = UiKit.Chip(p, p, Pers_Click);
            b.Padding = new Thickness(10, 4, 10, 4);
            b.FontSize = 11;
            return b;
        }).ToArray();
        foreach (var b in _persBtns) namePersRow.Children.Add(b);
        diyStack.Children.Add(namePersRow);

        // 配饰
        var accWrap = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        (string label, string key)[] accs = { ("无配饰", "none"), ("蝴蝶结", "bow"), ("小皇冠", "crown"), ("圆眼镜", "glasses"), ("草莓蒂", "berry"), ("小星星", "star") };
        _accBtns = accs.Select(a =>
        {
            var b = UiKit.Chip(a.label, a.key, Acc_Click);
            b.Padding = new Thickness(9, 4, 9, 4);
            b.FontSize = 11;
            return b;
        }).ToArray();
        foreach (var b in _accBtns) accWrap.Children.Add(b);
        diyStack.Children.Add(accWrap);

        // 尺寸 + 胶囊开关 + 说明
        var bottomOptWrap = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        _sizeBtns = new[] { ("小", 0.85), ("中", 1.0), ("大", 1.18) }.Select(sz =>
        {
            var b = UiKit.Chip("体型" + sz.Item1, sz.Item2, Size_Click);
            b.Padding = new Thickness(9, 4, 9, 4);
            b.FontSize = 11;
            return b;
        }).ToArray();
        foreach (var b in _sizeBtns) bottomOptWrap.Children.Add(b);
        _btnPillToggle = UiKit.Chip("胶囊显示小灵宠", "pill", (_, _) =>
        {
            var ss = GetSettings();
            ss.PetShowInPill = !ss.PetShowInPill;
            Persist();
            RefreshDiyChips();
            NotifyPillChanged?.Invoke();
        });
        _btnPillToggle.FontSize = 11;
        bottomOptWrap.Children.Add(_btnPillToggle);
        diyStack.Children.Add(bottomOptWrap);

        root.Children.Add(diyCard);

        // ===== 对话卡 =====
        var chatCard = UiKit.Card(19);
        var chatStack = new StackPanel();
        chatCard.Child = chatStack;
        chatStack.Children.Add(SecTitle("和小灵宠说说话"));

        // 模式切换条
        var modeRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        modeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _txtMode = new TextBlock { FontSize = 10.8, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        modeRow.Children.Add(_txtMode);
        var modeBtnsStack = new StackPanel { Orientation = Orientation.Horizontal };
        _btnGoApiKey = UiKit.ActionButton("填 Key", () => OpenSettingsRequested?.Invoke("pet"), false);
        _btnGoApiKey.FontSize = 10.5;
        _btnGoApiKey.Padding = new Thickness(8, 3, 8, 3);
        modeBtnsStack.Children.Add(_btnGoApiKey);
        _btnApiToggle = UiKit.ActionButton("切到 API 对话", ToggleApiMode, false);
        _btnApiToggle.FontSize = 10.5;
        _btnApiToggle.Padding = new Thickness(8, 3, 8, 3);
        modeBtnsStack.Children.Add(_btnApiToggle);
        Grid.SetColumn(modeBtnsStack, 1);
        modeRow.Children.Add(modeBtnsStack);
        chatStack.Children.Add(modeRow);

        // 消息列表
                _chatScroll = new ScrollViewer { MaxHeight = 168, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        ScrollViewer.SetHorizontalScrollBarVisibility(_chatScroll, ScrollBarVisibility.Disabled);
        _chatListPanel = new StackPanel();
        _chatScroll.Content = _chatListPanel;
        chatStack.Children.Add(_chatScroll);

        // 快捷提问 chips
        var quickWrap = new WrapPanel { Margin = new Thickness(0, 7, 0, 2) };
        (string label, string q)[] quicks =
        {
            ("今天穿什么", "今天天气怎么样，帮我看看穿什么"),
            ("电脑用多久了", "我今天用电脑多久了，给我点使用建议"),
            ("我有点累", "我有点累，想抱抱"),
            ("今日 Token", "今天 Token 消耗了多少？"),
            ("夸夸我", "快夸夸我，给我打打气")
        };
        foreach (var (label, q) in quicks)
        {
            string query = q;
            var b = UiKit.Chip(label, query, async (_, _) => { _input.Text = query; await SendChatAsync(); });
            b.Padding = new Thickness(9, 4, 9, 4);
            b.FontSize = 10.5;
            quickWrap.Children.Add(b);
        }
        chatStack.Children.Add(quickWrap);

        // 输入行
        var inGrid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _input = UiKit.Input("和它聊聊心情、天气、屏幕使用…", 36);
        _input.Margin = new Thickness(0, 0, 8, 4);
        _input.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await SendChatAsync(); }
            else if (e.Key == Key.Escape) { e.Handled = true; Keyboard.ClearFocus(); }
        };
        inGrid.Children.Add(_input);
        _btnSendChat = UiKit.ActionButton("发送", async () => await SendChatAsync(), true, GetTheme().Accent);
        _btnSendChat.Margin = new Thickness(0, 0, 0, 4);
        Grid.SetColumn(_btnSendChat, 1);
        inGrid.Children.Add(_btnSendChat);
        chatStack.Children.Add(inGrid);
        root.Children.Add(chatCard);

        // ===== 底部非商用常驻提示（不弹窗骚扰，点击查看完整说明界面） =====
        var noticeRow = new Grid { Margin = new Thickness(2, 2, 2, 4), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        noticeRow.MouseLeftButtonDown += (_, _) => ShowNoticeDialog();
        noticeRow.Children.Add(UiKit.Text(PetBrainService.NoticeShort + " · 查看说明", 10, UiKit.Mute(GetTheme())));
        root.Children.Add(noticeRow);

        ApplyCardGlass();
        RefreshDiyChips();
        RenderStats();
        RenderChatHistory();
        ReloadPetSprites();
        UpdateModeUi();
    }

    private static TextBlock SecTitle(string text)
        => UiKit.Text(text, 12.5, Brushes.White, FontWeights.SemiBold);

    private void ApplyCardGlass()
    {
        var theme = GetTheme(); var s = GetSettings();
        foreach (var child in ((StackPanel)Content).Children)
        {
            if (child is Border bd && bd.Name != "") UiKit.ApplyGlass(bd, theme, s);
            else if (child is Border bd2) UiKit.ApplyGlass(bd2, theme, s);
        }
    }

    private void Persist()
    {
        try { SaveSettings?.Invoke(); } catch { SettingsService.Save(GetSettings()); }
    }

    // ================= 精灵与配饰 =================
    private void ReloadPetSprites()
    {
        var s = GetSettings();
        if (s.PetUseCustomImage && !string.IsNullOrWhiteSpace(s.PetCustomImagePath) && File.Exists(s.PetCustomImagePath))
        {
            _currentCustomImg = PetImageService.LoadRawFrozen(s.PetCustomImagePath, true);
            _idleImg = _currentCustomImg;
            _joyImg = _currentCustomImg;
            if (_animState == "idle") _petSprite.Source = _idleImg;
            else _petSprite.Source = _joyImg;
        }
        else
        {
            _currentCustomImg = null;
            _idleImg = PetImageService.LoadFrozen(PetImageService.BuiltInPath(s.PetSpecies, "idle"));
            _joyImg = PetImageService.LoadFrozen(PetImageService.BuiltInPath(s.PetSpecies, "joy"));
            _petSprite.Source = _idleImg;
        }
        DrawAccessory();
    }

    private void DrawAccessory()
    {
        _accCanvas.Children.Clear();
        var s = GetSettings();
        string acc = s.PetCustomImagePath != null && s.PetUseCustomImage && s.PetAccessory != "none" ? s.PetAccessory : s.PetAccessory;
        switch (acc)
        {
            case "bow":
            {
                // 左上角小蝴蝶结（两个椭圆三角 + 中心圆结）
                AddEllipseToCanvas(18, 12, 20, 14, "#FF6FA5", 35);
                AddEllipseToCanvas(32, 12, 20, 14, "#FF6FA5", -35);
                AddEllipseToCanvas(31, 17, 8, 8, "#FF477E", 0);
                break;
            }
            case "crown":
            {
                // 头顶小皇冠
                var poly = new System.Windows.Shapes.Polygon
                {
                    Points = new PointCollection { new Point(44, 22), new Point(40, 6), new Point(50, 13), new Point(58, 3), new Point(66, 13), new Point(76, 6), new Point(72, 22) },
                    Fill = new SolidColorBrush(UiKit.Col("#FFD34E")),
                    Stroke = new SolidColorBrush(UiKit.Col("#D99A1E")),
                    StrokeThickness = 1.4,
                    StrokeLineJoin = PenLineJoin.Round
                };
                _accCanvas.Children.Add(poly);
                AddEllipseToCanvas(54, 14, 6, 6, "#FF6FA5", 0);
                break;
            }
            case "glasses":
            {
                // 圆框眼镜（略微偏下一点对准眼睛）
                var l = new Ellipse { Width = 24, Height = 24, Stroke = new SolidColorBrush(UiKit.Col("#E8ECF7")), StrokeThickness = 2.6, Fill = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)) };
                Canvas.SetLeft(l, 28); Canvas.SetTop(l, 44);
                var r = new Ellipse { Width = 24, Height = 24, Stroke = new SolidColorBrush(UiKit.Col("#E8ECF7")), StrokeThickness = 2.6, Fill = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)) };
                Canvas.SetLeft(r, 76); Canvas.SetTop(r, 44);
                var bridge = new System.Windows.Shapes.Line { X1 = 52, X2 = 76, Y1 = 53, Y2 = 53, Stroke = new SolidColorBrush(UiKit.Col("#E8ECF7")), StrokeThickness = 2.4 };
                _accCanvas.Children.Add(l); _accCanvas.Children.Add(r); _accCanvas.Children.Add(bridge);
                break;
            }
            case "berry":
            {
                var leaf = new PathShape
                {
                    Data = Geometry.Parse("M 48,24 C 50,12 58,10 64,20 C 68,10 78,12 78,24 C 70,28 56,28 48,24 Z"),
                    Fill = new SolidColorBrush(UiKit.Col("#42B865")),
                    Stroke = new SolidColorBrush(UiKit.Col("#2B8747")),
                    StrokeThickness = 1
                };
                _accCanvas.Children.Add(leaf);
                AddEllipseToCanvas(56, 18, 16, 14, "#FF5A76", 0);
                break;
            }
            case "star":
            {
                var star = new PathShape
                {
                    Data = Geometry.Parse("M 0,-11 L 3,-3.5 L 11,-3 L 5,2.5 L 7,10 L 0,5.8 L -7,10 L -5,2.5 L -11,-3 L -3,-3.5 Z"),
                    Fill = new SolidColorBrush(UiKit.Col("#FFD85E")),
                    Stroke = new SolidColorBrush(UiKit.Col("#E5A62E")),
                    StrokeThickness = 1.2,
                    RenderTransform = new RotateTransform(-18)
                };
                Canvas.SetLeft(star, 88); Canvas.SetTop(star, 20);
                _accCanvas.Children.Add(star);
                break;
            }
        }
    }

    private void AddEllipseToCanvas(double x, double y, double w, double h, string hex, double angle)
    {
        var e = new Ellipse
        {
            Width = w,
            Height = h,
            Fill = new SolidColorBrush(UiKit.Col(hex)),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(angle)
        };
        Canvas.SetLeft(e, x); Canvas.SetTop(e, y);
        _accCanvas.Children.Add(e);
    }

    // ================= 动作动画循环 =================
    public void TriggerAction(string action, bool playLine)
    {
        if (!_built) return;
        var s = GetSettings();
        var (line, statNote) = PetBrainService.Shared.InteractLocal(action, s);
        string anim = action == "tap" ? "cute" : action;
        StartAnim(anim, s.PetAnimations);

        bool hasCustom = s.PetUseCustomImage && _currentCustomImg != null;
        bool useJoy = anim is "rub" or "feed" or "play" or "dance" or "spin" or "sleep";
        _petSprite.Source = useJoy && !hasCustom && _joyImg != null ? _joyImg : (hasCustom ? _currentCustomImg : _idleImg);

        if (playLine || action != "tap")
            _txtBubble.Text = line;

        string fxGlyph = anim switch { "rub" => "♥", "feed" => s.PetSpecies == "bunny" ? "🍓" : "🐟", "dance" => "♪", "spin" => "✦", "sleep" => "Z", "play" => "★", _ => "♥" };
        SpawnParticles(fxGlyph, anim == "feed" ? 5 : 4);
        RenderStats();

        if (_tabShown) HeightDirty?.Invoke();
    }

    private void StartAnim(string anim, bool animated)
    {
        _animState = animated ? anim : "idle";
        _actionStart = DateTime.Now;
        _actionUntil = _actionStart.AddSeconds(anim switch { "dance" => 3.4, "sleep" => 5.0, "play" => 2.8, "feed" => 2.4, "rub" => 2.4, "spin" => 1.65, _ => 1.35 });
        _lastSpawn = 0;
        UpdateStageTimer();
    }

    private void AnimTick(object? sender, EventArgs e)
    {
        if (!_built || !_tabShown || !_detailOpen) { _animTimer.Stop(); return; }
        double now = (DateTime.Now - _animClockStart).TotalSeconds;
        double at = (DateTime.Now - _actionStart).TotalSeconds;
        double dur = Math.Max(0.2, (_actionUntil - _actionStart).TotalSeconds);
        double p = Math.Clamp(at / dur, 0, 1);

        if (DateTime.Now > _actionUntil && _animState != "idle")
        {
            _animState = "idle";
            var s0 = GetSettings();
            _petSprite.Source = (s0.PetUseCustomImage && _currentCustomImg != null) ? _currentCustomImg : _idleImg;
        }

        double x = 0, y = Math.Sin(now * 2.3) * 2.2, sx = 1, sy = 1 + Math.Sin(now * 2.3) * 0.016, rot = Math.Sin(now * 1.4) * 2.0;
        string activeAnim = _animState;

        switch (activeAnim)
        {
            case "cute":
            {
                // 果冻弹性阻尼波（像 Q 弹圆团子被戳一下）
                double amp = Math.Exp(-3.2 * p);
                double wave = Math.Sin(p * 22) * amp;
                sx = 1 + 0.18 * wave;
                sy = 1 - 0.15 * wave;
                rot = 11 * amp * Math.Sin(p * 14);
                y = -Math.Abs(Math.Sin(p * Math.PI * 2)) * 10 * amp;
                break;
            }
            case "rub":
                rot = Math.Sin(at * 13) * 10;
                y = -Math.Abs(Math.Sin(at * 9)) * 6;
                sx = 1.05; sy = 0.96;
                if (now - _lastSpawn > 0.32) { SpawnOne("♥", "#FF7EB6"); _lastSpawn = now; }
                break;
            case "feed":
                sx = 1 + Math.Sin(at * 22) * 0.065;
                sy = 1 - Math.Sin(at * 22) * 0.06;
                y = -Math.Abs(Math.Sin(at * 11)) * 5;
                rot = Math.Sin(at * 8) * 5;
                if (now - _lastSpawn > 0.45)
                {
                    string food = GetSettings().PetSpecies == "bunny" ? "🍓" : GetSettings().PetSpecies == "shiba" ? "🦴" : "🐟";
                    SpawnOne(food, "#FFD166", fallDown: true);
                    _lastSpawn = now;
                }
                break;
            case "play":
                y = -Math.Abs(Math.Sin(at * 10)) * 20;
                rot = Math.Sin(at * 10) * 11;
                sx = 1 + Math.Cos(at * 20) * 0.06;
                sy = 1 - Math.Cos(at * 20) * 0.06;
                if (now - _lastSpawn > 0.35) { SpawnOne("✦", "#FFD166"); _lastSpawn = now; }
                break;
            case "dance":
                x = Math.Sin(at * 8.5) * 20;
                y = -Math.Abs(Math.Sin(at * 17)) * 14;
                rot = Math.Sin(at * 8.5) * 13;
                sx = 1 + Math.Cos(at * 17) * 0.075;
                sy = 1 - Math.Cos(at * 17) * 0.075;
                if (now - _lastSpawn > 0.28)
                {
                    SpawnOne(_rng.Next(2) == 0 ? "♪" : "♫", _rng.Next(2) == 0 ? "#7C9CFF" : "#FF7EB6");
                    _lastSpawn = now;
                }
                break;
            case "spin":
            {
                double ease = 1 - Math.Pow(1 - Math.Clamp(p * 1.15, 0, 1), 3);
                rot = -360 * ease;
                double scalePop = 1 + 0.14 * Math.Sin(Math.Clamp(p, 0, 1) * Math.PI);
                sx = scalePop; sy = scalePop;
                if (now - _lastSpawn > 0.2) { SpawnOne("✦", "#9CE8FF"); _lastSpawn = now; }
                break;
            }
            case "sleep":
                y = Math.Sin(at * 2.2) * 1.8;
                sx = 1.03 + Math.Sin(at * 2.2) * 0.025;
                sy = 0.96 + Math.Sin(at * 2.2) * 0.03;
                rot = -6 + Math.Sin(at * 2.2) * 2;
                if (now - _lastSpawn > 1.1) { SpawnOne("Zzz", "#B8C8FF", slow: true); _lastSpawn = now; }
                break;
        }

        double baseScale = GetSettings().PetScale;
        _tt.X = x; _tt.Y = y;
        _st.ScaleX = baseScale * sx; _st.ScaleY = baseScale * sy;
        _rt.Angle = rot;

        // 更新粒子
        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            var pc = _particles[i];
            double age = now - pc.Born;
            if (age >= pc.Life)
            {
                _fxCanvas.Children.Remove(pc.Tb);
                _particles.RemoveAt(i);
                continue;
            }
            double nx = pc.X + pc.Vx * age + Math.Sin(age * 5) * 3;
            double ny = pc.Y + pc.Vy * age;
            Canvas.SetLeft(pc.Tb, nx);
            Canvas.SetTop(pc.Tb, ny);
            pc.Tb.Opacity = Math.Clamp(1 - age / pc.Life, 0, 1);
        }
    }

    private readonly Random _rng = new();

    private void SpawnParticles(string glyph, int count)
    {
        for (int i = 0; i < count; i++)
            SpawnOne(glyph, i % 2 == 0 ? "#FF8FB8" : "#9EC5FF", fallDown: glyph is "🐟" or "🍓");
    }

    private void SpawnOne(string glyph, string hex, bool fallDown = false, bool slow = false)
    {
        while (_particles.Count >= 18)
        {
            _fxCanvas.Children.Remove(_particles[0].Tb);
            _particles.RemoveAt(0);
        }
        double now = (DateTime.Now - _animClockStart).TotalSeconds;
        var tb = new TextBlock { Text = glyph, FontSize = slow ? 13 : 15, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(UiKit.Col(hex)), IsHitTestVisible = false };
        double px = 222 + (_rng.NextDouble() - 0.5) * 95;
        double py = fallDown ? 44 : 132 + (_rng.NextDouble() - 0.5) * 24;
        var pc = new Particle
        {
            Tb = tb,
            X = px, Y = py,
            Vx = (_rng.NextDouble() - 0.5) * (slow ? 10 : 22),
            Vy = fallDown ? 26 : (slow ? -18 : -36 - _rng.Next(16)),
            Born = now,
            Life = slow ? 2.6 : 1.55
        };
        Canvas.SetLeft(tb, px); Canvas.SetTop(tb, py);
        _fxCanvas.Children.Add(tb);
        _particles.Add(pc);
    }

    // ================= 养成数值 =================
    private void RenderStats()
    {
        if (_statFillBars.Length != 4) return;
        var st = PetBrainService.Shared.State;
        double[] vals = { st.Mood, st.Satiety, (st.BondXp % 100), st.Energy };
        string[] texts = { $"{(int)st.Mood}", $"{(int)st.Satiety}", $"{(int)(st.BondXp % 100)}", $"{(int)st.Energy}" };
        string[] colors = { "#FF7EB6", "#FFAD5B", "#8B7CFF", "#4CD6A8" };
        for (int i = 0; i < 4; i++)
        {
            _statVals[i].Text = texts[i];
            _statVals[i].Foreground = new SolidColorBrush(UiKit.Col(colors[i]));
            _statFillBars[i].Background = new SolidColorBrush(UiKit.Col(colors[i]));
            double frac = Math.Clamp(vals[i] / 100.0, 0.02, 1.0);
            if (_statFillBars[i].RenderTransform is ScaleTransform sc)
            {
                if (GetSettings().PetAnimations)
                {
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(frac, TimeSpan.FromMilliseconds(280))
                    {
                        EasingFunction = new System.Windows.Media.Animation.QuadraticEase()
                    });
                }
                else
                {
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    sc.ScaleX = frac;
                }
            }
        }
        _txtLv.Text = $"Lv.{PetBrainService.Shared.BondLevel} · 亲密养成";
    }

    // ================= DIY 操作 =================
    private void RefreshDiyChips()
    {
        if (!_built) return;
        var s = GetSettings(); var theme = GetTheme();
        foreach (var b in _speciesBtns) UiKit.StyleChip(b, !s.PetUseCustomImage && (string)b.Tag == s.PetSpecies, theme, s);
        foreach (var b in _modeBtns) UiKit.StyleChip(b, s.PetUseCustomImage && (string)b.Tag == s.PetCustomMode, theme, s);
        foreach (var b in _persBtns) UiKit.StyleChip(b, (string)b.Tag == s.PetPersonality, theme, s);
        foreach (var b in _accBtns) UiKit.StyleChip(b, (string)b.Tag == s.PetAccessory, theme, s);
        foreach (var b in _sizeBtns) UiKit.StyleChip(b, Math.Abs((double)b.Tag - s.PetScale) < 0.05, theme, s);
        UiKit.StyleChip(_btnPillToggle, s.PetShowInPill, theme, s);
        _btnPillToggle.Content = s.PetShowInPill ? "✓ 胶囊显示小灵宠" : "胶囊隐藏小灵宠";
        if (!_nickInput.IsKeyboardFocused) _nickInput.Text = s.PetNickname;
        _btnCustomBadge.Content = s.PetUseCustomImage ? "换一张自定义图片" : "导入图片做头像";
        UpdateModeUi();
    }

    private void ApplyNickname()
    {
        var s = GetSettings();
        string n = (_nickInput.Text ?? "").Trim();
        if (string.IsNullOrEmpty(n)) n = "团子";
        if (n.Length > 12) n = n.Substring(0, 12);
        if (s.PetNickname == n) return;
        s.PetNickname = n;
        Persist();
        _txtBubble.Text = $"以后我就叫「{n}」啦，请多关照～";
        RenderStats();
    }

    private void Species_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string key) return;
        var s = GetSettings();
        s.PetSpecies = key;
        s.PetUseCustomImage = false;
        Persist();
        ReloadPetSprites();
        RefreshDiyChips();
        NotifyPillChanged?.Invoke();
        string nm = s.PetNickname;
        var item = PetImageService.BuiltInSpecies.FirstOrDefault(x => x.Key == key);
        TriggerAction("cute", false);
        _txtBubble.Text = $"变身成「{item.Name}」啦！我是 {nm}，快摸摸我～";
    }

    private Button ModeBtn(string text, string mode) => UiKit.Chip(text, mode, async (_, _) =>
    {
        var s = GetSettings();
        string srcCopy = Path.Combine(AppPaths.PetDir, "custom_source.png");
        if (!File.Exists(srcCopy))
        {
            // 如果还没导入过，就直接走导入流程
            ImportCustomImage();
            return;
        }
        s.PetCustomMode = mode;
        var (img, saved, err) = PetImageService.ProcessCustomImage(srcCopy, mode);
        if (img != null)
        {
            s.PetUseCustomImage = true;
            s.PetCustomImagePath = saved;
            Persist();
            ReloadPetSprites();
            RefreshDiyChips();
            NotifyPillChanged?.Invoke();
            TriggerAction("cute", false);
            string modeName = mode switch { "sticker" => "抠图贴纸", "badge" => "圆徽章", _ => "圆角卡片" };
            _txtBubble.Text = $"换成「{modeName}」头像啦！仅限个人本地娱乐使用哦～";
        }
        else
        {
            _txtBubble.Text = err;
        }
    });

    private void Pers_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string p)
        {
            GetSettings().PetPersonality = p;
            Persist();
            RefreshDiyChips();
            TriggerAction("tap", false);
            _txtBubble.Text = p switch
            {
                "傲娇" => "哼…切换成傲娇模式又怎样，才不是特意为你变温柔的。",
                "元气" => "元气满满模式 ON！！今天也要一起冲鸭～",
                "理智" => "已切换到理智陪伴模式：咱们把问题拆小、一步一步来。",
                _ => "软软糯糯地抱住你～今天也要开开心心的呀。"
            };
        }
    }

    private void Acc_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string acc)
        {
            GetSettings().PetAccessory = acc;
            Persist();
            RefreshDiyChips();
            DrawAccessory();
            TriggerAction("tap", false);
            _txtBubble.Text = acc == "none" ? "光溜溜的造型也很清爽可爱！" : "嘿嘿，戴上新配饰臭美一下～好看吗？";
        }
    }

    private void Size_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is double sz)
        {
            GetSettings().PetScale = sz;
            Persist();
            RefreshDiyChips();
            UpdateStageTimer();
            TriggerAction("cute", false);
        }
    }

    private void ImportCustomImage()
    {
        // 用户要求有明确界面提醒：为个人学习娱乐所用、不用于商业用途；确认后即可选图
        bool ok = ShowNoticeDialog(askConfirmForImport: true);
        if (!ok) return;

        var dlg = new OpenFileDialog
        {
            Title = "选择灵宠头像图片（仅个人本地娱乐使用）",
            Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            string dir = AppPaths.PetDir;
            Directory.CreateDirectory(dir);
            string srcCopy = Path.Combine(dir, "custom_source.png");
            if (!string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(srcCopy), StringComparison.OrdinalIgnoreCase))
                File.Copy(dlg.FileName, srcCopy, true);

            var s = GetSettings();
            s.PetCustomMode = string.IsNullOrWhiteSpace(s.PetCustomMode) ? "sticker" : s.PetCustomMode;
            var (img, saved, err) = PetImageService.ProcessCustomImage(srcCopy, s.PetCustomMode);
            if (img != null)
            {
                s.PetUseCustomImage = true;
                s.PetCustomImagePath = saved;
                Persist();
                ReloadPetSprites();
                RefreshDiyChips();
                NotifyPillChanged?.Invoke();
                TriggerAction("cute", false);
                _txtBubble.Text = "新头像换上啦！很可爱吧～再次提醒：自定义头像仅限个人学习娱乐使用哦。";
            }
            else
            {
                _txtBubble.Text = err;
            }
        }
        catch (Exception ex)
        {
            _txtBubble.Text = "读取这张图片失败了：" + ex.Message;
        }
    }

    private bool ShowNoticeDialog(bool askConfirmForImport = false)
    {
        var win = new Window
        {
            Title = PetBrainService.NoticeTitle,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            Background = UiKit.C("#181C28"),
            Foreground = Brushes.White,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            Topmost = true,
            ShowInTaskbar = false
        };
        var border = new Border
        {
            Background = UiKit.C("#1A2030"),
            BorderBrush = UiKit.C("#40FFFFFF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(22, 18, 22, 18),
            Margin = new Thickness(10)
        };
        var st = new StackPanel();
        st.Children.Add(UiKit.Text("🐾  " + PetBrainService.NoticeTitle, 16, Brushes.White, FontWeights.SemiBold));
        var body = new TextBlock
        {
            Text = PetBrainService.NoticeBody,
            FontSize = 12,
            LineHeight = 20,
            TextWrapping = TextWrapping.Wrap,
            Foreground = UiKit.C("#D5DCEB"),
            Margin = new Thickness(0, 12, 0, 16)
        };
        st.Children.Add(body);

        bool confirmed = false;
        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        if (askConfirmForImport)
        {
            var btnCancel = UiKit.ActionButton("取消", () => { confirmed = false; win.Close(); }, false);
            btnCancel.Padding = new Thickness(16, 7, 16, 7);
            var btnOk = UiKit.ActionButton("我已知晓，仅个人学习娱乐使用", () => { confirmed = true; win.Close(); }, true);
            btnOk.Padding = new Thickness(16, 7, 16, 7);
            btnRow.Children.Add(btnCancel);
            btnRow.Children.Add(btnOk);
        }
        else
        {
            var btnOk = UiKit.ActionButton("知道啦", () => win.Close(), true);
            btnOk.Padding = new Thickness(22, 7, 22, 7);
            btnRow.Children.Add(btnOk);
        }
        st.Children.Add(btnRow);
        border.Child = st;
        win.Content = border;
        win.ShowDialog();
        return confirmed;
    }

    // ================= 对话 =================
    private void UpdateModeUi()
    {
        if (!_built) return;
        var s = GetSettings();
        bool hasKey = !string.IsNullOrWhiteSpace(s.PetApiKey) || !string.IsNullOrWhiteSpace(s.UsageApiKey);
        bool effApi = s.PetApiMode != "local" && (s.PetUseApi || !string.IsNullOrWhiteSpace(s.UsageApiKey) || (s.PetApiMode == "custom" && !string.IsNullOrWhiteSpace(s.PetApiKey)));
        if (effApi)
        {
            _txtMode.Text = hasKey
                ? "当前：API 对话模式（每次调用消耗 Token，并在岛上方和账本里报本次用量）"
                : "当前：API 模式，但还没配置 Key —— 发消息会自动回退本地免 Key，不扣 Token";
            _txtMode.Foreground = UiKit.C("#FFD08A");
            _btnApiToggle.Content = "切回免 Key";
        }
        else
        {
            _txtMode.Text = "当前：免 Key 本地模式（离线不花钱、0 Token 消耗）";
            _txtMode.Foreground = UiKit.C("#8CE8B8");
            _btnApiToggle.Content = "切到 API 对话";
        }
    }

    private void ToggleApiMode()
    {
        var s = GetSettings();
        s.PetUseApi = !s.PetUseApi;
        if (s.PetUseApi) { if (s.PetApiMode == "local") s.PetApiMode = "global"; }
        else s.PetApiMode = "local";
        Persist();
        UpdateModeUi();
        _txtBubble.Text = s.PetUseApi
            ? "已开启 API 对话！聊完会告诉你本次消耗多少 Token；想省钱随时切回免 Key～"
            : "切回免 Key 本地模式啦！现在随便聊，一个 Token 也不花。";
    }

    private void RenderChatHistory()
    {
        if (_chatListPanel == null) return;
        _chatListPanel.Children.Clear();
        var hist = PetBrainService.Shared.State.History.TakeLast(16).ToList();
        if (hist.Count == 0)
        {
            _chatListPanel.Children.Add(UiKit.Text("小灵宠会在这里陪你聊天。试试下面的小按钮，或者输入一句心情吧～", 11, UiKit.C("#B8C2D6")));
        }
        foreach (var h in hist)
        {
            bool isUser = h.Role == "user";
            var outer = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            var bd = new Border
            {
                CornerRadius = isUser ? new CornerRadius(13, 13, 4, 13) : new CornerRadius(13, 13, 13, 4),
                Background = isUser ? UiKit.C("#3B5E8CFF") : UiKit.C("#1EFFFFFF"),
                BorderBrush = isUser ? UiKit.C("#556E8CFF") : UiKit.C("#22FFFFFF"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7),
                MaxWidth = 370,
                HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left
            };
            var inner = new StackPanel();
            inner.Children.Add(new TextBlock { Text = h.Text, FontSize = 11.5, LineHeight = 17, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White });
            if (!isUser && !string.IsNullOrWhiteSpace(h.ModeTag))
                inner.Children.Add(UiKit.Text(h.ModeTag, 9.5, UiKit.C("#A9B8DC")) );
            bd.Child = inner;
            outer.Children.Add(bd);
            _chatListPanel.Children.Add(outer);
        }
    }

    private async Task SendChatAsync()
    {
        if (_sending || !_built) return;
        string q = (_input.Text ?? "").Trim();
        if (string.IsNullOrEmpty(q)) return;
        _input.Text = "";
        _sending = true;
        _btnSendChat.IsEnabled = false;
        try
        {
            // 先显示一条用户气泡 + 正在输入
            _chatListPanel.Children.Add(MakeBubble(q, true, ""));
            var loadingBd = MakeBubble("正在想怎么回你…", false, "");
            _chatListPanel.Children.Add(loadingBd);
            _chatScroll.ScrollToEnd();

            var s = GetSettings();
            var (reply, modeLabel, usedApi) = await PetBrainService.Shared.ChatAsync(s, q, GetWeather(), GetCityLabel());
            _chatListPanel.Children.Remove(loadingBd);
            PetBrainService.Shared.AddHistory(q, reply, modeLabel);
            _chatListPanel.Children.Add(MakeBubble(reply, false, modeLabel));
            // 只保留最近 18 个可视气泡防止过长
            while (_chatListPanel.Children.Count > 18) _chatListPanel.Children.RemoveAt(0);
            _chatScroll.ScrollToEnd();

            string shortLine = reply.Length > 46 ? reply.Substring(0, 46) + "…" : reply;
            _txtBubble.Text = shortLine;
            string low = q.ToLowerInvariant();
            string anim = q.Contains("累") || q.Contains("烦") || q.Contains("难过") ? "rub"
                : q.Contains("跳") ? "dance"
                : q.Contains("夸") || q.Contains("可爱") ? "cute"
                : "tap";
            StartAnim(anim, s.PetAnimations);
            _petSprite.Source = s.PetUseCustomImage ? _currentCustomImg : (anim == "rub" ? _joyImg : _idleImg);
            RenderStats();
        }
        finally
        {
            _sending = false;
            _btnSendChat.IsEnabled = true;
            HeightDirty?.Invoke();
        }
    }

    private Border MakeBubble(string text, bool isUser, string tag)
    {
        var bd = new Border
        {
            CornerRadius = isUser ? new CornerRadius(13, 13, 4, 13) : new CornerRadius(13, 13, 13, 4),
            Background = isUser ? UiKit.C("#3B5E8CFF") : UiKit.C("#1EFFFFFF"),
            BorderBrush = isUser ? UiKit.C("#556E8CFF") : UiKit.C("#22FFFFFF"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            MaxWidth = 370,
            Margin = new Thickness(0, 3, 0, 3),
            HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left
        };
        var inner = new StackPanel();
        inner.Children.Add(new TextBlock { Text = text, FontSize = 11.5, LineHeight = 17, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White });
        if (!string.IsNullOrWhiteSpace(tag)) inner.Children.Add(UiKit.Text(tag, 9.5, UiKit.C("#A9B8DC")));
        bd.Child = inner;
        return bd;
    }

    private static ControlTemplate MakeTransparentBtnTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        bd.AppendChild(cp);
        t.VisualTree = bd;
        return t;
    }
}
