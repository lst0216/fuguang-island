using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AuraIsland.Services;

namespace AuraIsland.Controls;

/// <summary>
/// 轻量学习专注页：正计时 / 倒计时、开始暂停与重置、一键学习和统一勿扰。
/// 计时基于系统时间差，不依赖 Tick 次数；切页或收起胶囊不会丢失计时。
/// 运行时仅每秒刷新一次文字，没有逐帧动画或后台轮询。
/// </summary>
public sealed class StudyHubView : UserControl
{
    public Func<AppSettings> GetSettings { get; set; } = null!;
    public Func<ThemeSnapshot> GetTheme { get; set; } = null!;
    public Action? SaveSettings { get; set; }
    public Func<bool> GetQuietMode { get; set; } = () => false;
    public Action<bool>? QuietModeChanged { get; set; }
    public Action? RequestCollapseToPill { get; set; }
    public Action? TimerDisplayChanged { get; set; }
    public Action<string, string>? ToastRequested { get; set; }
    public Action<string, string>? EncouragementRequested { get; set; }
    public Action? HeightDirty { get; set; }

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly HashSet<string> _firedEncouragements = new(StringComparer.Ordinal);
    private bool _built;
    private bool _running;
    private bool _hasSession;
    private string _mode = "countdown";
    private int _minutes = 25;
    private DateTime _startedAt;
    private TimeSpan _accumulated = TimeSpan.Zero;

    private Border _card = null!;
    private WrapPanel _durationWrap = null!;
    private TextBlock _txtTime = null!, _txtStatus = null!, _txtDurationLabel = null!;
    private Button _btnStart = null!, _btnReset = null!, _btnQuiet = null!, _btnEncouragement = null!, _btnSaveEncouragement = null!;
    private Button[] _modeBtns = Array.Empty<Button>();
    private Button[] _durationBtns = Array.Empty<Button>();
    private Button[] _sourceBtns = Array.Empty<Button>();
    private TextBlock _txtEncouragementHint = null!;
    private TextBox[] _timeInputs = Array.Empty<TextBox>();
    private TextBox[] _messageInputs = Array.Empty<TextBox>();
    private readonly HashSet<string> _pendingApiSlots = new(StringComparer.Ordinal);

    public StudyHubView()
    {
        Loaded += (_, _) =>
        {
            // XAML 的 Loaded 可能早于 MainWindow 注入回调；未接好配置时延迟到 OnShown 再建 UI。
            if (GetSettings == null || GetTheme == null) return;
            EnsureBuilt();
            // 收起详情或切页不能中断学习计时；若系统曾卸载视图，重新载入时恢复一秒刷新。
            if (_running && !_timer.IsEnabled) _timer.Start();
        };
        _timer.Tick += (_, _) => UpdateTimer(true);
    }

    public bool IsSessionActive => _hasSession || _running;
    public bool IsInputFocused => _timeInputs.Any(t => t.IsKeyboardFocused) || _messageInputs.Any(t => t.IsKeyboardFocused);

    public string PillText
    {
        get
        {
            if (!IsSessionActive) return "";
            string prefix = _running ? "" : "Ⅱ ";
            return prefix + FormatTime(_mode == "countdown" ? Remaining() : Elapsed(), _mode == "countdown");
        }
    }

    public void OnShown()
    {
        EnsureBuilt();
        RefreshQuietMode();
        UpdateTimer(false);
    }

    public void OnHidden()
    {
        // 学习计时跨页保留；真实时间差保证重新打开时显示准确。
    }

    public void DisposeTimers() => _timer.Stop();

    public void ToggleStartPause()
    {
        EnsureBuilt();
        if (_running) Pause();
        else StartResume();
    }

    public void StartOneClickStudy()
    {
        EnsureBuilt();
        QuietModeChanged?.Invoke(true);
        RefreshQuietMode();
        if (!_running) StartResume();
        RequestCollapseToPill?.Invoke();
    }

    public void RefreshQuietMode()
    {
        if (!_built || _btnQuiet == null) return;
        bool quiet = GetQuietMode();
        _btnQuiet.Content = quiet ? "勿扰模式：已开启" : "勿扰模式：已关闭";
        var theme = GetTheme();
        _btnQuiet.Background = quiet ? new SolidColorBrush(theme.AccentSoft) : new SolidColorBrush(theme.ChipBg);
        _btnQuiet.Foreground = quiet ? new SolidColorBrush(theme.Accent) : new SolidColorBrush(theme.Primary);
        UpdateStatus();
    }

