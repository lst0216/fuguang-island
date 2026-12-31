using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AuraIsland.Ui;

/// <summary>矢量天气图标：sunny / partly / cloudy / rain / thunder / snow / fog / night。</summary>
public sealed class WeatherGlyph : Viewbox
{
    public static readonly DependencyProperty CodeProperty =
        DependencyProperty.Register(nameof(Code), typeof(string), typeof(WeatherGlyph),
            new PropertyMetadata("cloudy", OnChanged));
    public static readonly DependencyProperty DarkProperty =
        DependencyProperty.Register(nameof(Dark), typeof(bool), typeof(WeatherGlyph),
            new PropertyMetadata(true, OnChanged));

    public string Code { get => (string)GetValue(CodeProperty); set => SetValue(CodeProperty, value); }
    public bool Dark { get => (bool)GetValue(DarkProperty); set => SetValue(DarkProperty, value); }

    private readonly Canvas _canvas = new() { Width = 48, Height = 48 };

    public WeatherGlyph()
    {
        Stretch = Stretch.Uniform;
        Child = _canvas;
        Build();
    }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((WeatherGlyph)d).Build();

    private static SolidColorBrush Br(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    private void Build()
    {
        _canvas.Children.Clear();
        string code = Code ?? "cloudy";
        bool dark = Dark;
        var cloud = Br(dark ? "#E8EEF8" : "#7B879B");
        var cloudShadow = Br(dark ? "#C6D2E4" : "#697588");
        var sun = Br("#FFC85C");
        var rain = Br("#6FB9FF");
        var snow = Br("#D9EEFF");
        var moon = Br("#FFD98A");

        bool showSun = code is "sunny" or "partly";
        if (code == "night")
        {
            var m = new Path
            {
                Data = Geometry.Parse("M 31,7 A 16,16 0 1 0 39,34 A 12.5,12.5 0 1 1 31,7 Z"),
                Fill = moon
            };
            _canvas.Children.Add(m);
            var star = new Path { Data = Geometry.Parse("M 14,12 L 15.6,16 L 20,16.5 L 16.6,19.4 L 17.7,23.6 L 14,21.4 L 10.3,23.6 L 11.4,19.4 L 8,16.5 L 12.4,16 Z"), Fill = moon, Opacity = 0.9 };
            _canvas.Children.Add(star);
            var cloudSmall = new Path { Data = Geometry.Parse("M 22,38 C 17,38 17,32 21,31.5 C 21,26 28,24 32,27.5 C 36,25 42,28 41,33 C 45,34 44,38 40,38 Z"), Fill = cloud, Opacity = 0.85 };
            _canvas.Children.Add(cloudSmall);
            return;
        }

        if (showSun)
        {
            double cx = code == "partly" ? 31 : 24, cy = code == "partly" ? 16 : 21, r = code == "partly" ? 7.5 : 9;
            var sunEl = new Ellipse { Width = r * 2, Height = r * 2, Fill = sun };
            Canvas.SetLeft(sunEl, cx - r); Canvas.SetTop(sunEl, cy - r);
            _canvas.Children.Add(sunEl);
            for (int i = 0; i < 8; i++)
            {
                double ang = i * Math.PI / 4;
                var line = new Line
                {
                    X1 = cx + Math.Cos(ang) * (r + 3), Y1 = cy + Math.Sin(ang) * (r + 3),
                    X2 = cx + Math.Cos(ang) * (r + 6), Y2 = cy + Math.Sin(ang) * (r + 6),
                    Stroke = sun, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                };
                _canvas.Children.Add(line);
            }
            if (code == "sunny") return;
        }

        double cyOff = code is "partly" or "cloudy" or "fog" ? 4 : 0;
        if (code is "cloudy" or "fog")
        {
            var backCloud = new Path { Data = Geometry.Parse("M 8,30 C 3,30 3,24 8,23 C 9,17 17,15 22,19 C 27,16 34,19 34,25 C 38,26 37,30 33,30 Z"), Fill = cloudShadow, Opacity = 0.65 };
            _canvas.Children.Add(backCloud);
            Canvas.SetLeft(backCloud, 6); Canvas.SetTop(backCloud, 2 + cyOff * 0.5);
        }

        var cloudPath = new Path
        {
            Data = Geometry.Parse("M 11,31 C 3,31 3,21 10,20 C 10,12 20,8 27,13 C 33,9 42,13 41,22 C 46,23 46,31 39,31 Z"),
            Fill = cloud
        };
        Canvas.SetLeft(cloudPath, code == "partly" ? 4 : 2);
        Canvas.SetTop(cloudPath, (code == "cloudy" ? 8 : code == "partly" ? 10 : 2));
        _canvas.Children.Add(cloudPath);

        if (code == "rain")
        {
            for (int i = 0; i < 3; i++)
            {
                var l = new Line { X1 = 16 + i * 8, Y1 = 35, X2 = 13 + i * 8, Y2 = 43, Stroke = rain, StrokeThickness = 2.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                _canvas.Children.Add(l);
            }
        }
        else if (code == "thunder")
        {
            var bolt = new Path { Data = Geometry.Parse("M 25,33 L 19,42 L 25,42 L 22,48 L 32,38 L 26,38 L 29,33 Z"), Fill = Br("#FFD166") };
            _canvas.Children.Add(bolt);
        }
        else if (code == "snow")
        {
            for (int i = 0; i < 3; i++)
            {
                var cx = 16 + i * 8; var cy = 38 + (i % 2) * 3;
                var d = new Ellipse { Width = 4, Height = 4, Fill = snow };
                Canvas.SetLeft(d, cx - 2); Canvas.SetTop(d, cy - 2);
                _canvas.Children.Add(d);
            }
        }
        else if (code == "fog")
        {
            for (int i = 0; i < 3; i++)
            {
                var l = new Line { X1 = 11 + i * 3, Y1 = 35 + i * 4, X2 = 37 - i * 3, Y2 = 35 + i * 4, Stroke = cloud, StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Opacity = 0.85 };
                _canvas.Children.Add(l);
            }
        }
    }
}