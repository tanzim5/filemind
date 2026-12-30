using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FileMind.Pages;

public sealed class FolderCard(FolderGroup group, ApiClient api, string caption, string place)
{
    public string Location => group.Path;
    public string Caption { get; set; } = caption;
    public int FileCount => group.Files;
    public string Count => group.Files.ToString("N0");
    /// <summary>When it was last worked in, and where it is.</summary>
    public string About { get; set; } = $"{DiscoverPage.WhenText(Math.Max(group.Latest, group.Opened))}  ·  {place}";
    /// <summary>Everything that shows, to tell whether a card that is on screen can stay.</summary>
    internal string Looks { get; } = LooksOf(group, caption);
    internal static string LooksOf(FolderGroup g, string caption) => $"{caption}|{g.Files}|{(long)Math.Max(g.Latest, g.Opened) / 3600}|{string.Join(".", g.Covers)}";

    public GridLength ExtraWidth => new(group.Covers.Length > 1 ? 1 : 0, GridUnitType.Star);
    public GridLength BottomHeight => new(group.Covers.Length > 2 ? 1 : 0, GridUnitType.Star);
    private readonly BitmapImage?[] _pictures = new BitmapImage?[3];
    // Kept with the card: coming back to the page shows the same pictures instead of loading them again.
    private BitmapImage? Cover(int i) => group.Covers.Length <= i ? null
        : _pictures[i] ??= new BitmapImage { DecodePixelWidth = i == 0 ? 380 : 160, UriSource = TileVm.PreviewUri(group.Covers[i], group.Thumbs.ElementAtOrDefault(i), api) };
    private Brush? Under(int i) => group.Covers.Length <= i ? null : TinyPictures.Under(group.Covers[i], group.Thumbs.ElementAtOrDefault(i), Ui.Brush("GlassFillStrongBrush"));
    public Brush? UnderMain => Under(0);
    public Brush? UnderTop => Under(1);
    public Brush? UnderBottom => Under(2);
    public BitmapImage? Main => Cover(0);
    public BitmapImage? Top => Cover(1);
    public BitmapImage? Bottom => Cover(2);
}

/// <summary>A heading of the page with its folders.</summary>
public sealed class FolderPart(string title, string hint, List<FolderCard> cards)
{
    public string Title { get; set; } = title;
    public string Hint { get; set; } = hint;
    public Visibility Shown => Title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public List<FolderCard> Cards { get; set; } = cards;
}

public sealed partial class FoldersPage : Page
{
    private List<FolderGroup> _groups = [];
    private AppSettings Preferences => AppRuntime.Current.Settings;

    private int Columns => Math.Max(1, (int)Math.Round((Cards.ActualWidth - Cards.Padding.Left - Cards.Padding.Right) / 260));

    private void FitCards()
    {
        if (Cards.ItemsPanelRoot is not ItemsWrapGrid panel || Cards.ActualWidth < 1) return;
        var width = Math.Max(1, Math.Floor((Cards.ActualWidth - Cards.Padding.Left - Cards.Padding.Right) / Columns));
        if (panel.ItemWidth != width) panel.ItemWidth = width;
    }

    private List<FolderPart> _parts = [];
    private readonly Dictionary<string, FolderCard> _cards = new(StringComparer.OrdinalIgnoreCase);
    private string _shown = "";

    private void Refresh()
    {
        if (AppRuntime.Current.Api is not { } api) return;
        var roots = LeaveOut.Roots;
        var shared = FolderOrder.Shared(_groups);
        FolderCard Card(FolderGroup g)
        {
            var caption = FolderOrder.Caption(g.Path, shared, roots);
            if (_cards.TryGetValue(g.Path, out var there) && there.Looks == FolderCard.LooksOf(g, caption)) return there;
            return _cards[g.Path] = new FolderCard(g, api, caption, FolderOrder.Place(g.Path, roots));
        }
        _parts = FolderOrder.Sections(_groups, Preferences, roots, Cards.ActualWidth > 1 ? Columns * 2 : 10).Select(s => new FolderPart(s.Title, s.Hint, s.Folders.Select(Card).ToList())).ToList();
        FilterCards();
    }

