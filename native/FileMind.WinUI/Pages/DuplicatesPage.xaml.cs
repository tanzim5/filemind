using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FileMind.Pages;

/// <summary>Duplicates: exact copies (same bytes) and look-alikes (same picture, different file). Nothing is selected
/// until you ask, a whole set can never be removed, and removal goes to the Recycle Bin after a confirmation.</summary>
public sealed partial class DuplicatesPage : Page
{
    private DuplicatesResponse? _data;
    private string _tab = "exact";
    private readonly HashSet<int> _sel = [];
    private readonly Dictionary<int, FileItem> _byId = [];
    private readonly Dictionary<int, (Border Ring, Border Check)> _marks = [];
    private ApiClient Api => AppRuntime.Current.Api!;

    // The last scan survives leaving the page, so coming back is instant.
    private static DuplicatesResponse? _cached;
    private static bool _all;                       // every set, not only the first ones
    private readonly SetList _sets = [];

    public DuplicatesPage()
    {
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Enabled;
        KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        // "Scan again" belongs to the shell's top bar; it is detached from the page so the bar can own it.
        ActionHolder.Children.Remove(RescanBtn);
        Groups.ItemTemplate = new Cards(this);
        Groups.ItemsSource = _sets;
        Loaded += (_, _) =>
        {
            App.Window?.SetTitle("Duplicates"); App.Window?.SetActions(RescanBtn);
            if (_cached is not null && !ReferenceEquals(_data, _cached)) Show(_cached);
            _ = ShowSavedAsync();
        };
    }

    private sealed class DupSet(List<FileItem> files) { public List<FileItem> Files { get; set; } = files; }

