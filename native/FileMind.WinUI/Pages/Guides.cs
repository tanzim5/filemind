using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace FileMind.Pages;

/// <summary>Something with edges the pointer can light up. <paramref name="Note"/> is shown under its corner (a picture's size).</summary>
internal readonly record struct GuideBox(Rect Area, float Radius, string? Note = null);

/// <summary>Guide lines around the pointer. The edges of whatever is near it light up as it passes, with what the canvas of a design
/// tool has: small handles on the corners, dashed lines that run on past them, and how big a picture is.
/// <see cref="Plain"/> is only the light, and only on the one thing the pointer is on. The lines are drawn once and only the light moves, on Windows' composition thread, so following the pointer costs next to nothing and standing still nothing.</summary>
internal sealed class Guides
{
    private const float Reach = 250, CornerReach = 130, Run = 340;

    private readonly Canvas _host;
    private readonly Action<Rect, List<GuideBox>> _find;
    private readonly Compositor _c;
    private readonly ShapeVisual _drawing;
    private readonly SpriteVisual _light;                       // never drawn: its position is where the light is
    private readonly CompositionRadialGradientBrush _edge, _dash, _corner, _hole;
    private readonly List<CompositionRoundedRectangleGeometry> _edges = [];
    private readonly List<CompositionLineGeometry> _lines = [];
    private readonly List<CompositionRectangleGeometry> _corners = [];
    private readonly CompositionRoundedRectangleGeometry _glintPath;
    private readonly CompositionColorBrush _glintInk;
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private Rect _glinted;
    private readonly CompositionContainerShape _edgeLayer, _lineLayer, _cornerLayer;
    private readonly TextBlock _note = new() { FontSize = 9.5, FontFamily = new FontFamily("Cascadia Mono, Consolas"), CharacterSpacing = 20 };
    private readonly Border _noteBox = new() { Padding = new Thickness(4, 0, 4, 1), CornerRadius = new CornerRadius(2), IsHitTestVisible = false, Opacity = 0 };
    private readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private readonly List<GuideBox> _boxes = [];
    private Point _at, _foundAt;
    private long _foundWhen;
    private Rect _active;
    private bool _shown, _pausing, _dark, _lit, _plain;

    /// <summary>Only the light on the edge of what the pointer is on, without lines, handles and sizes.</summary>
    public bool Plain
    {
        get => _plain;
        set
        {
            if (_plain == value) return;
            _plain = value;
            _edge.EllipseRadius = new Vector2(value ? 110 : Reach);
            if (_shown && !_pausing) Find();
        }
    }

    /// <param name="host">An empty layer over the page; it never takes a click.</param>
    /// <param name="find">Adds what has edges inside an area of that layer.</param>
    public Guides(Canvas host, Action<Rect, List<GuideBox>> find)
    {
        _host = host; _find = find;
        host.IsHitTestVisible = false;
        _c = ElementCompositionPreview.GetElementVisual(host).Compositor;
        _light = _c.CreateSpriteVisual();
        _edge = Light(Reach); _dash = Light(Reach * 1.15f); _corner = Light(CornerReach); _hole = Light(CornerReach);
        _drawing = _c.CreateShapeVisual();
        _drawing.RelativeSizeAdjustment = Vector2.One;
        _drawing.Opacity = 0;
        foreach (var layer in new[] { _lineLayer = _c.CreateContainerShape(), _edgeLayer = _c.CreateContainerShape(), _cornerLayer = _c.CreateContainerShape() }) _drawing.Shapes.Add(layer);
        _glintPath = _c.CreateRoundedRectangleGeometry();
        _glintInk = _c.CreateColorBrush(default);
        var glint = _c.CreateSpriteShape(_glintPath);
        glint.StrokeBrush = _glintInk; glint.StrokeThickness = 1.5f; glint.StrokeStartCap = glint.StrokeEndCap = CompositionStrokeCap.Round;
        _drawing.Shapes.Add(glint);
        _rest.Tick += (_, _) => { _rest.Stop(); Glint(); };
        var all = _c.CreateContainerVisual();
        all.RelativeSizeAdjustment = Vector2.One;
        all.Children.InsertAtTop(_light); all.Children.InsertAtTop(_drawing);
        ElementCompositionPreview.SetElementChildVisual(host, all);
        _noteBox.Child = _note;
        _noteBox.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
        host.Children.Add(_noteBox);
        _later.Tick += (_, _) => { _later.Stop(); _later.Interval = TimeSpan.FromMilliseconds(30); _pausing = false; if (_shown) Find(); };
        host.LayoutUpdated += (_, _) =>
        {
            if (!_shown || _later.IsEnabled) return;
            _later.Interval = TimeSpan.FromMilliseconds(90); _later.Start();      // something moved: look again
        };
        Recolour(true);
    }

