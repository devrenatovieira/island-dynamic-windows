// SPDX-License-Identifier: GPL-3.0-or-later
// Small builders so views read as layout, not boilerplate.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Island.App;

static class Ui
{
    public static T Res<T>(string key) where T : class => (T)Application.Current.FindResource(key);

    public static FontFamily IconFont => Res<FontFamily>("IconFont");
    public static FontFamily DisplayFont => Res<FontFamily>("DisplayFont");
    public static Brush Fg => Res<Brush>("Fg");
    public static Brush FgDim => Res<Brush>("FgDim");
    public static Brush FgFaint => Res<Brush>("FgFaint");
    public static Brush Surface => Res<Brush>("Surface");

    public static Color ParseColor(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return fallback;
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch (FormatException)
        {
            return fallback;
        }
    }

    public static SolidColorBrush Brush(string? hex, Color fallback = default)
    {
        var b = new SolidColorBrush(ParseColor(hex, fallback == default ? Colors.White : fallback));
        b.Freeze();
        return b;
    }

    public static TextBlock Text(string text, double size = 13, FontWeight? weight = null, Brush? fg = null, bool trim = true)
    {
        var t = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight ?? FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (fg is not null)
            t.Foreground = fg;
        if (trim)
            t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    public static TextBlock Icon(string glyph, double size = 14, Brush? fg = null) => new()
    {
        Text = glyph,
        FontFamily = IconFont,
        FontSize = size,
        Foreground = fg ?? Fg,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    public static Button IconButton(string glyph, string tip, Action click, double size = 16)
    {
        var b = new Button { Content = glyph, FontSize = size, ToolTip = tip, Style = Res<Style>("IconButton") };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Pill(string label, Action click, bool primary = false, string? glyph = null)
    {
        object content = label;
        if (glyph is not null)
        {
            var row = Row(6);
            row.Children.Add(Icon(glyph, 13));
            row.Children.Add(Text(label));
            content = row;
        }
        var b = new Button { Content = content, Style = Res<Style>(primary ? "PrimaryButton" : "IslandButton") };
        System.Windows.Automation.AutomationProperties.SetName(b, label);
        b.Click += (_, _) => click();
        return b;
    }

    public static StackPanel Row(double gap = 8, params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var c in children)
            p.Children.Add(c);
        if (gap > 0)
            Space(p, gap);
        return p;
    }

    public static StackPanel Column(double gap = 8, params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var c in children)
            p.Children.Add(c);
        if (gap > 0)
            Space(p, gap);
        return p;
    }

    /// <summary>Gap between the children of a stack, now and for children added later.</summary>
    static void Space(StackPanel p, double gap)
    {
        void Apply()
        {
            for (var i = 0; i < p.Children.Count; i++)
            {
                if (p.Children[i] is not FrameworkElement fe)
                    continue;
                var m = fe.Margin;
                var lead = i == 0 ? 0 : gap;
                fe.Margin = p.Orientation == Orientation.Horizontal
                    ? new Thickness(lead, m.Top, m.Right, m.Bottom)
                    : new Thickness(m.Left, lead, m.Right, m.Bottom);
            }
        }
        Apply();
        p.LayoutUpdated += (_, _) => { if (p.Tag is not int n || n != p.Children.Count) { p.Tag = p.Children.Count; Apply(); } };
    }

    /// <summary>A rounded card on the dark surface.</summary>
    public static Border Card(UIElement child, double padding = 12) => new()
    {
        Background = Surface,
        CornerRadius = new CornerRadius(16),
        Padding = new Thickness(padding),
        Child = child,
    };

    /// <summary>Rounded image from a file path or URI; null when it cannot be read.</summary>
    public static Border? Image(string? source, double size, double radius = 8)
    {
        var bmp = LoadBitmap(source, (int)(size * 2));
        if (bmp is null)
            return null;
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(radius),
            Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill },
        };
    }

    public static BitmapImage? LoadBitmap(string? source, int decodeWidth)
    {
        if (string.IsNullOrEmpty(source))
            return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(source, UriKind.RelativeOrAbsolute);
            bmp.DecodePixelWidth = decodeWidth;
            bmp.CacheOption = BitmapCacheOption.OnLoad; // do not keep the file locked
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UriFormatException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>A ring that fills clockwise from the top (timers).</summary>
sealed class ProgressRing : Grid
{
    readonly System.Windows.Shapes.Path _arc;
    readonly double _size;
    readonly double _thickness;

    public ProgressRing(double size, double thickness, Brush color, double progress = 0)
    {
        _size = size;
        _thickness = thickness;
        Width = Height = size;
        Children.Add(new System.Windows.Shapes.Ellipse
        {
            Stroke = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = thickness,
        });
        _arc = new System.Windows.Shapes.Path
        {
            Stroke = color,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
        };
        Children.Add(_arc);
        SetProgress(progress);
    }

    public void SetProgress(double p)
    {
        p = Math.Clamp(p, 0, 1);
        var r = (_size - _thickness) / 2;
        var c = _size / 2;
        if (p <= 0)
        {
            _arc.Data = null;
            return;
        }
        if (p >= 0.9999)
        {
            _arc.Data = new EllipseGeometry(new Point(c, c), r, r);
            return;
        }
        var angle = p * 2 * Math.PI;
        var end = new Point(c + r * Math.Sin(angle), c - r * Math.Cos(angle));
        var figure = new PathFigure { StartPoint = new Point(c, c - r), IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0, p > 0.5, SweepDirection.Clockwise, true));
        var geo = new PathGeometry([figure]);
        geo.Freeze();
        _arc.Data = geo;
    }
}
