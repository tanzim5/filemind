using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace FileMind.Pages;

public sealed partial class LibraryPage
{
    private List<string> _recentQueries => Settings.RecentQueries;
    private List<string> _recentFiles => Settings.RecentPaths;
    private readonly Dictionary<string, FileItem> _tray = new(StringComparer.OrdinalIgnoreCase);
    private TileVm? _hovered;
    private Image? _scrubImage;
    private int _scrubSlot = -1, _scrubGeneration;

    internal void RememberFile(FileItem item)
    {
        if (_recentFiles.FirstOrDefault() != item.Path) Remember(_recentFiles, item.Path);
    }

    private readonly DispatcherTimer _historyTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private void SaveHistory()
    {
        _historyTimer.Stop();
        _historyTimer.Tick -= FlushHistory;
        _historyTimer.Tick += FlushHistory;
        _historyTimer.Start();
    }

    private void FlushHistory(object? sender, object args)
    {
        _historyTimer.Stop();
        try { Settings.Save(AppRuntime.Current.Paths); }
        catch (Exception ex) { App.Log("history", ex, "Could not save recent items"); }
    }

    private void Remember(List<string> items, string text)
    {
        if (!Settings.RememberActivity || string.IsNullOrWhiteSpace(text)) return;
        items.RemoveAll(x => string.Equals(x, text, StringComparison.OrdinalIgnoreCase));
        items.Insert(0, text);
        if (items.Count > 20) items.RemoveAt(20);
        SaveHistory();
    }

