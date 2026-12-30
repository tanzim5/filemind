using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace FileMind.Pages;

/// <summary>Small drawn pictures for the welcome tour, so it never has to show anyone's own files. Drawn on a 160 by 108 grid.</summary>
internal static class MiniScene
{
    public const double Shape = 108.0 / 160;

    public static Border Make(string kind, double width, double round = 10)
    {
        var c = new Canvas { Width = 160, Height = 108 };
        switch (kind)
        {
            case "beach": Beach(c); break;
            case "car": Car(c); break;
            case "cat": Cat(c); break;
            case "invoice": Invoice(c); break;
            case "sound": Sound(c); break;
            case "city": City(c); break;
            case "balloon": Balloon(c); break;
            case "mountain": Mountain(c); break;
            default: Forest(c); break;
        }
        return new Border { Width = width, Height = Math.Round(width * Shape), CornerRadius = new CornerRadius(round), Child = new Viewbox { Stretch = Stretch.UniformToFill, Child = c } };
    }

    public static Color C(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    public static SolidColorBrush B(uint argb) => new(C(argb));
    public static LinearGradientBrush V(uint top, uint bottom) => new()
    {
        StartPoint = new Point(0, 0), EndPoint = new Point(0, 1),
        GradientStops = { new GradientStop { Color = C(top), Offset = 0 }, new GradientStop { Color = C(bottom), Offset = 1 } },
    };

    private static void Box(Canvas c, double x, double y, double w, double h, Brush fill, double r = 0)
    {
        var e = new Rectangle { Width = w, Height = h, Fill = fill, RadiusX = r, RadiusY = r };
        Canvas.SetLeft(e, x); Canvas.SetTop(e, y); c.Children.Add(e);
    }

    private static void Round(Canvas c, double x, double y, double w, double h, Brush fill)
    {
        var e = new Ellipse { Width = w, Height = h, Fill = fill };
        Canvas.SetLeft(e, x); Canvas.SetTop(e, y); c.Children.Add(e);
    }

    private static void Poly(Canvas c, Brush fill, params double[] xy)
    {
        var p = new Polygon { Fill = fill };
        for (var i = 0; i < xy.Length; i += 2) p.Points.Add(new Point(xy[i], xy[i + 1]));
        c.Children.Add(p);
    }

    private static void Curve(Canvas c, Brush ink, double thick, params double[] xy)
    {
        var f = new PathFigure { StartPoint = new Point(xy[0], xy[1]) };
        for (var i = 2; i < xy.Length; i += 4) f.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(xy[i], xy[i + 1]), Point2 = new Point(xy[i + 2], xy[i + 3]) });
        c.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = new PathGeometry { Figures = { f } }, Stroke = ink, StrokeThickness = thick, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
    }

    private static void Beach(Canvas c)
    {
        Box(c, 0, 0, 160, 66, V(0xFFFF8A5C, 0xFFFFD08A));
        Round(c, 62, 34, 38, 38, B(0xFFFFF1C9));
        Box(c, 0, 62, 160, 46, V(0xFF2F6F9F, 0xFF1E4C7A));
        foreach (var (x, y, w) in new[] { (66.0, 65.0, 30.0), (70, 71, 22), (64, 77, 34), (73, 83, 16) }) Box(c, x, y, w, 2, B(0xAAFFE3B0), 1);
        Poly(c, B(0xFFE9C48E), 0, 96, 46, 88, 104, 94, 160, 86, 160, 108, 0, 108);
        Curve(c, B(0xFF3A2B28), 3, 138, 98, 134, 70, 124, 50);
        foreach (var (x, y) in new[] { (104.0, 46.0), (110, 36), (128, 34), (142, 42), (140, 56) }) Curve(c, B(0xFF3A2B28), 3, 124, 50, (124 + x) / 2, Math.Min(50, y) - 5, x, y);
    }

    private static void Car(Canvas c)
    {
        Box(c, 0, 0, 160, 108, V(0xFF0B1030, 0xFF27306B));
        Round(c, 126, 12, 15, 15, B(0xFFF4EBCB));
        foreach (var (x, h) in new[] { (4.0, 46.0), (26, 34), (46, 54), (72, 40), (96, 50), (122, 36), (142, 46) })
        {
            Box(c, x, 84 - h, 18, h, B(0xFF151B45));
            for (var i = 0; i < 3; i++) Box(c, x + 4 + (i % 2) * 7, 90 - h + i * 9, 3, 4, B(0xCCFFD77A));
        }
        Box(c, 0, 82, 160, 26, B(0xFF14172B));
        foreach (var x in new[] { 8.0, 52, 96, 140 }) Box(c, x, 98, 18, 2, B(0x66FFFFFF));
        Poly(c, new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0), GradientStops = { new GradientStop { Color = C(0xAAFFF0B0), Offset = 0 }, new GradientStop { Color = C(0x00FFF0B0), Offset = 1 } } }, 112, 74, 160, 64, 160, 94, 112, 80);
        Poly(c, B(0xFFC22F2F), 50, 68, 60, 55, 86, 55, 100, 68);
        Poly(c, B(0xFF9FC4E8), 56, 67, 63, 58, 72, 58, 72, 67); Poly(c, B(0xFF9FC4E8), 75, 67, 75, 58, 84, 58, 93, 67);
        Box(c, 34, 66, 80, 18, V(0xFFF0443E, 0xFFB62525), 7);
        Round(c, 43, 76, 16, 16, B(0xFF0A0B14)); Round(c, 47, 80, 8, 8, B(0xFFB9BECB));
        Round(c, 88, 76, 16, 16, B(0xFF0A0B14)); Round(c, 92, 80, 8, 8, B(0xFFB9BECB));
    }

    private static void Cat(Canvas c)
    {
        Box(c, 0, 0, 160, 108, V(0xFFF7D58B, 0xFFEFB062));
        Box(c, 14, 52, 132, 46, B(0xFF1F7F7A), 12); Box(c, 22, 66, 116, 34, B(0xFF2B9A92), 9);
        Curve(c, B(0xFFDD7A2B), 8, 50, 76, 28, 76, 32, 58);
        Round(c, 44, 46, 66, 38, B(0xFFEE8D3C));
        Poly(c, B(0xFFEE8D3C), 90, 50, 91, 32, 103, 42); Poly(c, B(0xFFEE8D3C), 106, 42, 119, 32, 119, 52);
        Round(c, 88, 38, 33, 29, B(0xFFF29A4A));
        foreach (var x in new[] { 60.0, 70, 80 }) Curve(c, B(0xFFC9651C), 3, x, 48, x + 3, 53, x + 1, 60);
        Curve(c, B(0xFF5A2B10), 1.8, 95, 52, 98, 55, 101, 52); Curve(c, B(0xFF5A2B10), 1.8, 108, 52, 111, 55, 114, 52);
        Poly(c, B(0xFFB04A3A), 102.5, 56, 106.5, 56, 104.5, 58.5);
    }

    private static void Invoice(Canvas c)
    {
        Box(c, 0, 0, 160, 108, V(0xFFDDE4F1, 0xFFB9C5DB));
        Box(c, 45, 13, 74, 100, B(0x33203050), 3); Box(c, 42, 9, 74, 100, B(0xFFFFFFFF), 3);
        Round(c, 50, 17, 14, 14, B(0xFF2F6BFF)); Round(c, 54, 21, 6, 6, B(0xFFFFFFFF));
        Box(c, 82, 19, 26, 4, B(0xFF2A3142), 1); Box(c, 90, 26, 18, 2.5, B(0xFFA9B2C4), 1);
        for (var i = 0; i < 5; i++) { Box(c, 50, 42 + i * 9, 34 - i % 2 * 7, 3, B(0xFFB4BCCC), 1); Box(c, 96, 42 + i * 9, 12, 3, B(0xFFB4BCCC), 1); }
        Box(c, 50, 88, 58, 1, B(0xFFD4DAE6)); Box(c, 86, 93, 22, 5, B(0xFF2F6BFF), 1);
    }

    private static void Sound(Canvas c)
    {
        Box(c, 0, 0, 160, 108, V(0xFF7A3FF2, 0xFF33156F));
        double[] h = [10, 22, 34, 18, 46, 62, 40, 70, 52, 30, 58, 38, 20, 30, 14];
        for (var i = 0; i < h.Length; i++) Box(c, 21 + i * 8, 54 - h[i] / 2, 4, h[i], B(i < 8 ? 0xFFFFFFFF : 0x88FFFFFF), 2);
    }

    private static void City(Canvas c)
    {
        Box(c, 0, 0, 160, 108, V(0xFF2A1B5E, 0xFFFF8069));
        Round(c, 24, 52, 30, 30, B(0x99FFE0A8));
        foreach (var (x, h, w) in new[] { (0.0, 40.0, 22.0), (20, 58, 16), (40, 44, 24), (68, 74, 18), (90, 52, 22), (116, 64, 16), (136, 46, 26) })
        {
            Box(c, x, 108 - h, w, h, B(0xFF1B1238));
            for (var y = 0; y < h / 12 - 1; y++) for (var k = 0; k < w / 8 - 1; k++) if ((y * 3 + k * 5 + (int)x) % 4 != 0) Box(c, x + 4 + k * 7, 114 - h + y * 11, 3, 5, B(0xFFFFCF7D));
        }
        Box(c, 76.5, 22, 1.5, 14, B(0xFF1B1238));
    }

    private static void Balloon(Canvas c)
    {
        Box(c, 0, 0, 160, 108, V(0xFF58B4F5, 0xFFD9F1FF));
        Round(c, 6, 66, 44, 15, B(0xE6FFFFFF)); Round(c, 22, 59, 32, 18, B(0xE6FFFFFF)); Round(c, 116, 28, 36, 13, B(0xCCFFFFFF)); Round(c, 126, 22, 22, 14, B(0xCCFFFFFF));
        Round(c, 56, 10, 50, 54, B(0xFFF25C54)); Round(c, 65, 10, 32, 54, B(0xFFFFD166)); Round(c, 74, 10, 14, 54, B(0xFFF25C54));
        Curve(c, B(0xFF6B4A35), 1.2, 68, 58, 72, 66, 76, 74); Curve(c, B(0xFF6B4A35), 1.2, 94, 58, 90, 66, 86, 74);
        Box(c, 75, 74, 12, 9, B(0xFF8A5A3B), 2);
    }

    private static void Mountain(Canvas c)
    {
        Box(c, 0, 0, 160, 108, V(0xFF4353A8, 0xFFF4B0B8));
        Round(c, 112, 16, 16, 16, B(0xFFFFF3E2));
        Poly(c, B(0xFF7C7FBF), 0, 82, 34, 42, 62, 70, 92, 34, 134, 78, 160, 60, 160, 108, 0, 108);
        Poly(c, B(0xFF333D7A), 10, 108, 62, 36, 118, 108); Poly(c, B(0xFFF5F6FF), 62, 36, 50, 53, 58, 50, 63, 57, 68, 50, 75, 53);
        Poly(c, B(0xFF252D60), 74, 108, 120, 56, 160, 100, 160, 108); Poly(c, B(0xFFE6E9FF), 120, 56, 110, 67, 118, 65, 123, 70, 129, 66);
    }

    private static void Forest(Canvas c)
    {
        Box(c, 0, 0, 160, 108, V(0xFFBFE3B4, 0xFF5FA873));
        void Tree(double x, double y, double s, uint ink) { for (var i = 0; i < 3; i++) Poly(c, B(ink), x, y + i * 13 * s, x - (11 + i * 4) * s, y + (20 + i * 14) * s, x + (11 + i * 4) * s, y + (20 + i * 14) * s); }
        foreach (var x in new[] { 10.0, 34, 58, 84, 108, 132, 154 }) Tree(x, 34 + x % 7 * 2, 0.9, 0xFF3F8A5E);
        Box(c, 0, 84, 160, 24, B(0xFF1D5A41));
        foreach (var x in new[] { 22.0, 72, 122 }) Tree(x, 34 + x % 5 * 3, 1.25, 0xFF1D5A41);
        Curve(c, B(0xFFE8D9A8), 7, 92, 110, 84, 96, 100, 88);
    }
}
