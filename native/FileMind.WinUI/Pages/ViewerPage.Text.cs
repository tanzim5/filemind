using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace FileMind.Pages;

/// <summary>Reading the text in a picture, the way Snipping Tool does it: the words Windows found are
/// drawn over the picture, you drag across the ones you want, and they go to the clipboard.</summary>
public sealed partial class ViewerPage
{
    private Image? _stageImage;
    private Grid? _textLayer;
    private Canvas? _textCanvas;
    private TextButton? _copyPicked;
    private TextScan _scan = TextScan.Empty;
    private readonly List<Rectangle> _lineBoxes = [];
    private readonly HashSet<int> _picked = [];

    public bool TextLayerOpen => _textLayer is not null;

    private async void TextLayer_Click(object sender, RoutedEventArgs e)
    {
        if (_textLayer is not null) { CloseTextLayer(); return; }
        try
        {
            TextBtn.IsEnabled = false;
            var file = await GetFrameFileAsync();
            if (file is null) return;
            var scan = await TextInImage.ReadAsync(file);
            if (!scan.Any) { await Toast("No text to read here."); return; }
            _scan = scan;
            OpenTextLayer();
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException ex) { await Toast(ex.Message); }
        catch (Exception ex) { App.Log("viewer-text-layer", ex, ex.Message); await Toast("Couldn't read the text."); }
        finally { TextBtn.IsEnabled = true; }
    }

    /// <summary>Screenshot helper: reads the picture and shows the words, as the Text button does.</summary>
    public async Task DevReadTextAsync()
    {
        var file = await GetFrameFileAsync();
        if (file is null) return;
        _scan = await TextInImage.ReadAsync(file);
        App.Log("text-layer", null, $"{_scan.Lines.Count} lines read");
        if (_scan.Any) OpenTextLayer();
    }

    private void OpenTextLayer()
    {
        CloseTextLayer();
        _imageScroller?.ChangeView(0, 0, 1f);        // the words are placed on the whole picture, so start at 100%
        _picked.Clear();
        _lineBoxes.Clear();

        _textCanvas = new Canvas { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        foreach (var _ in _scan.Lines)
        {
            var box = new Rectangle
            {
                RadiusX = 3, RadiusY = 3,
                Fill = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(38, 255, 255, 255)),
                Stroke = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(56, 255, 255, 255)),
                StrokeThickness = 1,
            };
            _lineBoxes.Add(box);
            _textCanvas.Children.Add(box);
        }

