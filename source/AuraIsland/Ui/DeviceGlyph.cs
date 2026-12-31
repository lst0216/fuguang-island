using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using AuraIsland.Services;
using Path = System.Windows.Shapes.Path;

namespace AuraIsland.Ui;

/// <summary>纯矢量设备图形 + 一次性轻量开启动画（不常驻逐帧渲染）。</summary>
public sealed class DeviceGlyph : Grid
{
    public static readonly DependencyProperty CategoryProperty =
        DependencyProperty.Register(nameof(Category), typeof(string), typeof(DeviceGlyph),
            new PropertyMetadata("other", OnVisualChanged));
    public static readonly DependencyProperty BrandProperty =
        DependencyProperty.Register(nameof(Brand), typeof(string), typeof(DeviceGlyph),
            new PropertyMetadata("generic", OnVisualChanged));
    public static readonly DependencyProperty AnimateOnLoadProperty =
        DependencyProperty.Register(nameof(AnimateOnLoad), typeof(bool), typeof(DeviceGlyph),
            new PropertyMetadata(true));

    public string Category { get => (string)GetValue(CategoryProperty); set => SetValue(CategoryProperty, value); }
    public string Brand { get => (string)GetValue(BrandProperty); set => SetValue(BrandProperty, value); }
    public bool AnimateOnLoad { get => (bool)GetValue(AnimateOnLoadProperty); set => SetValue(AnimateOnLoadProperty, value); }

    private Canvas _canvas = new() { Width = 120, Height = 84, ClipToBounds = false };
    private Storyboard? _storyboard;
    private string _builtKey = "";

