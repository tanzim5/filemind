using FileMind.Core;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileMind.Pages;

public sealed class FolderCard(FolderGroup group, ApiClient api)
{
    public string Location => group.Path;
    public bool Pinned => AppRuntime.Current.Settings.PinnedFolders.Contains(Location);
    private readonly bool _wasPinned = AppRuntime.Current.Settings.PinnedFolders.Contains(group.Path);
    public bool Matches(FolderGroup other) => Location == other.Path && FileCount == other.Files &&
        _wasPinned == Pinned && group.Covers.SequenceEqual(other.Covers);
    public string Caption => (Pinned ? "Pinned · " : "") + Name;
    public string Name => Path.GetFileName(Location) is { Length: > 0 } name ? name : Location;
    public int FileCount => group.Files;
    public string Count => group.Files.ToString("N0");
    public GridLength ExtraWidth => new(group.Covers.Length > 1 ? 1 : 0, GridUnitType.Star);
    public GridLength BottomHeight => new(group.Covers.Length > 2 ? 1 : 0, GridUnitType.Star);
    private BitmapImage? Cover(int i) => group.Covers.Length > i
        ? new BitmapImage(api.ThumbUri(group.Covers[i])) { DecodePixelWidth = i == 0 ? 380 : 160 } : null;
    public BitmapImage? Main => Cover(0);
    public BitmapImage? Top => Cover(1);
    public BitmapImage? Bottom => Cover(2);
}

public sealed partial class FoldersPage : Page
{
    private List<FolderGroup> _groups = [];
    private AppSettings Preferences => AppRuntime.Current.Settings;

    private void FitCards()
    {
        if (Cards.ItemsPanelRoot is not ItemsWrapGrid panel || Cards.ActualWidth < 1) return;
        double available = Cards.ActualWidth - Cards.Padding.Left - Cards.Padding.Right;
        int columns = Math.Max(1, (int)Math.Round(available / 260));
        panel.ItemWidth = Math.Max(1, Math.Floor(available / columns));
    }

    private List<FolderCard> _ordered = [];

    private void Refresh()
    {
        if (AppRuntime.Current.Api is not { } api) return;
        var sorted = FolderOrder.Sort(_groups, Preferences);
        if (_ordered.Count > 0 && sorted.Count == _ordered.Count && sorted.Zip(_ordered).All(x => x.Second.Matches(x.First))) return;
        _ordered = sorted.Select(g => new FolderCard(g, api)).ToList();
        FilterCards();
    }

    private void FilterCards()
    {
        var term = Filter.Text.Trim();
        var result = term.Length == 0 ? _ordered :
            _ordered.FindAll(card => card.Location.Contains(term, StringComparison.OrdinalIgnoreCase));
        Note.Text = result.Count > 0 ? $"{result.Count:N0} folders  ·  {result.Sum(card => card.FileCount):N0} files"
            : _groups.Count == 0 ? "Add a folder to see its files here." : "No matching folders";
        Cards.ItemsSource = result;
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
            var groups = await api.GetDirectoriesAsync();
            if (!IsLoaded) return;
            App.Window?.SetCount("folders", groups.Count.ToString("N0"));
            _groups = groups;
            Refresh();
        }
        catch (Exception ex) { Note.Text = "Couldn't load folders. " + ex.Message; }
    }

    private void FolderMenu(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FolderCard card } row) return;
        e.Handled = true;
        var menu = new MenuFlyout().Inside();
        var toggle = new MenuFlyoutItem { Text = card.Pinned ? "Unpin folder" : "Pin folder" };
        toggle.Click += (_, _) =>
        {
            var settings = AppRuntime.Current.Settings;
            if (card.Pinned) settings.PinnedFolders.Remove(card.Location);
            else settings.PinnedFolders.Add(card.Location);
            settings.Save(AppRuntime.Current.Paths);
            Refresh();
        };
        menu.Items.Add(toggle);
        menu.ShowAt(row, e.GetPosition(row));
    }
    private void OpenFolder(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not FolderCard folder) return;
        var query = new FileQuery { DirectoryPath = folder.Location, Sort = LibraryPage.Current?.CurrentSort ?? "mtime" };
        App.Window?.GoLibrary(LibraryState.From(new LibraryRequest(query, folder.Name)));
    }
}