        var bar = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 16),
        };
        var pill = new Border
        {
            Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(8),
            Background = Ui.Brush("ToolbarGlassBrush"), BorderBrush = Ui.Brush("GlassStrokeBrush"), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 16), Child = bar,
        };
        bar.Children.Add(new TextButton($"Copy all text ({_scan.Lines.Count} lines)", () => CopyScan(all: true)).Button);
        _copyPicked = new TextButton("Copy selection", () => CopyScan(all: false));
        _copyPicked.Button.IsEnabled = false;
        bar.Children.Add(_copyPicked.Button);
        bar.Children.Add(new TextButton("Done", CloseTextLayer).Button);

        _textLayer = new Grid { Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(70, 0, 0, 0)) };
        _textLayer.Children.Add(_textCanvas);
        _textLayer.Children.Add(pill);
        MediaHost.Children.Add(_textLayer);

        _textLayer.PointerPressed += Layer_Pressed;
        _textLayer.PointerMoved += Layer_Moved;
        _textLayer.PointerReleased += Layer_Released;
        _textLayer.PointerCaptureLost += (_, _) => _picking = false;
        _textLayer.SizeChanged += (_, _) => PlaceLines();
        if (_stageImage is not null) _stageImage.SizeChanged += Stage_Resized;
        PlaceLines();
        PaintPicked();
        Focus(FocusState.Programmatic);
    }

    private void Stage_Resized(object sender, SizeChangedEventArgs e) => PlaceLines();

    /// <summary>Puts every line where it sits on the picture as it is drawn right now.</summary>
    private void PlaceLines()
    {
        if (_textCanvas is null || _stageImage is null || _textLayer is null) return;
        if (_stageImage.ActualWidth < 1 || _stageImage.ActualHeight < 1) return;
        Point at;
        try { at = _stageImage.TransformToVisual(_textLayer).TransformPoint(new Point(0, 0)); }
        catch (Exception) { return; }
        double w = _stageImage.ActualWidth, h = _stageImage.ActualHeight;
        _textCanvas.Width = w; _textCanvas.Height = h;
        _textCanvas.Margin = new Thickness(at.X, at.Y, 0, 0);
        for (var i = 0; i < _lineBoxes.Count && i < _scan.Lines.Count; i++)
        {
            var l = _scan.Lines[i];
            var box = _lineBoxes[i];
            box.Width = Math.Max(2, l.W * w);
            box.Height = Math.Max(2, l.H * h);
            Canvas.SetLeft(box, l.X * w);
            Canvas.SetTop(box, l.Y * h);
        }
    }

    private bool _picking;
    private Point _dragFrom;

    private void Layer_Pressed(object sender, PointerRoutedEventArgs e)
    {
        if (_textCanvas is null) return;
        _dragFrom = e.GetCurrentPoint(_textCanvas).Position;
        _picking = true;
        if (!Down(Windows.System.VirtualKey.Control)) _picked.Clear();
        PickWithin(_dragFrom, _dragFrom);
        _textLayer?.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void Layer_Moved(object sender, PointerRoutedEventArgs e)
    {
        if (!_picking || _textCanvas is null) return;
        PickWithin(_dragFrom, e.GetCurrentPoint(_textCanvas).Position);
    }

    private void Layer_Released(object sender, PointerRoutedEventArgs e)
    {
        if (!_picking) return;
        _picking = false;
        _textLayer?.ReleasePointerCapture(e.Pointer);
    }

    /// <summary>Selects every line the dragged box touches. A tap is a box of no size, so it picks the line under it.</summary>
    private void PickWithin(Point a, Point b)
    {
        var rect = new Rect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
        for (var i = 0; i < _lineBoxes.Count; i++)
        {
            var box = _lineBoxes[i];
            double x = Canvas.GetLeft(box), y = Canvas.GetTop(box);
            var hit = rect.X <= x + box.Width && x <= rect.X + rect.Width
                   && rect.Y <= y + box.Height && y <= rect.Y + rect.Height;
            if (hit) _picked.Add(i);
        }
        PaintPicked();
    }

    private void PaintPicked()
    {
        var accent = (Ui.Brush("AccentBrush") as SolidColorBrush)?.Color ?? Microsoft.UI.Colors.DodgerBlue;
        for (var i = 0; i < _lineBoxes.Count; i++)
        {
            var on = _picked.Contains(i);
            _lineBoxes[i].Fill = new SolidColorBrush(on
                ? Microsoft.UI.ColorHelper.FromArgb(96, accent.R, accent.G, accent.B)
                : Microsoft.UI.ColorHelper.FromArgb(38, 255, 255, 255));
            _lineBoxes[i].Stroke = new SolidColorBrush(on
                ? Microsoft.UI.ColorHelper.FromArgb(200, accent.R, accent.G, accent.B)
                : Microsoft.UI.ColorHelper.FromArgb(56, 255, 255, 255));
        }
        if (_copyPicked is not null)
        {
            _copyPicked.Button.IsEnabled = _picked.Count > 0;
            _copyPicked.Label.Text = _picked.Count switch
            {
                0 => "Copy selection",
                1 => "Copy 1 line",
                var n => $"Copy {n} lines",
            };
        }
    }

    private void SelectAllText()
    {
        for (var i = 0; i < _lineBoxes.Count; i++) _picked.Add(i);
        PaintPicked();
    }

    private async void CopyScan(bool all)
    {
        var text = all || _picked.Count == 0
            ? _scan.Text
            : string.Join(Environment.NewLine, _picked.OrderBy(i => i).Select(i => _scan.Lines[i].Text));
        if (text.Length == 0) return;
        try
        {
            var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            data.SetText(text);
            Clipboard.SetContent(data);
            try { Clipboard.Flush(); } catch (Exception fx) { App.Log("viewer-text-layer", fx, "flush: " + fx.Message); }
            var lines = text.Split('\n').Length;
            await Toast(lines == 1 ? "Text copied" : $"{lines} lines of text copied");
        }
        catch (Exception ex) { App.Log("viewer-text-layer", ex, ex.Message); await Toast("Couldn't copy that."); }
    }

    private void CloseTextLayer()
    {
        if (_stageImage is not null) _stageImage.SizeChanged -= Stage_Resized;
        if (_textLayer is not null) MediaHost.Children.Remove(_textLayer);
        _textLayer = null; _textCanvas = null; _copyPicked = null;
        _lineBoxes.Clear(); _picked.Clear(); _picking = false;
    }

    /// <summary>A flat button in the reading bar. Keeps a handle on its label so the count can change.</summary>
    private sealed class TextButton
    {
        public readonly Button Button;
        public readonly TextBlock Label;

        public TextButton(string text, Action run)
        {
            Label = new TextBlock { Text = text, FontSize = 12 };
            Button = new Button { Style = Ui.Style("GlassButton"), Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(6), Content = Label };
            Button.Click += (_, _) => run();
        }
    }
}
