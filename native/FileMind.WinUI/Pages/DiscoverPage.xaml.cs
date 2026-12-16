using FileMind.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FileMind.Pages;

/// <summary>Two sections, each with a line saying what it is: the visual themes in the library, and a few searches worth trying. Everything opens in the Library.</summary>
public sealed partial class DiscoverPage : Page
{
    private const int SuggestionCount = 10;
    private CancellationTokenSource _cts = new();
    private List<IdeaEntry> _ideas = [];
    private int _at;

    private ApiClient Api => AppRuntime.Current.Api!;
    public DiscoverPage()
    {
        InitializeComponent();
        KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        AllSpaces.Click += (_, _) => App.Window?.ShowPage("spaces");
        SpaceStrip.SizeChanged += (_, _) => DrawSpaces();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Enabled;
        Loaded += async (_, _) =>
        {
            App.Window?.SetTitle("Discover");
            _cts = new();
            await Task.WhenAll(LoadAsync(_cts.Token), LoadSpacesAsync(_cts.Token));
        };
        Unloaded += (_, _) => _cts.Cancel();
    }

    private List<ProjectEntry> _spaces = [];
    private int _shown = -1;
    private async Task LoadSpacesAsync(CancellationToken ct)
    {
        try
        {
            var spaces = (await Api.GetProjectsAsync(ct)).Where(s => s.Count > 0)
                .OrderByDescending(s => s.Cover.Count()).ThenByDescending(s => s.Count).ToList();
            ct.ThrowIfCancellationRequested();
            if (_spaces.Count > 0 && _spaces.Count == spaces.Count && _spaces.Zip(spaces).All(p =>
                p.First.Id == p.Second.Id && p.First.Name == p.Second.Name && p.First.Count == p.Second.Count &&
                p.First.Cover.Select(f => f.Id).SequenceEqual(p.Second.Cover.Select(f => f.Id)))) return;
            _spaces = spaces;
            _shown = -1;
            SpaceHint.Text = "Create a space to collect related files.";
            SpaceHint.Visibility = _spaces.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            DrawSpaces();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SpaceHint.Text = ex.Message; }
    }

