using System.Windows;
using System.Windows.Media;

namespace AuraIsland.Ui;

/// <summary>
/// 轻量音乐律动：支持「音柱 / 波形 / 圆点」三种样式，可关闭。
/// 只由 MainWindow 在「胶囊 + 正在播放」或「展开 + 正在播放」时低频驱动，其余时候完全停止。
/// </summary>
public sealed class MediaWave : FrameworkElement
{
    private const int N = 26;
    private readonly double[] _levels = new double[N];
    private double _phase;
    private double _energy = 0.5;

    // 自有冻结画刷缓存：绝不冻结外部共享画刷（AccentBrush 在主题切换时带 ColorAnimation，不可冻结）。
    private Color _cachedColor;
    private bool _cacheReady;
    private SolidColorBrush _bStrong = null!, _bSoft = null!, _bDot1 = null!, _bDot2 = null!, _bDot3 = null!;
    private Pen _penMain = null!, _penEcho = null!;

    public string Mode { get; set; } = "wave";

    public Brush BarBrush
    {
        get => (Brush)GetValue(BarBrushProperty);
        set => SetValue(BarBrushProperty, value);
    }
    public static readonly DependencyProperty BarBrushProperty =
        DependencyProperty.Register(nameof(BarBrush), typeof(Brush), typeof(MediaWave), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsActive { get; set; }

    /// <summary>设置当前段落能量：0 前奏/间奏/尾奏，0.55 主歌，0.95 高潮。</summary>
    public void SetEnergy(double energy, bool playing)
    {
        _energy = Math.Clamp(energy, 0, 1);
        IsActive = playing;
    }

    public void Step(double dt)
    {
        double speed = !IsActive ? 0.5 : _energy > 0.75 ? 4.6 : _energy > 0.3 ? 2.5 : 1.15;
        _phase += dt * speed;
        double amp = !IsActive ? 0.10 : 0.22 + _energy * 0.74;
        for (int i = 0; i < N; i++)
        {
            double x = (double)i / (N - 1);
            double center = 1.0 - Math.Abs(x - 0.5) * 1.25;
            double v = Math.Sin(_phase * 1.0 + i * 0.62) * Math.Sin(_phase * 0.57 + i * 0.21 + 1.2);
            double detail = Math.Sin(_phase * 2.13 + i * 0.93);
            double target = IsActive
                ? Math.Clamp(0.10 + amp * (0.55 * (0.5 + 0.5 * v) + 0.22 * (0.5 + 0.5 * detail)) * Math.Max(0.18, center), 0.07, 1.0)
                : 0.08 + 0.035 * Math.Sin(_phase + i * 0.5);
            _levels[i] += (target - _levels[i]) * Math.Min(1, dt * (IsActive ? 13 : 5));
        }
        InvalidateVisual();
    }

    private static Color ResolveColor(Brush? brush)
    {
        if (brush is SolidColorBrush scb) return scb.Color;
        if (brush is GradientBrush gb && gb.GradientStops.Count > 0) return gb.GradientStops[0].Color;
        return Colors.White;
    }

    private void EnsureBrushes(Color color)
    {
        if (_cacheReady && _cachedColor == color) return;
        _cachedColor = color;
        _cacheReady = true;

        static SolidColorBrush MakeColor(Color c, double opacity)
        {
            var b = new SolidColorBrush(c) { Opacity = opacity };
            b.Freeze();
            return b;
        }
        static Pen MakePen(Color c, double opacity, double thickness)
        {
            var p = new Pen(MakeColor(c, opacity), thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            p.Freeze();
            return p;
        }

        _bStrong = MakeColor(color, 0.95);
        _bSoft = MakeColor(color, 0.62);
        _bDot1 = MakeColor(color, 0.45);
        _bDot2 = MakeColor(color, 0.75);
        _bDot3 = MakeColor(color, 1.0);
        _penMain = MakePen(color, 1.0, 2.1);
        _penEcho = MakePen(color, 0.42, 1.2);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Mode == "off") return;
        double w = ActualWidth, h = ActualHeight;
        if (w <= 2 || h <= 2) return;
        try
        {
            RenderCore(dc, w, h);
        }
        catch
        {
            // 渲染保护：任何异常都不允许打断布局与胶囊刷新
        }
    }

    private void RenderCore(DrawingContext dc, double w, double h)
    {
        EnsureBrushes(ResolveColor(BarBrush));
        double mid = h / 2;

        if (Mode == "bars")
        {
            // 窄胶囊（24px）自动减少音柱数量，所有柱子严格排在控件宽度内，绝不溢出盖到文字/按钮上
            int n = Math.Clamp((int)(w / 3.2), 4, N);
            double slot = w / n;
            double gap = Math.Min(1.8, slot * 0.34);
            double bw = Math.Max(1.0, slot - gap);
            for (int i = 0; i < n; i++)
            {
                double lv = _levels[(int)Math.Round((double)i * (N - 1) / (n - 1))];
                double bh = Math.Max(2.2, Math.Clamp(lv, 0.06, 1) * h * 0.92);
                double x = i * slot + (slot - bw) / 2;
                bool centerBoost = i >= n / 3 && i <= n * 2 / 3;
                dc.DrawRoundedRectangle(centerBoost ? _bStrong : _bSoft, null, new Rect(x, mid - bh / 2, bw, bh), bw / 2, bw / 2);
            }
            return;
        }

        if (Mode == "dots")
        {
            int nd = Math.Clamp((int)(w / 5.5), 3, N);
            double maxR = Math.Min(2.6, Math.Max(1.0, w / nd * 0.32));
            double step = (w - maxR * 2) / Math.Max(1, nd - 1);
            for (int i = 0; i < nd; i++)
            {
                double lv = Math.Clamp(_levels[(int)Math.Round((double)i * (N - 1) / (nd - 1))], 0.05, 1);
                double r = maxR * (0.42 + lv * 0.58);
                double y = mid - (lv - 0.5) * h * 0.55;
                dc.DrawEllipse(lv > 0.7 ? _bDot3 : lv > 0.35 ? _bDot2 : _bDot1, null, new Point(maxR + i * step, y), r, r);
            }
            return;
        }

        // 波形：上下两条平滑折线 + 中线微光
        int nw = Math.Clamp((int)(w / 2.4), 6, N);
        var geom = new StreamGeometry();
        using (var ctx = geom.Open())
        {
            ctx.BeginFigure(new Point(0, mid), false, false);
            for (int i = 0; i < nw; i++)
            {
                double lv = Math.Clamp(_levels[(int)Math.Round((double)i * (N - 1) / (nw - 1))], 0.05, 1);
                double x = i * w / (nw - 1);
                double y = mid - lv * h * 0.44;
                ctx.LineTo(new Point(x, y), true, true);
            }
            geom.Freeze();
        }
        dc.DrawGeometry(null, _penMain, geom);

        var geom2 = new StreamGeometry();
        using (var ctx = geom2.Open())
        {
            ctx.BeginFigure(new Point(0, mid), false, false);
            for (int i = 0; i < nw; i++)
            {
                double lv = Math.Clamp(_levels[(int)Math.Round((double)i * (N - 1) / (nw - 1))], 0.05, 1);
                double x = i * w / (nw - 1);
                double y = mid + lv * h * 0.28;
                ctx.LineTo(new Point(x, y), true, true);
            }
            geom2.Freeze();
        }
        dc.DrawGeometry(null, _penEcho, geom2);
    }
}