    private sealed class SetList : ObservableCollection<DupSet>
    {
        /// <summary>A thousand sets told as one change.</summary>
        public void AddRange(List<DupSet> more)
        {
            if (more.Count == 0) return;
            var at = Count;
            foreach (var s in more) Items.Add(s);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, more, at));
        }
    }

    /// <summary>Draws a set when it comes near the screen and lets go of it when it leaves. The frame of a set is there at once and
    /// its pictures follow one set at a time, so neither opening the page nor a fast scroll holds a frame up.</summary>
    private sealed partial class Cards(DuplicatesPage page) : IElementFactory
    {
        private readonly Stack<Border> _free = [];
        private readonly LinkedList<Border> _waiting = [];
        private bool _drawing;

        private async void Draw()
        {
            if (_drawing) return;
            _drawing = true;
            try
            {
                while (_waiting.First is { Value: var host })
                {
                    _waiting.RemoveFirst();
                    if (host.Tag is DupSet set) page.FillCard(host, set.Files);
                    await Ui.Breath(page);
                }
            }
            catch (Exception ex) { App.Log("duplicates", ex, ex.Message); }
            finally { _drawing = false; }
        }

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var host = _free.Count > 0 ? _free.Pop() : new Border { Style = Ui.Style("GlassCard"), Padding = new Thickness(16, 12, 16, 10), Height = 234 };
            host.Tag = args.Data;
            _waiting.AddLast(host);
            Draw();
            return host;
        }
        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is not Border host) return;
            _waiting.Remove(host);
            if (host.Tag is DupSet gone) foreach (var f in gone.Files) page._marks.Remove(f.Id);
            host.Child = null; host.Tag = null;
            _free.Push(host);
        }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    /// <summary>The engine keeps the last scan, so coming back (even after a restart) shows it without comparing anything. The first
    /// sets come at once and the rest right after; what is on screen is touched only when something is different.</summary>
    private async Task ShowSavedAsync()
    {
        try
        {
            var first = await Api.GetDuplicatesAsync(cachedOnly: true);
            if (first.Scanned <= 0) return;
            var same = _cached is { } was && was.Scanned == first.Scanned && was.TotalExact == first.TotalExact && was.TotalVisual == first.TotalVisual;
            if (same && _all) return;
            if (!same) { _all = false; _cached = first; Show(first); }
            if (first.TotalExact <= first.Exact.Count && first.TotalVisual <= first.Visual.Count) { _all = true; return; }
            await Task.Delay(400);                       // the page first
            var every = await Api.GetDuplicatesAsync(cachedOnly: true, every: true);
            if (every.Scanned != first.Scanned || !ReferenceEquals(_data, _cached)) return;
            _cached = every; _all = true;
            Show(every, more: true);
        }
        catch (Exception ex) { App.Log("duplicates", ex, ex.Message); }
    }

    private static string Ago(double unix)
    {
        var span = DateTime.UtcNow - DateTimeOffset.FromUnixTimeSeconds((long)unix).UtcDateTime;
        return span.TotalMinutes < 1 ? "just now" : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min ago"
             : span.TotalDays < 1 ? $"{(int)span.TotalHours} h ago" : $"{(int)span.TotalDays} d ago";
    }

    public async Task ScanAsync()
    {
        Scroll.Visibility = Visibility.Collapsed; Bar.Visibility = Visibility.Collapsed; RescanBtn.Visibility = Visibility.Collapsed;
        Hero.Visibility = Visibility.Visible; ScanBtn.Visibility = Visibility.Collapsed;
        Busy.Visibility = Visibility.Visible; Busy.IsActive = true;
        HeroIcon.Glyph = "duplicates"; HeroIcon.Tone = "duplicates";
        HeroTitle.Text = "Comparing your files…";
        HeroBody.Text = "Large libraries take a minute: every file that shares its size with another is read and fingerprinted.";
        try { _all = false; _cached = await Api.GetDuplicatesAsync(rescan: true); Show(_cached); _ = ShowSavedAsync(); }
        catch (Exception ex)
        {
            App.Log("duplicates", ex, ex.Message);
            HeroTitle.Text = "Couldn't finish the scan"; HeroBody.Text = ex.Message; ScanBtn.Visibility = Visibility.Visible;
        }
        finally { Busy.IsActive = false; Busy.Visibility = Visibility.Collapsed; }
    }

    /// <param name="more">The same result with more sets in it: the place in the list and what is selected stay.</param>
    private void Show(DuplicatesResponse d, bool more = false)
    {
        _data = d; _byId.Clear();
        if (!more) _sel.Clear();
        foreach (var f in d.Exact.Concat(d.Visual).SelectMany(g => g)) _byId[f.Id] = f;
        Heading(d);
        var sets = d.TotalExact + d.TotalVisual;
        if (sets > 0 && more) { Render(keepPlace: true); return; }
        App.Window?.SetCount("duplicates", sets > 0 ? sets.ToString("N0") : "");
        RescanBtn.Visibility = Visibility.Visible;
        if (sets == 0)
        {
            Hero.Visibility = Visibility.Visible; Scroll.Visibility = Visibility.Collapsed; Bar.Visibility = Visibility.Collapsed;
            HeroIcon.Glyph = "check"; HeroIcon.Tone = "spaces";
            HeroTitle.Text = "No duplicates"; HeroBody.Text = "Every file in your folders is one of a kind."; ScanBtn.Visibility = Visibility.Collapsed;
            Summary.Text = "Nothing to clean up.";
            return;
        }
        Hero.Visibility = Visibility.Collapsed; Scroll.Visibility = Visibility.Visible; Bar.Visibility = Visibility.Visible;
        if (_tab == "exact" && d.Exact.Count == 0) _tab = "visual";
        Render();
    }

    private void Heading(DuplicatesResponse d)
    {
        ExactTab.Content = $"Exact copies   {d.TotalExact:N0}";
        VisualTab.Content = $"Look-alikes   {d.TotalVisual:N0}";
        Summary.Text = (d.Waste > 0 ? $"Extra exact copies take up {Size(d.Waste)} you could get back." : "Copies and near-copies across your folders. Nothing is removed until you choose.")
            + (d.Scanned > 0 ? $"   ·   Compared {Ago(d.Scanned)}" : "");
    }

    private void Tab_Click(object sender, RoutedEventArgs e) { _tab = (string)((FrameworkElement)sender).Tag; Render(); }

    private List<List<FileItem>> Current => _data is null ? [] : _tab == "exact" ? _data.Exact : _data.Visual;

    private void Render(bool keepPlace = false)
    {
        ExactTab.IsChecked = _tab == "exact"; VisualTab.IsChecked = _tab == "visual";
        var now = Current.Where(g => g.Count > 1).ToList();
        // Sets that are already in the list stay the same objects, so nothing on screen is drawn again.
        var same = 0;
        while (keepPlace && same < _sets.Count && same < now.Count && _sets[same].Files.Select(f => f.Id).SequenceEqual(now[same].Select(f => f.Id))) same++;
        for (var i = 0; i < same; i++) _sets[i].Files = now[i];
        if (same == 0) { _marks.Clear(); _sets.Clear(); }
        while (_sets.Count > same) _sets.RemoveAt(_sets.Count - 1);
        _sets.AddRange(now.Skip(same).Select(g => new DupSet(g)).ToList());
        NoneText.Text = _tab == "exact" ? "No exact copies." : "No look-alikes.";
        NoneText.Visibility = now.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!keepPlace) Scroll.ChangeView(null, 0, null, true);
        Sync();
    }

    /// <summary>Files went to the Recycle Bin: they leave their sets, and a set of one is no set any more. Nothing is compared again.</summary>
    private void TakeOut(ISet<int> gone)
    {
        if (_data is not { } d) return;
        (List<List<FileItem>>, List<DupPick>) Left(List<List<FileItem>> sets, List<DupPick> infos)
        {
            var (keep, info) = (new List<List<FileItem>>(), new List<DupPick>());
            for (var i = 0; i < sets.Count; i++)
            {
                var set = sets[i].Any(f => gone.Contains(f.Id)) ? sets[i].Where(f => !gone.Contains(f.Id)).ToList() : sets[i];
                if (set.Count < 2) continue;
                keep.Add(set); info.Add(i < infos.Count ? infos[i] : new DupPick());
            }
            return (keep, info);
        }
        d.Waste = Math.Max(0, d.Waste - d.Exact.Sum(g => Math.Min(g.Count - 1, g.Count(f => gone.Contains(f.Id))) * g[0].Size));
        var (exact, visual) = (d.Exact.Count, d.Visual.Count);
        (d.Exact, d.ExactInfo) = Left(d.Exact, d.ExactInfo);
        (d.Visual, d.VisualInfo) = Left(d.Visual, d.VisualInfo);
        d.TotalExact -= exact - d.Exact.Count; d.TotalVisual -= visual - d.Visual.Count;
        _sel.ExceptWith(gone);
        if (d.TotalExact + d.TotalVisual == 0) { Show(d); return; }
        foreach (var id in gone) _byId.Remove(id);
        Heading(d);
        App.Window?.SetCount("duplicates", (d.TotalExact + d.TotalVisual).ToString("N0"));
        var left = Current.ToDictionary(g => g[0].Id);
        for (var i = _sets.Count - 1; i >= 0; i--)
        {
            if (!_sets[i].Files.Any(f => gone.Contains(f.Id))) continue;
            var rest = _sets[i].Files.FirstOrDefault(f => !gone.Contains(f.Id));
            if (rest is not null && left.TryGetValue(rest.Id, out var set)) _sets[i] = new DupSet(set); else _sets.RemoveAt(i);
        }
        Sync();
    }

    private void FillCard(Border card, List<FileItem> g)
    {
        var stack = new StackPanel { Spacing = 10 };
        var keep = Keeper(g, out var reason);
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new StackPanel { Spacing = 1 };
        title.Children.Add(new TextBlock
        {
            FontSize = 12.5, Foreground = Ui.Brush("GlassTextSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis,
            Text = _tab == "exact" ? $"{g.Count} copies  ·  {g[0].SizeText} each  ·  {g[0].Name}" : $"{g.Count} look alike  ·  {g[0].Name}",
        });
        if (reason.Length > 0) title.Children.Add(new TextBlock { FontSize = 12, Foreground = Ui.Brush("GlassTextTertiaryBrush"), Text = $"Keeping the best one: {reason}" });
        head.Children.Add(title);
        var keepBest = new Button { Style = Ui.Style("GlassButton"), Padding = new Thickness(12, 5, 12, 5), Content = new TextBlock { Text = "Keep best", FontSize = 12.5 }, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(keepBest, "Select the others in this set, then confirm");
        keepBest.Click += (_, _) =>
        {
            foreach (var f in g) { if (f.Id == keep.Id) _sel.Remove(f.Id); else _sel.Add(f.Id); }
            Sync(); Remove_Click(this, new RoutedEventArgs());
        };
        Grid.SetColumn(keepBest, 1); head.Children.Add(keepBest);
        stack.Children.Add(head);
        // A set can hold hundreds: the ones further right are drawn when someone scrolls there.
        var Some = Math.Clamp((int)(Scroll.ActualWidth / 180) + 1, 4, 14);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        void More(int upTo) { while (row.Children.Count < Math.Min(upTo, g.Count)) { var f = g[row.Children.Count]; row.Children.Add(FileTile(f, f.Id == keep.Id)); } }
        More(Some);
        var side = new ScrollViewer
        {
            Content = row, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 0, 8),
        };
        if (g.Count > Some) side.ViewChanged += (_, _) => { if (row.Children.Count < g.Count && side.HorizontalOffset > side.ScrollableWidth - 700) More(row.Children.Count + Some); };
        stack.Children.Add(side);
        card.Child = stack;
    }

    /// <summary>Which file of a set to keep: the oldest exact copy (usually the original), or the sharpest look-alike.</summary>
    private FileItem Keeper(List<FileItem> g, out string reason)
    {
        reason = "";
        var set = _tab == "exact" ? _data?.Exact : _data?.Visual;
        var infos = _tab == "exact" ? _data?.ExactInfo : _data?.VisualInfo;
        var at = set?.IndexOf(g) ?? -1;
        if (infos is not null && at >= 0 && at < infos.Count && g.FirstOrDefault(f => f.Id == infos[at].Best) is { } pick)
        { reason = infos[at].Reason; return pick; }
        return _tab == "exact" ? g.OrderBy(f => f.Mtime).First()
             : g.OrderByDescending(f => (long)(f.Width ?? 0) * (f.Height ?? 0)).ThenByDescending(f => f.Size).First();
    }
    private FileItem Keeper(List<FileItem> g) => Keeper(g, out _);

    private static SolidColorBrush Dim => new(Windows.UI.Color.FromArgb(0x88, 0, 0, 0));

    private UIElement FileTile(FileItem f, bool suggested)
    {
        const double W = 168, H = 118;
        var img = new Grid { Width = W, Height = H, CornerRadius = new CornerRadius(5), Background = TinyPictures.Under(f.Id, f.ThumbFile, Ui.Brush("GlassFillBrush")) };
        if (f.HasThumb) img.Children.Add(new Image { Source = new BitmapImage { DecodePixelWidth = 340, UriSource = TileVm.PreviewUri(f, Api) }, Stretch = Stretch.UniformToFill });
        else img.Children.Add(new LineIcon { Kind = f.Kind is "video" or "audio" or "text" ? f.Kind : "file", Size = 30, Opacity = 0.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        var ring = new Border { BorderBrush = Ui.Brush("AccentBrush"), BorderThickness = new Thickness(2.5), CornerRadius = new CornerRadius(5), Opacity = 0, IsHitTestVisible = false };
        var check = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(4), Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Background = Dim, BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 255, 255, 255)), BorderThickness = new Thickness(1.5),
            Child = new LineIcon { Kind = "check", Size = 12, Stroke = 2.2, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), Opacity = 0 },
        };
        img.Children.Add(ring); img.Children.Add(check);
        if (suggested)
            img.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8), Padding = new Thickness(7, 2, 7, 2), CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB0, 0, 0, 0)),
                Child = new TextBlock { Text = "Best", FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
            });
        _marks[f.Id] = (ring, check);
        Mark(f.Id, ring, check);

        var info = new StackPanel { Spacing = 1, Width = W };
        info.Children.Add(new TextBlock { Text = f.Name, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
        var folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(f.Path) ?? "");
        var when = Dates.Day(f.Mtime);
        var dims = f.Width is > 0 && f.Height is > 0 ? $" · {f.Width}×{f.Height}" : "";
        info.Children.Add(new TextBlock
        {
            Text = _tab == "exact" ? $"{folder} · {when}" : $"{f.SizeText}{dims}", FontSize = 12,
            Foreground = Ui.Brush("GlassTextTertiaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var tile = new StackPanel { Spacing = 7, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        tile.Children.Add(img); tile.Children.Add(info);
        ToolTipService.SetToolTip(tile, f.Path);
        tile.DoubleTapped += (_, _) => Open(f.Path);
        var press = Pressable.Around(tile, () => $"{f.Name}{(suggested ? ", the best one" : "")}, {f.SizeText}, {folder}", () => Toggle(f.Id), () => _sel.Contains(f.Id));
        press.ContextRequested += (_, e) =>
        {
            var menu = new MenuFlyout().Inside();
            void Item(string text, Action a) { var m = new MenuFlyoutItem { Text = text }; m.Click += (_, _) => a(); menu.Items.Add(m); }
            Item("Open", () => Open(f.Path));
            Item("Show in folder", () => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{f.Path}\"") { UseShellExecute = false }));
            e.Handled = true;
            if (e.TryGetPosition(press, out var at)) menu.ShowAt(press, at); else menu.ShowAt(press);
        };
        return press;
    }

    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { App.Log("open", ex, path); }
    }

    private void Toggle(int id) { if (!_sel.Remove(id)) _sel.Add(id); Sync(); }

    private void Sync()
    {
        foreach (var (id, (ring, check)) in _marks) Mark(id, ring, check);
        var bytes = _sel.Where(_byId.ContainsKey).Sum(i => _byId[i].Size);
        SelText.Text = _sel.Count == 0 ? "Click files to select them, or let Smart select choose." : $"{_sel.Count:N0} selected  ·  {Size(bytes)}";
        RemoveBtn.IsEnabled = _sel.Count > 0;
        RemoveText.Text = _sel.Count == 0 ? "Move to Recycle Bin" : $"Move {_sel.Count:N0} to Recycle Bin";
    }

    private void Mark(int id, Border ring, Border check)
    {
        var on = _sel.Contains(id);
        ring.Opacity = on ? 1 : 0;
        check.Background = on ? Ui.Brush("AccentBrush") : Dim;
        ((LineIcon)check.Child).Opacity = on ? 1 : 0;
    }

    private void Smart_Click(object sender, RoutedEventArgs e)
    {
        foreach (var g in Current)
        {
            var keep = Keeper(g).Id;
            foreach (var f in g) { if (f.Id == keep) _sel.Remove(f.Id); else _sel.Add(f.Id); }
        }
        Sync();
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_sel.Count == 0 || _data is null) return;
        // A whole set never goes: at least one file of every group must stay.
        var whole = _data.Exact.Concat(_data.Visual).FirstOrDefault(g => g.Count > 1 && g.All(f => _sel.Contains(f.Id)));
        if (whole is not null)
        {
            await Dialog("Keep at least one", $"Every copy of “{whole[0].Name}” is selected. Leave one unticked so the file isn't lost.", null);
            return;
        }
        var bytes = _sel.Where(_byId.ContainsKey).Sum(i => _byId[i].Size);
        if (!await Dialog($"Move {_sel.Count:N0} files to the Recycle Bin?", $"That frees {Size(bytes)}. You can restore them from the Recycle Bin.", "Move to Recycle Bin")) return;
        try
        {
            var went = await Api.DeleteFilesAsync(_sel);
            if (LibraryPage.Current is { } library) _ = library.TakeAsync(went);
            TakeOut(went.Ids.ToHashSet());
        }
        catch (Exception ex) { await Dialog("Some files couldn't be moved", ex.Message, null); _cached = null; await ShowSavedAsync(); }
    }

    private async Task<bool> Dialog(string title, string body, string? primary)
    {
        return await Dialogs.ShowAsync(XamlRoot, title, Dialogs.Text(body), primary, primary is null ? "OK" : "Cancel", enterConfirms: false);
    }

    private static string Size(long b) => new FileItem { Size = b }.SizeText;
}
