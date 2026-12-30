using FileMind.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FileMind.Pages;

/// <summary>What the library is made of, each part with a line saying what it is: the projects found in it, the user's spaces, visual themes, and a few searches worth trying. Everything opens in the Library.</summary>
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
        AllProjects.Click += (_, _) => { _allProjects = !_allProjects; _ = DrawProjects(); };
        HiddenProjects.Click += async (_, _) => await ShowAgainAsync();
        SpaceStrip.SizeChanged += (_, _) => DrawSpaces();
        People.SizeChanged += (_, e) => People.Columns = Math.Max(1, (int)(e.NewSize.Width / 208));
        NewPerson.Click += (_, _) => Open(new LibraryRequest(new FileQuery { Discover = LibraryPage.PeopleKey }, "Pick a few pictures of one person"));
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Enabled;
        Loaded += async (_, _) =>
        {
            App.Window?.SetTitle("Discover");
            _cts = new();
            var life = _cts.Token;
            await Task.WhenAll(LoadAsync(life), LoadSpacesAsync(life), LoadCollectionsAsync(life));
        };
        Unloaded += (_, _) => _cts.Cancel();
    }

    private readonly HashSet<string> _collapsed = [];

    private async Task LoadCollectionsAsync(CancellationToken life, bool retry = true)
    {
        try
        {
            var stats = Api.GetStatsAsync(life);
            var sources = Api.GetSourcesAsync(life);
            var tags = Api.GetTagsAsync(life);
            var formats = Api.GetFormatsAsync(life);
            await Task.WhenAll(stats, sources, tags, formats);
            if (life.IsCancellationRequested) return;
            Collections.Children.Clear();
            var utilities = new WrapPanel();
            var media = utilities;
            void Add(WrapPanel group, string label, string glyph, int? count, FileQuery? query)
            {
                if (count is <= 0) return;
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16, Width = 20, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
                var text = new TextBlock { Text = label, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                var number = new TextBlock { Text = count?.ToString("N0") ?? "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("GlassTextSecondaryBrush") };
                Grid.SetColumn(number, 2);
                row.Children.Add(number);
                var button = new Button { Style = Ui.Style("GlassButton"), Content = row, Height = 42,
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 0, 12, 0) };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
                Ui.Tip(button, label);
                button.Click += (_, _) =>
                {
                    if (query == null) App.Window?.ShowPage("duplicates");
                    else Open(new LibraryRequest(query.Clone(), ""));
                };
                group.Children.Add(button);
            }
            void Section(string title, WrapPanel group)
            {
                if (group.Children.Count == 0) return;
                var caret = new LineIcon { Size = 12, Foreground = Ui.Brush("AccentBrush") };
                var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                header.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                header.Children.Add(caret);
                var toggle = new Button { Content = header, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0) };
                void Update()
                {
                    bool closed = _collapsed.Contains(title);
                    group.Visibility = closed ? Visibility.Collapsed : Visibility.Visible;
                    caret.Kind = closed ? "chevup" : "chevdown";
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, (closed ? "Expand " : "Collapse ") + title);
                }
                toggle.Click += (_, _) => { if (!_collapsed.Add(title)) _collapsed.Remove(title); Update(); };
                Update();
                group.Spacing = 8;
                group.Columns = 2;
                group.SizeChanged += (_, e) =>
                {
                    var columns = Math.Clamp((int)(e.NewSize.Width / 185), 1, Math.Min(6, group.Children.Count));
                    if (group.Columns != columns) { group.Columns = columns; group.InvalidateMeasure(); }
                };
                Collections.Children.Add(new StackPanel { Spacing = 8, Children = { toggle, group } });
            }
            var kinds = stats.Result.Kinds;
            Add(utilities, "Favourites", "\uEB51", tags.Result.Tags.FirstOrDefault(t => t.Name == TagInfo.Favourite)?.Count ?? 0, new() { Tag = TagInfo.Favourite });
            Add(utilities, "Duplicates", "\uE8C8", null, null);
            Add(utilities, "Documents", "\uE8A5", kinds.GetValueOrDefault("doc"), new() { Kind = "doc" });
            Add(utilities, "Text files", "\uE8D2", kinds.GetValueOrDefault("text"), new() { Kind = "text" });
            foreach (var source in sources.Result.Where(s => s.Key is "downloads" or "attachments" or "camera" or "screenshot" or "screenrec"))
                Add(source.Key is "downloads" or "attachments" ? utilities : media, source.Label,
                    source.Key switch { "downloads" => "\uE896", "attachments" => "\uE723", "camera" => "\uE722", "screenshot" => "\uE722", _ => "\uE7C8" },
                    source.Count, new() { Source = source.Key });
            Add(media, "Photos", "\uEB9F", kinds.GetValueOrDefault("image"), new() { Kind = "image" });
            Add(media, "Videos", "\uE714", kinds.GetValueOrDefault("video"), new() { Kind = "video" });
            Add(media, "Audio", "\uE8D6", kinds.GetValueOrDefault("audio"), new() { Kind = "audio" });
            foreach (var (ext, n) in formats.Result)
                if (ext is ".gif" or ".heic" or ".mov" or ".pdf" or ".dng" or ".cr2" or ".nef" or ".arw" or ".webp")
                    Add(media, ext[1..].ToUpperInvariant(), ext == ".mov" ? "\uE714" : ext == ".pdf" ? "\uE8A5" : "\uEB9F", n, new() { Extension = ext });
            Add(media, "Vertical", "\uE8A7", null, new() { Aspect = "portrait" });
            Add(media, "Square", "\uE739", null, new() { Aspect = "square" });
            Add(media, "Widescreen", "\uE7F4", null, new() { Aspect = "wide" });
            Add(media, "4K width", "\uE7F8", null, new() { MinWidth = 3840 });
            Add(media, "Last 7 days", "\uE787", null, new() { After = DateTimeOffset.Now.AddDays(-7).ToUnixTimeSeconds() });
            Add(media, "High frame rate", "\uE916", null, new() { Kind = "video", MinFps = 60 });
            Section("Quick filters", utilities);
            if (ClickBench.Wanted) App.Log("collections", null, $"{utilities.Children.Count} utilities, {media.Children.Count} media types");
        }
        catch (OperationCanceledException) { }
        catch (System.Net.Http.HttpRequestException ex) when (retry && ex.StatusCode is null)
        {
            if (!life.IsCancellationRequested) await LoadCollectionsAsync(life, false);
        }
        catch (Exception ex) { App.Log("collections", ex, ex.Message); }
    }

    private List<ProjectEntry> _spaces = [], _allSpaces = [];
    private int _shown = -1;
    private async Task LoadSpacesAsync(CancellationToken ct)
    {
        try
        {
            var spaces = (await Api.GetProjectsAsync(ct)).Where(s => s.Count > 0)
                .OrderByDescending(s => s.Cover.Count()).ThenByDescending(s => s.Count).ToList();
            ct.ThrowIfCancellationRequested();
            if (_allSpaces.Count > 0 && _allSpaces.Count == spaces.Count && _allSpaces.Zip(spaces).All(p =>
                p.First.Id == p.Second.Id && p.First.Name == p.Second.Name && p.First.Count == p.Second.Count &&
                p.First.Cover.Select(f => f.Id).SequenceEqual(p.Second.Cover.Select(f => f.Id)))) return;
            _allSpaces = spaces;
            _spaces = spaces.Where(s => !s.Person).ToList();
            People.Children.Clear();
            foreach (var p in spaces.Where(s => s.Person).OrderByDescending(s => s.Count))
                People.Children.Add(SpacesPage.Card(p.Name, p.Count, p.Cover.Take(3).Select(x => x.Id).ToList(), LibraryPage.SpaceRing(p.Id), () => SpacesPage.Open(p)));
            PeopleBox.Visibility = spaces.Any(s => s.Person) || _themes.Any(t => t.Key == LibraryPage.PeopleKey)
                ? Visibility.Visible : Visibility.Collapsed;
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
            // The engine keeps what it found, so this answers at once. It asks again only while the very first look is still being
            // made, with a growing wait. What is on the page is never shuffled while someone looks at it.
            var wait = 2500;
            for (var tries = 0; tries < 40 && !ct.IsCancellationRequested; tries++)
            {
                var d = await Api.GetDiscoverAsync(ct);
                ct.ThrowIfCancellationRequested();
                _found = d.Groups.Where(g => g.IsProject).ToList();
                await DrawProjects();
                ct.ThrowIfCancellationRequested();
                await DrawThemesAsync(d.Groups);
                if (tries == 0) await LoadIdeasAsync(ct);
                if (!d.Building) break;
                Note.Text = "Looking for projects and themes for the first time…";
                await Task.Delay(wait, ct);
                wait = Math.Min(30_000, (int)(wait * 1.6));
            }
            Note.Text = _ideas.Count == 0 && _found.Count == 0 && ThemesBox.Visibility == Visibility.Collapsed
                ? "Nothing to suggest yet. Add a folder in the Library; once its files are read, projects, themes and searches appear here." : "";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("discover", ex, ex.Message); Note.Text = "Couldn't read your library just now."; }
    }

    private async Task LoadIdeasAsync(CancellationToken ct)
    {
        if (_ideas.Count > 0) return;                    // the same ones for as long as the app runs; "More" shows others
        await Breath();
        // The ones with pictures first: a chip with faces is worth more than a bare phrase.
        var ideas = (await Api.GetIdeasAsync(36, ct)).OrderByDescending(i => i.Top.Count > 0).ToList();
        ct.ThrowIfCancellationRequested();
        await Breath();
        _ideas = ideas;
        DrawSuggestions();
    }

    private Task Breath() => Ui.Breath(this);

    private static void Open(LibraryRequest request)
    {
        LibraryPage.Request = request;
        App.Window?.ShowLibrary();
    }

    // ------------------------------------------------------------ projects
    private List<DiscoverGroup> _found = [];
    private bool _allProjects;
    private readonly Dictionary<string, (string Looks, UIElement Card)> _cards = [];

    private static int ProjectColumns(double width) => Math.Max(1, (int)((width + 20) / 300));

    private void Projects_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ProjectColumns(e.NewSize.Width) != ProjectColumns(e.PreviousSize.Width) || e.PreviousSize.Width == 0) _ = DrawProjects();
    }

    /// <summary>What is being worked on now, then what was worked on before (two rows, or all). A card that is already there stays
    /// the same card, so nothing blinks when one number changes.</summary>
    private async Task DrawProjects()
    {
        var shown = _found.Where(g => !g.Hidden && g.Count > 0).ToList();
        var width = Projects.ActualWidth > 0 ? Projects.ActualWidth : NowProjects.ActualWidth > 0 ? NowProjects.ActualWidth : ActualWidth - 48;
        var columns = ProjectColumns(width);
        var now = shown.Where(g => g.Now).Take(columns * 3).ToList();
        if (now.Count > columns) now = now.Take(now.Count - now.Count % columns).ToList();       // full rows; the rest leads the next part
        var before = shown.Except(now).ToList();
        var some = before.Take(_allProjects ? int.MaxValue : columns * 2).ToList();
        NowBox.Visibility = now.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ProjectsBox.Visibility = before.Count > 0 || _found.Any(g => g.Hidden) ? Visibility.Visible : Visibility.Collapsed;
        ProjectsTitle.Text = now.Count > 0 ? "Earlier projects" : "Projects";
        AllProjects.Visibility = before.Count > columns * 2 ? Visibility.Visible : Visibility.Collapsed;
        AllProjects.Content = _allProjects ? "Show fewer" : $"Show all {before.Count:N0}";
        var hidden = _found.Count(g => g.Hidden);
        HiddenProjects.Visibility = _allProjects && hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
        HiddenProjects.Content = hidden == 1 ? "Bring back 1 hidden project" : $"Bring back {hidden:N0} hidden projects";
        if (NowProjects.Columns != columns)
        {
            NowProjects.Columns = Projects.Columns = columns;
            NowProjects.InvalidateMeasure(); Projects.InvalidateMeasure();
        }
        if (await Ui.FillAsync(NowProjects, now, CardOf)) await Ui.FillAsync(Projects, some, CardOf);
    }

    private (UIElement, bool) CardOf(DiscoverGroup g)
    {
        var looks = $"{g.Title}|{g.Count}|{Facts(g)}|{string.Join(".", g.Sample.Select(s => s.Id))}|{string.Join(".", g.Tags.Select(t => t.Title))}";
        if (_cards.TryGetValue(g.Key, out var there) && there.Looks == looks) return (there.Card, false);
        var card = ProjectCard(g);
        _cards[g.Key] = (looks, card);
        return (card, true);
    }

    private static string Facts(DiscoverGroup g) => $"{g.Count:N0} files · {(g.Days > 1 ? $"{g.Days:N0} days of work · " : "")}{WhenText(g.Last)}";

    internal static string WhenText(double unix)
    {
        var day = DateTimeOffset.FromUnixTimeSeconds((long)unix).LocalDateTime.Date;
        var ago = (DateTime.Today - day).Days;
        return ago <= 0 ? "Today" : ago == 1 ? "Yesterday" : ago < 7 ? $"{ago} days ago" : day.Year == DateTime.Today.Year ? Dates.DayOfYear(day) : Dates.Month(day);
    }

    private static Brush? Under(CoverRef? c) => c is null ? Ui.Brush("GlassFillStrongBrush") : TinyPictures.Under(c.Id, c.ThumbFile, Ui.Brush("GlassFillStrongBrush"));
    private BitmapImage Picture(CoverRef c, int width) => new() { DecodePixelWidth = width, UriSource = TileVm.PreviewUri(c.Id, c.ThumbFile, Api) };

    /// <summary>One large picture and up to three small ones, then the name, how much and when, and its tags.</summary>
    private UIElement ProjectCard(DiscoverGroup g)
    {
        Grid Cell(int index)
        {
            var cell = new Grid { Background = Under(g.Sample.ElementAtOrDefault(index)) };
            if (index < g.Sample.Count) cell.Children.Add(new Image { Source = Picture(g.Sample[index], index == 0 ? 420 : 160), Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            else if (index == 0) cell.Children.Add(new LineIcon { Kind = "folder", Size = 30, Opacity = 0.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            return cell;
        }
        var pic = new Grid { CornerRadius = new CornerRadius(8), ColumnSpacing = 2, MinHeight = 100 };
        var small = Math.Min(3, g.Sample.Count - 1);
        pic.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        pic.Children.Add(Cell(0));
        if (small > 0)
        {
            pic.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var side = new Grid { RowSpacing = 2 };
            for (var i = 0; i < small; i++)
            {
                side.RowDefinitions.Add(new RowDefinition());
                var c = Cell(i + 1); Grid.SetRow(c, i); side.Children.Add(c);
            }
            Grid.SetColumn(side, 1); pic.Children.Add(side);
        }
        pic.SizeChanged += (_, e) => { var h = Math.Round(e.NewSize.Width * 0.56); if (double.IsNaN(pic.Height) || Math.Abs(pic.Height - h) > 1) pic.Height = h; };

        var name = new TextBlock { Text = g.Title, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var facts = new TextBlock { Text = Facts(g), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush("GlassTextSecondaryBrush") };
        var open = new StackPanel { Spacing = 8, Background = new SolidColorBrush(Colors.Transparent), Children = { pic, new StackPanel { Spacing = 1, Children = { name, facts } } } };
        if (g.Detail.Length > 0) ToolTipService.SetToolTip(open, g.Detail);
        var card = new StackPanel { Spacing = 8, Children = { Pressable.Around(open, () => $"{g.Title}, {g.Count:N0} files", () => Open(new LibraryRequest(new FileQuery { Discover = g.Key }, g.Title))) } };
        if (g.Tags.Count > 0)
        {
            // One line of them; the rest are a click away, inside the project.
            var row = new WrapPanel { Spacing = 5, MaxHeight = 25 };
            foreach (var t in g.Tags.Take(5))
            {
                var chip = new Button { Style = Ui.Style("GlassButton"), Height = 24, MinWidth = 0, Padding = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(5), Content = new TextBlock { Text = "#" + t.Title, FontSize = 12 } };
                ToolTipService.SetToolTip(chip, $"{t.Count:N0} files");
                chip.Click += (_, _) => Open(new LibraryRequest(new FileQuery { Discover = t.Key }, $"{g.Title}: {t.Title}"));
                row.Children.Add(chip);
            }
            card.Children.Add(new Grid { Height = 25, Children = { row } });
            row.SizeChanged += (_, e) => row.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, 25) };
        }

        var menu = new MenuFlyout().Inside();
        void Item(string text, string glyph, Action act) { var m = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } }; m.Click += (_, _) => act(); menu.Items.Add(m); }
        var prefs = AppRuntime.Current.Settings;
        Item(prefs.SidebarProjects.ContainsKey(g.Key) ? "Unpin project" : "Pin project", "\uE718", () =>
        {
            if (!prefs.SidebarProjects.Remove(g.Key)) prefs.SidebarProjects[g.Key] = g.Title;
            prefs.Save(AppRuntime.Current.Paths);
            LibraryPage.Current?.RefreshPins();
        });
        Item("Rename", "\uE8AC", () => AskName(card, g));
        Item("Keep as a space", "\uE710", async () => await KeepAsync(g));
        if (g.Detail.Length > 0) Item("Open the folder", "\uE838", () => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(g.Detail) { UseShellExecute = true }); } catch (Exception ex) { App.Log("open-folder", ex, ex.Message); } });
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Don't show this project", "\uED1A", async () => { g.Hidden = true; await DrawProjects(); await SayAsync(g, hidden: true); });
        card.ContextFlyout = menu;
        return card;
    }

    private void AskName(FrameworkElement at, DiscoverGroup g)
    {
        var box = new TextBox { Text = g.Title, Width = 240, MaxLength = 80 };
        var flyout = new Flyout { Content = box, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom }.Inside();
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        box.KeyDown += async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            flyout.Hide();
            var name = box.Text.Trim();
            if (name == g.Title) return;
            if (name.Length > 0) g.Title = name;
            await DrawProjects();
            await SayAsync(g, name: name);
        };
        flyout.ShowAt(at);
    }

    private async Task SayAsync(DiscoverGroup g, string? name = null, bool? hidden = null)
    {
        try
        {
            await Api.SetFoundProjectAsync(g.Key, name, hidden);
            if (name is not { Length: 0 }) return;
            _found = (await Api.GetDiscoverAsync()).Groups.Where(x => x.IsProject).ToList();      // an empty name gives it its own back
            await DrawProjects();
        }
        catch (Exception ex) { App.Log("project", ex, ex.Message); Note.Text = "Couldn't save that just now."; }
    }

    private async Task KeepAsync(DiscoverGroup g)
    {
        try
        {
            await Api.CreateProjectAsync(g.Title, await Api.GetFileIdsAsync(new FileQuery { Discover = g.Key }));
            await LoadSpacesAsync(_cts.Token);
        }
        catch (Exception ex) { App.Log("project", ex, ex.Message); Note.Text = "Couldn't make the space just now."; }
    }

    private async Task ShowAgainAsync()
    {
        var back = _found.Where(g => g.Hidden).ToList();
        foreach (var g in back) g.Hidden = false;
        await DrawProjects();
        foreach (var g in back) await SayAsync(g, hidden: false);
    }

    // ------------------------------------------------------------ themes
    private List<DiscoverGroup> _themes = [];

    private async Task DrawThemesAsync(List<DiscoverGroup> groups)
    {
        var next = groups.Where(g => g.Key.StartsWith("theme:") && g.Count > 0).ToList();
        // While a folder is being read the counts move every few seconds. Rebuilding the grid for that
        // threw away every picture and drew it again, which is the flicker — so when the same themes come
        // back in the same order, only the numbers and any changed cover are touched.
        if (next.Select(g => g.Key).SequenceEqual(_themes.Select(g => g.Key)))
        {
            for (var i = 0; i < next.Count && i < Themes.Children.Count; i++)
            {
                if (Themes.Children[i] is not Pressable { Children: [StackPanel card] }) continue;
                UpdateThemeCard(card, _themes[i], next[i]);
            }
            _themes = next;
            return;
        }
        _themes = next;
        Themes.Children.Clear();
        ThemesBox.Visibility = _themes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NewPerson.Visibility = _themes.Any(t => t.Key == LibraryPage.PeopleKey) ? Visibility.Visible : Visibility.Collapsed;      // the themes may still be on their way
        PeopleBox.Visibility = _allSpaces.Any(s => s.Person) || _themes.Any(t => t.Key == LibraryPage.PeopleKey) ? Visibility.Visible : Visibility.Collapsed;
        Themes.Columns = ColumnsFor(Themes.ActualWidth > 0 ? Themes.ActualWidth : Projects.ActualWidth);
        await Ui.FillAsync(Themes, _themes, g => (ThemeCard(g), true), 3);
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
        if (pic.Children.FirstOrDefault() is Image image) image.Source = Picture(now.Sample[0], 480);
        else pic.Children.Insert(0, new Image { Source = Picture(now.Sample[0], 480), Stretch = Stretch.UniformToFill });
    }

    /// <summary>Equal columns that follow the width, so the grid fills the page with no ragged edge.</summary>
    private static int ColumnsFor(double width) => Math.Max(2, (int)(width / 230));

    private void Themes_SizeChanged(object sender, SizeChangedEventArgs e) => Themes.Columns = ColumnsFor(e.NewSize.Width);

    /// <summary>A 4:3 picture with rounded corners, the theme's name and its file count underneath.</summary>
    private UIElement ThemeCard(DiscoverGroup g)
    {
        var pic = new Grid { MinHeight = 90, CornerRadius = new CornerRadius(8), Background = Under(g.Sample.FirstOrDefault()) };
        pic.SizeChanged += (_, e) => { var h = Math.Round(e.NewSize.Width * 0.75); if (double.IsNaN(pic.Height) || Math.Abs(pic.Height - h) > 1) pic.Height = h; };
        if (g.Sample.Count > 0) pic.Children.Add(new Image { Source = Picture(g.Sample[0], 480), Stretch = Stretch.UniformToFill });
        pic.Children.Add(new Microsoft.UI.Xaml.Controls.Border { CornerRadius = new CornerRadius(8), BorderBrush = Ui.Brush("GlassStrokeBrush"), BorderThickness = new Thickness(1), IsHitTestVisible = false });
        var card = new StackPanel { Spacing = 8, Background = new SolidColorBrush(Colors.Transparent) };
        card.Children.Add(pic);
        var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        text.Children.Add(new TextBlock { Text = g.Title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 150 });
        var count = new TextBlock { Text = $"{g.Count:N0}", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("GlassTextSecondaryBrush") };
        text.Children.Add(count);
        card.Children.Add(text);
        return Pressable.Around(card, () => $"{g.Title}, {count.Text} files", () => Open(new LibraryRequest(new FileQuery { Discover = g.Key }, "Theme: " + g.Title)));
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
                var face = new Grid { Width = 24, Height = 24, CornerRadius = new CornerRadius(5), Background = Under(c) };
                face.Children.Add(new Image { Source = Picture(c, 60), Stretch = Stretch.UniformToFill });
                faces.Children.Add(face);
            }
            if (faces.Children.Count > 0) row.Children.Add(faces);
            row.Children.Add(new TextBlock { Text = Capital(idea.Q), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var chip = new Button { Style = Ui.Style("GlassButton"), Padding = new Thickness(10, 6, 14, 6), CornerRadius = new CornerRadius(8), Content = row };
            Ui.Name(chip);
            chip.Click += (_, _) => Open(new LibraryRequest(new FileQuery(), "", [(idea.Q, idea.Q)]));
            Thoughts.Children.Add(chip);
        }
        if (_ideas.Count > shown)
        {
            var moreRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            moreRow.Children.Add(new LineIcon { Kind = "refresh", Size = 13 });
            moreRow.Children.Add(new TextBlock { Text = "More", FontSize = 13 });
            var more = new Button { Style = Ui.Style("GlassButton"), Padding = new Thickness(14, 6, 14, 6), CornerRadius = new CornerRadius(8), Content = moreRow };
            Ui.Name(more);
            more.Click += (_, _) => { _at = (_at + SuggestionCount) % _ideas.Count; DrawSuggestions(); };
            Thoughts.Children.Add(more);
        }
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