    public DeviceGlyph()
    {
        Width = 100; Height = 72;
        Background = Brushes.Transparent;
        Loaded += (_, _) =>
        {
            EnsureBuilt();
            if (AnimateOnLoad) Dispatcher.BeginInvoke(new Action(Play), System.Windows.Threading.DispatcherPriority.Loaded);
        };
        Unloaded += (_, _) => Stop();
    }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var g = (DeviceGlyph)d;
        g._builtKey = "";
        if (g.IsLoaded) { g.EnsureBuilt(); if (g.AnimateOnLoad) g.Play(); }
    }

    private void EnsureBuilt()
    {
        string key = $"{Category}|{Brand}";
        if (_builtKey == key && _canvas.Children.Count > 0) return;
        _builtKey = key;
        _storyboard = null;
        _canvas = new Canvas { Width = 120, Height = 84, ClipToBounds = false };
        var vb = new Viewbox { Stretch = Stretch.Uniform, Child = _canvas };
        Children.Clear();
        Children.Add(vb);
        var accent = ColorFrom(DeviceClassifier.AccentFor(Brand), Color.FromRgb(0x9A, 0xA7, 0xBD));
        var light = ImageService.Mix(accent, Colors.White, 0.55);
        var deep = ImageService.Mix(accent, Color.FromRgb(0x0C, 0x0E, 0x14), 0.42);
        var grad = new LinearGradientBrush(light, deep, new Point(0, 0), new Point(1, 1));
        grad.Freeze();
        var gradDeep = new LinearGradientBrush(ImageService.Mix(accent, Colors.Black, 0.35), ImageService.Mix(accent, Colors.Black, 0.72), new Point(0, 0), new Point(1, 1));
        gradDeep.Freeze();
        var soft = new SolidColorBrush(Color.FromArgb(0x30, accent.R, accent.G, accent.B));

        var sb = new Storyboard();
        switch (Category ?? "other")
        {
            case "earbuds": BuildEarbuds(sb, accent, light, grad, gradDeep, soft); break;
            case "headphones": BuildHeadphones(sb, accent, light, grad, gradDeep, soft); break;
            case "controller": BuildController(sb, accent, light, grad, soft); break;
            case "mouse": BuildMouse(sb, accent, light, grad, gradDeep, soft); break;
            case "keyboard": BuildKeyboard(sb, accent, light, grad, soft); break;
            default: BuildGeneric(sb, accent, light, soft); break;
        }
        _storyboard = sb;
    }

    public void Play()
    {
        if (_storyboard == null) return;
        try { Stop(); _storyboard.Begin(this, true); } catch { }
    }

    public void Stop()
    {
        try { _storyboard?.Stop(this); } catch { }
    }

    private static Color ColorFrom(string hex, Color fallback) => ImageService.ParseColor(hex, fallback);

    private static SolidColorBrush B(Color c, double opacity = 1)
    {
        var b = new SolidColorBrush(c) { Opacity = opacity };
        b.Freeze();
        return b;
    }

    /// <summary>同一个属性只创建一条关键帧动画，避免重复动画相互覆盖。</summary>
    private static void Anim(Storyboard sb, DependencyObject target, DependencyProperty dp,
        params (double T, double V, IEasingFunction? Ease)[] keys)
    {
        var anim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(keys[^1].T + 0.02) };
        foreach (var k in keys)
            anim.KeyFrames.Add(new EasingDoubleKeyFrame(k.V, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(Math.Max(0, k.T))), k.Ease));
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, new PropertyPath(dp));
        sb.Children.Add(anim);
    }

    private static void To(Storyboard sb, DependencyObject target, DependencyProperty dp, double from, double to, double seconds, double begin = 0, IEasingFunction? ease = null)
    {
        if (begin > 0)
            Anim(sb, target, dp, (0, from, null), (begin, from, null), (begin + seconds, to, ease));
        else
            Anim(sb, target, dp, (0, from, null), (seconds, to, ease));
    }

    private static CubicEase EaseOut() => new() { EasingMode = EasingMode.EaseOut };
    private static BackEase BackOut() => new() { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };

    // ---------- 真无线耳机：仓盖 + 左右耳机滑出 ----------
    private void BuildEarbuds(Storyboard sb, Color accent, Color light, Brush grad, Brush gradDeep, Brush soft)
    {
        var glow = new Ellipse { Width = 100, Height = 60, Fill = B(accent, 0.16), Effect = new BlurEffect { Radius = 16 } };
        Canvas.SetLeft(glow, 10); Canvas.SetTop(glow, 14); _canvas.Children.Add(glow);

        var caseBody = new Border
        {
            Width = 58, Height = 32, CornerRadius = new CornerRadius(14),
            Background = gradDeep, BorderBrush = B(Colors.White, 0.28), BorderThickness = new Thickness(1.2),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 4, Opacity = 0.35, Color = Colors.Black }
        };
        Canvas.SetLeft(caseBody, 31); Canvas.SetTop(caseBody, 46);
        var caseGrid = new Grid();
        var lidSeam = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 9, 12, 0), Background = B(Colors.White, 0.32) };
        var led = new Ellipse { Width = 5, Height = 5, Fill = B(light, 0.95), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        caseGrid.Children.Add(lidSeam); caseGrid.Children.Add(led);
        caseBody.Child = caseGrid;
        _canvas.Children.Add(caseBody);

        var leftTranslate = new TranslateTransform(0, 14);
        var leftRotate = new RotateTransform(0, 11, 26);
        var leftGroup = new TransformGroup();
        leftGroup.Children.Add(leftRotate); leftGroup.Children.Add(leftTranslate);
        var leftBud = BuildBud(grad, light);
        leftBud.RenderTransform = leftGroup;
        leftBud.Opacity = 0.0;
        Canvas.SetLeft(leftBud, 28); Canvas.SetTop(leftBud, 10);
        _canvas.Children.Add(leftBud);

        var rightTranslate = new TranslateTransform(0, 14);
        var rightRotate = new RotateTransform(0, 11, 26);
        var rightGroup = new TransformGroup();
        rightGroup.Children.Add(rightRotate); rightGroup.Children.Add(rightTranslate);
        var rightBud = BuildBud(grad, light);
        rightBud.RenderTransform = rightGroup;
        rightBud.Opacity = 0.0;
        Canvas.SetLeft(rightBud, 70); Canvas.SetTop(rightBud, 10);
        _canvas.Children.Add(rightBud);

        To(sb, leftTranslate, TranslateTransform.XProperty, 0, -7, 0.58, 0.05, BackOut());
        To(sb, leftTranslate, TranslateTransform.YProperty, 14, -15, 0.62, 0.05, BackOut());
        To(sb, leftRotate, RotateTransform.AngleProperty, 0, -16, 0.62, 0.05, EaseOut());
        Anim(sb, leftBud, OpacityProperty, (0, 0, null), (0.05, 0, null), (0.33, 1, EaseOut()));

        To(sb, rightTranslate, TranslateTransform.XProperty, 0, 7, 0.58, 0.1, BackOut());
        To(sb, rightTranslate, TranslateTransform.YProperty, 14, -15, 0.62, 0.1, BackOut());
        To(sb, rightRotate, RotateTransform.AngleProperty, 0, 16, 0.62, 0.1, EaseOut());
        Anim(sb, rightBud, OpacityProperty, (0, 0, null), (0.1, 0, null), (0.38, 1, EaseOut()));

        var cs = new ScaleTransform(1, 1);
        caseBody.RenderTransformOrigin = new Point(0.5, 0.5);
        caseBody.RenderTransform = cs;
        Anim(sb, cs, ScaleTransform.ScaleXProperty, (0, 1, null), (0.22, 1.04, EaseOut()), (0.62, 1, EaseOut()));
        Anim(sb, cs, ScaleTransform.ScaleYProperty, (0, 1, null), (0.22, 1.04, EaseOut()), (0.62, 1, EaseOut()));

        Anim(sb, led, OpacityProperty, (0, 0.35, null), (0.35, 1, null), (1.1, 0.35, null));
    }

    private static Canvas BuildBud(Brush grad, Color light)
    {
        var c = new Canvas { Width = 22, Height = 44 };
        var ring = new Ellipse { Width = 17, Height = 17, Stroke = grad, StrokeThickness = 3.2, Fill = Brushes.Transparent };
        Canvas.SetLeft(ring, 1); Canvas.SetTop(ring, 0);
        var stem = new Border
        {
            Width = 12, Height = 29, CornerRadius = new CornerRadius(6.5),
            Background = grad, BorderBrush = B(Colors.White, 0.32), BorderThickness = new Thickness(0.8)
        };
        Canvas.SetLeft(stem, 5); Canvas.SetTop(stem, 12);
        var shine = new Ellipse { Width = 4, Height = 12, Fill = B(Colors.White, 0.42) };
        Canvas.SetLeft(shine, 9); Canvas.SetTop(shine, 18);
        c.Children.Add(stem); c.Children.Add(ring); c.Children.Add(shine);
        return c;
    }

    // ---------- 头戴耳机：耳罩浮动 + 声波 ----------
    private void BuildHeadphones(Storyboard sb, Color accent, Color light, Brush grad, Brush gradDeep, Brush soft)
    {
        var glow = new Ellipse { Width = 96, Height = 62, Fill = B(accent, 0.13), Effect = new BlurEffect { Radius = 16 } };
        Canvas.SetLeft(glow, 12); Canvas.SetTop(glow, 12); _canvas.Children.Add(glow);

        var rootTrans = new TranslateTransform(0, 8);
        var rootScale = new ScaleTransform(0.94, 0.94);
        var group = new TransformGroup(); group.Children.Add(rootScale); group.Children.Add(rootTrans);

        var band = new Path
        {
            Data = Geometry.Parse("M 26,52 C 26,8 94,8 94,52"),
            Stroke = grad, StrokeThickness = 8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Fill = Brushes.Transparent, RenderTransform = group, RenderTransformOrigin = new Point(0.5, 0.75)
        };
        _canvas.Children.Add(band);
        var bandShine = new Path
        {
            Data = Geometry.Parse("M 28,50 C 28,12 92,12 92,50"),
            Stroke = B(Colors.White, 0.28), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Fill = Brushes.Transparent, RenderTransform = group, RenderTransformOrigin = new Point(0.5, 0.75)
        };
        _canvas.Children.Add(bandShine);

        var leftCup = new Border
        {
            Width = 26, Height = 38, CornerRadius = new CornerRadius(13), Background = grad,
            BorderBrush = B(Colors.White, 0.3), BorderThickness = new Thickness(1),
            RenderTransform = group, RenderTransformOrigin = new Point(0.5, 0.5),
            Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35, Color = Colors.Black }
        };
        leftCup.Child = new Border { Width = 11, Height = 25, CornerRadius = new CornerRadius(5.5), Background = B(Colors.Black, 0.28), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Canvas.SetLeft(leftCup, 13); Canvas.SetTop(leftCup, 44); _canvas.Children.Add(leftCup);

        var rightCup = new Border
        {
            Width = 26, Height = 38, CornerRadius = new CornerRadius(13), Background = grad,
            BorderBrush = B(Colors.White, 0.3), BorderThickness = new Thickness(1),
            RenderTransform = group, RenderTransformOrigin = new Point(0.5, 0.5),
            Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = 0.35, Color = Colors.Black }
        };
        rightCup.Child = new Border { Width = 11, Height = 25, CornerRadius = new CornerRadius(5.5), Background = B(Colors.Black, 0.28), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Canvas.SetLeft(rightCup, 81); Canvas.SetTop(rightCup, 44); _canvas.Children.Add(rightCup);

        To(sb, rootTrans, TranslateTransform.YProperty, 8, 0, 0.7, 0, BackOut());
        To(sb, rootScale, ScaleTransform.ScaleXProperty, 0.94, 1, 0.7, 0, BackOut());
        To(sb, rootScale, ScaleTransform.ScaleYProperty, 0.94, 1, 0.7, 0, BackOut());

        for (int i = 0; i < 2; i++)
        {
            var waveL = new Path
            {
                Data = Geometry.Parse("M 10,42 C 4,50 4,58 10,66"),
                Stroke = B(accent, 0.9), StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Opacity = 0
            };
            var waveR = new Path
            {
                Data = Geometry.Parse("M 110,42 C 116,50 116,58 110,66"),
                Stroke = B(accent, 0.9), StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Opacity = 0
            };
            _canvas.Children.Insert(0, waveL);
            _canvas.Children.Insert(0, waveR);
            double begin = 0.26 + i * 0.17;
            var scL = new ScaleTransform(0.85, 0.85); waveL.RenderTransformOrigin = new Point(1, 0.5); waveL.RenderTransform = scL;
            var scR = new ScaleTransform(0.85, 0.85); waveR.RenderTransformOrigin = new Point(0, 0.5); waveR.RenderTransform = scR;
            Anim(sb, waveL, OpacityProperty, (0, 0, null), (begin, 0, EaseOut()), (begin + 0.16, 0.9, EaseOut()), (begin + 0.42, 0, null));
            Anim(sb, scL, ScaleTransform.ScaleXProperty, (0, 0.85, null), (begin, 0.85, null), (begin + 0.4, 1.22, EaseOut()));
            Anim(sb, scL, ScaleTransform.ScaleYProperty, (0, 0.85, null), (begin, 0.85, null), (begin + 0.4, 1.22, EaseOut()));
            Anim(sb, waveR, OpacityProperty, (0, 0, null), (begin, 0, EaseOut()), (begin + 0.16, 0.9, EaseOut()), (begin + 0.42, 0, null));
            Anim(sb, scR, ScaleTransform.ScaleXProperty, (0, 0.85, null), (begin, 0.85, null), (begin + 0.4, 1.22, EaseOut()));
            Anim(sb, scR, ScaleTransform.ScaleYProperty, (0, 0.85, null), (begin, 0.85, null), (begin + 0.4, 1.22, EaseOut()));
        }
    }

    // ---------- 手柄：上浮 + 灯条呼吸 ----------
    private void BuildController(Storyboard sb, Color accent, Color light, Brush grad, Brush soft)
    {
        var glow = new Ellipse { Width = 104, Height = 56, Fill = B(accent, 0.16), Effect = new BlurEffect { Radius = 18 } };
        Canvas.SetLeft(glow, 8); Canvas.SetTop(glow, 18); _canvas.Children.Add(glow);

        var trans = new TranslateTransform(0, 10);
        var scale = new ScaleTransform(0.94, 0.94);
        var group = new TransformGroup(); group.Children.Add(scale); group.Children.Add(trans);

        var body = new Path
        {
            Data = Geometry.Parse("M 30,31 C 42,25 78,25 90,31 C 102,36 110,59 101,68 C 94,75 84,63 76,59 C 68,55 52,55 44,59 C 36,63 26,75 19,68 C 10,59 18,36 30,31 Z"),
            Fill = grad, Stroke = B(Colors.White, 0.28), StrokeThickness = 1.2,
            RenderTransform = group, RenderTransformOrigin = new Point(0.5, 0.55),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 4, Opacity = 0.38, Color = Colors.Black }
        };
        _canvas.Children.Add(body);

        var bar = new Border
        {
            Width = 26, Height = 5, CornerRadius = new CornerRadius(2.5),
            Background = new SolidColorBrush(light), RenderTransform = group, RenderTransformOrigin = new Point(0.5, 0.5),
            Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 0, Opacity = 0.9, Color = accent }
        };
        Canvas.SetLeft(bar, 47); Canvas.SetTop(bar, 33); _canvas.Children.Add(bar);

        var dpadH = new Border { Width = 17, Height = 5.5, CornerRadius = new CornerRadius(2), Background = B(Colors.White, 0.82), RenderTransform = group, RenderTransformOrigin = new Point(0.5, 0.5) };
        var dpadV = new Border { Width = 5.5, Height = 17, CornerRadius = new CornerRadius(2), Background = B(Colors.White, 0.82), RenderTransform = group, RenderTransformOrigin = new Point(0.5, 0.5) };
        Canvas.SetLeft(dpadH, 30); Canvas.SetTop(dpadH, 44); _canvas.Children.Add(dpadH);
        Canvas.SetLeft(dpadV, 35.7); Canvas.SetTop(dpadV, 38.2); _canvas.Children.Add(dpadV);

        var btnPos = new[] { new Point(83, 36), new Point(90, 43.5), new Point(76, 43.5), new Point(83, 51) };
        Color[] btnColors = { Color.FromRgb(0x4E, 0xC3, 0x8A), Color.FromRgb(0xFF, 0x5D, 0x6E), Color.FromRgb(0x5D, 0x9B, 0xFF), Color.FromRgb(0xFF, 0xC2, 0x4D) };
        for (int i = 0; i < 4; i++)
        {
            var st = new ScaleTransform(1, 1);
            var b = new Ellipse { Width = 6.4, Height = 6.4, Fill = new SolidColorBrush(btnColors[i]), RenderTransform = st, RenderTransformOrigin = new Point(0.5, 0.5), Opacity = 0.92 };
            Canvas.SetLeft(b, btnPos[i].X - 3.2); Canvas.SetTop(b, btnPos[i].Y - 3.2);
            _canvas.Children.Add(b);
            double begin = 0.3 + i * 0.07;
            Anim(sb, st, ScaleTransform.ScaleXProperty, (0, 0.8, null), (begin, 0.8, EaseOut()), (begin + 0.16, 1.28, EaseOut()), (begin + 0.36, 1, EaseOut()));
            Anim(sb, st, ScaleTransform.ScaleYProperty, (0, 0.8, null), (begin, 0.8, EaseOut()), (begin + 0.16, 1.28, EaseOut()), (begin + 0.36, 1, EaseOut()));
        }

        To(sb, trans, TranslateTransform.YProperty, 10, 0, 0.72, 0, BackOut());
        To(sb, scale, ScaleTransform.ScaleXProperty, 0.94, 1, 0.72, 0, BackOut());
        To(sb, scale, ScaleTransform.ScaleYProperty, 0.94, 1, 0.72, 0, BackOut());

        Anim(sb, bar, OpacityProperty, (0, 0.45, null), (0.3, 1, EaseOut()), (1.1, 0.72, EaseOut()));
    }

    // ---------- 鼠标：滑动 + 指针轨迹 + 点击脉冲 ----------
    private void BuildMouse(Storyboard sb, Color accent, Color light, Brush grad, Brush gradDeep, Brush soft)
    {
        var glow = new Ellipse { Width = 80, Height = 64, Fill = B(accent, 0.15), Effect = new BlurEffect { Radius = 16 } };
        Canvas.SetLeft(glow, 16); Canvas.SetTop(glow, 10); _canvas.Children.Add(glow);

        var trans = new TranslateTransform(0, 12);
        var mouse = new Border
        {
            Width = 42, Height = 58, CornerRadius = new CornerRadius(20), Background = grad,
            BorderBrush = B(Colors.White, 0.35), BorderThickness = new Thickness(1.1),
            RenderTransform = trans, RenderTransformOrigin = new Point(0.5, 0.5),
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 4, Opacity = 0.4, Color = Colors.Black }
        };
        var mg = new Grid();
        mg.Children.Add(new Border { Width = 1.2, Height = 24, VerticalAlignment = VerticalAlignment.Top, Background = B(Colors.White, 0.28) });
        var wheelSt = new ScaleTransform(1, 1);
        var wheel = new Border
        {
            Width = 6, Height = 13, CornerRadius = new CornerRadius(3), Background = B(Colors.White, 0.88),
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = wheelSt
        };
        mg.Children.Add(wheel);
        mouse.Child = mg;
        Canvas.SetLeft(mouse, 34); Canvas.SetTop(mouse, 14); _canvas.Children.Add(mouse);

        var cursorTrans = new TranslateTransform(0, 0);
        var cursor = new Path
        {
            Data = Geometry.Parse("M 0,0 L 0,17 L 4.2,13 L 8.4,21 L 11.4,19.4 L 7.3,11.8 L 12.6,11 Z"),
            Fill = B(Colors.White, 0.95), Stroke = B(accent, 0.9), StrokeThickness = 0.8,
            RenderTransform = cursorTrans, Opacity = 0,
            Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 1, Opacity = 0.5, Color = Colors.Black }
        };
        Canvas.SetLeft(cursor, 22); Canvas.SetTop(cursor, 56); _canvas.Children.Add(cursor);

        To(sb, trans, TranslateTransform.YProperty, 12, 0, 0.65, 0, BackOut());
        To(sb, cursorTrans, TranslateTransform.XProperty, 0, 58, 0.72, 0.14, EaseOut());
        To(sb, cursorTrans, TranslateTransform.YProperty, 0, -38, 0.72, 0.14, EaseOut());
        Anim(sb, cursor, OpacityProperty, (0, 0, null), (0.12, 0, EaseOut()), (0.3, 1, EaseOut()), (0.74, 1, EaseOut()), (1.02, 0, EaseOut()));
        Anim(sb, wheelSt, ScaleTransform.ScaleXProperty, (0, 1, null), (0.34, 1, EaseOut()), (0.46, 1.28, EaseOut()), (0.66, 1, EaseOut()));
        Anim(sb, wheelSt, ScaleTransform.ScaleYProperty, (0, 1, null), (0.34, 1, EaseOut()), (0.46, 0.8, EaseOut()), (0.66, 1, EaseOut()));
    }

    // ---------- 键盘：按键波浪 ----------
    private void BuildKeyboard(Storyboard sb, Color accent, Color light, Brush grad, Brush soft)
    {
        var glow = new Ellipse { Width = 104, Height = 48, Fill = B(accent, 0.14), Effect = new BlurEffect { Radius = 16 } };
        Canvas.SetLeft(glow, 8); Canvas.SetTop(glow, 22); _canvas.Children.Add(glow);

        var trans = new TranslateTransform(0, 9);
        var board = new Border
        {
            Width = 102, Height = 48, CornerRadius = new CornerRadius(11), Background = grad,
            BorderBrush = B(Colors.White, 0.28), BorderThickness = new Thickness(1.1),
            RenderTransform = trans, RenderTransformOrigin = new Point(0.5, 0.5),
            Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 4, Opacity = 0.35, Color = Colors.Black }
        };
        var grid = new UniformGrid { Rows = 3, Columns = 6, Margin = new Thickness(10, 8, 10, 8) };
        for (int r = 0; r < 3; r++)
        {
            for (int c = 0; c < 6; c++)
            {
                var key = new Border { Height = 7.5, CornerRadius = new CornerRadius(2.2), Background = B(Colors.White, 0.3), Margin = new Thickness(2, 2.6, 2, 2.6), Opacity = 0.3 };
                grid.Children.Add(key);
                double begin = 0.1 + (r * 6 + c) * 0.035;
                Anim(sb, key, OpacityProperty, (0, 0.3, null), (begin, 0.3, EaseOut()), (begin + 0.14, 1, EaseOut()), (begin + 0.42, 0.3, EaseOut()));
            }
        }
        board.Child = grid;
        Canvas.SetLeft(board, 9); Canvas.SetTop(board, 18); _canvas.Children.Add(board);
        To(sb, trans, TranslateTransform.YProperty, 9, 0, 0.68, 0, BackOut());
    }

    private void BuildGeneric(Storyboard sb, Color accent, Color light, Brush soft)
    {
        var ring = new Ellipse { Width = 46, Height = 46, Stroke = new SolidColorBrush(accent), StrokeThickness = 2.5, Opacity = 0.7 };
        var sc = new ScaleTransform(0.8, 0.8);
        ring.RenderTransformOrigin = new Point(0.5, 0.5);
        ring.RenderTransform = sc;
        Canvas.SetLeft(ring, 37); Canvas.SetTop(ring, 19); _canvas.Children.Add(ring);
        var dot = new Ellipse { Width = 20, Height = 20, Fill = new LinearGradientBrush(light, accent, new Point(0, 0), new Point(1, 1)) };
        Canvas.SetLeft(dot, 50); Canvas.SetTop(dot, 32); _canvas.Children.Add(dot);
        To(sb, sc, ScaleTransform.ScaleXProperty, 0.7, 1.15, 0.65, 0, EaseOut());
        To(sb, sc, ScaleTransform.ScaleYProperty, 0.7, 1.15, 0.65, 0, EaseOut());
        To(sb, ring, OpacityProperty, 0.8, 0.35, 0.65, 0, EaseOut());
    }
}