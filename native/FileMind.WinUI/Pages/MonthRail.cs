using System.Numerics;
using FileMind.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FileMind.Pages;

/// <summary>The timeline at the right edge of the gallery: a faint ruler in the empty strip beside the tiles, one mark per month
/// and a longer one per year. While the gallery scrolls, the month on screen floats beside it; point at the ruler and the years
/// appear, click or drag to go there.</summary>
public sealed partial class MonthRail : Grid
{
    private const double Edge = 3, Quiet = 0.34, HitClosed = 20, HitOpen = 78;

    private readonly Canvas _marks = new() { IsHitTestVisible = false, Opacity = Quiet };
    private readonly Canvas _years = new() { IsHitTestVisible = false, Opacity = 0 };
    private readonly Border _shade = new() { IsHitTestVisible = false, Opacity = 0, Width = 118, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, -12, 0, -18) };
    private readonly Border _here = new() { Width = 11, Height = 2, CornerRadius = new CornerRadius(1), IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, Edge - 1, 0) };
    private readonly TextBlock _text = new() { FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly Border _pill = new() { CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), Padding = new Thickness(9, 3, 9, 4), IsHitTestVisible = false, Opacity = 0, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 20, 0) };
    private readonly Border _hit = new() { Width = HitClosed, HorizontalAlignment = HorizontalAlignment.Right, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly DispatcherTimer _still = new() { Interval = TimeSpan.FromMilliseconds(900) };

    private Timeline? _timeline;
    private bool _over, _dragging;
    private double _at;                 // where the gallery is, 0 to 1
    private string _month = "";

    /// <summary>The place in the list the person wants to see.</summary>
    public event Action<int>? Jump;
    /// <summary>The pointer has reached the ruler, so a jump is likely.</summary>
    public event Action? Opened;
    public bool IsOpen => _over || _dragging;

    public MonthRail()
    {
        Width = 165;
        HorizontalAlignment = HorizontalAlignment.Right;
        Visibility = Visibility.Collapsed;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        AutomationProperties.SetName(_hit, "Timeline");
        AutomationProperties.SetHelpText(_hit, "Control plus Page Up or Page Down moves between months.");
        ToolTipService.SetToolTip(_hit, "Jump by month (Ctrl+Page Up / Page Down)");
        _pill.Child = _text;
        _pill.Background = Ui.Brush("OverlayBrush"); _pill.BorderBrush = Ui.Brush("DividerBrush");
        _text.Foreground = Ui.Brush("GlassTextPrimaryBrush");
        _here.Background = Ui.Brush("AccentBrush");
        foreach (var e in new UIElement[] { _marks, _years, _shade, _pill }) e.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) };
        foreach (var e in new UIElement[] { _shade, _marks, _years, _here, _pill, _hit }) Children.Add(e);
        SizeChanged += (_, e) => { if (e.NewSize.Height != e.PreviousSize.Height) Draw(); };
        _still.Tick += (_, _) => { _still.Stop(); Show(); };
        _hit.PointerEntered += (_, _) => { _over = true; Show(); Opened?.Invoke(); };
        _hit.PointerExited += (_, _) => { _over = false; if (!_dragging) Show(); };
        _hit.PointerMoved += (_, e) => Aim(e.GetCurrentPoint(this).Position.Y, _dragging);
        _hit.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _dragging = _hit.CapturePointer(e.Pointer);
            Aim(e.GetCurrentPoint(this).Position.Y, true);
            e.Handled = true;
        };
        _hit.PointerReleased += (_, e) => { _hit.ReleasePointerCapture(e.Pointer); e.Handled = true; };
        _hit.PointerCaptureLost += (_, _) => { _dragging = false; Show(); };
    }

    /// <summary>The months of the list on screen. Null, or everything in one month, puts the ruler away.</summary>
    public void SetMonths(Timeline? timeline)
    {
        _timeline = timeline is { Months.Count: > 1 } ? timeline : null;
        Visibility = _timeline is null ? Visibility.Collapsed : Visibility.Visible;
        _still.Stop();
        Draw(); Show();
    }

    /// <summary>The gallery is now at this place in the list. <paramref name="moving"/> is true while it is being scrolled.</summary>
    public void Follow(int index, bool moving)
    {
        if (_timeline is not { } t) return;
        _at = Math.Clamp(index / (double)Math.Max(1, t.Total - 1), 0, 1);
        _month = t.MonthOf(index)?.Label ?? "";
        _here.Translation = new Vector3(0, (float)(_at * ActualHeight - 1), 0);
        if (_over || _dragging) return;                   // the label belongs to the pointer
        if (moving) { _still.Stop(); _still.Start(); }
        Show();
    }

    private void Aim(double y, bool go)
    {
        if (_timeline is not { } t) return;
        y = Math.Clamp(y, 0, ActualHeight);
        var index = t.IndexAt(y, ActualHeight);
        Label(t.MonthOf(index)?.Label ?? "", y);
        if (go) Jump?.Invoke(index);
    }

    private void Label(string text, double y)
    {
        if (_text.Text != text) _text.Text = text;
        _pill.Translation = new Vector3(0, (float)Math.Clamp(y - 17, 0, Math.Max(0, ActualHeight - 34)), 0);
    }

    private void Show()
    {
        var open = _over || _dragging;
        if (open && _shade.Opacity == 0) Shade();
        _hit.Width = open ? HitOpen : HitClosed;
        _marks.Opacity = open ? 1 : _still.IsEnabled ? 0.7 : Quiet;
        _years.Opacity = _shade.Opacity = open ? 1 : 0;
        if (!open) Label(_month, _at * ActualHeight);
        _pill.Opacity = open || _still.IsEnabled ? 1 : 0;
    }

    /// <summary>The years stand on pictures, so the page's own colour fades in behind them.</summary>
    private void Shade()
    {
        var c = ThemeEngine.Find(AppRuntime.Current.Settings.Theme).Panel;
        _shade.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 0),
            GradientStops =
            {
                new GradientStop { Color = Windows.UI.Color.FromArgb(0, c.R, c.G, c.B), Offset = 0 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(190, c.R, c.G, c.B), Offset = 0.55 },
                new GradientStop { Color = Windows.UI.Color.FromArgb(235, c.R, c.G, c.B), Offset = 1 },
            },
        };
    }

    private void Draw()
    {
        _marks.Children.Clear();
        _years.Children.Clear();
        if (_timeline is not { } t || ActualHeight < 60) return;
        var ink = Ui.Brush("GlassTextPrimaryBrush");
        foreach (var m in t.Marks(ActualHeight))
        {
            var line = new Border { Width = m.NewYear ? 8 : 4, Height = 1, Background = ink, Opacity = m.NewYear ? 1 : 0.7 };
            Canvas.SetLeft(line, Width - Edge - line.Width);
            Canvas.SetTop(line, Math.Round(m.At));
            _marks.Children.Add(line);
            if (m.YearLabel is null) continue;
            var year = new TextBlock { Text = m.YearLabel, FontSize = 12, Width = 40, TextAlignment = TextAlignment.Right, Foreground = Ui.Brush("GlassTextSecondaryBrush") };
            Canvas.SetLeft(year, Width - 19 - year.Width);
            Canvas.SetTop(year, Math.Clamp(Math.Round(m.At) - 8, 0, ActualHeight - 14));
            _years.Children.Add(year);
        }
        _here.Translation = new Vector3(0, (float)(_at * ActualHeight - 1), 0);
    }

    /// <summary>Development aid: what the ruler looks like with the pointer on it at a height from 0 to 1.</summary>
    internal void DevPoint(double at, bool go) { _over = true; Show(); Aim(at * ActualHeight, go); }
}
