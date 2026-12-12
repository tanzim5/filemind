using FileMind.Core;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileMind.Pages;

public sealed class FolderCard(FolderGroup group, ApiClient api)
{
    public string Location => group.Path;
    public bool Pinned => AppRuntime.Current.Settings.PinnedFolders.Contains(Location);
    public string Caption => (Pinned ? "Pinned · " : "") + Name;
    public string Name => Path.GetFileName(Location) is { Length: > 0 } name ? name : Location;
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
    public FoldersPage()
    {
        InitializeComponent();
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
        Note.Text = "Loading folders...";
        try
        {
            var api = AppRuntime.Current.Api!;
            var groups = await api.GetDirectoriesAsync();
            if (!IsLoaded) return;
            App.Window?.SetCount("folders", groups.Count.ToString("N0"));
            Note.Text = groups.Count == 0 ? "Add a folder to see its files here."
                : $"{groups.Count:N0} folders  ·  {groups.Sum(g => g.Files):N0} files";
            Cards.ItemsSource = groups.OrderByDescending(g => AppRuntime.Current.Settings.PinnedFolders.Contains(g.Path)).Select(g => new FolderCard(g, api)).ToList();
        }
        catch (Exception ex) { Note.Text = "Couldn't load folders. " + ex.Message; }
    }

    private void FolderMenu(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: FolderCard card } row) return;
        e.Handled = true;
        var menu = new MenuFlyout();
        var toggle = new MenuFlyoutItem { Text = card.Pinned ? "Unpin folder" : "Pin folder" };
        toggle.Click += async (_, _) =>
        {
            var settings = AppRuntime.Current.Settings;
            if (card.Pinned) settings.PinnedFolders.Remove(card.Location);
            else settings.PinnedFolders.Add(card.Location);
            settings.Save(AppRuntime.Current.Paths);
            await LoadFoldersAsync();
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