    private void EnsureBuilt()
    {
        if (_built) return;
        _built = true;
        var s = GetSettings();
        _mode = s.StudyTimerMode == "countup" ? "countup" : "countdown";
        _minutes = NormalizeMinutes(s.StudyCountdownMinutes);
        BuildUi();
        UpdateTimer(false);
    }

    private static int NormalizeMinutes(int value) => value is 25 or 45 or 60 ? value : 25;

    private void BuildUi()
    {
        var theme = GetTheme();
        var s = GetSettings();
        var page = new StackPanel();
        // 滚动统一交给外层 DetailTabScroll，避免小屏笔记本出现嵌套滚动和固定高度截断。
        Content = page;
        _card = UiKit.Card(16, new Thickness(0, 8, 0, 8), new Thickness(16, 14, 16, 14));
        UiKit.ApplyGlass(_card, theme, s, true);
        var root = new StackPanel();
        _card.Child = root;
        page.Children.Add(_card);

        root.Children.Add(UiKit.Text("学习专注 · 番茄钟", 18, UiKit.Fore(theme), FontWeights.SemiBold));
        root.Children.Add(new TextBlock
        {
            Text = "只保留计时与勿扰，简单开始，不被工具打断。",
            Foreground = UiKit.Mute(theme),
            FontSize = 11.5,
            Margin = new Thickness(0, 4, 0, 10),
            TextWrapping = TextWrapping.Wrap
        });

        var modes = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        _modeBtns = new[]
        {
            UiKit.Chip("倒计时", "countdown", Mode_Click),
            UiKit.Chip("正计时", "countup", Mode_Click)
        };
        AutomationProperties.SetAutomationId(_modeBtns[0], "StudyModeCountdown"); AutomationProperties.SetAutomationId(_modeBtns[1], "StudyModeCountup"); foreach (var b in _modeBtns) modes.Children.Add(b);
        root.Children.Add(modes);

        _txtDurationLabel = UiKit.Text("选择专注时长", 11.5, UiKit.Mute(theme));
        _txtDurationLabel.Margin = new Thickness(0, 4, 0, 3);
        root.Children.Add(_txtDurationLabel);
        _durationWrap = new WrapPanel();
        _durationBtns = new[]
        {
            UiKit.Chip("25 分钟", 25, Duration_Click),
            UiKit.Chip("45 分钟", 45, Duration_Click),
            UiKit.Chip("60 分钟", 60, Duration_Click)
        };
        AutomationProperties.SetAutomationId(_durationBtns[0], "StudyDuration25"); AutomationProperties.SetAutomationId(_durationBtns[1], "StudyDuration45"); AutomationProperties.SetAutomationId(_durationBtns[2], "StudyDuration60"); foreach (var b in _durationBtns) _durationWrap.Children.Add(b);
        root.Children.Add(_durationWrap);

        _txtTime = new TextBlock
        {
            FontSize = 48,
            FontWeight = FontWeights.Light,
            Foreground = new SolidColorBrush(theme.Accent),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI")
        };
        AutomationProperties.SetAutomationId(_txtTime, "StudyTimeText"); root.Children.Add(_txtTime);
        _txtStatus = new TextBlock
        {
            FontSize = 12,
            Foreground = UiKit.Sub(theme),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 12),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center
        };
        AutomationProperties.SetAutomationId(_txtStatus, "StudyStatusText"); root.Children.Add(_txtStatus);

        var controls = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        controls.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _btnStart = UiKit.ActionButton("开始", ToggleStartPause, true, theme.Accent);
        _btnStart.Margin = new Thickness(0, 0, 5, 0);
        _btnStart.Padding = new Thickness(10, 9, 10, 9);
        AutomationProperties.SetAutomationId(_btnStart, "StudyStartPauseBtn"); controls.Children.Add(_btnStart);
        _btnReset = UiKit.ActionButton("重置", Reset);
        _btnReset.Margin = new Thickness(5, 0, 0, 0);
        _btnReset.Padding = new Thickness(10, 9, 10, 9);
        UiKit.StylePlainButton(_btnReset, theme);
        Grid.SetColumn(_btnReset, 1);
        AutomationProperties.SetAutomationId(_btnReset, "StudyResetBtn"); controls.Children.Add(_btnReset);
        root.Children.Add(controls);

        var oneClick = UiKit.ActionButton("一键学习：开始计时 + 勿扰 + 收起", StartOneClickStudy, true, theme.Accent);
        oneClick.Margin = new Thickness(0, 0, 0, 7);
        oneClick.Padding = new Thickness(10, 9, 10, 9);
        AutomationProperties.SetAutomationId(oneClick, "StudyOneClickBtn"); root.Children.Add(oneClick);

