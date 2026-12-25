using System.Numerics;
using FileMind.Core;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using static FileMind.Pages.MiniScene;

namespace FileMind.Pages;

/// <summary>The first thing a new person sees: five full-window steps, each with its own colour and a small moving picture of what
/// it talks about, while the engine starts and its model downloads behind it. It ends by choosing the folders to read.
/// Everything moves on the composition thread and stands still when Windows has animations turned off.</summary>
internal sealed class WelcomeTour : Grid
{
    /// <summary>The folders to add (none when it was skipped).</summary>
    public event Action<IReadOnlyList<string>>? Finished;

    private const int Last = 4;
    private const double W = 1080, H = 590;

    private readonly bool _again;
    private readonly Grid _sky = new() { IsHitTestVisible = false }, _page = new() { Width = W, Height = H };
    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _status = new() { Spacing = 7, Width = 260, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };
    private readonly TextBlock _statusText = new() { FontSize = 12, Foreground = B(0xB3FFFFFF), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressBar _statusBar = new() { Minimum = 0, Maximum = 1, Height = 3, CornerRadius = new CornerRadius(1.5), Foreground = B(0xE6FFFFFF), Background = B(0x33FFFFFF) };
    private readonly Button _skip;
    private readonly HashSet<string> _have = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Name, string Path, string Icon, bool On)> _folders = [];
    private readonly CompositionPropertySet _tilt;
    private CancellationTokenSource _life = new();
    private Grid? _content;
    private Button? _main;
    private int _step = -1;
    private bool _done;

    private static AppSettings St => AppRuntime.Current.Settings;