    private void FilterCards()
    {
        var term = Filter.Text.Trim();
        var parts = term.Length == 0 ? _parts
            : _parts.Select(p => new FolderPart(p.Title, p.Hint, p.Cards.FindAll(c => c.Location.Contains(term, StringComparison.OrdinalIgnoreCase)))).Where(p => p.Cards.Count > 0).ToList();
        int folders = parts.Sum(p => p.Cards.Count), files = parts.Sum(p => p.Cards.Sum(c => c.FileCount));
        Note.Text = folders > 0 ? $"{folders:N0} folders  ·  {files:N0} files" : _groups.Count == 0 ? "Add a folder to see its files here." : "No matching folders";
        // The list is only touched when something in it is different, so coming back finds it as it was left.
        var now = string.Join("\n", parts.Select(p => p.Title + ":" + string.Join("|", p.Cards.Select(c => c.Location + c.Looks))));
        if (now == _shown) return;
        _shown = now;
        Source.Source = parts;
        FitCards();
    }

    public FoldersPage()
    {
        InitializeComponent();
        // Required, not Enabled: Enabled lets the page be thrown away, and rebuilding a thousand folder
        // cards blanks the window for half a second every time you come back to it.
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Required;
        Cards.SizeChanged += (_, _) => FitCards();
        Cards.Loaded += (_, _) => FitCards();
        Order.SelectedValue = Preferences.FolderSort;
        Order.SelectionChanged += (_, _) =>
        {
            if (Order.SelectedValue is not string key) return;
            Preferences.FolderSort = key;
            Preferences.Save(AppRuntime.Current.Paths);
            Refresh();
        };
        Filter.TextChanged += (_, _) => FilterCards();
        LeftNote.Click += (_, _) => App.Window?.OpenSettings("Folders");
        var add = new Button { Content = "Add folder", Style = Ui.Style("GlassAccentButton"), CornerRadius = new CornerRadius(7) };
        add.Click += async (_, _) =>
        {
            add.IsEnabled = false;
            try
            {
                if (LibraryPage.Current is { } library) await library.AddFolderAsync();
                if (IsLoaded) await LoadFoldersAsync();
            }
            catch (Exception ex) { Note.Text = ex.Message; }
            finally { add.IsEnabled = true; }
        };
        LeaveOut.Changed += () => DispatcherQueue.TryEnqueue(async () => { if (IsLoaded) await LoadFoldersAsync(); });
        Loaded += async (_, _) =>
        {
            App.Window?.SetTitle("Folders");
            App.Window?.SetActions(add);
            await LoadFoldersAsync();
        };
    }

    private async Task LoadFoldersAsync()
    {
        if (_groups.Count == 0) Note.Text = "Loading folders...";      // only on the very first visit; after that the list stays up while it refreshes
        try
        {
            var api = AppRuntime.Current.Api!;
            if (LeaveOut.Roots.Count == 0) LeaveOut.Roots = (await api.GetRootsAsync()).Select(r => r.Path).ToList();
            var groups = await Task.Run(() => api.GetDirectoriesAsync());
            if (!IsLoaded) return;
            App.Window?.SetCount("folders", groups.Count.ToString("N0"));
            _groups = groups;
            Refresh();
            await Ui.Breath(this);
            var left = (await api.GetLeftOutAsync()).Out.Count;
            LeftNote.Content = left == 1 ? "1 folder left out" : $"{left:N0} folders left out";
            LeftNote.Visibility = left > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex) { App.Log("folders", ex, ex.Message); Note.Text = "Couldn't load folders. " + ex.Message; }
    }

    private void FolderMenu(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FolderCard card } row) return;
        e.Handled = true;
        var menu = new MenuFlyout().Inside();
        void Item(string text, string glyph, Action act) { var m = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } }; m.Click += (_, _) => act(); menu.Items.Add(m); }
        var pinned = Preferences.PinnedFolders.Contains(card.Location);
        Item(pinned ? "Unpin folder" : "Pin folder", pinned ? "\uE77A" : "\uE718", () =>
        {
            if (pinned) Preferences.PinnedFolders.Remove(card.Location); else Preferences.PinnedFolders.Add(card.Location);
            LibraryPage.Current?.RefreshPins();
            Preferences.Save(AppRuntime.Current.Paths);
            Refresh();
        });
        Item("Show in Explorer", "\uE838", () =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(card.Location) { UseShellExecute = true }); }
            catch (Exception ex) { App.Log("open-folder", ex, ex.Message); }
        });
        if (LeaveOut.Item(card.Location) is { } leave) { menu.Items.Add(new MenuFlyoutSeparator()); menu.Items.Add(leave); }
        menu.ShowAt(row, e.GetPosition(row));
    }

    private void OpenFolder(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not FolderCard folder) return;
        var query = new FileQuery { DirectoryPath = folder.Location, Sort = LibraryPage.Current?.CurrentSort ?? "mtime" };
        App.Window?.GoLibrary(LibraryState.From(new LibraryRequest(query, Path.GetFileName(folder.Location) is { Length: > 0 } name ? name : folder.Location)));
    }
}
