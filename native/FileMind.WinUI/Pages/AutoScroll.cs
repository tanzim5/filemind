using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace FileMind.Pages;

/// <summary>Middle-click scrolling, as in a browser. Press the wheel and move away from the spot: the further, the faster.
/// Click, turn the wheel or press a key to stop; or hold the wheel down, drag, and let go. Works in every list of the window.</summary>
internal sealed partial class AutoScroll : Grid
{
    private const double Still = 12;       // this close to the spot nothing moves

    private readonly Panel _root;
    private readonly Border _spot;
    private readonly Stopwatch _clock = new();
    private ScrollViewer? _target;
    private Point _from, _now;
    private double _x, _y;
    private bool _held, _wide, _tall;

    public static AutoScroll Attach(Panel root) => new(root);

    private AutoScroll(Panel root)
    {
        _root = root;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var arrows = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 1 };
        arrows.Children.Add(new LineIcon { Kind = "chevup", Size = 9 });
        arrows.Children.Add(new Border { Width = 3, Height = 3, CornerRadius = new CornerRadius(2), Background = Ui.Brush("GlassTextPrimaryBrush"), HorizontalAlignment = HorizontalAlignment.Center });
        arrows.Children.Add(new LineIcon { Kind = "chevdown", Size = 9 });
        _spot = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(1), Child = arrows, IsHitTestVisible = false,
            Background = Ui.Brush("OverlayBrush"), BorderBrush = Ui.Brush("FieldBorderBrush"),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        Children.Add(_spot);
        root.AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var p = e.GetCurrentPoint(root);
            if (_target is not null || !p.Properties.IsMiddleButtonPressed) return;
            if (Under(e.OriginalSource as DependencyObject) is not { } list) return;
            Start(list, p.Position);
            e.Handled = true;
        }), true);
        PointerMoved += (_, e) => _now = e.GetCurrentPoint(_root).Position;
        PointerPressed += (_, e) => { Stop(); e.Handled = true; };
        PointerReleased += (_, e) =>
        {
            // Let go after dragging: done. Let go on the spot: it was a click, so it carries on until the next one.
            if (_held && Math.Max(Math.Abs(_now.X - _from.X), Math.Abs(_now.Y - _from.Y)) > Still) Stop();
            _held = false;
            e.Handled = true;
        };
        PointerWheelChanged += (_, e) => { Stop(); e.Handled = true; };
        root.PreviewKeyDown += (_, e) => { if (_target is null) return; Stop(); e.Handled = e.Key == Windows.System.VirtualKey.Escape; };
        Unloaded += (_, _) => Stop();
    }

    /// <summary>The list under the pointer that has somewhere to scroll to.</summary>
    internal static ScrollViewer? Under(DependencyObject? d)
    {
        for (; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer { IsHitTestVisible: true } s && (Tall(s) || Wide(s))) return s;
        return null;
    }

    private static bool Tall(ScrollViewer s) => s.VerticalScrollMode != ScrollMode.Disabled && s.ScrollableHeight > 1;
    private static bool Wide(ScrollViewer s) => s.HorizontalScrollMode != ScrollMode.Disabled && s.ScrollableWidth > 1;

    internal void Start(ScrollViewer list, Point at)
    {
        _target = list; _from = _now = at; _held = true;
        (_x, _y, _wide, _tall) = (list.HorizontalOffset, list.VerticalOffset, Wide(list), Tall(list));
        _spot.Translation = new Vector3((float)at.X - 15, (float)at.Y - 15, 0);
        ProtectedCursor = InputSystemCursor.Create(_wide && _tall ? InputSystemCursorShape.SizeAll : _wide ? InputSystemCursorShape.SizeWestEast : InputSystemCursorShape.SizeNorthSouth);
        _root.Children.Add(this);
        _clock.Restart();
        CompositionTarget.Rendering += Step;
    }

    internal void Stop()
    {
        if (_target is null) return;
        _target = null;
        CompositionTarget.Rendering -= Step;
        _root.Children.Remove(this);
    }

    internal void DevPoint(Point at) => _now = at;

    /// <summary>Pixels a second for a distance from the spot: slow and steady nearby, quick further out.</summary>
    internal static double Speed(double away)
    {
        var d = Math.Abs(away) - Still;
        return d <= 0 ? 0 : Math.Sign(away) * Math.Min(12000, 4 * d + 0.0085 * Math.Pow(d, 2.2));
    }

    private void Step(object? sender, object e)
    {
        if (_target is not { } list) return;
        var seconds = Math.Min(0.05, _clock.Elapsed.TotalSeconds);
        _clock.Restart();
        double vx = _wide ? Speed(_now.X - _from.X) : 0, vy = _tall ? Speed(_now.Y - _from.Y) : 0;
        if (vx == 0 && vy == 0) return;
        _x = Math.Clamp(_x + vx * seconds, 0, list.ScrollableWidth);
        _y = Math.Clamp(_y + vy * seconds, 0, list.ScrollableHeight);
        list.ChangeView(_wide ? _x : null, _tall ? _y : null, null, true);
    }
}