        _btnQuiet = UiKit.ActionButton("勿扰模式：已关闭", () => QuietModeChanged?.Invoke(!GetQuietMode()));
        _btnQuiet.Margin = new Thickness(0, 0, 0, 6);
        _btnQuiet.Padding = new Thickness(10, 8, 10, 8);
        AutomationProperties.SetAutomationId(_btnQuiet, "StudyQuietBtn"); root.Children.Add(_btnQuiet);

        root.Children.Add(new TextBlock
        {
            Text = "勿扰会关闭设备连接等非必要弹出；学习计时完成仍会提醒。",
            Foreground = UiKit.Mute(theme),
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 16
        });
        BuildEncouragementCard(page);
    }

    private void BuildEncouragementCard(StackPanel page)
    {
        var theme = GetTheme();
        var s = GetSettings();
        var card = UiKit.Card(15, new Thickness(0, 0, 0, 8), new Thickness(14, 12, 14, 12));
        UiKit.ApplyGlass(card, theme, s);
        var root = new StackPanel();
        card.Child = root;
        page.Children.Add(card);

        root.Children.Add(UiKit.Text("分时段鼓励", 15, UiKit.Fore(theme), FontWeights.SemiBold));
        root.Children.Add(new TextBlock
        {
            Text = "学习计时运行时，到点只在未展开的胶囊外侧提醒；打开详情立即收起。",
            Foreground = UiKit.Mute(theme),
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 8),
            LineHeight = 16
        });
        _btnEncouragement = UiKit.ActionButton("", () =>
        {
            var settings = GetSettings();
            settings.StudyEncouragementEnabled = !settings.StudyEncouragementEnabled;
            SaveSettings?.Invoke();
            RefreshEncouragementButton();
        });
        _btnEncouragement.Margin = new Thickness(0, 0, 0, 6);
        AutomationProperties.SetAutomationId(_btnEncouragement, "StudyEncouragementToggle"); root.Children.Add(_btnEncouragement);

        root.Children.Add(new TextBlock
        {
            Text = "文案来源",
            Foreground = UiKit.Mute(theme),
            FontSize = 11.5,
            Margin = new Thickness(0, 4, 0, 4)
        });
        var sourceWrap = new WrapPanel();
        _sourceBtns = new[]
        {
            UiKit.Chip("固定文案", "custom", Source_Click),
            UiKit.Chip("每日随机", "daily", Source_Click),
            UiKit.Chip("AI 生成", "api", Source_Click)
        };
        AutomationProperties.SetAutomationId(_sourceBtns[0], "StudySourceCustom");
        AutomationProperties.SetAutomationId(_sourceBtns[1], "StudySourceDaily");
        AutomationProperties.SetAutomationId(_sourceBtns[2], "StudySourceApi");
        foreach (var b in _sourceBtns) sourceWrap.Children.Add(b);
        root.Children.Add(sourceWrap);
        _txtEncouragementHint = new TextBlock
        {
            Foreground = UiKit.Mute(theme),
            FontSize = 10.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 16,
            Margin = new Thickness(0, 3, 0, 8)
        };
        AutomationProperties.SetAutomationId(_txtEncouragementHint, "StudySourceHint");
        root.Children.Add(_txtEncouragementHint);

        var diyPanel = new StackPanel { Visibility = Visibility.Collapsed };
        var diyToggle = UiKit.ActionButton("自定义时间与固定文案 ▾", () =>
        {
            diyPanel.Visibility = diyPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            HeightDirty?.Invoke();
        });
        diyToggle.Margin = new Thickness(0, 0, 0, 7);
        UiKit.StylePlainButton(diyToggle, theme);
        AutomationProperties.SetAutomationId(diyToggle, "StudyDiyToggle"); root.Children.Add(diyToggle);
        root.Children.Add(diyPanel);

        string[] labels = { "早晨", "中午", "深夜" };
        string[] times = { s.StudyMorningTime, s.StudyNoonTime, s.StudyNightTime };
        string[] messages = { s.StudyMorningMessage, s.StudyNoonMessage, s.StudyNightMessage };
        _timeInputs = new TextBox[3];
        _messageInputs = new TextBox[3];
        for (int i = 0; i < 3; i++)
        {
            diyPanel.Children.Add(UiKit.Text(labels[i] + "触发", 11.5, UiKit.Sub(theme), FontWeights.SemiBold));
            var timeInput = UiKit.Input("24 小时制，例如 07:00、12:00、23:30", 32);
            timeInput.Text = times[i];
            timeInput.Width = 82;
            timeInput.HorizontalAlignment = HorizontalAlignment.Left;
            timeInput.Margin = new Thickness(0, 3, 0, 5);
            _timeInputs[i] = timeInput; AutomationProperties.SetAutomationId(timeInput, "StudyTimeInput" + i);
            diyPanel.Children.Add(timeInput);
            var messageInput = UiKit.Input("自定义鼓励语，最多 80 字", 48);
            messageInput.Text = messages[i];
            messageInput.MaxLength = 80;
            messageInput.AcceptsReturn = true;
            messageInput.TextWrapping = TextWrapping.Wrap;
            messageInput.Margin = new Thickness(0, 0, 0, 10);
            _messageInputs[i] = messageInput; AutomationProperties.SetAutomationId(messageInput, "StudyMessageInput" + i);
            diyPanel.Children.Add(messageInput);
        }
        var actions = new WrapPanel();
        _btnSaveEncouragement = UiKit.ActionButton("保存鼓励设置", SaveEncouragementSettings, true, theme.Accent);
        AutomationProperties.SetAutomationId(_btnSaveEncouragement, "StudySaveEncouragementBtn"); actions.Children.Add(_btnSaveEncouragement);
        var defaults = UiKit.ActionButton("恢复默认", RestoreEncouragementDefaults);
        UiKit.StylePlainButton(defaults, theme);
        actions.Children.Add(defaults);
        diyPanel.Children.Add(actions);
        RefreshEncouragementButton();
    }

    private void RefreshEncouragementButton()
    {
        if (_btnEncouragement == null) return;
        var s = GetSettings();
        var theme = GetTheme();
        bool enabled = s.StudyEncouragementEnabled;
        _btnEncouragement.Content = enabled ? "贴心鼓励：已开启" : "贴心鼓励：已关闭";
        _btnEncouragement.Opacity = enabled ? 1 : 0.65;
        if (_sourceBtns.Length == 3)
        {
            foreach (var b in _sourceBtns)
            {
                UiKit.StyleChip(b, b.Tag?.ToString() == s.StudyEncouragementSource, theme, s);
                b.IsEnabled = true;
                b.Opacity = 1;
            }
        }
        bool custom = s.StudyEncouragementSource == "custom";
        foreach (var t in _messageInputs)
        {
            t.IsEnabled = custom;
            t.Opacity = custom ? 1 : 0.5;
        }
        RefreshSourceHint();
    }

    private void RefreshSourceHint(string? overrideText = null)
    {
        if (_txtEncouragementHint == null) return;
        if (!string.IsNullOrEmpty(overrideText))
        {
            _txtEncouragementHint.Text = overrideText;
            return;
        }
        string source = GetSettings().StudyEncouragementSource;
        if (source == "daily")
        {
            _txtEncouragementHint.Text = "内置早安/午间/深夜三组文案池，每天自动换一句（同日同时段固定），免 Key、0 Token、断网可用。";
        }
        else if (source == "api")
        {
            var scope = GlobalApiClient.ResolveScope(GetSettings(), "study");
            _txtEncouragementHint.Text = string.IsNullOrWhiteSpace(scope.Key)
                ? "AI 生成未检测到全局 API Key：触发时会自动用每日随机文案兜底。可到「设置 → AI 与 API」粘贴 Key 后自动识别。"
                : $"使用全局配置（{scope.Model}）现场生成；每个时段每天最多请求 1 次并缓存，自动记入 Token 账本，失败自动换本地文案。";
        }
        else
        {
            _txtEncouragementHint.Text = "使用下方你写的固定文案；展开「自定义时间与固定文案」可改触发时间和内容。";
        }
    }

    private void Source_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b) return;
        string mode = b.Tag?.ToString() ?? "custom";
        if (mode is not ("custom" or "daily" or "api")) mode = "custom";
        var s = GetSettings();
        s.StudyEncouragementSource = mode;
        SaveSettings?.Invoke();
        RefreshEncouragementButton();
        RefreshSourceHint();
        HeightDirty?.Invoke();
    }

    private void SaveEncouragementSettings()
    {
        var s = GetSettings();
        string[] defaultsTime = { "07:00", "12:00", "23:30" };
        string[] defaultsMessage =
        {
            "早安，不用急着满分。先专注这一小步，今天也会很有收获。",
            "先好好吃饭，再慢慢继续。休息不是偷懒，是在找回专注力。",
            "已经很晚了，你今天的努力算数。收个尾就休息吧，别熬坏身体。"
        };
        var times = new string[3];
        var messages = new string[3];
        for (int i = 0; i < 3; i++)
        {
            string rawTime = (_timeInputs[i].Text ?? "").Trim();
            times[i] = TimeSpan.TryParseExact(rawTime, new[] { "hh\\:mm", "h\\:mm" }, CultureInfo.InvariantCulture, TimeSpanStyles.None, out var t)
                ? t.ToString("hh\\:mm", CultureInfo.InvariantCulture)
                : defaultsTime[i];
            _timeInputs[i].Text = times[i];
            string message = _messageInputs[i].Text.Trim();
            messages[i] = string.IsNullOrWhiteSpace(message) ? defaultsMessage[i] : message;
            _messageInputs[i].Text = messages[i];
        }
        s.StudyMorningTime = times[0]; s.StudyNoonTime = times[1]; s.StudyNightTime = times[2];
        s.StudyMorningMessage = messages[0]; s.StudyNoonMessage = messages[1]; s.StudyNightMessage = messages[2];
        SaveSettings?.Invoke();
        if (_btnSaveEncouragement != null) _btnSaveEncouragement.Content = "已保存 ✓";
        RefreshSourceHint("已保存 ✓ 新的触发时间与设置已生效，无需重启。");
        HeightDirty?.Invoke();
    }

    private void RestoreEncouragementDefaults()
    {
        string[] times = { "07:00", "12:00", "23:30" };
        string[] messages =
        {
            "早安，不用急着满分。先专注这一小步，今天也会很有收获。",
            "先好好吃饭，再慢慢继续。休息不是偷懒，是在找回专注力。",
            "已经很晚了，你今天的努力算数。收个尾就休息吧，别熬坏身体。"
        };
        for (int i = 0; i < 3; i++)
        {
            _timeInputs[i].Text = times[i];
            _messageInputs[i].Text = messages[i];
        }
        SaveEncouragementSettings();
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        if (IsSessionActive || sender is not Button b) return;
        _mode = b.Tag?.ToString() == "countup" ? "countup" : "countdown";
        var s = GetSettings();
        s.StudyTimerMode = _mode;
        SaveSettings?.Invoke();
        _accumulated = TimeSpan.Zero;
        UpdateTimer(false);
    }

    private void Duration_Click(object sender, RoutedEventArgs e)
    {
        if (IsSessionActive || sender is not Button b || b.Tag is not int minutes) return;
        _minutes = NormalizeMinutes(minutes);
        var s = GetSettings();
        s.StudyCountdownMinutes = _minutes;
        SaveSettings?.Invoke();
        _accumulated = TimeSpan.Zero;
        UpdateTimer(false);
    }

    private void StartResume()
    {
        if (_running) return;
        if (_mode == "countdown" && Remaining() <= TimeSpan.Zero)
        {
            _accumulated = TimeSpan.Zero;
            _hasSession = false;
        }
        _startedAt = DateTime.Now;
        _running = true;
        _hasSession = true;
        _timer.Start();
        UpdateTimer(false);
    }

    private void Pause()
    {
        if (!_running) return;
        _accumulated = Elapsed();
        _running = false;
        _timer.Stop();
        UpdateTimer(false);
    }

    private void Reset()
    {
        _running = false;
        _hasSession = false;
        _accumulated = TimeSpan.Zero;
        _timer.Stop();
        UpdateTimer(false);
    }

    private TimeSpan Elapsed()
    {
        var value = _accumulated + (_running ? DateTime.Now - _startedAt : TimeSpan.Zero);
        return value < TimeSpan.Zero ? TimeSpan.Zero : value;
    }

    private TimeSpan Remaining()
    {
        var left = TimeSpan.FromMinutes(_minutes) - Elapsed();
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private void UpdateTimer(bool fromTick)
    {
        if (!_built) return;
        if (_running && _mode == "countdown" && Remaining() <= TimeSpan.Zero)
        {
            _running = false;
            _hasSession = false;
            _accumulated = TimeSpan.FromMinutes(_minutes);
            _timer.Stop();
            ToastRequested?.Invoke("学习计时完成", $"{_minutes} 分钟专注结束，起来活动一下吧。");
        }

        _txtTime.Text = FormatTime(_mode == "countdown" ? Remaining() : Elapsed(), _mode == "countdown");
        UpdateStatus();
        RefreshButtonStates();
        TimerDisplayChanged?.Invoke();
        if (fromTick && _running && GetSettings().StudyEncouragementEnabled) CheckEncouragement();
    }

    private void CheckEncouragement()
    {
        var s = GetSettings();
        TryFireEncouragement("morning", s.StudyMorningTime, s.StudyMorningMessage, "早安，慢慢来");
        TryFireEncouragement("noon", s.StudyNoonTime, s.StudyNoonMessage, "午间休息一下");
        TryFireEncouragement("night", s.StudyNightTime, s.StudyNightMessage, "夜深了，记得休息");
    }

    private void TryFireEncouragement(string slot, string timeText, string message, string title)
    {
        if (!TimeSpan.TryParseExact((timeText ?? "").Trim(), new[] { "hh\\:mm", "h\\:mm" }, CultureInfo.InvariantCulture, TimeSpanStyles.None, out var time)) return;
        var now = DateTime.Now;
        var occurrence = now.Date.Add(time);
        if (occurrence > now) occurrence = occurrence.AddDays(-1);
        var since = now - occurrence;
        if (since < TimeSpan.Zero || since > TimeSpan.FromMinutes(90)) return;
        string key = slot + occurrence.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        if (!_firedEncouragements.Add(key)) return;
        _ = DeliverEncouragementAsync(slot, occurrence, title, message);
        // 只保留近期键，防止长期运行无限积累。
        if (_firedEncouragements.Count > 36)
        {
            string today = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            string yesterday = now.AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            foreach (var old in _firedEncouragements.Where(k => !k.Contains(today, StringComparison.Ordinal) && !k.Contains(yesterday, StringComparison.Ordinal)).ToList())
                _firedEncouragements.Remove(old);
        }
    }

    private async System.Threading.Tasks.Task DeliverEncouragementAsync(string slot, DateTime occurrence, string title, string customMessage)
    {
        int slotIndex = slot == "morning" ? 0 : slot == "noon" ? 1 : 2;
        string source = GetSettings().StudyEncouragementSource;
        if (source == "custom")
        {
            EncouragementRequested?.Invoke(title + " · 自定义", customMessage);
            return;
        }
        if (source == "daily")
        {
            EncouragementRequested?.Invoke(title + " · 每日随机", PickDailyCopy(slotIndex, occurrence.Date));
            return;
        }

        var s = GetSettings();
        string dateKey = occurrence.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string cached = ReadApiCache(s, slot, dateKey);
        if (!string.IsNullOrEmpty(cached))
        {
            EncouragementRequested?.Invoke(title + " · AI 缓存", cached);
            return;
        }

        var resolved = GlobalApiClient.ResolveScope(s, "study");
        if (resolved.Protocol == "local" || string.IsNullOrWhiteSpace(resolved.Key))
        {
            RefreshSourceHint("未填全局 API Key：本次已用每日随机文案兜底，0 Token 消耗。填好 Key 后即可用 AI 生成。");
            EncouragementRequested?.Invoke(title + " · 本地兜底", PickDailyCopy(slotIndex, occurrence.Date));
            return;
        }

        if (!_pendingApiSlots.Add(slot)) return;
        RefreshSourceHint($"正在请求 {resolved.Model} 生成本次鼓励语…（每时段每天最多 1 次）");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string prompt = slot switch
            {
                "morning" => $"现在是早晨 {s.StudyMorningTime}，用户正在做清晨学习专注。写一句让他安心起步、不必焦虑的短鼓励。",
                "noon" => $"现在是中午 {s.StudyNoonTime}，用户刚专注学习了一阵。写一句提醒他好好吃饭、放松眼睛、稍作休息的短鼓励。",
                _ => $"现在是深夜 {s.StudyNightTime}，用户还在熬夜学习或加班。写一句肯定他今天付出、劝他收个尾早点休息的温柔短话，不说教、不制造焦虑。"
            };
            const string system = "你是温暖克制的中文陪伴者。只输出一句 22 到 46 字的自然中文鼓励话，像朋友说话一样真诚，不要标题、不要引号、不要表情符号、不要网络烂梗，不要提及或自称任何 AI 产品品牌。";
            string reply = await GlobalApiClient.CompleteAsync(s, "study", system, prompt, null, cts.Token);
            string clean = CleanEncouragementLine(reply);

            // 请求期间用户关闭了鼓励开关或切走了文案来源：结果保留进缓存，但不打扰弹窗。
            s = GetSettings();
            if (!string.IsNullOrWhiteSpace(clean)) WriteApiCache(s, slot, dateKey, clean);
            SaveSettings?.Invoke();
            if (!s.StudyEncouragementEnabled || s.StudyEncouragementSource != "api") return;

            if (string.IsNullOrWhiteSpace(clean))
            {
                RefreshSourceHint("模型这次返回为空，已用每日随机文案兜底，不会重复请求本时段。");
                EncouragementRequested?.Invoke(title + " · 本地兜底", PickDailyCopy(slotIndex, occurrence.Date));
                return;
            }
            RefreshSourceHint($"AI 文案已生成并缓存（{resolved.Model}，本次用量已自动记账）。同一时段今天重启应用也不会重复生成。");
            EncouragementRequested?.Invoke(title + " · AI 生成", clean);
        }
        catch (Exception ex)
        {
            var cur = GetSettings();
            if (!cur.StudyEncouragementEnabled || cur.StudyEncouragementSource != "api") return;
            string why = ex is OperationCanceledException ? "本次未发起、被取消或超时" : (ex.Message != null && ex.Message.Contains("返回了空内容") ? "模型这次返回为空" : "接口暂时不可用");
            RefreshSourceHint($"{why}，已自动改用本地每日随机文案，不重复重试。");
            EncouragementRequested?.Invoke(title + " · 本地兜底", PickDailyCopy(slotIndex, occurrence.Date));
        }
        finally
        {
            _pendingApiSlots.Remove(slot);
        }
    }

    private static string ReadApiCache(AppSettings s, string slot, string dateKey)
    {
        string raw = slot == "morning" ? s.StudyEncouragementApiCacheMorning : slot == "noon" ? s.StudyEncouragementApiCacheNoon : s.StudyEncouragementApiCacheNight;
        int sep = raw.IndexOf('|');
        if (sep < 0 || raw.Substring(0, sep) != dateKey) return "";
        return raw.Substring(sep + 1).Trim();
    }

    private static void WriteApiCache(AppSettings s, string slot, string dateKey, string text)
    {
        string packed = dateKey + "|" + text;
        if (slot == "morning") s.StudyEncouragementApiCacheMorning = packed;
        else if (slot == "noon") s.StudyEncouragementApiCacheNoon = packed;
        else s.StudyEncouragementApiCacheNight = packed;
    }

    private static string CleanEncouragementLine(string raw)
    {
        string text = (raw ?? "").Replace("\r", "\n");
        var firstLine = text.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "";
        firstLine = System.Text.RegularExpressions.Regex.Replace(firstLine, @"^\d+[.、)）]\s*", "").Trim();
        firstLine = firstLine.Trim(' ', '\t', '"', '\'', '“', '”', '‘', '’', '「', '」', '『', '』', '《', '》').Trim();
        if (firstLine.Length > 56) firstLine = firstLine[..56];
        return firstLine;
    }

    private static readonly string[] MorningPool =
    {
        "早上好，先喝口温水。不用追求一下全会，今天啃懂一个小点就很棒。",
        "新的一天不用急着和别人比，按自己的节奏把眼前这一页吃透就好。",
        "早安，刚开始脑子有点慢很正常。坐下来五分钟，状态会慢慢回来。",
        "今天也给自己一个小目标：专注做完一件事，再安心去休息。",
        "早安。哪怕只背十个词、弄懂一道题，都是在稳稳往前挪。",
        "别被还没学的内容吓到，先把今天手边这一点做完就够了。",
        "清晨的安静是给自己的礼物，慢慢进入状态，不着急。",
        "早起的努力已经值得肯定，记得吃早饭，脑子才有力气转。",
        "今天不求完美开局，只求认真开始。你坐下来就已经赢了一半。",
        "早安，允许自己有磨合期。学一会儿缓一缓，路是一步步走出来的。",
        "把大目标先放一边，现在的任务只有眼前这二十五分钟。",
        "早上脑子清醒一点的时候留给最难的那一科，先啃硬骨头。",
        "不用等「状态最好」才开始，现在开始五分钟，状态自然来。",
        "早安。昨天的进度算数，今天的每一小步也一样算数。",
        "先定一个小到不会失败的计划，比如认真听完一节、弄懂两个点。",
        "阳光起来了，人也慢慢舒展开。今天踏踏实实学，开开心心歇。"
    };

    private static readonly string[] NoonPool =
    {
        "先停笔去好好吃饭吧，胃舒服了，下午才有精神接着冲。",
        "午间提醒：离开屏幕十分钟，看看远处让眼睛歇一歇。",
        "饭要按时吃，水要记得喝。照顾好自己比多刷一道题更紧要。",
        "上午的辛苦先放一放，吃饱休息好，下午效率反而更高。",
        "该吃午饭啦，别拿零食随便对付。你的身体也在陪你备考。",
        "中午给自己留一点空白，饭后眯二十分钟或散散步都很好。",
        "好好吃饭不是浪费时间，是在给下午的大脑补充燃料。",
        "学到这先打个勾。去吃点热乎的，回来再继续也不迟。",
        "中午的阳光正好，起身舒展一下肩膀和脖子吧。",
        "别空着肚子硬撑，吃饭这件小事值得认真完成。",
        "午休不是偷懒，是让记忆有机会沉淀一下。安心去休息。",
        "上午已经投入过了，中午就把注意力交还给吃饭和休息吧。",
        "好好睡一觉午觉或安静闭眼十分钟，下午会轻松很多。",
        "吃饭慢一点儿，别一边刷手机一边狼吞虎咽，让自己真正松下来。",
        "把上午的错题先合上，吃饱喝足，下午我们再从容收拾它们。",
        "照顾自己这件事不能等上岸再开始，现在就从好好吃饭做起。"
    };

    private static readonly string[] NightPool =
    {
        "已经很晚了，今天的努力已经算数。把手头这点收个尾，安心去睡吧。",
        "熬夜换来的时间往往没那么划算，睡饱了明天才能接着走得稳。",
        "深夜还在坚持的你很辛苦，但身体不是机器。今天就到这儿吧。",
        "不用带着焦虑入睡。今天学了多少都是收获，明天醒来再继续。",
        "夜深了，把屏幕调暗一点。给自己十分钟洗漱，好好睡一觉。",
        "你不需要靠熬坏自己来证明自己努力，好好休息也是备考的一部分。",
        "最后给自己五分钟的收尾时间，合上书本就让自己下班吧。",
        "今天已经很了不起了。没看完的部分交给明天，不会跑掉的。",
        "深夜的安静适合做梦，不适合硬撑。去躺下，让脑子歇一歇。",
        "别因为觉得「还不够」就不停加时，会休息的人走得更长远。",
        "辛苦了，今晚先原谅自己的不完美，明天太阳出来重新来。",
        "手机放下，灯光调暗。好好睡一觉，是对明天最好的投资。",
        "已经很晚了，今晚欠下的觉补不回来。现在就温柔地结束今天吧。",
        "你对自己的要求已经很高了，深夜里也请允许自己停一停。",
        "与其硬撑着多看两页，不如睡个好觉换明天高效的半小时。",
        "把没做完的事记在明天的第一行，然后安心关灯睡觉。"
    };

    private static string PickDailyCopy(int slotIndex, DateTime date)
    {
        var pool = slotIndex == 0 ? MorningPool : slotIndex == 1 ? NoonPool : NightPool;
        int seed = unchecked(date.Year * 397 ^ date.DayOfYear * 31 ^ (slotIndex * 7919));
        int idx = ((seed % pool.Length) + pool.Length) % pool.Length;
        return pool[idx];
    }

    private void UpdateStatus()
    {
        if (!_built || _txtStatus == null) return;
        string modeText = _mode == "countdown" ? $"{_minutes} 分钟倒计时" : "正计时";
        string stateText = _running ? "正在专注" : _hasSession ? "已暂停" : "准备开始";
        _txtStatus.Text = $"{stateText} · {modeText}" + (GetQuietMode() ? " · 勿扰已开" : "");
    }

    private void RefreshButtonStates()
    {
        var theme = GetTheme();
        var s = GetSettings();
        _btnStart.Content = _running ? "暂停" : _hasSession ? "继续" : "开始";
        _btnReset.IsEnabled = IsSessionActive;
        _btnReset.Opacity = _btnReset.IsEnabled ? 1 : 0.45;
        _durationWrap.Visibility = _mode == "countdown" ? Visibility.Visible : Visibility.Collapsed;
        _txtDurationLabel.Visibility = _durationWrap.Visibility;
        foreach (var b in _modeBtns)
        {
            UiKit.StyleChip(b, b.Tag?.ToString() == _mode, theme, s);
            b.IsEnabled = !IsSessionActive;
            b.Opacity = b.IsEnabled ? 1 : 0.55;
        }
        foreach (var b in _durationBtns)
        {
            UiKit.StyleChip(b, b.Tag is int m && m == _minutes, theme, s);
            b.IsEnabled = !IsSessionActive;
            b.Opacity = b.IsEnabled ? 1 : 0.55;
        }
    }

    private static string FormatTime(TimeSpan value, bool ceil)
    {
        double seconds = ceil ? Math.Ceiling(value.TotalSeconds) : Math.Floor(value.TotalSeconds);
        long total = (long)Math.Max(0, seconds);
        long h = total / 3600;
        long m = total % 3600 / 60;
        long sec = total % 60;
        return h > 0 ? $"{h}:{m:00}:{sec:00}" : $"{m:00}:{sec:00}";
    }
}