    /// <param name="again">Opened from Settings by someone who already has a library.</param>
    /// <param name="have">Folders that are already part of the library.</param>
    public WelcomeTour(bool again, IEnumerable<string> have, int start = 0)
    {
        _again = again;
        foreach (var h in have) _have.Add(h.TrimEnd('\\'));
        RequestedTheme = ElementTheme.Dark;
        Background = B(0xFF140B10);
        TabFocusNavigation = KeyboardNavigationMode.Cycle;
        XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Disabled;
        AutomationProperties.SetName(this, "Welcome to File Mind");
        RowDefinitions.Add(new RowDefinition());
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(62) });
        SetRowSpan(_sky, 2);
        Children.Add(_sky);
        Children.Add(new Viewbox { Child = _page, Stretch = Stretch.Uniform, MaxWidth = W * 1.3, MaxHeight = H * 1.3, Margin = new Thickness(36, 48, 36, 0) });

        var foot = new Grid { Padding = new Thickness(36, 0, 36, 14) };
        SetRow(foot, 1);
        _status.Children.Add(_statusText); _status.Children.Add(_statusBar);
        _status.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(400) };
        for (var i = 0; i <= Last; i++)
        {
            var n = i;
            var dot = new Button { Width = 8, Height = 8, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(0), IsTabStop = false };
            Paint(dot, 0x55FFFFFF, 0x99FFFFFF);
            AutomationProperties.SetName(dot, $"Step {i + 1} of {Last + 1}");
            dot.Click += (_, _) => Show(n);
            _dots.Children.Add(dot);
        }
        _skip = Quiet("Skip", () => { if (_step < Last) Show(Last); else Finish([]); });
        _skip.HorizontalAlignment = HorizontalAlignment.Right;
        foot.Children.Add(_status); foot.Children.Add(_dots); foot.Children.Add(_skip);
        Children.Add(foot);

        var c = ElementCompositionPreview.GetElementVisual(this).Compositor;
        _tilt = c.CreatePropertySet();
        _tilt.InsertVector2("At", Vector2.Zero);
        PointerMoved += (_, e) =>
        {
            if (!Anim.On || ActualWidth < 1) return;
            var p = e.GetCurrentPoint(this).Position;
            var a = c.CreateSpringVector2Animation();
            a.FinalValue = new Vector2((float)(0.5 - p.X / ActualWidth), (float)(0.5 - p.Y / ActualHeight));
            a.DampingRatio = 1; a.Period = TimeSpan.FromMilliseconds(140);
            _tilt.StartAnimation("At", a);
        };
        KeyDown += (_, e) =>
        {
            if (e.Key is VirtualKey.Right or VirtualKey.PageDown && _step < Last) { Show(_step + 1); e.Handled = true; }
            else if (e.Key is VirtualKey.Left or VirtualKey.PageUp && _step > 0) { Show(_step - 1); e.Handled = true; }
            else if (e.Key == VirtualKey.Escape) { if (_again) Finish([]); else if (_step < Last) Show(Last); e.Handled = true; }
        };
        FindFolders();
        Loaded += (_, _) => { if (_step < 0) Show(Math.Clamp(start, 0, Last)); };
        Unloaded += (_, _) => _life.Cancel();
    }

    /// <summary>What is being set up behind the tour (null when it is ready).</summary>
    public void Status(string? text, double? part)
    {
        if (text is null)
        {
            if (_status.Opacity == 0) return;
            _statusText.Text = "Ready to go";
            _statusBar.IsIndeterminate = false; _statusBar.Value = 1;
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            t.Tick += (_, _) => { t.Stop(); _status.Opacity = 0; };
            t.Start();
            return;
        }
        if (_statusText.Text != text) _statusText.Text = text;
        _statusBar.IsIndeterminate = part is null;
        if (part is { } p) _statusBar.Value = Math.Clamp(p, 0, 1);
        _status.Opacity = 1;
    }

    /// <summary>Something behind the tour took the keyboard (a page that has just loaded): take it back.</summary>
    public void TakeFocus() => _main?.Focus(FocusState.Programmatic);

    /// <summary>Screenshot helper: walks through the steps by itself, and at the end starts with one folder when there is one to try.</summary>
    public async Task DevWalkAsync(int each, string? folder)
    {
        for (var i = 1; i <= Last; i++) { await Task.Delay(each); Show(i); }
        await Task.Delay(each);
        if (folder is { Length: > 0 }) Finish([folder]);
    }

    private void Finish(IReadOnlyList<string> folders)
    {
        if (_done) return;
        _done = true;
        IsHitTestVisible = false;
        _life.Cancel();
        Finished?.Invoke(folders);
    }

    // ------------------------------------------------------------------ moving between steps
    private void Show(int step)
    {
        if (step == _step || _done) return;
        _life.Cancel();
        _life = new CancellationTokenSource();
        var old = _content;
        _step = step;
        Sky(step);
        _entering.Clear();
        _content = step switch { 0 => Welcome(), 1 => Search(), 2 => Look(), 3 => Anywhere(), _ => Folders() };
        _page.Children.Add(_content);
        for (var i = 0; i < _entering.Count; i++) Anim.In(_entering[i], 460, 18, 140 + 75 * i);
        if (old is not null) { old.IsHitTestVisible = false; Anim.Out(old, 150, () => _page.Children.Remove(old)); }
        for (var i = 0; i < _dots.Children.Count; i++)
        {
            var dot = (Button)_dots.Children[i];
            dot.Width = i == step ? 22 : 8;
            Paint(dot, i == step ? 0xF2FFFFFF : 0x55FFFFFF, 0xCCFFFFFF);
        }
        _skip.Content = step < Last ? "Skip" : _again ? "Close" : "Not now";
        if (_main is { } go) go.Loaded += (_, _) => go.Focus(FocusState.Programmatic);
    }

    private readonly List<UIElement> _entering = [];
    private T Enter<T>(T e) where T : UIElement { _entering.Add(e); return e; }

    // One mood for each step: a deep base, a large light and a second one across from it, drifting slowly.
    private static readonly (uint Base, uint Light, uint Other)[] Moods =
    [
        (0xFF1A0C12, 0xFFE07A55, 0xFF8A2F7A), (0xFF080E26, 0xFF4668FF, 0xFF16A3B8), (0xFF150A24, 0xFFA04DF5, 0xFFF0567A),
        (0xFF041A1C, 0xFF12A890, 0xFF2A62F0), (0xFF1D0E0A, 0xFFF08A4B, 0xFFC4365F),
    ];

    private void Sky(int step)
    {
        var (dark, light, other) = Moods[step];
        var g = new Grid { Background = B(dark) };
        Rectangle Glow(uint ink, byte strong, double x, double y, double r)
        {
            var c = C(ink);
            var b = new RadialGradientBrush { Center = new Point(x, y), GradientOrigin = new Point(x, y), RadiusX = r, RadiusY = r * 1.25 };
            foreach (var (at, a) in new[] { (0.0, 1.0), (0.35, 0.62), (0.7, 0.18), (1.0, 0.0) })
                b.GradientStops.Add(new GradientStop { Offset = at, Color = Color.FromArgb((byte)(strong * a), c.R, c.G, c.B) });
            return new Rectangle { Fill = b, Margin = new Thickness(-120) };
        }
        var one = Glow(light, 0x9C, 0.74, 0.2, 0.72); var two = Glow(other, 0x86, 0.12, 0.95, 0.7);
        g.Children.Add(one); g.Children.Add(two);
        Drift(one, 46, 26, 15); Drift(two, -38, -30, 19);
        _sky.Children.Add(g);
        if (_sky.Children.Count == 1 || !Anim.On) { while (_sky.Children.Count > 1) _sky.Children.RemoveAt(0); return; }
        Anim.In(g, 800);
        var old = _sky.Children.Take(_sky.Children.Count - 1).ToList();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        t.Tick += (_, _) => { t.Stop(); foreach (var o in old) _sky.Children.Remove(o); };
        t.Start();
    }

    /// <summary>Sways an element there and back for as long as it is on screen.</summary>
    private static void Drift(UIElement e, float x, float y, double seconds)
    {
        if (!Anim.On) return;
        ElementCompositionPreview.SetIsTranslationEnabled(e, true);
        var v = ElementCompositionPreview.GetElementVisual(e);
        var soft = v.Compositor.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0), new Vector2(0.55f, 1));
        var a = v.Compositor.CreateVector3KeyFrameAnimation();
        a.InsertKeyFrame(0, Vector3.Zero); a.InsertKeyFrame(0.5f, new Vector3(x, y, 0), soft); a.InsertKeyFrame(1, Vector3.Zero, soft);
        a.Duration = TimeSpan.FromSeconds(seconds); a.IterationBehavior = AnimationIterationBehavior.Forever;
        v.StartAnimation("Translation", a);
    }

    /// <summary>Follows the pointer a little: things that are nearer (deeper) move further.</summary>
    private void Parallax(UIElement e, float depth)
    {
        if (!Anim.On) return;
        ElementCompositionPreview.SetIsTranslationEnabled(e, true);
        var v = ElementCompositionPreview.GetElementVisual(e);
        var x = v.Compositor.CreateExpressionAnimation("Vector3(t.At.X * d, t.At.Y * d, 0)");
        x.SetReferenceParameter("t", _tilt); x.SetScalarParameter("d", depth);
        v.StartAnimation("Translation", x);
    }

    // ------------------------------------------------------------------ parts
    private static readonly FontFamily Display = new("Segoe UI Variable Display, Segoe UI");

    private static TextBlock Title(string text, double size = 42)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontFamily = Display, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = B(0xFFFFFFFF), TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.14, CharacterSpacing = -12 };
        AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level1);
        return t;
    }

    private static TextBlock Body(string text) => new() { Text = text, FontSize = 16, LineHeight = 25, Foreground = B(0xC7FFFFFF), TextWrapping = TextWrapping.Wrap };

    private static void Paint(Button b, uint rest, uint over)
    {
        b.Background = B(rest);
        b.Resources["ButtonBackground"] = B(rest);
        b.Resources["ButtonBackgroundPointerOver"] = B(over); b.Resources["ButtonBackgroundPressed"] = B(over);
    }

    private Button Main(string text, Action click)
    {
        var b = new Button { Content = text, Height = 44, Padding = new Thickness(26, 0, 26, 1), CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(0), FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = B(0xFF17131A) };
        Paint(b, 0xFFFFFFFF, 0xE6FFFFFF);
        b.Resources["ButtonForegroundPointerOver"] = b.Resources["ButtonForegroundPressed"] = b.Foreground;
        b.Click += (_, _) => click();
        return _main = b;
    }

    private static Button Quiet(string text, Action click)
    {
        var b = new Button { Content = text, Height = 44, Padding = new Thickness(16, 0, 16, 1), CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(0), FontSize = 14, Foreground = B(0xC7FFFFFF) };
        Paint(b, 0x00FFFFFF, 0x1FFFFFFF);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Words on the left, a picture of it on the right.</summary>
    private Grid Split(string title, string body, FrameworkElement stage, params UIElement[] more)
    {
        var g = new Grid { ColumnSpacing = 56 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(448) }); g.ColumnDefinitions.Add(new ColumnDefinition());
        var words = new StackPanel { Spacing = 18, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(Enter(Title(title))); words.Children.Add(Enter(Body(body)));
        foreach (var m in more) words.Children.Add(Enter(m));
        words.Children.Add(Enter(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 12, 0, 0), Children = { Main("Continue", () => Show(_step + 1)), Quiet("Back", () => Show(_step - 1)) } }));
        SetColumn(stage, 1);
        stage.HorizontalAlignment = HorizontalAlignment.Center; stage.VerticalAlignment = VerticalAlignment.Center;
        g.Children.Add(words); g.Children.Add(Enter(stage));
        return g;
    }

    /// <summary>A button that stays chosen, drawn the same in every state but for its frame and tint.</summary>
    private static ToggleButton Choice(UIElement content, bool on, double round, string name)
    {
        var b = new ToggleButton { Content = content, IsChecked = on, CornerRadius = new CornerRadius(round), Padding = new Thickness(0), BorderThickness = new Thickness(1.5), HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        foreach (var (state, fill, line) in new[]
        {
            ("", 0x14FFFFFFu, 0x1FFFFFFFu), ("PointerOver", 0x24FFFFFFu, 0x3DFFFFFFu), ("Pressed", 0x1CFFFFFFu, 0x3DFFFFFFu), ("Disabled", 0x14FFFFFFu, 0x1FFFFFFFu),
            ("Checked", 0x33FFFFFFu, 0xF2FFFFFFu), ("CheckedPointerOver", 0x3DFFFFFFu, 0xFFFFFFFFu), ("CheckedPressed", 0x33FFFFFFu, 0xF2FFFFFFu), ("CheckedDisabled", 0x24FFFFFFu, 0x66FFFFFFu),
        })
        {
            b.Resources["ToggleButtonBackground" + state] = B(fill);
            b.Resources["ToggleButtonBorderBrush" + state] = B(line);
            b.Resources["ToggleButtonForeground" + state] = B(0xFFFFFFFF);
        }
        AutomationProperties.SetName(b, name);
        return b;
    }

    private static async Task<bool> Wait(int ms, CancellationToken ct)
    {
        try { await Task.Delay(ms, ct); return !ct.IsCancellationRequested; } catch (OperationCanceledException) { return false; }
    }

    // ------------------------------------------------------------------ 1: welcome
    private Grid Welcome()
    {
        var g = new Grid();
        var air = new Canvas { Width = W, Height = H };
        foreach (var (kind, x, y, w, turn, depth) in new[]
        {
            ("beach", 10.0, 62.0, 214.0, -7.0, 58f), ("invoice", 236, 6, 118, 5, 26f), ("cat", 70, 268, 172, 5, 40f), ("mountain", -18, 440, 196, -5, 66f), ("sound", 238, 500, 112, 6, 22f),
            ("city", 852, 40, 220, 6, 62f), ("forest", 716, 2, 118, -6, 24f), ("balloon", 836, 244, 168, -5, 38f), ("car", 908, 420, 196, 5, 68f), ("beach", 728, 498, 116, -4, 20f),
        })
        {
            var pic = Make(kind, w, w / 16);
            pic.BorderBrush = B(0x2EFFFFFF); pic.BorderThickness = new Thickness(1);
            var turned = new Grid { RenderTransform = new RotateTransform { Angle = turn }, RenderTransformOrigin = new Point(0.5, 0.5), Children = { pic } };
            if (w < 120) pic.Child = new Grid { Children = { Take(pic), new Border { Background = B(0x802A1214) } } };      // the far ones are in shade
            var holder = new Grid { Children = { turned } };
            Canvas.SetLeft(holder, x); Canvas.SetTop(holder, y);
            air.Children.Add(holder);
            Parallax(holder, depth);
            Drift(turned, (float)(depth / 12), (float)(turn > 0 ? 9 : -9), 7 + depth % 5);
            Anim.In(pic, 700, 0, 60 + (int)(x + y) % 420);
        }
        g.Children.Add(air);
        var middle = new StackPanel { Spacing = 14, Width = 470, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        middle.Children.Add(Enter(Hero.Mark(118)));
        var title = Title("Welcome to File Mind", 46); title.TextAlignment = TextAlignment.Center;
        var body = Body("Every picture, video, sound and document on this PC, found by describing it."); body.TextAlignment = TextAlignment.Center;
        body.Margin = new Thickness(36, 0, 36, 0);
        middle.Children.Add(Enter(title)); middle.Children.Add(Enter(body));
        var go = Main("Get started", () => Show(1)); go.HorizontalAlignment = HorizontalAlignment.Center; go.Margin = new Thickness(0, 16, 0, 0);
        middle.Children.Add(Enter(go));
        g.Children.Add(middle);
        return g;
    }

    private static UIElement Take(Border b) { var c = b.Child; b.Child = null; return c; }

    // ------------------------------------------------------------------ 2: search by describing
    private static readonly (string Words, string[] Found)[] Searches =
    [
        ("sunset at the beach", ["beach"]), ("a red car at night", ["car"]), ("the invoice with a blue logo", ["invoice"]), ("orange cat asleep on the sofa", ["cat"]),
    ];

    private Grid Search()
    {
        var line = new TextBlock { FontSize = 17, Foreground = B(0xFFFFFFFF), VerticalAlignment = VerticalAlignment.Center };
        var caret = new Rectangle { Width = 1.5, Height = 21, Fill = B(0xFFFFFFFF), VerticalAlignment = VerticalAlignment.Center };
        var pill = new Border
        {
            Height = 52, CornerRadius = new CornerRadius(11), Background = B(0x26FFFFFF), BorderBrush = B(0x40FFFFFF), BorderThickness = new Thickness(1), Padding = new Thickness(18, 0, 18, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { new LineIcon { Kind = "search", Size = 17, Foreground = B(0xCCFFFFFF), Margin = new Thickness(0, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center }, line, caret } },
        };
        var tiles = new Dictionary<string, Border>();
        var grid = new Grid { ColumnSpacing = 13, RowSpacing = 13, HorizontalAlignment = HorizontalAlignment.Center };
        for (var i = 0; i < 3; i++) { grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.RowDefinitions.Add(new RowDefinition()); }
        var n = 0;
        foreach (var kind in new[] { "mountain", "car", "sound", "invoice", "city", "beach", "cat", "forest", "balloon" })
        {
            var pic = Make(kind, 172);
            // Dimmed by a shade in front of it: a picture made of shapes turns see-through when it is faded itself.
            var shade = new Border { Background = B(0xFF14235E), Opacity = 0, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(260) } };
            pic.Child = new Grid { Children = { Take(pic), shade } };
            var t = new Border { Tag = shade, Child = pic, CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(2), Padding = new Thickness(1), Margin = new Thickness(-3), BorderBrush = B(0x00FFFFFF) };
            SetColumn(t, n % 3); SetRow(t, n / 3); n++;
            tiles[kind] = t; grid.Children.Add(t);
        }
        _ = TypeAsync(line, caret, tiles, _life.Token);
        return Split("Search the way\nyou remember", "Type what was in it, not what it was called. File Mind looks inside your pictures, videos and documents, and reads the words in your screenshots.",
            new StackPanel { Width = 542, Spacing = 16, Children = { pill, grid } });
    }

    private static async Task TypeAsync(TextBlock line, UIElement caret, Dictionary<string, Border> tiles, CancellationToken ct)
    {
        void Light(string[]? found)
        {
            foreach (var (kind, t) in tiles)
            {
                var hit = found?.Contains(kind) == true;
                ((Border)t.Tag).Opacity = found is null || hit ? 0 : 0.8;
                ((SolidColorBrush)t.BorderBrush).Color = hit ? Colors.White : Colors.Transparent;
                Anim.Spring(t, hit ? 1.07f : 1f, 0.6f, 60);
            }
        }
        if (!Anim.On) { line.Text = Searches[0].Words; Light(Searches[0].Found); return; }
        if (!await Wait(900, ct)) return;
        while (true)
            foreach (var (words, found) in Searches)
            {
                for (var n = 1; n <= words.Length; n++) { line.Text = words[..n]; if (!await Wait(words[n - 1] == ' ' ? 78 : 34 + n * 13 % 31, ct)) return; }
                if (!await Wait(160, ct)) return;
                Light(found);
                for (var i = 0; i < 5; i++) { if (!await Wait(430, ct)) return; caret.Opacity = i % 2 == 0 ? 0 : 1; }
                caret.Opacity = 1;
                Light(null);
                for (var n = words.Length - 1; n >= 0; n--) { line.Text = words[..n]; if (!await Wait(11, ct)) return; }
                if (!await Wait(320, ct)) return;
            }
    }

    // ------------------------------------------------------------------ 3: theme and pointer
    private Grid Look()
    {
        // A small File Mind in the chosen colours, with a pointer that shows the chosen effect.
        var fade = new BrushTransition { Duration = TimeSpan.FromMilliseconds(260) };
        var rail = new Border { Width = 118, HorizontalAlignment = HorizontalAlignment.Left, BackgroundTransition = fade };
        var railRows = new StackPanel { Spacing = 11, Margin = new Thickness(14, 20, 14, 0) };
        var marks = new List<Border>();
        for (var i = 0; i < 4; i++) { var m = new Border { Height = 7, Width = new[] { 62, 50, 70, 44 }[i], CornerRadius = new CornerRadius(3.5), HorizontalAlignment = HorizontalAlignment.Left, BackgroundTransition = new BrushTransition() }; marks.Add(m); railRows.Children.Add(m); }
        rail.Child = railRows;
        var bar = new Border { Height = 24, Width = 230, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(134, 14, 0, 0), BackgroundTransition = new BrushTransition() };
        const double tileW = 122, tileH = 82, left = 134, top = 52, gap = 11;
        var canvas = new Canvas { Width = 540, Height = 350 };
        var places = new List<Rect>();
        foreach (var kind in new[] { "beach", "city", "balloon", "mountain", "cat", "forest", "car", "sound", "invoice" })
        {
            var i = places.Count;
            var at = new Rect(left + i % 3 * (tileW + gap), top + i / 3 * (tileH + gap), tileW, tileH);
            var t = Make(kind, tileW, 6); t.Height = tileH; Canvas.SetLeft(t, at.X); Canvas.SetTop(t, at.Y);
            places.Add(at); canvas.Children.Add(t);
        }
        var edge = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, RadiusX = 90, RadiusY = 90, GradientStops = { new GradientStop { Color = C(0xFFFFFFFF), Offset = 0 }, new GradientStop { Color = C(0x00FFFFFF), Offset = 1 } } };
        var face = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, RadiusX = 80, RadiusY = 80, GradientStops = { new GradientStop { Color = C(0x59FFFFFF), Offset = 0 }, new GradientStop { Color = C(0x00FFFFFF), Offset = 1 } } };
        var glow = new Border { Width = tileW, Height = tileH, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1.5), BorderBrush = edge, Background = face, Opacity = 0, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) } };
        canvas.Children.Add(glow);
        var lines = new Canvas { Width = 540, Height = 350 };
        var guides = new Guides(lines, (area, into) => { foreach (var r in places) if (r.X < area.Right && r.Right > area.X && r.Y < area.Bottom && r.Bottom > area.Y) into.Add(new GuideBox(r, 6)); });
        var hand = new Polygon { Fill = B(0xFFFFFFFF), Stroke = B(0xFF15151A), StrokeThickness = 1.1, StrokeLineJoin = PenLineJoin.Round };
        foreach (var (x, y) in new[] { (0.0, 0.0), (0, 16.4), (3.9, 12.8), (6.4, 18.6), (9.1, 17.4), (6.6, 11.8), (11.8, 11.6) }) hand.Points.Add(new Point(x, y));
        var over = new Canvas { Width = 540, Height = 350, IsHitTestVisible = false, Children = { hand } };
        var inside = new Grid { Width = 540, Height = 350, CornerRadius = new CornerRadius(11), BackgroundTransition = new BrushTransition { Duration = TimeSpan.FromMilliseconds(260) }, Children = { rail, bar, canvas, lines, over } };
        var window = new Border { CornerRadius = new CornerRadius(12), BorderBrush = B(0x40FFFFFF), BorderThickness = new Thickness(1), Child = inside };

        void Colours()
        {
            var p = ThemeEngine.Find(St.Theme);
            var ink = p.Dark ? 0x2EFFFFFFu : 0x24101828u;
            inside.Background = new SolidColorBrush(p.Panel); rail.Background = new SolidColorBrush(p.Rail);
            for (var i = 0; i < marks.Count; i++) marks[i].Background = i == 0 ? new SolidColorBrush(ThemeEngine.AccentColor(St)) : B(ink);
            bar.Background = B(ink);
            guides.Recolour(true);
        }
        Colours();

        // The pointer wanders by itself until the real one comes along.
        Point? real = null;
        inside.PointerMoved += (_, e) => real = e.GetCurrentPoint(inside).Position;
        inside.PointerExited += (_, _) => real = null;
        void Move(Point at)
        {
            Canvas.SetLeft(hand, at.X); Canvas.SetTop(hand, at.Y);
            hand.Visibility = real is null ? Visibility.Visible : Visibility.Collapsed;
            if (St.PointerGuides) guides.Move(at); else guides.Hide();
            var on = places.FirstOrDefault(r => r.Contains(at));
            if (!St.GlassHover || on.Width < 1) { glow.Opacity = 0; return; }
            Canvas.SetLeft(glow, on.X); Canvas.SetTop(glow, on.Y);
            edge.Center = face.Center = edge.GradientOrigin = face.GradientOrigin = new Point(at.X - on.X, at.Y - on.Y);
            glow.Opacity = 1;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        EventHandler<object>? tick = null;
        var stop = _life.Token;
        if (Anim.On)
        {
            tick = (_, _) =>
            {
                if (stop.IsCancellationRequested) { CompositionTarget.Rendering -= tick; guides.Hide(); return; }
                var t = clock.Elapsed.TotalSeconds;
                Move(real ?? new Point(330 + 150 * Math.Sin(t * 0.62), 190 + 96 * Math.Sin(t * 0.97 + 0.8)));
            };
            CompositionTarget.Rendering += tick;
        }
        else Move(new Point(385, 200));

        var themes = new Grid { ColumnSpacing = 10, RowSpacing = 10, HorizontalAlignment = HorizontalAlignment.Left, Width = 400 };
        for (var i = 0; i < 3; i++) themes.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 2; i++) themes.RowDefinitions.Add(new RowDefinition());
        var all = new List<ToggleButton>();
        foreach (var p in ThemeEngine.All.Append(ThemeEngine.Find("system") with { Key = "system", Name = "Match Windows" }))
        {
            var pic = new Grid { Height = 40, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(p.Panel), Margin = new Thickness(6, 6, 6, 0) };
            pic.Children.Add(new Border { Width = 30, HorizontalAlignment = HorizontalAlignment.Left, Background = new SolidColorBrush(p.Rail), BorderBrush = B(p.Dark ? 0x1FFFFFFFu : 0x1A000000u), BorderThickness = new Thickness(0, 0, 1, 0) });
            for (var k = 0; k < 2; k++) pic.Children.Add(new Border { Width = 32, Height = 22, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(40 + k * 37, 0, 0, 0), Background = B(p.Dark ? 0x38FFFFFFu : 0x24101828u) });
            var b = Choice(new StackPanel { Children = { pic, new TextBlock { Text = p.Name, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 7) } } }, St.Theme == p.Key, 9, p.Name);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.Click += (_, _) =>
            {
                foreach (var o in all) o.IsChecked = ReferenceEquals(o, b);
                St.Theme = p.Key;
                Keep(); Colours();
            };
            SetColumn(b, all.Count % 3); SetRow(b, all.Count / 3);
            all.Add(b); themes.Children.Add(b);
        }
        var effects = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var picks = new List<ToggleButton>();
        foreach (var (name, hover, guide) in new[] { ("None", false, false), ("Glow", true, false), ("Guide lines", false, true) })
        {
            var now = St.PointerGuides ? "Guide lines" : St.GlassHover ? "Glow" : "None";
            var b = Choice(new TextBlock { Text = name, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 7, 16, 8) }, now == name, 8, "Pointer effect: " + name);
            b.Click += (_, _) =>
            {
                foreach (var o in picks) o.IsChecked = ReferenceEquals(o, b);
                St.GlassHover = hover; St.PointerGuides = guide;
                Keep();
            };
            picks.Add(b); effects.Children.Add(b);
        }
        return Split("Make it yours", "Pick a look and how the pointer lights things up. Both can be changed any time in Settings.", window,
            themes, new StackPanel { Spacing = 9, Children = { new TextBlock { Text = "Pointer", FontSize = 13, Foreground = B(0xC7FFFFFF) }, effects } });
    }

    private static void Keep()
    {
        St.Save(AppRuntime.Current.Paths);
        App.Window?.ApplyGlass();
    }

    // ------------------------------------------------------------------ 4: quick search
    private static StackPanel Keys(string combo, double size, List<Border>? into = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = size / 6 };
        foreach (var key in combo.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var cap = new Border
            {
                MinWidth = size, Height = size, CornerRadius = new CornerRadius(size / 6), Background = V(0xFF47535E, 0xFF29323B), BorderBrush = B(0x59000000), BorderThickness = new Thickness(1, 1, 1, size / 13), Padding = new Thickness(size / 3.6, 0, size / 3.6, 0),
                TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(90) }, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(90) },
                Child = new TextBlock { Text = key, FontSize = size * 0.3, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = B(0xF2FFFFFF), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            into?.Add(cap); row.Children.Add(cap);
        }
        AutomationProperties.SetName(row, combo);
        return row;
    }

    private Grid Anywhere()
    {
        // A small desktop with someone else's window on it, and quick search coming down over it.
        var desk = new Grid { Width = 540, Height = 306, CornerRadius = new CornerRadius(11), Background = V(0xFF20407A, 0xFF57A0B8) };
        var other = new Border { Width = 330, Height = 190, CornerRadius = new CornerRadius(7), Background = B(0xF2F4F6F9), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(38, 40, 0, 0) };
        var text = new StackPanel { Spacing = 9, Margin = new Thickness(22, 24, 22, 0) };
        foreach (var w in new[] { 120, 262, 240, 270, 180, 250 }) text.Children.Add(new Border { Height = w == 120 ? 9 : 5, Width = w, CornerRadius = new CornerRadius(2.5), Background = B(w == 120 ? 0xFF7D8896u : 0xFFC9D0D9u), HorizontalAlignment = HorizontalAlignment.Left });
        other.Child = text;
        var task = new Border { Height = 28, VerticalAlignment = VerticalAlignment.Bottom, Background = B(0xCC10202E) };
        var icons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var ink in new[] { 0xFF4CC2FFu, 0xFFFFC857u, 0xFFE07A55u, 0xFF7BD88Fu, 0xFFB69CFFu }) icons.Children.Add(new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3.5), Background = B(ink) });
        task.Child = icons;

        var line = new TextBlock { FontSize = 14, Foreground = B(0xFFFFFFFF), VerticalAlignment = VerticalAlignment.Center };
        var found = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Opacity = 0, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(200) } };
        foreach (var k in new[] { "beach", "mountain", "balloon" }) found.Children.Add(Make(k, 106, 6));
        var launcher = new Border
        {
            Width = 364, CornerRadius = new CornerRadius(10), Background = B(0xF518191E), BorderBrush = B(0x33FFFFFF), BorderThickness = new Thickness(1), Padding = new Thickness(13, 11, 13, 13), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 74, 0, 0), Opacity = 0, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) }, TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(190) }, Translation = new Vector3(0, -10, 0),
            Child = new StackPanel { Spacing = 11, Children = { new StackPanel { Height = 22, Orientation = Orientation.Horizontal, Spacing = 9, Children = { new LineIcon { Kind = "search", Size = 14, Foreground = B(0xB3FFFFFF), VerticalAlignment = VerticalAlignment.Center }, line } }, found } },
        };
        desk.Children.Add(other); desk.Children.Add(task); desk.Children.Add(launcher);

        var caps = new List<Border>();
        var keys = App.ActiveHotkey ?? St.QuickSearchHotkey;
        var row = Keys(keys, 58, caps); row.HorizontalAlignment = HorizontalAlignment.Center;
        _ = PressAsync(caps, launcher, line, found, _life.Token);
        var voice = App.ActiveVoiceHotkey ?? St.VoiceHotkey;
        var say = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { new LineIcon { Kind = "mic", Size = 18, Foreground = B(0xE6FFFFFF), VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = "Or just say it", FontSize = 14, Foreground = B(0xE6FFFFFF), VerticalAlignment = VerticalAlignment.Center }, Keys(voice, 32) } };
        return Split("There when\nyou need it", "Press the shortcut in any app and describe the file. Open it, or copy it and paste it where you were. File Mind waits quietly by the clock.",
            new StackPanel { Spacing = 24, Children = { new Border { CornerRadius = new CornerRadius(12), BorderBrush = B(0x33FFFFFF), BorderThickness = new Thickness(1), Child = desk }, row } }, say);
    }

    private static async Task PressAsync(List<Border> caps, Border launcher, TextBlock line, UIElement found, CancellationToken ct)
    {
        const string words = "that photo from the trip";
        void Open(bool on) { launcher.Opacity = on ? 1 : 0; launcher.Translation = new Vector3(0, on ? 0 : -10, 0); }
        if (!Anim.On) { line.Text = words; found.Opacity = 1; Open(true); return; }
        if (!await Wait(1000, ct)) return;
        while (true)
        {
            foreach (var c in caps) { c.Translation = new Vector3(0, 3, 0); c.Opacity = 0.72; if (!await Wait(110, ct)) return; }
            Open(true);
            if (!await Wait(170, ct)) return;
            foreach (var c in caps) { c.Translation = Vector3.Zero; c.Opacity = 1; }
            if (!await Wait(330, ct)) return;
            for (var n = 1; n <= words.Length; n++) { line.Text = words[..n]; if (!await Wait(words[n - 1] == ' ' ? 74 : 40, ct)) return; }
            found.Opacity = 1;
            if (!await Wait(2600, ct)) return;
            Open(false);
            if (!await Wait(260, ct)) return;
            line.Text = ""; found.Opacity = 0;
            if (!await Wait(900, ct)) return;
        }
    }

    // ------------------------------------------------------------------ 5: folders
    private bool Had(string path) => _have.Contains(path.TrimEnd('\\'));

    private void FindFolders()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var (name, path, icon, on) in new[]
        {
            ("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "f-photo", true), ("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "f-video", true),
            ("Downloads", System.IO.Path.Combine(user, "Downloads"), "download", false), ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "folder", false),
        })
            if (path.Length > 0 && Directory.Exists(path)) _folders.Add((name, path, icon, on && !_again));
    }

    private Grid Folders()
    {
        var g = new Grid();
        var column = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var title = Title("Where should File Mind look?"); title.TextAlignment = TextAlignment.Center;
        var body = Body("Choose the folders to read, with everything inside them. It all happens on this PC. Nothing is uploaded."); body.TextAlignment = TextAlignment.Center;
        body.MaxWidth = 620;
        column.Children.Add(Enter(title)); column.Children.Add(Enter(body));
        var cards = new Grid { ColumnSpacing = 14, RowSpacing = 14, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) };
        column.Children.Add(Enter(cards));
        var go = Hero.RoundButton("Start", 116);
        go.Margin = new Thickness(0, 14, 0, 0);
        void Ready() { var n = _folders.Count(f => f.On && !Had(f.Path)); go.IsEnabled = n > 0; go.Opacity = n > 0 ? 1 : 0.4; }
        void Fill()
        {
            cards.Children.Clear(); cards.ColumnDefinitions.Clear(); cards.RowDefinitions.Clear();
            var across = Math.Min(5, _folders.Count + 1);
            for (var i = 0; i < across; i++) cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(178) });
            for (var i = 0; i <= _folders.Count / across; i++) cards.RowDefinitions.Add(new RowDefinition { Height = new GridLength(126) });
            void Put(FrameworkElement e, int i) { e.HorizontalAlignment = HorizontalAlignment.Stretch; e.VerticalAlignment = VerticalAlignment.Stretch; SetColumn(e, i % across); SetRow(e, i / across); cards.Children.Add(e); }
            for (var i = 0; i < _folders.Count; i++)
            {
                var n = i;
                var f = _folders[i];
                var had = Had(f.Path);
                var tick = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(10), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(11), Background = B(0xFFFFFFFF), Opacity = f.On || had ? 1 : 0,
                    OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) }, Child = new LineIcon { Kind = "check", Size = 11, Foreground = B(0xFF2A1710), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                var inside = new Grid { Children = {
                    new StackPanel { Margin = new Thickness(16, 16, 12, 12), Spacing = 3, VerticalAlignment = VerticalAlignment.Stretch, Children = {
                        new LineIcon { Kind = f.Icon, Size = 26, Foreground = B(0xF2FFFFFF), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 13) },
                        new TextBlock { Text = f.Name, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = had ? "Already in your library" : f.Path, FontSize = 11.5, Foreground = B(0x99FFFFFF), TextTrimming = TextTrimming.CharacterEllipsis } } },
                    tick } };
                var b = Choice(inside, f.On || had, 11, had ? $"{f.Name}, already in your library" : f.Name);
                b.IsEnabled = !had;
                ToolTipService.SetToolTip(b, f.Path);
                b.Click += (_, _) => { _folders[n] = _folders[n] with { On = b.IsChecked == true }; tick.Opacity = b.IsChecked == true ? 1 : 0; Ready(); };
                Put(b, i);
            }
            var more = new Button { CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1.5), BorderBrush = B(0x33FFFFFF), Padding = new Thickness(12),
                Content = new StackPanel { Spacing = 9, Children = { new LineIcon { Kind = "folderplus", Size = 24, Foreground = B(0xD9FFFFFF), HorizontalAlignment = HorizontalAlignment.Center }, new TextBlock { Text = "Another folder…", FontSize = 13.5, Foreground = B(0xE6FFFFFF) } } } };
            Paint(more, 0x00FFFFFF, 0x1FFFFFFF);
            more.Click += async (_, _) => { if (await PickAsync()) Fill(); };
            Put(more, _folders.Count);
            Ready();
        }
        Fill();
        go.Click += (_, _) => Finish(_folders.Where(f => f.On && !Had(f.Path)).Select(f => f.Path).ToList());
        _main = go;
        column.Children.Add(Enter(go));
        g.Children.Add(column);
        return g;
    }

    private async Task<bool> PickAsync()
    {
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
            if (await picker.PickSingleFolderAsync() is not { Path.Length: > 0 } folder) return false;
            var i = _folders.FindIndex(f => string.Equals(f.Path, folder.Path, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) _folders[i] = _folders[i] with { On = true };
            else if (_folders.Count < 9) _folders.Add((folder.Name, folder.Path, "folder", true));
            return true;
        }
        catch (Exception ex) { App.Log("welcome", ex, ex.Message); return false; }
    }
}
