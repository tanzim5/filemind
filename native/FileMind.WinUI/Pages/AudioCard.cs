using FileMind.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace FileMind.Pages;

/// <summary>A sound in the Library: a warm gradient card with its waveform and a play button that plays right there.</summary>
public sealed class AudioCard : Grid
{
    // Every card wears the same few brushes, and its waveform is one shape. A bar used to be an element with a brush of its own:
    // forty a card, so opening the sounds stood still for 0.2 seconds.
    private static SolidColorBrush Colour(byte a, byte r, byte g, byte b) => new(Windows.UI.Color.FromArgb(a, r, g, b));
    private static readonly SolidColorBrush Idle = Colour(170, 214, 150, 150), Hot = Colour(255, 255, 106, 40), Warm = Colour(235, 255, 176, 150);
    private static readonly SolidColorBrush Soft = Colour(200, 255, 255, 255), White = new(Colors.White), Button = Colour(70, 255, 255, 255), Nothing = new(Colors.Transparent);
    private static readonly LinearGradientBrush Dusk = new()
    {
        StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1),
        GradientStops =
        {
            new GradientStop { Color = Windows.UI.Color.FromArgb(255, 30, 24, 30), Offset = 0 },
            new GradientStop { Color = Windows.UI.Color.FromArgb(255, 78, 40, 56), Offset = 0.7 },
            new GradientStop { Color = Windows.UI.Color.FromArgb(255, 120, 52, 52), Offset = 1 },
        }
    };
    private static readonly Dictionary<(int, double, long), double[]> Peaks = [];
    private static readonly double[] Quiet = [0.06];              // not measured yet: a calm line, never an invented shape
    private static MediaPlayer? _player;
    private static AudioCard? _current;
    private static readonly DispatcherTimer Tick = new();

    private const int N = 36;
    private const double High = 54;
    private readonly Canvas _waveBox;                             // a canvas: what is drawn in it never changes the card's layout
    private double _wide;
    private readonly Path _all = Line(Idle);
    private Path? _done, _under;                                  // the part that has been played, and the part up to the mouse
    private double[] _shape = Quiet;
    private readonly Border _play = new();
    private readonly TextBlock _meta = new() { FontSize = 12, Foreground = Soft };
    private readonly TextBlock _time = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, Foreground = Soft };
    private readonly TextBlock _name = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, Foreground = White };
    private bool _loadedWave;
    private CancellationTokenSource? _wave;
    private LineIcon? _sign;
    private double _seekTo = -1;
    private int _hover = -1;

    static AudioCard() { Tick.Tick += (_, _) => _current?.Progress(); }

    public static readonly DependencyProperty VmProperty = DependencyProperty.Register(nameof(Vm), typeof(TileVm), typeof(AudioCard), new PropertyMetadata(null, (d, _) => ((AudioCard)d).Bind()));
    public TileVm? Vm { get => (TileVm?)GetValue(VmProperty); set => SetValue(VmProperty, value); }

    public AudioCard()
    {
        CornerRadius = new CornerRadius(6);
        Background = Dusk;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Padding = new Thickness(14, 12, 14, 12);

        var head = new Grid();
        head.Children.Add(_meta); head.Children.Add(_time);
        Children.Add(head);

        var mid = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 8, 0, 8) };
        mid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        mid.ColumnDefinitions.Add(new ColumnDefinition());
        _play.Width = 38; _play.Height = 38; _play.CornerRadius = new CornerRadius(19); _play.VerticalAlignment = VerticalAlignment.Center;
        Look(false);
        _play.Tapped += (_, e) => { e.Handled = true; Toggle(); };
        _play.PointerPressed += (_, e) => e.Handled = true;      // a press on the button must not start a tile drag or selection
        mid.Children.Add(_play);

        _waveBox = new Canvas { VerticalAlignment = VerticalAlignment.Center, Height = High, Background = Nothing };
        _waveBox.PointerPressed += (_, e) => e.Handled = true;           // scrubbing must not start a tile drag or selection
        _waveBox.PointerMoved += (_, e) => { _hover = Math.Clamp((int)(e.GetCurrentPoint(_waveBox).Position.X / Math.Max(_waveBox.ActualWidth, 1) * N), 0, N - 1); Paint(); };
        _waveBox.PointerExited += (_, _) => { _hover = -1; Paint(); };
        _waveBox.Tapped += (_, e) => { e.Handled = true; Scrub(e.GetPosition(_waveBox).X / Math.Max(_waveBox.ActualWidth, 1)); };
        _waveBox.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - _wide) > 0.5) { _wide = e.NewSize.Width; Draw(); } };
        _waveBox.Children.Add(_all);
        Grid.SetColumn(_waveBox, 1); mid.Children.Add(_waveBox);
        Grid.SetRow(mid, 1); Children.Add(mid);

        Grid.SetRow(_name, 2); Children.Add(_name);
        Loaded += async (_, _) => await LoadWaveAsync();
        Unloaded += (_, _) => { _wave?.Cancel(); if (_current == this) Reset(); };
    }

    private void Bind()
    {
        _wave?.Cancel();
        _hover = -1;
        if (Vm is not { } vm) return;
        var f = vm.Item;
        _meta.Text = $"{f.Ext.TrimStart('.')} · {f.SizeText}";
        _time.Text = f.DurationText;
        _name.Text = f.Name;
        var p = Known(f);
        _loadedWave = p is not null;
        if (vm.Wide > 90) _wide = vm.Wide - 76;                   // what is beside the waveform; so it is drawn once and not again when the card is laid out
        Shape(p ?? Quiet);
        if (IsLoaded) _ = LoadWaveAsync();
        if (_current != this) { _played = 0; Paint(); Look(false); }
    }

    /// <summary>The waveform that came with the file list (one character a bar, 0 to z), or the one asked for earlier.</summary>
    private static double[]? Known(FileItem f)
    {
        if (f.Wave is not { Length: > 0 } wave) return Peaks.GetValueOrDefault((f.Id, f.Mtime, f.Size));
        var a = new double[wave.Length];
        for (var i = 0; i < a.Length; i++) a[i] = (wave[i] <= '9' ? wave[i] - '0' : wave[i] - 'a' + 10) / 35.0;
        return a;
    }

    private static Path Line(Brush colour) => new() { Stroke = colour, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false };

    private void Shape(double[] p) { _shape = p; Draw(); }

    /// <summary>One upright line a bar, all of them in one shape.</summary>
    private void Draw()
    {
        var step = _wide / N;
        if (step <= 0) return;
        var thick = Math.Max(1, step - 2.4);
        var path = new System.Text.StringBuilder(N * 24);
        for (var i = 0; i < N; i++)
        {
            var half = Math.Max(0.05, (6 + 46 * Math.Clamp(_shape[Math.Min(i * _shape.Length / N, _shape.Length - 1)], 0, 1) - thick) / 2);
            path.Append(System.Globalization.CultureInfo.InvariantCulture, $"M{(i + .5) * step:0.##},{High / 2 - half:0.##}V{High / 2 + half:0.##}");
        }
        var data = path.ToString();
        foreach (var line in new[] { _all, _under, _done })
        {
            if (line is null) continue;
            line.StrokeThickness = thick;
            line.Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), data);
        }
        Paint();
    }

    private async Task LoadWaveAsync()
    {
        if (_loadedWave || Vm is not { } vm || AppRuntime.Current.Api is not { } api) return;
        _wave?.Cancel();
        using var request = new CancellationTokenSource();
        _wave = request;
        try
        {
            // A fast fling can recycle the card before it needs a waveform.
            await Task.Delay(100, request.Token);
            var w = await api.GetWaveAsync(vm.Item.Id, request.Token);
            if (request.IsCancellationRequested || Vm != vm) return;
            if (w.Peaks.Count == 0) return;
            var a = new double[N];
            for (var i = 0; i < N; i++) a[i] = w.Peaks[Math.Min(i * w.Peaks.Count / N, w.Peaks.Count - 1)];
            if (Peaks.Count >= 1024) Peaks.Remove(Peaks.Keys.First());
            Peaks[(vm.Item.Id, vm.Item.Mtime, vm.Item.Size)] = a;
            _loadedWave = true;
            Shape(a);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { /* Keep the placeholder when a preview is unavailable. */ }
        finally { if (_wave == request) _wave = null; }
    }

    /// <summary>For <see cref="ClickBench"/>: plays the first long sound on screen without a sound.</summary>
    internal static Task DevPlayAsync(DependencyObject from)
    {
        IEnumerable<AudioCard> Cards(DependencyObject at)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
            {
                var child = VisualTreeHelper.GetChild(at, i);
                if (child is AudioCard card) yield return card;
                else foreach (var deeper in Cards(child)) yield return deeper;
            }
        }
        if (_current is { } on) { App.Trace($"sound at {on._time.Text}, {on._played:0.000}"); on.Toggle(); return Task.CompletedTask; }
        var first = Cards(from).FirstOrDefault(c => c.Vm?.Item.Duration > 5 && c.Vm.Item.Duration < 60) ?? Cards(from).First();
        first._hover = 5; first.Paint(); first.Toggle();
        return Task.Delay(1400);
    }

    private void Toggle()
    {
        if (Vm is not { } vm || AppRuntime.Current.Api is not { } api) return;
        if (_current == this && _player is not null)
        {
            if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) { _player.Pause(); Tick.Stop(); Look(false); }
            else { _player.Play(); Tick.Start(); Look(true); }
            return;
        }
        _current?.Reset();
        _current = this;
        var player = _player = new MediaPlayer { AutoPlay = false, Volume = AppRuntime.Current.Settings.Volume, IsMuted = ClickBench.Wanted };
        _viaEngine = LocalFiles.UriOf(vm.Item.Path) is null ? null : api.FileUri(vm.Item.Id);
        player.Source = MediaSource.CreateFromUri(LocalFiles.UriOf(vm.Item.Path) ?? api.FileUri(vm.Item.Id));
        void On(Action act) => DispatcherQueue.TryEnqueue(() => { if (_player == player && _current == this) act(); });
        player.MediaFailed += (_, _) => On(Failed);
        player.MediaEnded += (_, _) => On(Reset);
        player.MediaOpened += (_, _) => On(Opened);
        // A short sound crosses the card quickly, so it is followed more closely.
        Tick.Interval = TimeSpan.FromMilliseconds(vm.Item.Duration is > 0 and < 20 ? 33 : 120);
        player.Play(); Look(true); Tick.Start();
    }

    // Where to try next when Windows won't open a sound by its path; null once that has been tried.
    private static Uri? _viaEngine;
    private void Failed()
    {
        if (_viaEngine is not { } next || _player is null) { Reset(); return; }
        _viaEngine = null;
        _player.Source = MediaSource.CreateFromUri(next);
        _player.Play();
    }

    private void Opened()
    {
        try
        {
            if (_seekTo >= 0 && _player!.PlaybackSession.NaturalDuration.TotalSeconds is > 0 and var d) _player.PlaybackSession.Position = TimeSpan.FromSeconds(d * _seekTo);
        }
        catch { }
        _seekTo = -1;
    }

    /// <summary>Click on the waveform: jump there and play (starting the sound if it was not playing yet).</summary>
    private void Scrub(double ratio)
    {
        ratio = Math.Clamp(ratio, 0, 1);
        if (_current != this || _player is null) { _seekTo = ratio; Toggle(); return; }
        try
        {
            var d = _player.PlaybackSession.NaturalDuration.TotalSeconds;
            if (d > 0) _player.PlaybackSession.Position = TimeSpan.FromSeconds(d * ratio);
            if (_player.PlaybackSession.PlaybackState != MediaPlaybackState.Playing) { _player.Play(); Tick.Start(); Look(true); }
            Progress();
        }
        catch { }
    }

    private void Look(bool playing)
    {
        _play.Background = playing ? Hot : Button;
        if (_sign is null) _play.Child = _sign = new LineIcon { Size = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _sign.Kind = playing ? "pause" : "play";
    }

    private double _played;                                       // 0 to 1

    /// <summary>Colours the waveform up to a point. The coloured copy of it is only made when it is needed.</summary>
    private void Paint()
    {
        void Upto(ref Path? line, Brush colour, double part)
        {
            if (line is null)
            {
                if (part <= 0 || _wide <= 0) return;
                line = Line(colour);
                _waveBox.Children.Insert(colour == Hot ? _waveBox.Children.Count : 1, line);
                line.StrokeThickness = _all.StrokeThickness;
                Draw();                                           // comes back here with the line in place
                return;
            }
            line.Visibility = part > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (part > 0) line.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, _wide * part, High) };
        }
        Upto(ref _under, Warm, (_hover + 1.0) / N);
        Upto(ref _done, Hot, _played);
    }

    private void Reset()
    {
        Look(false); _played = 0; Paint(); _time.Text = Vm?.Item.DurationText ?? "";
        if (_current != this) return;
        _current = null; Tick.Stop();
        // Closing the player takes a while, and lets go of the file so that it can be moved or deleted.
        if (Interlocked.Exchange(ref _player, null) is { } old) Task.Run(() => { try { old.Pause(); old.Dispose(); } catch (Exception) { } });
    }

    private void Progress()
    {
        try
        {
            if (_player is null) return;
            var d = _player.PlaybackSession.NaturalDuration.TotalSeconds;
            if (d <= 0) return;
            var pos = _player.PlaybackSession.Position.TotalSeconds;
            _played = Math.Clamp(pos / d, 0, 1);
            var text = $"{Clock(pos)} / {Clock(d)}";
            if (_time.Text != text) _time.Text = text;
            Paint();
        }
        catch { }
    }

    private static string Clock(double s) { var t = TimeSpan.FromSeconds(Math.Max(0, s)); return $"{(int)t.TotalMinutes}:{t.Seconds:00}"; }
}
