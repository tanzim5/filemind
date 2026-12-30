using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.DragDrop;

namespace FileMind.Pages;

public sealed partial class LibraryPage
{
    readonly StackPanel _pins = new() { Spacing = 2 };
    readonly StackPanel _sideFacets = new() { Spacing = 8 };
    bool FiltersNeeded => _filtersOpen || Settings.SidebarFilters.Any(k => k != "formats");
    string _dragKey = "";
    int[] _dragIds = [];

    Button SidebarOptions()
    {
        var menu = new MenuFlyout().Inside();
        foreach (var key in new[] { "formats", "Date", "Quality", "Shape", "Length", "Motion", "File size", "colours", "moods", "folders", "labels" })
        {
            var toggle = new ToggleMenuFlyoutItem { Text = key == "formats" ? "File types" : char.ToUpperInvariant(key[0]) + key[1..], IsChecked = Settings.SidebarFilters.Contains(key) };
            toggle.Click += (_, _) =>
            {
                Settings.SidebarFilters.Remove(key);
                if (toggle.IsChecked) Settings.SidebarFilters.Add(key);
                Settings.Save(AppRuntime.Current.Paths);
                FiltersBtn.Flyout?.Hide();
                DispatcherQueue.TryEnqueue(() => { ApplySections(); RebuildPanels(); ShowRefine(); _ = FillRefineAsync(); });
            };
            menu.Items.Add(toggle);
        }
        return new Button { Content = "Customise sidebar", Flyout = menu, HorizontalAlignment = HorizontalAlignment.Stretch };
    }

    internal void RefreshPins()
    {
        _pins.Children.Clear();
        foreach (var path in Settings.PinnedFolders.Distinct(StringComparer.OrdinalIgnoreCase))
            AddPin(path, Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path, false);
        foreach (var pair in Settings.SidebarProjects) AddPin(pair.Key, pair.Value, true);
        if (_pins.Children.Count > 0)
            _pins.Children.Insert(0, new Border { Height = 1, Background = Ui.Brush("DividerBrush"), Margin = new Thickness(2, 4, 2, 7) });
        _pins.Visibility = _pins.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    void AddPin(string key, string name, bool project)
    {
        var icon = new FontIcon { Glyph = Settings.PinIcons.GetValueOrDefault(key, project ? "\uE821" : "\uE8B7"), FontSize = 15 };
        if (Settings.PinColors.TryGetValue(key, out var hex) && uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
            icon.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(icon);
        var label = new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        var button = new Button { Content = row, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6,5,6,5) };
        ToolTipService.SetToolTip(button, project ? name : key + "\nCtrl to copy, Shift to move");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => App.Window?.GoLibrary(LibraryState.From(new LibraryRequest(
            project ? new FileQuery { Discover = key } : new FileQuery { DirectoryPath = key }, name)));
        var menu = new MenuFlyout().Inside();
        void Change(string text, string glyph, Action action)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => { action(); Settings.Save(AppRuntime.Current.Paths); RefreshPins(); };
            menu.Items.Add(item);
        }
        foreach (var (title, glyph) in new[] { ("Folder","\uE8B7"), ("Camera","\uE722"), ("Video","\uE714"), ("Star","\uE734"), ("Document","\uE8A5") })
            Change(title, glyph, () => Settings.PinIcons[key] = glyph);
        menu.Items.Add(new MenuFlyoutSeparator());
        foreach (var (title, color) in new[] { ("Blue","4597EC"), ("Coral","EF7467"), ("Green","3BB489"), ("Purple","A07BE5") })
            Change(title, "\uE790", () => Settings.PinColors[key] = color);
        Change("Unpin", "\uE77A", () => { Settings.SidebarProjects.Remove(key); Settings.PinnedFolders.Remove(key); Settings.PinIcons.Remove(key); Settings.PinColors.Remove(key); });
        button.ContextFlyout = menu;
        if (!project)
        {
            button.AllowDrop = true;
            bool Local(DragEventArgs e) => e.DataView.Properties.TryGetValue("FileMindSelection", out var token) && token as string == _dragKey && _dragIds.Length > 0;
            DataPackageOperation Operation(DragEventArgs e) => e.Modifiers.HasFlag(DragDropModifiers.Shift) ? DataPackageOperation.Move : DataPackageOperation.Copy;
            button.DragOver += (_, e) => { if (Local(e)) { e.AcceptedOperation = Operation(e); e.Handled = true; } };
            button.Drop += async (_, e) =>
            {
                if (!Local(e)) return;
                var ids = _dragIds;
                var move = Operation(e) == DataPackageOperation.Move;
                e.Handled = true;
                e.AcceptedOperation = DataPackageOperation.None;
                var deferral = e.GetDeferral();
                try
                {
                    if (move && !await AskAsync("Move selected files?", $"Move {ids.Length} items to {key} on disk?", "Move")) return;
                    if (!Directory.Exists(key)) { ShowToast("Folder unavailable."); return; }
                    await Api.FileActionAsync(move ? "move" : "copy", ids, key);
                    e.AcceptedOperation = move ? DataPackageOperation.Move : DataPackageOperation.Copy;
                    await ReloadAsync();
                    ShowToast((move ? "Moved to " : "Copied to ") + name);
                }
                catch (Exception ex) { ShowToast(ex.Message); }
                finally { deferral.Complete(); }
            };
        }
        _pins.Children.Add(button);
    }
}
