using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace FileMind.Pages;

/// <summary>A soft round light inside the one control the pointer is on, brightest on the edge nearest to it. It never lights anything
/// else, and it goes out the moment the pointer leaves, the control moves away or the window loses the pointer.</summary>
internal sealed class PointerLight
{
    private readonly UIElement _shell;
    private readonly Border _light = new() { BorderThickness = new Thickness(1), Opacity = 0, IsHitTestVisible = false };
    private readonly GradientStop _edgeInk = new() { Offset = 0 }, _faceInk = new() { Offset = 0 };
    private readonly GradientStop _edgeEnd = new() { Offset = 1 }, _faceEnd = new() { Offset = 1 };
    private readonly RadialGradientBrush _edge, _face;
    private FrameworkElement? _on;
    private Point _place;

    public PointerLight(UIElement shell, Canvas host)
    {
        _shell = shell;
        RadialGradientBrush Round(double radius, GradientStop from, GradientStop to) =>
            new() { MappingMode = BrushMappingMode.Absolute, RadiusX = radius, RadiusY = radius, GradientStops = { from, to } };
        _light.BorderBrush = _edge = Round(80, _edgeInk, _edgeEnd);
        _light.Background = _face = Round(70, _faceInk, _faceEnd);
        _light.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(85) };
        host.Children.Add(_light);
        Recolour();
    }

    /// <summary>White light on dark themes, ink on light ones.</summary>
    public void Recolour()
    {
        var dark = ThemeEngine.Find(AppRuntime.Current.Settings.Theme).Dark;
        void Set(GradientStop from, GradientStop to, Color c) { from.Color = c; to.Color = Color.FromArgb(0, c.R, c.G, c.B); }
        Set(_edgeInk, _edgeEnd, dark ? Color.FromArgb(185, 255, 255, 255) : Color.FromArgb(145, 54, 70, 104));
        Set(_faceInk, _faceEnd, dark ? Color.FromArgb(33, 255, 255, 255) : Color.FromArgb(25, 50, 70, 110));
    }

    public void Track(PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_shell);
        if (point.IsInContact || Lightable(e.OriginalSource as DependencyObject) is not { } control) { Hide(); return; }
        At(control, e.GetCurrentPoint(control).Position);
    }

    /// <summary>The control this belongs to, if it is one that lights up.</summary>
    public FrameworkElement? Lightable(DependencyObject? at)
    {
        while (at is not null && !ReferenceEquals(at, _shell) &&
               at is not (ButtonBase or NavigationViewItem or ToggleSwitch or Slider or TextBox or ComboBox or Grid { Tag: "ViewerSwatch" } or Border { Name: "DetailsCard" }))
            at = VisualTreeHelper.GetParent(at);
        return at is FrameworkElement f && !ReferenceEquals(f, _shell) && f is not Slider ? f : null;
    }

    public void At(FrameworkElement control, Point local)
    {
        if (!ReferenceEquals(_on, control))
        {
            Hide();
            _on = control;
            control.PointerExited += Left;
            control.Unloaded += Gone;
            control.LayoutUpdated += Moved;
            _light.CornerRadius = control is Control c && c.CornerRadius.TopLeft > 0 ? c.CornerRadius : new CornerRadius(7);
            _place = Place(control);
            _light.Translation = new Vector3((float)_place.X, (float)_place.Y, 0);
            _light.Opacity = control is Border ? 0.55 : 1;
        }
        var (x, y) = Inset(control);
        _light.Width = Math.Max(0, control.ActualWidth - 2 * x); _light.Height = Math.Max(0, control.ActualHeight - 2 * y);
        _edge.Center = _edge.GradientOrigin = _face.Center = _face.GradientOrigin = new Point(local.X - x, local.Y - y);
    }

    /// <summary>A sidebar row draws its rounded shape a little inside itself, and the light has to sit on that shape.</summary>
    private static (double X, double Y) Inset(FrameworkElement control) => control is NavigationViewItem ? (4, 2) : (0, 0);

    private Point Place(FrameworkElement control)
    {
        var (x, y) = Inset(control);
        return control.TransformToVisual(_shell).TransformPoint(new Point(x, y));
    }

    public void Hide()
    {
        if (_on is not { } was) return;
        _on = null;
        was.PointerExited -= Left;
        was.Unloaded -= Gone;
        was.LayoutUpdated -= Moved;
        _light.Opacity = 0;
    }

    private void Left(object sender, PointerRoutedEventArgs e) => Hide();
    private void Gone(object sender, RoutedEventArgs e) => Hide();

    /// <summary>The control scrolled away, was hidden or changed place under a pointer that did not move: Windows says nothing about that.</summary>
    private void Moved(object? sender, object e)
    {
        if (_on is not { } on) return;
        if (on.XamlRoot is null || on.ActualWidth < 1 || on.Visibility != Visibility.Visible) { Hide(); return; }
        try { if (Place(on) is var now && Math.Abs(now.X - _place.X) + Math.Abs(now.Y - _place.Y) > 1) Hide(); }
        catch (Exception) { Hide(); }                        // no longer part of the window
    }
}
