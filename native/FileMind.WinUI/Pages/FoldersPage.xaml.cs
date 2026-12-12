using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FileMind.Pages;

public sealed partial class FoldersPage : Page
{
    private readonly StackPanel _rows = new() { Spacing = 8, Padding = new Thickness(32, 56, 32, 32) };
    private readonly TextBlock _note = new() { Style = Ui.Style("SecondaryText"), TextWrapping = TextWrapping.Wrap };

    public FoldersPage()
    {
        InitializeComponent();
        FolderScroll.Content = _rows;
        var add = new Button { Content = "Add folder", Style = Ui.Style("GlassAccentButton"), CornerRadius = new CornerRadius(7) };
        add.Click += async (_, _) =>
        {
            add.IsEnabled = false;
            try
            {
                if (LibraryPage.Current is { } library) await library.AddFolderAsync();
                if (IsLoaded) await LoadFoldersAsync();
            }
            catch (Exception ex) { _note.Text = ex.Message; }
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
        _rows.Children.Clear();
        _rows.Children.Add(_note);
        _note.Text = "Loading folders…";
        try
        {
            var roots = await AppRuntime.Current.Api!.GetRootsAsync();
            if (!IsLoaded) return;
            App.Window?.SetCount("folders", roots.Count.ToString("N0"));
            _note.Text = roots.Count == 0 ? "Add a folder to see its files here." : "Folders in your library";
            foreach (var root in roots.OrderBy(r => r.Path, StringComparer.CurrentCultureIgnoreCase))
            {
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(root.Path));
                if (string.IsNullOrEmpty(name)) name = root.Path;
                var row = new Grid { ColumnSpacing = 14 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new LineIcon { Kind = "folder", Size = 22, Foreground = Ui.Brush("AccentBrush"), VerticalAlignment = VerticalAlignment.Center });
                var lines = new StackPanel { Spacing = 3 };
                lines.Children.Add(new TextBlock { Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                lines.Children.Add(new TextBlock { Text = root.Path, Style = Ui.Style("SecondaryText"), TextTrimming = TextTrimming.CharacterEllipsis });
                Grid.SetColumn(lines, 1);
                row.Children.Add(lines);
                var count = new TextBlock { Text = root.Files == 1 ? "1 file" : $"{root.Files:N0} files", VerticalAlignment = VerticalAlignment.Center, Style = Ui.Style("SecondaryText") };
                Grid.SetColumn(count, 2);
                row.Children.Add(count);
                var open = new Button
                {
                    Style = Ui.Style("GlassButton"), CornerRadius = new CornerRadius(8), Content = row,
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(16, 12, 16, 12)
                };
                ToolTipService.SetToolTip(open, root.Path);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, $"{root.Path}, {count.Text}");
                open.Click += (_, _) =>
                {
                    var query = new FileMind.Core.FileQuery { Root = root.Id, Sort = LibraryPage.Current?.CurrentSort ?? "mtime" };
                    App.Window?.GoLibrary(LibraryState.From(new LibraryRequest(query, name)));
                };
                _rows.Children.Add(open);
            }
        }
        catch (Exception ex) { _note.Text = "Couldn't load folders. " + ex.Message; }
    }
}
