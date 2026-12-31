using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AuraIsland.Services;

namespace AuraIsland.Controls;

public static class UiKit
{
    public static Brush C(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
    public static Color Col(string hex) => (Color)ColorConverter.ConvertFromString(hex)!;

    public static SolidColorBrush Alpha(Color c, double a)
    {
        a = Math.Clamp(a, 0, 1);
        return new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * a), c.R, c.G, c.B));
    }

    public static TextBlock Text(string text, double size, Brush fg, FontWeight? weight = null)
        => new()
        {
            Text = text,
            FontSize = size,
            Foreground = fg,
            FontWeight = weight ?? FontWeights.Normal
        };

    public static Brush Fore(ThemeSnapshot theme) => new SolidColorBrush(theme.Primary);
    public static Brush Sub(ThemeSnapshot theme) => new SolidColorBrush(theme.Secondary);
    public static Brush Mute(ThemeSnapshot theme) => new SolidColorBrush(theme.Tertiary);

    public static Style ChipStyle { get; } = BuildChipStyle();

    private static Style BuildChipStyle()
    {
        var s = new Style(typeof(Button));
        s.Setters.Add(new Setter(Button.CursorProperty, Cursors.Hand));
        s.Setters.Add(new Setter(Button.BorderThicknessProperty, new Thickness(1)));
        s.Setters.Add(new Setter(Button.PaddingProperty, new Thickness(10, 5, 10, 5)));
        s.Setters.Add(new Setter(Button.MarginProperty, new Thickness(0, 0, 6, 5)));
        s.Setters.Add(new Setter(Button.FontSizeProperty, 11.5));
        var t = new ControlTemplate(typeof(Button));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
        bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
        bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        bd.AppendChild(cp);
        t.VisualTree = bd;
        s.Setters.Add(new Setter(Button.TemplateProperty, t));
        return s;
    }

    public static Button Chip(string text, object tag, RoutedEventHandler onClick)
    {
        var b = new Button
        {
            Style = ChipStyle,
            Content = text,
            Tag = tag
        };
        b.Click += onClick;
        return b;
    }

    public static void StyleChip(Button b, bool selected, ThemeSnapshot theme, AppSettings s)
    {
        if (selected)
        {
            b.Background = new SolidColorBrush(theme.AccentSoft);
            b.Foreground = new SolidColorBrush(theme.Accent);
            b.BorderBrush = Alpha(theme.Accent, theme.UseLightText ? 0.42 : 0.28);
            b.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            b.Background = theme.HasImage ? new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)) : new SolidColorBrush(theme.ChipBg);
            b.Foreground = new SolidColorBrush(theme.Primary);
            b.BorderBrush = Brushes.Transparent;
            b.FontWeight = FontWeights.Normal;
        }
    }

    public static Button ActionButton(string text, Action onClick, bool primary = false, Color accent = default)
    {
        var b = new Button
        {
            Style = ChipStyle,
            Content = text,
            Padding = new Thickness(11, 6, 11, 6),
            Margin = new Thickness(0, 0, 6, 4)
        };
        if (primary)
        {
            Color ac = accent == default ? Col("#6E8CFF") : accent;
            b.Background = new LinearGradientBrush(ac, UiMix(ac, Colors.White, 0.14), 0);
            b.Foreground = Brushes.White;
            b.BorderBrush = Brushes.Transparent;
            b.FontWeight = FontWeights.SemiBold;
        }
        b.Click += (_, _) => onClick();
        return b;
    }

    public static Color UiMix(Color a, Color b, double t)
        => Color.FromRgb(
            (byte)(a.R + (b.R - a.R) * t),
            (byte)(a.G + (b.G - a.G) * t),
            (byte)(a.B + (b.B - a.B) * t));

    public static void StylePlainButton(Button b, ThemeSnapshot theme)
    {
        if (b.Style != ChipStyle) b.Style = ChipStyle;
        b.Background = theme.HasImage ? new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)) : new SolidColorBrush(theme.ChipBg);
        b.Foreground = new SolidColorBrush(theme.Primary);
        b.BorderBrush = new SolidColorBrush(theme.Border);
    }

    public static Border Card(double cornerRadius, Thickness? margin = null, Thickness? padding = null)
        => new()
        {
            CornerRadius = new CornerRadius(cornerRadius),
            BorderThickness = new Thickness(1),
            Padding = padding ?? new Thickness(12, 10, 12, 10),
            Margin = margin ?? new Thickness(0, 0, 0, 8)
        };

    public static void ApplyGlass(Border card, ThemeSnapshot theme, AppSettings s, bool hero = false)
    {
        if (theme.HasImage)
        {
            double alpha = Math.Clamp(0.62 - s.GlassTransparency * 0.62, 0.14, 0.56);
            if (hero) alpha = Math.Min(0.6, alpha + 0.06);
            var top = Color.FromArgb((byte)Math.Clamp((int)Math.Round(alpha * 255 * 1.08), 24, 170), 24, 30, 46);
            var bot = Color.FromArgb((byte)Math.Clamp((int)Math.Round(alpha * 255), 22, 155), 13, 18, 30);
            card.Background = new LinearGradientBrush(top, bot, 90);
            card.BorderBrush = new SolidColorBrush(Color.FromArgb(hero ? (byte)0x4A : (byte)0x38, 255, 255, 255));
        }
        else
        {
            double k = Math.Clamp(0.35 + s.GlassTransparency * 0.9, 0.4, 1.0);
            byte a = (byte)Math.Clamp((int)Math.Round(theme.ChipBg.A * k), 14, 110);
            Color baseC = theme.UseLightText ? Colors.White : Colors.Black;
            var top = Color.FromArgb(a, baseC.R, baseC.G, baseC.B);
            card.Background = new LinearGradientBrush(top, Color.FromArgb((byte)(a * 0.8), baseC.R, baseC.G, baseC.B), 90);
            card.BorderBrush = new SolidColorBrush(theme.Border);
        }
    }

    public static TextBox Input(string tooltip, double minHeight = 34)
    {
        var tb = new TextBox
        {
            ToolTip = tooltip,
            MinHeight = minHeight,
            Background = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Foreground = Brushes.White,
            CaretBrush = Brushes.White,
            Padding = new Thickness(9, 5, 9, 5),
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 12,
            SelectionBrush = new SolidColorBrush(Color.FromArgb(120, 110, 140, 255))
        };
        var t = new ControlTemplate(typeof(TextBox));
        var bd = new FrameworkElementFactory(typeof(Border));
        bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Border.BackgroundProperty));
        bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Border.BorderBrushProperty));
        bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Border.BorderThicknessProperty));
        bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Border.PaddingProperty));
        var grid = new FrameworkElementFactory(typeof(Grid));
        var host = new FrameworkElementFactory(typeof(ScrollViewer));
        host.Name = "PART_ContentHost";
        var ph = new FrameworkElementFactory(typeof(TextBlock));
        ph.Name = "PART_Placeholder";
        ph.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        ph.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromArgb(128, 255, 255, 255)));
        ph.SetValue(TextBlock.FontSizeProperty, 11.5);
        ph.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        ph.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        ph.SetValue(UIElement.IsHitTestVisibleProperty, false);
        ph.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        ph.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("ToolTip")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        grid.AppendChild(host);
        grid.AppendChild(ph);
        bd.AppendChild(grid);
        t.VisualTree = bd;
        var trEmpty = new Trigger { Property = TextBox.TextProperty, Value = "" };
        trEmpty.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "PART_Placeholder"));
        t.Triggers.Add(trEmpty);
        var st = new Style(typeof(TextBox));
        st.Setters.Add(new Setter(TextBox.TemplateProperty, t));
        tb.Style = st;
        return tb;
    }
}