    private CompositionRadialGradientBrush Light(float radius)
    {
        var b = _c.CreateRadialGradientBrush();
        b.MappingMode = CompositionMappingMode.Absolute;
        b.EllipseRadius = new Vector2(radius);
        foreach (var at in new[] { 0f, 0.45f, 1f }) b.ColorStops.Add(_c.CreateColorGradientStop(at, default));
        var follow = _c.CreateExpressionAnimation("Vector2(light.Offset.X, light.Offset.Y)");
        follow.SetReferenceParameter("light", _light);
        b.StartAnimation("EllipseCenter", follow);
        return b;
    }

    /// <summary>White light on dark themes, ink on light ones.</summary>
    public void Recolour(bool force = false)
    {
        var p = ThemeEngine.Find(AppRuntime.Current.Settings.Theme);
        if (!force && _dark == p.Dark) return;
        _dark = p.Dark;
        void Set(CompositionRadialGradientBrush b, byte strong, Color c)
        {
            b.ColorStops[0].Color = Color.FromArgb(strong, c.R, c.G, c.B);
            b.ColorStops[1].Color = Color.FromArgb((byte)(strong * 0.55), c.R, c.G, c.B);
            b.ColorStops[2].Color = Color.FromArgb(0, c.R, c.G, c.B);
        }
        var ink = p.Dark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 40, 48, 70);
        Set(_edge, 225, ink); Set(_dash, 165, ink); Set(_corner, 255, ink); Set(_hole, 255, p.Panel);
        _note.Foreground = Ui.Brush("GlassTextSecondaryBrush");
        _noteBox.Background = new SolidColorBrush(Color.FromArgb(225, p.Panel.R, p.Panel.G, p.Panel.B));
    }

    // ---- following the pointer ----
    public void Move(Point at)
    {
        _at = at;
        var to = new Vector3((float)at.X, (float)at.Y, 0);
        if (_shown && Anim.On)
        {
            // The light trails the pointer by a moment, which is what makes it feel like light and not like a cursor.
            var glide = _c.CreateSpringVector3Animation();
            glide.FinalValue = to; glide.DampingRatio = 1f; glide.Period = TimeSpan.FromMilliseconds(38);
            _light.StartAnimation("Offset", glide);
        }
        else { _light.StopAnimation("Offset"); _light.Offset = to; }
        if (_pausing) return;
        if (!_shown) { _shown = true; Recolour(); Find(); return; }
        var moved = Math.Abs(at.X - _foundAt.X) + Math.Abs(at.Y - _foundAt.Y);
        if (moved < 1 || moved < 36 && _active.Contains(at)) return;
        if (Environment.TickCount64 - _foundWhen >= 30) Find();
        else if (!_later.IsEnabled) _later.Start();
    }

    public void Hide()
    {
        if (!_shown) return;
        _shown = _pausing = false;
        _glinted = default;
        _later.Stop(); _rest.Stop();
        Fade(0, 220);
        _noteBox.Opacity = 0;
    }

    /// <summary>While a page scrolls the lines step aside; they come back where things have come to rest.</summary>
    public void Pause()
    {
        if (!_shown) return;
        if (!_pausing) { Fade(0, 90); _noteBox.Opacity = 0; }
        _pausing = true;
        _later.Stop(); _later.Interval = TimeSpan.FromMilliseconds(170); _later.Start();
    }

    private void Fade(float to, int ms)
    {
        if (_lit == to > 0) return;
        _lit = to > 0;
        if (!Anim.On) { _drawing.StopAnimation("Opacity"); _drawing.Opacity = to; return; }
        var a = _c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, to); a.Duration = TimeSpan.FromMilliseconds(ms);
        _drawing.StartAnimation("Opacity", a);
    }

    // ---- drawing ----
    private void Find()
    {
        _foundAt = _at; _foundWhen = Environment.TickCount64;
        _boxes.Clear();
        try { _find(new Rect(_at.X - Reach - 60, _at.Y - Reach - 60, 2 * Reach + 120, 2 * Reach + 120), _boxes); }
        catch (Exception ex) { App.Log("guides", ex, ex.Message); }
        if (_plain)
        {
            var under = _boxes.Where(b => b.Area.Contains(_at)).OrderBy(b => b.Area.Width * b.Area.Height).Take(1).ToList();
            _boxes.Clear(); _boxes.AddRange(under);
        }
        // On whole pixels of the screen, or a one-pixel line turns into two faint ones.
        var scale = _host.XamlRoot?.RasterizationScale ?? 1;
        double Px(double v) => Math.Round(v * scale) / scale;
        for (var i = 0; i < _boxes.Count; i++)
        {
            var a = _boxes[i].Area;
            double x = Px(a.X), y = Px(a.Y);
            _boxes[i] = _boxes[i] with { Area = new Rect(x, y, Px(a.Right) - x, Px(a.Bottom) - y) };
        }
        double Away(Rect r) => Math.Max(Math.Max(r.X - _at.X, _at.X - r.Right), Math.Max(Math.Max(r.Y - _at.Y, _at.Y - r.Bottom), 0));
        int lines = 0, corners = 0;
        for (var i = 0; i < _boxes.Count; i++) Edge(i, _boxes[i]);
        for (var i = _boxes.Count; i < _edges.Count; i++) if (_edges[i].Size != Vector2.Zero) _edges[i].Size = Vector2.Zero;

        // Dashed lines and handles only for the one box the pointer is in or next to, so a page full of tiles stays calm.
        GuideBox? near = null;
        foreach (var b in _boxes)
            if (Away(b.Area) is var d && d <= 40 && (near is not { } n || d < Away(n.Area) || d == Away(n.Area) && b.Area.Width * b.Area.Height < n.Area.Width * n.Area.Height)) near = b;
        if (!_plain) foreach (var b in _boxes)
        {
            float l = (float)b.Area.X - 0.5f, t = (float)b.Area.Y - 0.5f, r = (float)b.Area.Right + 0.5f, m = (float)b.Area.Bottom + 0.5f;
            foreach (var (x, y) in new[] { (l, t), (r, t), (l, m), (r, m) })
                if (Math.Abs(x - _at.X) < CornerReach + 40 && Math.Abs(y - _at.Y) < CornerReach + 40 && b.Area.Width > 60 && b.Area.Height > 40) Corner(corners++, x, y);
        }
        if (!_plain && near is { } box)
        {
            float l = (float)box.Area.X - 0.5f, t = (float)box.Area.Y - 0.5f, r = (float)box.Area.Right + 0.5f, m = (float)box.Area.Bottom + 0.5f;
            foreach (var y in new[] { t, m }) { Line(lines++, l - 5, y, l - Run, y); Line(lines++, r + 5, y, r + Run, y); }
            foreach (var x in new[] { l, r }) { Line(lines++, x, t - 5, x, t - Run); Line(lines++, x, m + 5, x, m + Run); }
        }
        for (var i = lines; i < _lines.Count; i++) if (_lines[i].Start != _lines[i].End) _lines[i].Start = _lines[i].End = Vector2.Zero;
        for (var i = corners; i < _corners.Count; i++) if (_corners[i].Size != Vector2.Zero) _corners[i].Size = Vector2.Zero;

        var was = _active;
        _active = near is { } on ? on.Area : default;
        if (_active != was) { _rest.Stop(); if (!_plain && near is { Area: { Width: > 60, Height: > 40 } } && _active != _glinted) _rest.Start(); }
        if (!_plain && near is { Note: { Length: > 0 } note } pic && _active.Contains(_at))
        {
            if (_note.Text != note) _note.Text = note;
            _noteBox.Translation = new Vector3((float)Math.Round(pic.Area.X) + 9, (float)Math.Round(pic.Area.Bottom) - 1, 0);
            _noteBox.Opacity = 1;
        }
        else _noteBox.Opacity = 0;
        Fade(1, 160);
    }

    /// <summary>Once, when the pointer comes to rest on something new: a glint runs along its edge from the nearest corner.</summary>
    private void Glint()
    {
        if (!_shown || _pausing || !Anim.On || _active.Width < 1) return;
        var r = _glinted = _active;
        _glintPath.Offset = new Vector2((float)r.X - 0.5f, (float)r.Y - 0.5f);
        _glintPath.Size = new Vector2((float)r.Width + 1, (float)r.Height + 1);
        _glintPath.CornerRadius = new Vector2(6.5f);
        var wide = (float)(r.Width / (2 * (r.Width + r.Height)));
        bool left = _at.X < r.X + r.Width / 2, top = _at.Y < r.Y + r.Height / 2;
        var from = top ? left ? 0 : wide : left ? 0.5f + wide : 0.5f;       // the outline is drawn clockwise from the top left
        _glintPath.TrimStart = 0;
        var ease = _c.CreateCubicBezierEasingFunction(new Vector2(0.3f, 0f), new Vector2(0.3f, 1f));
        var time = TimeSpan.FromMilliseconds(1100);
        CompositionAnimation Scalar(params (float At, float Value)[] keys)
        {
            var a = _c.CreateScalarKeyFrameAnimation();
            foreach (var (at, value) in keys) a.InsertKeyFrame(at, value, ease);
            a.Duration = time;
            return a;
        }
        _glintPath.StartAnimation("TrimOffset", Scalar((0, from), (1, from + wide)));
        _glintPath.StartAnimation("TrimEnd", Scalar((0, 0.002f), (0.4f, 0.09f), (1, 0.004f)));
        var fade = _c.CreateColorKeyFrameAnimation();
        var ink = _corner.ColorStops[0].Color;
        fade.InsertKeyFrame(0, Color.FromArgb(0, ink.R, ink.G, ink.B)); fade.InsertKeyFrame(0.2f, ink); fade.InsertKeyFrame(0.6f, ink);
        fade.InsertKeyFrame(1, Color.FromArgb(0, ink.R, ink.G, ink.B));
        fade.Duration = time;
        _glintInk.StartAnimation("Color", fade);
    }

    private void Edge(int i, GuideBox box)
    {
        if (i == _edges.Count)
        {
            var g = _c.CreateRoundedRectangleGeometry();
            var s = _c.CreateSpriteShape(g); s.StrokeBrush = _edge; s.StrokeThickness = 1;
            _edges.Add(g); _edgeLayer.Shapes.Add(s);
        }
        var at = new Vector2((float)box.Area.X - 0.5f, (float)box.Area.Y - 0.5f);
        var size = new Vector2((float)box.Area.Width + 1, (float)box.Area.Height + 1);
        if (_edges[i].Offset != at) _edges[i].Offset = at;
        if (_edges[i].Size != size) _edges[i].Size = size;
        var round = new Vector2(Math.Min(box.Radius + 0.5f, Math.Min(size.X, size.Y) / 2));
        if (_edges[i].CornerRadius != round) _edges[i].CornerRadius = round;
    }

    private void Line(int i, float x1, float y1, float x2, float y2)
    {
        if (i == _lines.Count)
        {
            var g = _c.CreateLineGeometry();
            var s = _c.CreateSpriteShape(g); s.StrokeBrush = _dash; s.StrokeThickness = 1;
            s.StrokeDashArray.Add(3); s.StrokeDashArray.Add(4);
            _lines.Add(g); _lineLayer.Shapes.Add(s);
        }
        _lines[i].Start = new Vector2(x1, y1); _lines[i].End = new Vector2(x2, y2);
    }

    private void Corner(int i, float x, float y)
    {
        if (i == _corners.Count)
        {
            var g = _c.CreateRectangleGeometry();
            var s = _c.CreateSpriteShape(g); s.StrokeBrush = _corner; s.FillBrush = _hole; s.StrokeThickness = 1;
            _corners.Add(g); _cornerLayer.Shapes.Add(s);
        }
        _corners[i].Offset = new Vector2(x - 2.5f, y - 2.5f); _corners[i].Size = new Vector2(5);
    }
}
