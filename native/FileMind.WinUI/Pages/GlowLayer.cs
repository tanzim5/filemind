using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace FileMind.Pages;

/// <summary>The ambient background: a handful of large, soft blobs of colour (the accent and four companions) behind everything,
/// like out-of-focus lights. They are plain radial gradients, drawn once and never animated: a drifting backdrop under frosted glass
/// makes the compositor re-blur the glass every frame (measured at about 18% of a core, even idle), and the app must idle at 0.</summary>
internal sealed class GlowLayer
{
    private sealed record Blob(double X, double Y, double Size, double Hue, double Sat, double Light, double Weight);

    // Position and size are fractions of the window (size of the longer side); Hue is degrees away from the accent.
    private static readonly Blob[] Blobs =
    [
        new(0.06, 0.20, 0.62, 0,    0.92, 0.56, 1.00),
        new(0.80, 0.06, 0.66, 205,  0.88, 0.58, 0.95),
        new(0.68, 0.92, 0.62, -38,  0.88, 0.60, 0.90),
        new(0.22, 0.96, 0.55, 262,  0.80, 0.62, 0.85),
        new(1.00, 0.50, 0.50, 168,  0.85, 0.52, 0.85),
        new(0.46, 0.42, 0.42, 22,   0.92, 0.62, 0.50),
    ];

    private readonly Canvas _canvas;
    private readonly List<(Ellipse E, Blob B)> _items = [];
    private bool _on;
    private double _w, _h;

    public GlowLayer(Canvas canvas)
    {
        _canvas = canvas;
        foreach (var b in Blobs)
        {
            var e = new Ellipse { IsHitTestVisible = false, Fill = NewBrush() };
            _canvas.Children.Add(e);
            _items.Add((e, b));
        }
        _canvas.SizeChanged += (_, args) => { _w = args.NewSize.Width; _h = args.NewSize.Height; Layout(); };
    }

    private static RadialGradientBrush NewBrush()
    {
        var g = new RadialGradientBrush();
        foreach (var o in new[] { 0.0, 0.35, 0.65, 1.0 }) g.GradientStops.Add(new GradientStop { Offset = o });
        return g;
    }

    private static Color Hsl(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360;
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        (double r, double g, double b) = h switch { < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x), < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x) };
        return Color.FromArgb(255, (byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    private static double HueOf(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b)), d = mx - mn;
        if (d < 1e-6) return 20;
        var h = mx == r ? ((g - b) / d) % 6 : mx == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return h * 60;
    }

    /// <summary>Recolours for the theme and accent, and switches the layer on or off. Cheap: it only edits gradient stops.</summary>
    public void Update(Palette p, Color accent, bool on)
    {
        _on = on;
        _canvas.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        // Pastel wash on a light page, richer on dark, held back on black so true black stays dominant.
        var peak = p.Key == "light" ? 0.60 : p.Key == "dark" ? 0.58 : 0.34;
        var hue = HueOf(accent);
        foreach (var (e, b) in _items)
        {
            var c = Hsl(hue + b.Hue, b.Sat, p.Key == "light" ? Math.Min(0.72, b.Light + 0.10) : b.Light);
            var a = peak * b.Weight;
            var g = (RadialGradientBrush)e.Fill;
            double[] f = [1.0, 0.62, 0.22, 0.0];
            for (var i = 0; i < 4; i++) g.GradientStops[i].Color = Color.FromArgb((byte)Math.Round(255 * a * f[i]), c.R, c.G, c.B);
        }
        Layout();
    }

    private void Layout()
    {
        if (_w <= 0 || _h <= 0) return;
        var side = Math.Max(_w, _h * 1.25);
        foreach (var (e, b) in _items)
        {
            var d = b.Size * side;
            e.Width = e.Height = d;
            Canvas.SetLeft(e, b.X * _w - d / 2); Canvas.SetTop(e, b.Y * _h - d / 2);
        }
    }
}
