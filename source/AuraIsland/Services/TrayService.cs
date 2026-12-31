using System.Drawing;
using System.Windows.Forms;

namespace AuraIsland.Services;

public sealed class TrayService : IDisposable
{
    private NotifyIcon? _icon;
    private ContextMenuStrip? _menu;
    private ToolStripMenuItem? _enableItem, _autoStartItem;
    private readonly Dictionary<int, ToolStripMenuItem> _hideItems = new();

    public Action? OnShow { get; set; }
    public Action? OnPeek { get; set; }
    public Action<bool>? OnSetEnabled { get; set; }
    public Action<int>? OnSetAutoHide { get; set; }
    public Action<bool>? OnSetAutoStart { get; set; }
    public Action? OnSettings { get; set; }
    public Action? OnCheckUpdate { get; set; }
    public Action? OnExit { get; set; }

    public void Init()
    {
        _menu = new ContextMenuStrip { Font = new Font("Microsoft YaHei UI", 9f) };
        _enableItem = new ToolStripMenuItem("启用灵动岛") { CheckOnClick = false };
        _enableItem.Click += (_, _) => OnSetEnabled?.Invoke(!_enableItem.Checked);
        _menu.Items.Add(_enableItem);

        var show = new ToolStripMenuItem("显示 / 展开灵动岛");
        show.Click += (_, _) => OnShow?.Invoke();
        _menu.Items.Add(show);

        var peek = new ToolStripMenuItem("立即收起为细线（节省空间）");
        peek.Click += (_, _) => OnPeek?.Invoke();
        _menu.Items.Add(peek);

        var autoMenu = new ToolStripMenuItem("闲置自动收起");
        foreach (var (min, label) in new[] { (1, "1 分钟"), (3, "3 分钟"), (5, "5 分钟"), (10, "10 分钟"), (0, "不自动收起") })
        {
            var item = new ToolStripMenuItem(label);
            int m = min;
            item.Click += (_, _) => OnSetAutoHide?.Invoke(m);
            _hideItems[min] = item;
            autoMenu.DropDownItems.Add(item);
        }
        _menu.Items.Add(autoMenu);

        _autoStartItem = new ToolStripMenuItem("开机自动启动");
        _autoStartItem.Click += (_, _) => OnSetAutoStart?.Invoke(!_autoStartItem.Checked);
        _menu.Items.Add(_autoStartItem);

        _menu.Items.Add(new ToolStripSeparator());

        var settings = new ToolStripMenuItem("设置…");
        settings.Click += (_, _) => OnSettings?.Invoke();
        _menu.Items.Add(settings);

        var update = new ToolStripMenuItem("检查更新…");
        update.Click += (_, _) => OnCheckUpdate?.Invoke();
        _menu.Items.Add(update);

        _menu.Items.Add(new ToolStripSeparator());
        var exit = new ToolStripMenuItem("退出浮光岛");
        exit.Click += (_, _) => OnExit?.Invoke();
        _menu.Items.Add(exit);

        Icon? icon = null;
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe)) icon = Icon.ExtractAssociatedIcon(exe);
        }
        catch { }
        icon ??= SystemIcons.Application;

        _icon = new NotifyIcon
        {
            Icon = icon,
            Text = "浮光岛",
            Visible = true,
            ContextMenuStrip = _menu
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) OnShow?.Invoke();
        };
        _icon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) OnShow?.Invoke();
        };
    }

    public void ShowTip(string title, string text)
    {
        try { _icon?.ShowBalloonTip(2500, title, text, ToolTipIcon.Info); } catch { }
    }

    public void RefreshState(bool enabled, int autoHideMinutes, bool autoStart)
    {
        try
        {
            if (_enableItem != null) _enableItem.Checked = enabled;
            if (_autoStartItem != null) _autoStartItem.Checked = autoStart;
            foreach (var kv in _hideItems) kv.Value.Checked = kv.Key == autoHideMinutes;
        }
        catch { }
    }

    public void UpdateText(string text)
    {
        try
        {
            if (_icon == null) return;
            // NotifyIcon.Text 上限 63 个字符
            if (text.Length > 62) text = text.Substring(0, 60) + "…";
            _icon.Text = text;
        }
        catch { }
    }

    public void Dispose()
    {
        try
        {
            if (_icon != null) { _icon.Visible = false; _icon.Dispose(); _icon = null; }
            _menu?.Dispose();
        }
        catch { }
    }
}