    internal async Task DevWorkspaceAsync(string page)
    {
        try
        {
            await Task.Delay(2600);
            if (!IsLoaded) return;
            if (page == "selection-bar")
            {
                foreach (var tile in _tiles.Take(4)) SetChecked(tile, true);
                AfterSelectionChange();
                await Task.Delay(600);
                if (!IsLoaded) return;
                var root = (UIElement)XamlRoot.Content;
                var hits = new List<string>();
                foreach (var action in SelectionActions.Children.OfType<Control>().Where(x => x.Visibility == Visibility.Visible))
                {
                    var point = action.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(action.ActualWidth / 2, action.ActualHeight / 2));
                    var found = VisualTreeHelper.FindElementsInHostCoordinates(point, root).ToList();
                    var top = found.FirstOrDefault();
                    DependencyObject? d = top;
                    while (d != null && d != action) d = VisualTreeHelper.GetParent(d);
                    hits.Add(d == action && action.IsEnabled ? "hit" : $"miss {point} {top?.GetType().Name} {found.Contains(action)}");
                }
                App.Log("selection-bar", null, $"{_sel.Count} selected, targets {string.Join(", ", hits)}");
            }
            if (page == "sources-open") { _expandedSources = true; BuildSourceChips(); }
            if (page == "name-groups") NameGroups_Click(this, new RoutedEventArgs());
            if (page == "documents") await GoAsync(() => _q.Kind = "doc");
            if (page == "sounds") await GoAsync(() => _q.Kind = "audio");
            if (page == "leave-out")
            {
                // The menu of a tile, then the folder of that tile out and back, then a search and Library clicked again.
                var deep = _tiles.First(t => FolderOrder.Around(Path.GetDirectoryName(t.Item.Path) ?? "", LeaveOut.Roots).Count > 1);
                if (TileRepeater.TryGetElement(_tiles.IndexOf(deep)) is FrameworkElement on) ShowTileMenu(deep, on, new(20, 20));
                await Task.Delay(1500);
                var folders = LeaveOut.Item(Path.GetDirectoryName(deep.Item.Path)!) as MenuFlyoutSubItem;
                App.Log("leave-out", null, $"menus open {VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Count}, \"{folders?.Text}\" offers {folders?.Items.Count} folders");
                foreach (var open in VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot)) open.IsOpen = false;
                await LeaveOut.DoAsync(FolderOrder.Around(Path.GetDirectoryName(deep.Item.Path)!, LeaveOut.Roots)[0]);
                await Task.Delay(1500);
                App.Log("leave-out", null, $"out: {_total} files, still there {_tiles.Contains(deep)}, notice {App.Window!.OfferOpen}");
                App.Window!.DevAccept();
                await Task.Delay(1200);
                App.Log("leave-out", null, $"back: {_total} files, notice {App.Window!.OfferOpen}");
                await DevSayAsync(["red car"]);
                await Task.Delay(1500);
                SetChecked(_tiles[0], true); AfterSelectionChange(); ScrollTo(900);
                App.Log("home", null, $"searched: box '{SearchBox.Text}', {_tags.Count} words, {_sel.Count} ticked, {_tiles.Count} tiles");
                await Task.Delay(300);
                App.Window!.ShowPage("library");
                await Task.Delay(1200);
                App.Log("home", null, $"home: box '{SearchBox.Text}', {_tags.Count} words, {_sel.Count} ticked, {_total} files, at {TileScroll.VerticalOffset}");
            }
            if (page == "history") await HistoryAsync();
            if (page == "workspace") Workspace_Click(ToolsBtn, new RoutedEventArgs());
            if (page == "compare") await CompareAsync(_tiles.Where(t => t.Item.Kind == "image").Take(2).Select(t => t.Item).ToList());
            if (page == "versions") await GroupsAsync("Versions");
            if (page == "transcripts") await TranscriptsAsync();
            if (page == "tray") { Collect(_tiles.Take(3).Select(t => t.Item)); await TrayAsync(); }
            if (page == "index-options") await IndexOptionsAsync();
        }
        catch (Exception ex) { App.Log("dev-workspace", ex, page); }
    }

    private void Density_Click(object sender, RoutedEventArgs e)
    {
        var compact = (string)((MenuFlyoutItem)sender).Tag == "compact";
        Settings.TileGap = compact ? 5 : 12;
        Settings.TileSize = compact ? 190 : 280;
        Settings.Save(AppRuntime.Current.Paths);
        ApplyLook();
    }

    private Task QuickLookAsync()
    {
        var target = KeyTile ?? _hovered ?? _focused ?? _tiles.FirstOrDefault(t => t.Checked);
        if (target is not null && IsLoaded)
            App.Window?.OpenViewer(new ViewerRequest(target.Item, _tiles.Select(t => t.Item).ToList(), Quick: true));
        return Task.CompletedTask;
    }

    private void StopScrub()
    {
        _scrubGeneration++;
        if (_hovered != null) _hovered.Hover = false;
        _hovered = null;
        _scrubSlot = -1;
        if (_scrubImage is null) return;
        _scrubImage.Source = null;
        _scrubImage.Visibility = Visibility.Collapsed;
        _scrubImage = null;
    }

    private async void Tile_Moved(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Grid grid || Vm(grid) is not { } tile || tile != _hovered ||
            tile.Item.Kind != "video" || tile.Item.Duration is not > 0 || tile.Item.Seq != null) return;
        var point = e.GetCurrentPoint(grid);
        if (point.IsInContact || grid.ActualWidth < 1) return;
        int slot = Math.Clamp((int)(point.Position.X * 12 / grid.ActualWidth), 0, 11);
        if (_scrubSlot == slot) return;
        int generation = ++_scrubGeneration;
        _scrubSlot = slot;
        await Task.Delay(_scrubImage == null ? 350 : 130);
        if (generation != _scrubGeneration || !grid.IsLoaded || Vm(grid) != tile || AppRuntime.Current.Api is null) return;
        if (grid.Children.OfType<Image>().FirstOrDefault(x => x.Name == "ScrubPreview") is not { } preview) return;
        _scrubImage = preview;
        var bitmap = new BitmapImage { DecodePixelWidth = 360 };
        bitmap.ImageOpened += (_, _) =>
        {
            if (generation == _scrubGeneration && Vm(grid) == tile) preview.Visibility = Visibility.Visible;
        };
        preview.Source = bitmap;
        bitmap.UriSource = Api.MomentFrameUri(tile.Item.Id, tile.Item.Duration.Value * (slot + .5) / 12);
    }

    private void Workspace_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout().Inside();
        void Command(string title, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = title };
            item.Click += async (_, _) =>
            {
                try { await action(); }
                catch (Exception ex) { ShowToast(ex.Message); }
            };
            menu.Items.Add(item);
        }
        var selected = SelectedItems();
        if (selected.Count > 0) Command("Add selection to tray", () => { Collect(selected); return Task.CompletedTask; });
        Command($"Tray ({_tray.Count})", TrayAsync);
        if (selected.Count == 2 && selected.All(f => f.Kind is "image" or "video"))
            Command("Compare selection", () => CompareAsync(selected));
        Command("Recent and pinned", HistoryAsync);
        Command("Search transcripts", TranscriptsAsync);
        menu.Items.Add(new MenuFlyoutSeparator());
        Command("Version stacks", () => GroupsAsync("Versions"));
        Command("Suggested projects", () => GroupsAsync("Projects"));
        Command("Indexing and exclusions", IndexOptionsAsync);
        menu.ShowAt(ToolsBtn);
    }

    private void Collect(IEnumerable<FileItem> files)
    {
        foreach (var item in files) _tray[item.Path] = item;
        ClearSelection();
        ToolTipService.SetToolTip(ToolsBtn, $"Workspace · {_tray.Count} in tray (Ctrl+J)");
        ShowToast($"{_tray.Count:N0} in tray · Ctrl+J");
    }

    private static Button RowButton(string text, Action run)
    {
        var b = new Button { Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis },
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Style = Ui.Style("GlassButton"), Padding = new Thickness(12, 8, 12, 8) };
        ToolTipService.SetToolTip(b, text);
        b.Click += (_, _) => run();
        return b;
    }

    private async Task TrayAsync()
    {
        var list = new StackPanel { Spacing = 6 };
        var drag = RowButton("Drag originals to another app or folder", () => { });
        drag.CanDrag = true;
        drag.DragStarting += async (_, args) =>
        {
            var wait = args.GetDeferral();
            try
            {
                var files = new List<IStorageItem>();
                foreach (var path in _tray.Keys.ToList())
                {
                    if (await FileAsync(path) is not { } file) { args.Cancel = true; drag.Content = "Missing file · " + path; return; }
                    files.Add(file);
                }
                args.Data.SetStorageItems(files);
                args.Data.RequestedOperation = DataPackageOperation.Copy;
            }
            catch (Exception ex) { args.Cancel = true; drag.Content = ex.Message; }
            finally { wait.Complete(); }
        };
        void Refresh()
        {
            list.Children.Clear();
            ToolTipService.SetToolTip(ToolsBtn, $"Workspace · {_tray.Count} in tray (Ctrl+J)");
            if (_tray.Count == 0) { list.Children.Add(Dialogs.Text("Right-click files and choose Add to tray. The tray lasts until you quit.")); return; }
            list.Children.Add(drag);
            list.Children.Add(Dialogs.Text($"Click a row to remove it from the tray · {_tray.Count:N0} files"));
            foreach (var f in _tray.Values)
                list.Children.Add(RowButton("×   " + f.Path, () => { _tray.Remove(f.Path); Refresh(); }));
        }
        Refresh();
        await Dialogs.ShowAsync(XamlRoot, "Tray", list, null, "Done", width: 600);
    }

    private async Task CompareAsync(List<FileItem> pair)
    {
        var body = new StackPanel { Spacing = 10 };
        var grid = new Grid { ColumnSpacing = 8, Height = Math.Clamp(XamlRoot.Size.Height * .55, 180, 580) };
        var zoom = new Slider { Header = "Linked zoom", Minimum = 1, Maximum = 4, StepFrequency = .1, Value = 1 };
        var players = new List<MediaPlayer>();
        var transforms = new List<ScaleTransform>();
        try
        {
            foreach (var f in pair)
            {
                var pane = new Grid { RowSpacing = 6 };
                pane.RowDefinitions.Add(new RowDefinition());
                pane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(pane, grid.ColumnDefinitions.Count);
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                var box = new Grid { CornerRadius = new CornerRadius(8), Background = Ui.Brush("GlassFillStrongBrush") };
                FrameworkElement visual;
                if (f.Kind == "video")
                {
                    var player = new MediaPlayer { IsMuted = true, AutoPlay = false };
                    players.Add(player);
                    var video = new MediaPlayerElement { AreTransportControlsEnabled = false, PosterSource = new BitmapImage(TileVm.PreviewUri(f, Api)) };
                    video.SetMediaPlayer(player);
                    player.Source = MediaSource.CreateFromUri(LocalFiles.UriOf(f.Path) ?? Api.FileUri(f.Id));
                    visual = video;
                }
                else visual = new Image { Stretch = Stretch.Uniform, Source = new BitmapImage(LocalFiles.UriOf(f.Path) ?? Api.FileUri(f.Id)) };
                var scale = new ScaleTransform();
                transforms.Add(scale);
                visual.RenderTransform = scale;
                visual.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
                box.Children.Add(visual);
                pane.Children.Add(box);
                var name = Dialogs.Text(f.Name);
                Grid.SetRow(name, 1);
                pane.Children.Add(name);
                grid.Children.Add(pane);
            }
            zoom.ValueChanged += (_, e) => { foreach (var t in transforms) t.ScaleX = t.ScaleY = e.NewValue; };
            body.Children.Add(grid);
            body.Children.Add(zoom);
            if (players.Count > 0)
            {
                var play = new ToggleButton { Content = "Play together" };
                play.Click += (_, _) =>
                {
                    foreach (var p in players)
                        if (play.IsChecked == true) { p.PlaybackSession.Position = TimeSpan.Zero; p.Play(); } else p.Pause();
                };
                body.Children.Add(play);
            }
            await Dialogs.ShowAsync(XamlRoot, "Compare", body, null, "Close", width: Math.Min(1150, XamlRoot.Size.Width - 80));
        }
        finally { foreach (var p in players) p.Dispose(); }
    }

    internal async Task HistoryAsync()
    {
        try { await ShowHistoryAsync(); }
        catch (Exception ex) { App.Log("history", ex, ex.Message); ShowToast(ex.Message); }
    }

    private Border? _historyList;
    private UIElement? _historyRoot;

    private void CloseHistory()
    {
        if (_historyList == null) return;
        Host.Children.Remove(_historyList);
        _historyList = null;
        _historyRoot?.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(HistoryOutside));
        _historyRoot = null;
        SearchPill.SizeChanged -= PositionHistory;
        Host.SizeChanged -= PositionHistory;
    }

    private void HistoryOutside(object sender, PointerRoutedEventArgs e)
    {
        for (var node = e.OriginalSource as DependencyObject; node != null; node = VisualTreeHelper.GetParent(node))
            if (node == _historyList || node == SearchPill) return;
        CloseHistory();
    }

    private void PositionHistory(object? sender, object? args)
    {
        if (_historyList is not { } panel || !SearchPill.IsLoaded) return;
        var pos = SearchPill.TransformToVisual(Host).TransformPoint(new Windows.Foundation.Point(0, SearchPill.ActualHeight));
        var top = Math.Max(54, pos.Y + 5);
        panel.Margin = new Thickness(Math.Max(0, pos.X), top, 0, 0);
        panel.Width = Math.Max(0, SearchPill.ActualWidth);
        panel.MaxHeight = Math.Clamp(Host.ActualHeight - top - 16, 0, 380);
    }

    private async Task ShowHistoryAsync()
    {
        if (_historyList != null) { CloseHistory(); return; }
        if (!IsLoaded || !SearchPill.IsLoaded) return;
        var recent = new List<FileItem>();
        var list = new StackPanel { Spacing = 2 };
        var panel = new Border
        {
            Background = Ui.Brush(ThemeEngine.Liquid ? "OverlayBrush" : "SurfaceBrush"),
            BorderBrush = Ui.Brush("DividerBrush"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, Padding = new Thickness(6),
            Child = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        _historyList = panel;
        Canvas.SetZIndex(panel, 500);
        Host.Children.Add(panel);
        _historyRoot = (UIElement)XamlRoot.Content;
        _historyRoot.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(HistoryOutside), true);
        SearchPill.SizeChanged += PositionHistory;
        Host.SizeChanged += PositionHistory;
        PositionHistory(null, null);

        Button Entry(string text, Action action)
        {
            var button = RowButton(text, action);
            button.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.BorderThickness = new Thickness(0);
            button.Padding = new Thickness(10, 4, 10, 4);
            button.Height = 32;
            return button;
        }
        void Heading(string text) => list.Children.Add(new TextBlock
        {
            Text = text, FontSize = 12, Foreground = Ui.Brush("GlassTextSecondaryBrush"),
            Margin = new Thickness(10, 6, 0, 3)
        });
        var suggested = new StackPanel { Spacing = 2 };
        async Task SuggestAsync()
        {
            try
            {
                var ideas = await Api.GetIdeasAsync(12, _cts.Token);
                if (_historyList != panel || !Settings.SearchSuggestions) return;
                var matches = new List<Button>();
                foreach (var query in ideas.Where(i => i.Top.Count > 0).Select(i => i.Q)
                    .Except(Settings.PinnedQueries.Concat(_recentQueries), StringComparer.OrdinalIgnoreCase).Take(4))
                    matches.Add(Entry(query, async () => { CloseHistory(); await ApplySmartAsync(query); }));
                if (matches.Count == 0) return;
                if (suggested.Children.Any(c => c is Button b && b.FocusState != FocusState.Unfocused)) return;
                suggested.Children.Clear();
                foreach (var entry in matches) suggested.Children.Add(entry);
                suggested.Children.Insert(0, new TextBlock { Text = "Suggested from your library", FontSize = 12,
                        Foreground = Ui.Brush("GlassTextSecondaryBrush"), Margin = new Thickness(10, 6, 0, 3) });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { App.Log("suggestions", ex, ex.Message); }
        }
        if (Settings.SearchSuggestions)
        {
            foreach (var (kind, title) in new[] { ("image", "Photos"), ("video", "Videos"), ("doc", "Documents") })
                if (_stats.Kinds.GetValueOrDefault(kind) > 0)
                    suggested.Children.Add(Entry(title, async () =>
                    {
                        CloseHistory();
                        await GoAsync(() => _q.Kind = kind);
                    }));
            if (suggested.Children.Count > 0) suggested.Children.Insert(0, new TextBlock { Text = "Search in", FontSize = 12,
                Foreground = Ui.Brush("GlassTextSecondaryBrush"), Margin = new Thickness(10, 6, 0, 3) });
            _ = SuggestAsync();
        }
        void Refresh()
        {
            list.Children.Clear();
            list.Children.Add(suggested);
            if (Settings.PinnedQueries.Count + _recentQueries.Count > 0) Heading("Search history");
            var pinned = Settings.PinnedQueries;
            foreach (var text in pinned.Concat(_recentQueries).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var row = new Grid { ColumnSpacing = 4 };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(Entry(text, () =>
                {
                    CloseHistory();
                    SearchBox.Text = "";
                    App.Window?.GoLibrary(new LibraryState(new FileQuery { Sort = _q.Sort }, [(text, text)], 0, "", null, ""));
                }));
                bool saved = pinned.Contains(text);
                var pin = Entry(saved ? "Unpin" : "Pin", () =>
                {
                    if (saved) pinned.Remove(text); else pinned.Add(text);
                    FlushHistory(null, EventArgs.Empty);
                    Refresh();
                });
                Grid.SetColumn(pin, 1);
                row.Children.Add(pin);
                list.Children.Add(row);
            }
            if (_recentQueries.Count + pinned.Count == 0) Heading(Settings.RememberActivity ? "Your searches will appear here." : "History is off in Search & voice settings.");
            if (recent.Count > 0) Heading("Recently opened");
            foreach (var file in recent)
            {
                var row = Entry(file.Name, () => _ = OpenRecentAsync(file));
                ToolTipService.SetToolTip(row, file.Path);
                list.Children.Add(row);
            }
            if (_recentFiles.Count + _recentQueries.Count + Settings.FolderVisits.Count > 0)
                list.Children.Add(Entry("Clear history and folder counts", () =>
                {
                    recent.Clear();
                    _recentFiles.Clear();
                    _recentQueries.Clear();
                    Settings.FolderVisits.Clear(); Settings.FolderSeen.Clear();
                    FlushHistory(null, EventArgs.Empty);
                    Refresh();
                }));
        }
        Refresh();
        if (_recentFiles.Count == 0) return;
        async Task OpenRecentAsync(FileItem file)
        {
            CloseHistory();
            try
            {
                var result = await Api.ResolveAsync([file.Id]);
                if (!IsLoaded) return;
                if (result.Files.FirstOrDefault() is { } current && current.Path == file.Path)
                    App.Window?.OpenViewer(new ViewerRequest(current, [current]));
                else ShowToast("This file is no longer indexed.");
            }
            catch (Exception ex) { if (IsLoaded) ShowToast(ex.Message); }
        }
        var files = await Api.ResolvePathsAsync(_recentFiles.ToList());
        if (_historyList != panel || _recentFiles.Count == 0) return;
        recent.AddRange(files.Files);
        Refresh();
    }

    private async Task TranscriptsAsync()
    {
        var input = new TextBox { PlaceholderText = "Words in a completed audio transcript" };
        var results = new StackPanel { Spacing = 6 };
        var find = new Button { Content = "Search transcripts", Style = Ui.Style("GlassAccentButton") };
        var body = new StackPanel { Spacing = 10, Children = { input, find, results } };
        Action close = () => { };
        MomentHit? choice = null;
        async Task Search()
        {
            if (!find.IsEnabled || string.IsNullOrWhiteSpace(input.Text)) return;
            find.IsEnabled = false;
            results.Children.Clear();
            try
            {
                var hits = (await Api.TranscriptSearchAsync(input.Text)).Moments;
                if (hits.Count == 0) results.Children.Add(Dialogs.Text("No matches in saved transcripts. Transcribe an audio file in the viewer first."));
                foreach (var hit in hits)
                    results.Children.Add(RowButton($"{hit.TimeText}  ·  {hit.File.Name}  ·  {hit.Text}", () => { choice = hit; close(); }));
            }
            catch (Exception ex) { results.Children.Add(Dialogs.Text(ex.Message)); }
            finally { find.IsEnabled = true; }
        }
        find.Click += async (_, _) => await Search();
        input.KeyDown += async (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await Search(); } };
        await Dialogs.ShowAsync(XamlRoot, "Search transcripts", body, null, "Close", width: 640, gotClose: c => close = c);
        if (choice != null) App.Window?.OpenViewer(new ViewerRequest(choice.File, [choice.File], choice.Start, choice.End));
    }

    private async Task GroupsAsync(string kind)
    {
        var groups = (await Api.GroupsAsync()).Where(g => g.Kind == kind).ToList();
        var list = new StackPanel { Spacing = 6 };
        var filter = new TextBox { PlaceholderText = "Filter by name or folder" };
        var body = new StackPanel { Spacing = 10, Children = { filter, list } };
        Action close = () => { };
        WorkGroup? selected = null;
        void Refresh()
        {
            list.Children.Clear();
            var visible = groups.Where(g => (g.Name + " " + g.Folder).Contains(filter.Text, StringComparison.OrdinalIgnoreCase)).ToList();
            list.Children.Add(Dialogs.Text($"{visible.Count:N0} suggestions · showing up to 80"));
            foreach (var g in visible.Take(80))
                list.Children.Add(RowButton($"{g.Name}  ·  {g.Ids.Length:N0} files  ·  {g.Folder}", () => { selected = g; close(); }));
        }
        Refresh();
        filter.TextChanged += (_, _) => Refresh();
        await Dialogs.ShowAsync(XamlRoot, kind, body, null, "Close", width: 650, gotClose: c => close = c);
        if (selected == null) return;
        int offset = 0;
        while (true)
        {
            var files = (await Api.ResolveAsync(selected.Ids.Skip(offset).Take(50))).Files;
            FileItem? chosen = null;
            var rows = new StackPanel { Spacing = 6 };
            foreach (var f in files)
            {
                var b = RowButton(f.Name, () => { chosen = f; close(); });
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                if (f.HasThumb) row.Children.Add(new Image { Width = 64, Height = 40, Source = new BitmapImage { DecodePixelWidth = 130, UriSource = TileVm.PreviewUri(f, Api) }, Stretch = Stretch.UniformToFill });
                row.Children.Add(Dialogs.Text(f.Name));
                b.Content = row;
                rows.Children.Add(b);
            }
            bool more = offset + 50 < selected.Ids.Length;
            var next = await Dialogs.ShowAsync(XamlRoot, selected.Name, rows, more ? "Next 50" : null, "Done", width: 640, gotClose: c => close = c);
            if (chosen != null) App.Window?.OpenViewer(new ViewerRequest(chosen, files));
            if (!next || !more || chosen != null) break;
            offset += 50;
        }
    }

    private async Task IndexOptionsAsync()
    {
        var options = await Api.IndexOptionsAsync();
        var exclude = new TextBox { Header = "Skip subfolder names, separated by semicolons", PlaceholderText = "Cache; Preview Files; Renders", Text = options.Exclude };
        var pause = new CheckBox { Content = "Pause embedding above 90% system CPU", IsChecked = options.Yield };
        var body = new StackPanel { Spacing = 12, Children = { exclude, pause,
            Dialogs.Text("Exclusions apply on the next scan. Files already indexed keep their tags and remain searchable.") } };
        await Dialogs.ShowAsync(XamlRoot, "Indexing", body, "Save", onPrimary: async () =>
        {
            if (exclude.Text.IndexOfAny(['/', '\\', ':']) >= 0) return "Enter folder names, without paths.";
            await Api.IndexOptionsAsync(new IndexOptions(exclude.Text, pause.IsChecked == true));
            return null;
        });
    }
}