    private void DrawSpaces()
    {
        int count = Math.Min(_spaces.Count, Math.Max(1, (int)(SpaceStrip.ActualWidth / 208)));
        if (_shown == count) return;
        if (count == 0) { SpaceStrip.Children.Clear(); _shown = 0; return; }
        _shown = count;
        SpaceStrip.Children.Clear();
        SpaceStrip.Columns = count;
        foreach (var s in _spaces.Take(count))
            SpaceStrip.Children.Add(SpacesPage.Card(s.Name, s.Count, s.Cover.Take(3).Select(x => x.Id).ToList(),
                LibraryPage.SpaceRing(s.Id), () => SpacesPage.Open(s)));
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        try
        {
            // The ones with pictures first: a chip with faces is worth more than a bare phrase.
            var ideas = (await Api.GetIdeasAsync(36, ct)).OrderByDescending(i => i.Top.Count > 0).ToList();
            ct.ThrowIfCancellationRequested();
            if (_ideas.Count == 0 || !_ideas.Select(i => i.Q).SequenceEqual(ideas.Select(i => i.Q)))
            {
                _ideas = ideas;
                _at = 0;
                DrawSuggestions();
            }
            // Themes are rebuilt behind the scenes while a folder is being read. Ask again with a growing
            // wait — quickly at first, then every half minute — instead of poking the engine all day.
            var wait = 2500;
            for (var tries = 0; tries < 40 && !ct.IsCancellationRequested; tries++)
            {
                var d = await Api.GetDiscoverAsync(ct);
                ct.ThrowIfCancellationRequested();
                DrawThemes(d.Groups);
                if (!d.Building) break;
                Note.Text = "Updating themes in the background…";
                await Task.Delay(wait, ct);
                wait = Math.Min(30_000, (int)(wait * 1.6));
            }
            Note.Text = "";
            if (_ideas.Count == 0 && ThemesBox.Visibility == Visibility.Collapsed)
                Note.Text = "Nothing to suggest yet. Add a folder in the Library; once its files are read, themes and searches appear here.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("discover", ex, ex.Message); Note.Text = "Couldn't read your library just now."; }
    }

    private static void Open(LibraryRequest request)
    {
        LibraryPage.Request = request;
        App.Window?.ShowLibrary();
    }

    // ------------------------------------------------------------ themes
    private List<DiscoverGroup> _themes = [];

    private void DrawThemes(List<DiscoverGroup> groups)
    {
        var next = groups.Where(g => g.Key.StartsWith("theme:") && g.Count > 0).ToList();
        // While a folder is being read the counts move every few seconds. Rebuilding the grid for that
        // threw away every picture and drew it again, which is the flicker — so when the same themes come
        // back in the same order, only the numbers and any changed cover are touched.
        if (next.Select(g => g.Key).SequenceEqual(_themes.Select(g => g.Key)))
        {
            for (var i = 0; i < next.Count && i < Themes.Children.Count; i++)
            {
                if (Themes.Children[i] is not StackPanel card) continue;
                UpdateThemeCard(card, _themes[i], next[i]);
            }
            _themes = next;
            return;
        }
        _themes = next;
        Themes.Children.Clear();
        foreach (var g in _themes) Themes.Children.Add(ThemeCard(g));
        ThemesBox.Visibility = _themes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Themes.Columns = ColumnsFor(Themes.ActualWidth);
    }

    /// <summary>Changes only what moved on a card that is already on screen.</summary>
    private void UpdateThemeCard(StackPanel card, DiscoverGroup was, DiscoverGroup now)
    {
        if (was.Count != now.Count && card.Children.ElementAtOrDefault(1) is StackPanel text
            && text.Children.ElementAtOrDefault(1) is TextBlock count)
            count.Text = $"{now.Count:N0}";
        var wasCover = was.Sample.FirstOrDefault()?.Id;
        var nowCover = now.Sample.FirstOrDefault()?.Id;
        if (wasCover == nowCover || nowCover is null || card.Children.ElementAtOrDefault(0) is not Grid pic) return;
        if (pic.Children.FirstOrDefault() is Image image) image.Source = new BitmapImage(Api.ThumbUri(nowCover.Value)) { DecodePixelWidth = 480 };
        else pic.Children.Insert(0, new Image { Source = new BitmapImage(Api.ThumbUri(nowCover.Value)) { DecodePixelWidth = 480 }, Stretch = Stretch.UniformToFill });
    }

    /// <summary>Equal columns that follow the width, so the grid fills the page with no ragged edge.</summary>
    private static int ColumnsFor(double width) => Math.Max(2, (int)(width / 230));

    private void Themes_SizeChanged(object sender, SizeChangedEventArgs e) => Themes.Columns = ColumnsFor(e.NewSize.Width);

    /// <summary>A 4:3 picture with rounded corners, the theme's name and its file count underneath.</summary>
    private UIElement ThemeCard(DiscoverGroup g)
    {
        var pic = new Grid { MinHeight = 90, CornerRadius = new CornerRadius(8), Background = Ui.Brush("GlassFillStrongBrush") };
        pic.SizeChanged += (_, e) => { var h = Math.Round(e.NewSize.Width * 0.75); if (double.IsNaN(pic.Height) || Math.Abs(pic.Height - h) > 1) pic.Height = h; };
        if (g.Sample.Count > 0) pic.Children.Add(new Image { Source = new BitmapImage(Api.ThumbUri(g.Sample[0].Id)) { DecodePixelWidth = 480 }, Stretch = Stretch.UniformToFill });
        pic.Children.Add(new Microsoft.UI.Xaml.Controls.Border { CornerRadius = new CornerRadius(8), BorderBrush = Ui.Brush("GlassStrokeBrush"), BorderThickness = new Thickness(1), IsHitTestVisible = false });
        var card = new StackPanel { Spacing = 8, Background = new SolidColorBrush(Colors.Transparent) };
        card.Children.Add(pic);
        var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        text.Children.Add(new TextBlock { Text = g.Title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150 });
        text.Children.Add(new TextBlock { Text = $"{g.Count:N0}", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
        card.Children.Add(text);
        card.Tapped += (_, _) => Open(new LibraryRequest(new FileQuery { Discover = g.Key }, "Theme: " + g.Title));
        return card;
    }

    // ------------------------------------------------------------ searches worth trying
    private void DrawSuggestions()
    {
        ThoughtsBox.Visibility = _ideas.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Thoughts.Children.Clear();
        if (_ideas.Count == 0) return;
        var shown = Math.Min(SuggestionCount, _ideas.Count);
        for (var i = 0; i < shown; i++)
        {
            var idea = _ideas[(_at + i) % _ideas.Count];
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var faces = new StackPanel { Orientation = Orientation.Horizontal, Spacing = -8 };
            foreach (var c in idea.Top.Take(2))
            {
                var face = new Grid { Width = 24, Height = 24, CornerRadius = new CornerRadius(5), Background = Ui.Brush("GlassFillStrongBrush") };
                face.Children.Add(new Image { Source = new BitmapImage(Api.ThumbUri(c.Id)) { DecodePixelWidth = 60 }, Stretch = Stretch.UniformToFill });
                faces.Children.Add(face);
            }
            if (faces.Children.Count > 0) row.Children.Add(faces);
            row.Children.Add(new TextBlock { Text = Capital(idea.Q), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var chip = new Button { Style = Ui.Style("GlassButton"), Padding = new Thickness(10, 6, 14, 6), CornerRadius = new CornerRadius(8), Content = row };
            chip.Click += (_, _) => Open(new LibraryRequest(new FileQuery(), "", [(idea.Q, idea.Q)]));
            Thoughts.Children.Add(chip);
        }
        if (_ideas.Count > shown)
        {
            var moreRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            moreRow.Children.Add(new LineIcon { Kind = "refresh", Size = 13 });
            moreRow.Children.Add(new TextBlock { Text = "More", FontSize = 13 });
            var more = new Button { Style = Ui.Style("GlassButton"), Padding = new Thickness(14, 6, 14, 6), CornerRadius = new CornerRadius(8), Content = moreRow };
            more.Click += (_, _) => { _at = (_at + SuggestionCount) % _ideas.Count; DrawSuggestions(); };
            Thoughts.Children.Add(more);
        }
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
