using System.Collections.ObjectModel;
using System.Diagnostics;
using FileMind.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;

namespace FileMind.Pages;

/// <summary>Something another page wants the library to show (a Discover group, a space, a duplicate set…).</summary>
public sealed record LibraryRequest(FileQuery Query, string Title, List<(string Label, string Query)>? Tags = null, int Similar = 0, string SimilarName = "");

public sealed record ViewerRequest(FileItem Item, IReadOnlyList<FileItem> Siblings, double? StartAt = null, double? EndAt = null, bool Quick = false);

public sealed record LibraryState(FileQuery Q, List<(string Label, string Query)> Tags, int Similar, string SimilarName, string? ImagePath, string Title)
{
    public string Key => Q.ToQueryString(1, 0) + "|" + string.Join("+", Tags.Select(t => t.Query)) + "|" + Similar + "|" + ImagePath + "|" + Title + "|" + string.Join(",", Q.SoftChips) + string.Join(",", Q.TakenBack);
    public static LibraryState Home(string sort) => new(new FileQuery { Sort = sort }, [], 0, "", null, "");
    public static LibraryState From(LibraryRequest r) => new(r.Query.Clone(), r.Tags is { } tags ? [.. tags] : [], r.Similar, r.SimilarName, null, r.Title);
}

public sealed partial class LibraryPage : Page
{
    private const int PageSize = 200;

    /// <summary>Set by the shell or another page right before navigating here.</summary>
    public static LibraryRequest? Request { get; set; }

    private readonly TileList _tiles = [];
    private readonly HashSet<int> _sel = [];
    private (LibraryState? State, double Scroll)? _wanted;
    private string _shownKey = "";
    private double _pendingScroll = -1;
    public void DevScroll() => ScrollTo(1800);

    /// <summary>Development aid: scrolls the gallery the way a person would, so FrameWatch has something
    /// real to measure. Walks down the library in screen-sized steps and back up again.</summary>
    public void DevScrollExercise()
    {
        var step = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        timer.Tick += (_, _) =>
        {
            var reach = Math.Max(0, TileScroll.ScrollableHeight);
            if (reach < 200) return;                       // tiles are not in yet
            var stops = 16;
            if (step >= stops * 2) { timer.Stop(); FrameWatch.Mark("scroll done"); return; }
            var at = step < stops ? step : stops * 2 - step;
            FrameWatch.Mark($"scroll {at}/{stops}");
            TileScroll.ChangeView(null, reach * at / stops, null, false);
            step++;
        };
        timer.Start();
    }
    public double ScrollOffset => TileScroll.VerticalOffset;
    public string CurrentSort => _q.Sort;

    public void Present(LibraryState? state, double scroll)
    {
        _wanted = (state, scroll);
        if (_ready && IsLoaded) _ = ApplyWantedAsync(false);
    }

    private async Task ApplyWantedAsync(bool force)
    {
        if (_wanted is not { } wanted) { if (force) await ReloadAsync(); return; }
        _wanted = null;
        if (wanted.State is { Tags.Count: 0, Similar: 0, ImagePath: null } home && !home.Q.IsNarrowed) { SearchBox.Text = _boxQuery = ""; CloseHistory(); if (_sel.Count > 0) ClearSelection(); }
        if (wanted.State is { } state && (force || state.Key != _shownKey))
        {
            Restore(state);
            _pendingScroll = wanted.Scroll;
            await ReloadAsync();
        }
        else if (force) { _pendingScroll = wanted.Scroll; await ReloadAsync(); }
        else
        {
            // The cached grid normally retains its offset. Restore before the first
            // visible frame instead of posting a second jump to the idle queue.
            if (Math.Abs(TileScroll.VerticalOffset - wanted.Scroll) < 0.5) { _pendingScroll = -1; return; }
            if (wanted.Scroll <= TileScroll.ScrollableHeight)
            {
                _pendingScroll = -1;
                ScrollTo(wanted.Scroll);
                return;
            }
            _pendingScroll = wanted.Scroll;
            RestoreScroll();
        }
    }

    private void ScrollTo(double y) => TileScroll.ChangeView(null, y, null, true);

    private void RestoreScroll()
    {
        if (_pendingScroll < 0) return;
        if (_pendingScroll <= 1) { _pendingScroll = -1; ScrollTo(0); return; }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!IsLoaded || _pendingScroll < 0) return;
            TileScroll.UpdateLayout();
            if (TileScroll.ScrollableHeight >= _pendingScroll || !_more) { ScrollTo(Math.Min(_pendingScroll, TileScroll.ScrollableHeight)); _pendingScroll = -1; }
            else _ = LoadMoreAsync(_cts.Token, (int)Math.Clamp(_tiles.Count * (_pendingScroll / Math.Max(1, TileScroll.ScrollableHeight) - 1) * 1.1, PageSize, FarPage));   // all of the way in one go
        });
    }
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    // While a folder is being read the app follows it closely; when nothing is happening it steps back
    // so an idle File Mind is not waking the engine every second all day.
    private static readonly TimeSpan PollBusy = TimeSpan.FromMilliseconds(1200), PollIdle = TimeSpan.FromSeconds(6);
    /// <summary>Folders that have gained a file we could index, and when the last one arrived.</summary>
    private readonly HashSet<string> _newIn = new(StringComparer.OrdinalIgnoreCase);
    private long _newFilesAt;
    private static readonly HashSet<string> MediaExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif", ".jfif",
        ".mp4", ".mov", ".mkv", ".avi", ".webm", ".m4v", ".wmv", ".mpg", ".mpeg",
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma",
        ".pdf", ".docx", ".txt", ".md", ".rtf",
    };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.6) };
    private readonly DispatcherTimer _detailDebounce = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private CancellationTokenSource _cts = new();

    private FileQuery _q = new();
    private List<(string Label, string Query)> _tags = [];
    private int _similarTo;
    private string _similarName = "", _title = "";
    private string? _imagePath;
    private List<FileItem> _imageHits = [];

    private int _offset, _total, _every, _lastChecked = -1;
    private bool _more, _loading, _wasIndexing, _syncing;
    private TileVm? _focused;

    private LibraryStats _stats = new();
    private List<ColorSwatch> _colors = [];
    private List<SourceEntry> _sources = [];
    private List<MoodEntry> _moods = [];
    private List<ProjectEntry> _projects = [];
    private List<RootFolder> _roots = [];

    private ApiClient Api => AppRuntime.Current.Api!;
    private AppSettings Settings => AppRuntime.Current.Settings;
    private TileLayout Layout => (TileLayout)TileRepeater.Layout;

    /// <summary>The live Library, so Settings can reshape its sidebar sections.</summary>
    public static LibraryPage? Current { get; private set; }

    /// <summary>Puts the sidebar sections in the order chosen in Settings and hides those switched off.</summary>
    public void ApplySections()
    {
        SectionStack.Children.Clear();
        _filtersStack.Children.Clear();
        var byKey = new Dictionary<string, UIElement>
        {
            ["types"] = SecTypes, ["sources"] = SecSources, ["palette"] = QuickColours,
            ["refine"] = SecDetails, ["colours"] = SecColours, ["moods"] = SecMoods, ["folders"] = SecFolders,
        };
        // Colour shortcuts share the same query as the full palette in Filters.
        foreach (var key in OrderedSectionKeys())
        {
            byKey[key].Visibility = Visibility.Visible;
            SectionStack.Children.Add(byKey[key]);
        }
        FiltersBtn.Visibility = Visibility.Visible;
        var media = new ToggleSwitch { Header = "Only pictures and videos on All", IsOn = FileQuery.DefaultMediaOnly, OnContent = "", OffContent = "" };
        media.Toggled += async (_, _) =>
        {
            if (media.IsOn == FileQuery.DefaultMediaOnly) return;
            FileQuery.DefaultMediaOnly = media.IsOn; Settings.OnlyPicturesVideos = media.IsOn; Settings.Save(AppRuntime.Current.Paths);
            _shownKey = "";
            await GoAsync(() => { });
        };
        _filtersStack.Children.Add(media);
        var takes = new ToggleSwitch { Header = "Stack takes and layers", IsOn = FileQuery.Stacks, OnContent = "", OffContent = "" };
        takes.Toggled += async (_, _) =>
        {
            if (takes.IsOn == FileQuery.Stacks) return;
            FileQuery.Stacks = takes.IsOn; Settings.StackTakes = takes.IsOn; Settings.Save(AppRuntime.Current.Paths);
            _shownKey = "";
            await GoAsync(() => { });
        };
        _filtersStack.Children.Add(takes);
        _filtersStack.Children.Add(_hidePanel);
        foreach (var key in new[] { "refine", "colours", "moods", "folders" })
        {
            byKey[key].Visibility = Visibility.Visible;
            _filtersStack.Children.Add(byKey[key]);
        }
        SecLabels.Visibility = Visibility.Visible;
        _filtersStack.Children.Add(SecLabels);
        DispatcherQueue.TryEnqueue(() => FitSidebar(true));
    }


    // The detailed filters (Refine, Colours, Looks & moods, Folders) open from the Filters button in the toolbar.
    private readonly HidePanel _hidePanel = new();
    private readonly StackPanel _filtersStack = new() { Spacing = 18, Padding = new Thickness(4, 4, 8, 8), Width = 340 };

    private void BuildFiltersFlyout()
    {
        var scroll = new ScrollViewer { Content = _filtersStack, MaxHeight = 640, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        FiltersBtn.Flyout = new Flyout { Content = scroll, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight }.Inside();
    }

    /// <summary>How many of the Filters-panel filters are on: Refine choices, a colour, a folder.</summary>
    private int FilterCount() => _q.DetailFilters().Count + (_q.Color is not null ? 1 : 0) + (_q.Near is not null ? 1 : 0) + (_q.Root is not null || _q.DirectoryPath is not null ? 1 : 0) + (_q.Tag is null ? 0 : 1) + ActiveLabels().Count;

    /// <summary>The sidebar sections in the default order, with their names for Settings.</summary>
    public static (string Key, string Name)[] SidebarSections => BarSections;

    private static readonly (string Key, string Name)[] BarSections =
    [
        ("types", "File types"), ("sources", "Sources"), ("palette", "Colours"),
    ];

    /// <summary>The order chosen in Settings; sections it doesn't mention keep their default place after it.</summary>
    public static List<string> OrderedSectionKeys()
    {
        var all = SidebarSections.Select(s => s.Key).ToList();
        var chosen = AppRuntime.Current.Settings.SidebarOrder.Select(k => k == "tags" ? "labels" : k).Where(all.Contains).Distinct().ToList();
        return chosen.Concat(all.Where(k => !chosen.Contains(k))).ToList();
    }

    private static bool IsFolded(string key) => AppRuntime.Current.Settings.Collapsed.Contains(key);

    private static void SetFolded(string key, bool folded)
    {
        var s = AppRuntime.Current.Settings;
        s.Collapsed.Remove(key);
        if (folded) s.Collapsed.Add(key);
        try { s.Save(AppRuntime.Current.Paths); } catch (Exception ex) { App.Log("fold", ex, null); }
    }

    /// <summary>Clicking a heading's text folds or unfolds what is under it. The choice is remembered.</summary>
    private static void Foldable(FrameworkElement hit, string key, Action<bool> apply)
    {
        apply(IsFolded(key));
        hit.Tapped += (_, e) => { var f = !IsFolded(key); SetFolded(key, f); apply(f); e.Handled = true; };
    }

    /// <summary>Makes a sidebar section foldable with a stock Expander: the heading becomes its header, everything under it the body. The choice is remembered.</summary>
    private void MakeCollapsible(StackPanel sec, string key)
    {
        var body = new StackPanel { Spacing = sec.Spacing };
        while (sec.Children.Count > 1) { var c = sec.Children[1]; sec.Children.RemoveAt(1); body.Children.Add(c); }
        var header = (FrameworkElement)sec.Children[0];
        sec.Children.Clear();
        var none = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        if (key is "sources" or "palette")
        {
            var toggle = new Button
            {
                Content = header, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 26,
                Background = none, BorderThickness = new Thickness(0), Padding = new Thickness(0)
            };
            void Apply(bool folded)
            {
                body.Visibility = folded ? Visibility.Collapsed : Visibility.Visible;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle,
                    (folded ? "Expand " : "Collapse ") + ((TextBlock)header).Text);
            }
            Apply(IsFolded(key));
            toggle.Click += (_, _) =>
            {
                var folded = body.Visibility == Visibility.Visible;
                SetFolded(key, folded);
                Apply(folded);
                DispatcherQueue.TryEnqueue(() => FitSidebar(true));
            };
            sec.Children.Add(toggle);
            sec.Children.Add(body);
            return;
        }
        var ex = new Expander
        {
            Header = header, Content = body, IsExpanded = !IsFolded(key),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = none, CornerRadius = new CornerRadius(6),
        };
        foreach (var k in new[] { "ExpanderHeaderBackground", "ExpanderHeaderBackgroundPointerOver", "ExpanderHeaderBackgroundPressed", "ExpanderContentBackground",
                                  "ExpanderHeaderBorderBrush", "ExpanderContentBorderBrush", "ExpanderHeaderBorderBrushPointerOver", "ExpanderHeaderBorderBrushPressed" })
            ex.Resources[k] = none;
        ex.Resources["ExpanderMinHeight"] = 28.0;
        ex.Resources["ExpanderHeaderPadding"] = new Thickness(0, 2, 4, 2);
        ex.Resources["ExpanderContentPadding"] = new Thickness(0, 4, 0, 4);
        ex.Resources["ExpanderChevronMargin"] = new Thickness(0, 0, 0, 0);
        // The stock template's header is a tall, indented toggle; trim it to a compact sidebar heading.
        ex.Loaded += (_, _) =>
        {
            var stack = new Stack<DependencyObject>(); stack.Push(ex);
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                {
                    var c = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(d, i);
                    if (c is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton tb && tb.Name == "ExpanderHeader") { tb.MinHeight = 26; tb.Padding = new Thickness(0, 2, 6, 2); tb.CornerRadius = new CornerRadius(6); }
                    else if (c is Microsoft.UI.Xaml.Controls.ContentPresenter cp && cp.Name == "ExpanderContent") cp.Padding = new Thickness(0, 4, 0, 4);
                    if (c is FrameworkElement m && m is not Microsoft.UI.Xaml.Controls.Primitives.ToggleButton && m.MinHeight >= 40) m.MinHeight = 0;
                    stack.Push(c);
                }
            }
        };
        ex.Expanding += (_, _) => SetFolded(key, false);
        ex.Collapsed += (_, _) => SetFolded(key, true);
        sec.Children.Add(ex);
    }

    /// <summary>Frosted or liquid look for the floating pieces: the search pill, the selection bar and the toast.</summary>
    public void ApplySurface()
    {
        Ui.Surface(SearchPill, 8); Ui.Surface(ActionGlass, 9);
    }

    public LibraryPage()
    {
        InitializeComponent();
        _rest.Tick += (_, _) => PicturesNow();
        TileRepeater.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) };
        SortMenu.Inside(); LayoutMenu.Inside();
        foreach (var (sec, key) in new (StackPanel, string)[] { (SecLabels, "labels"), (SecSources, "sources"), (QuickColours, "palette"), (SecDetails, "refine"),
                                                               (SecColours, "colours"), (SecMoods, "moods"), (SecFolders, "folders") })
            MakeCollapsible(sec, key);
        Current = this;
        KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        SideScroll.SizeChanged += (_, _) => DispatcherQueue.TryEnqueue(() => FitSidebar(true));
        BuildFiltersFlyout();
        ApplySections();
        ApplySurface();
        SearchPill.SizeChanged += (_, e) => ChipScroll.MaxWidth = Math.Max(48, e.NewSize.Width * .48);
        QueryTags.SizeChanged += (_, _) => ChipScroll.ChangeView(ChipScroll.ScrollableWidth, null, null, true);
        AddAccelerator(VirtualKey.J, VirtualKeyModifiers.Control, () => { Workspace_Click(ToolsBtn, new RoutedEventArgs()); return Task.CompletedTask; }, true);
        AddAccelerator(VirtualKey.Space, VirtualKeyModifiers.None, QuickLookAsync, false);
        TileRepeater.ElementClearing += (_, args) =>
        {
            if (_hovered != null && Vm(args.Element) == _hovered) StopScrub();
        };
        HookKeys();
        TileRepeater.ItemsSource = Layout.Items = _tiles;
        Layout.Racing = ColoursFirst;
        Layout.Target = Settings.TileSize; Layout.Gap = Settings.TileGap;
        Layout.Mode = ParseMode(Settings.Layout);
        _timer.Tick += async (_, _) => { if (App.Window is not { Resting: true }) await PollAsync(); };
        _goneTimer.Tick += async (_, _) => await HideGoneAsync();
        _forgetTimer.Tick += async (_, _) => await ForgetGoneAsync();
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.IsOpen = false; };
        _detailDebounce.Tick += async (_, _) => { _detailDebounce.Stop(); await ApplyDetailFieldsAsync(); };

        AddAccelerator(VirtualKey.A, VirtualKeyModifiers.Control, async () => await SelectAllAsync(), false);
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () => { SearchBox.Focus(FocusState.Programmatic); return Task.CompletedTask; }, true);
        // Single keys (never while typing in a box): / search, F favourite, 1-7 colour label, 0 no label for the selected files.
        AddAccelerator((VirtualKey)191, VirtualKeyModifiers.None, () => { SearchBox.Focus(FocusState.Programmatic); return Task.CompletedTask; }, false);
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.None, () => { if (_sel.Count > 0) Favourite_Click(this, new RoutedEventArgs()); return Task.CompletedTask; }, false);
        for (var i = 0; i <= 7; i++)
        {
            var n = i;
            AddAccelerator((VirtualKey)((int)VirtualKey.Number0 + n), VirtualKeyModifiers.None, async () =>
            {
                if (_sel.Count == 0) return;
                await ApplyLabelAsync(_sel.ToList(), n == 0 ? null : LabelInfo.All[n - 1].Name);
            }, false);
        }
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => { FiltersBtn.Flyout?.ShowAt(FiltersBtn); return Task.CompletedTask; }, true);
        AddAccelerator(VirtualKey.Escape, VirtualKeyModifiers.None, () => { if (_historyList != null) CloseHistory(); else if (_listening) CancelVoice(); else ClearSelection(); return Task.CompletedTask; }, true);
        AddAccelerator(VirtualKey.V, VirtualKeyModifiers.Menu, () => { ToggleVoice(); return Task.CompletedTask; }, true);
        AddAccelerator(VirtualKey.Delete, VirtualKeyModifiers.None, async () => await DeleteSelectedAsync(), false);
        AddAccelerator(VirtualKey.C, VirtualKeyModifiers.Control, async () => await CopySelectedAsync(false), false);
        AddAccelerator(VirtualKey.C, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, async () => await CopySelectedAsync(true), false);
        AddAccelerator(VirtualKey.Enter, VirtualKeyModifiers.None, () => { OpenSelected(); return Task.CompletedTask; }, false);

        // The filters live in the app's left rail on every page; the buttons live in the shell's top bar while this page shows.
        BodyGrid.Children.Remove(FilterPanel);
        Host.Children.Remove(ToolbarRow);
        if (Seed is { } seed)
        {
            _stats = new LibraryStats { Total = seed.Total, Kinds = new(seed.Kinds) };
            _sources = seed.Sources;
        }
        UpdateTypes();
        BuildSourceChips();
        BuildQuickColours();
        App.Window?.SetSidebar(FilterPanel);

        NavigationCacheMode = NavigationCacheMode.Required;
        ToolbarRow.SizeChanged += (_, _) => App.Window?.RefreshTitleRegions();
        Loaded += async (_, _) =>
        {
            App.Window?.SetActions(null);
            App.Window?.SetCenter(ToolbarRow);
            PushTitle();
            App.Window?.SyncNav();
            if (_cts.IsCancellationRequested) _cts = new CancellationTokenSource();
            if (AppRuntime.Current.Api is null) { SeedFromSnapshot(); return; }   // launch: the engine is still starting, show the last view
            _timer.Start();
            if (_ready) { await ApplyWantedAsync(false); return; }
            _ready = true;
            await RefreshFacetsAsync();
            await ApplyWantedAsync(true);
        };
        Unloaded += (_, _) =>
        {
            CloseHistory();
            _timer.Stop();
            // A cancelled next page can resume at the current offset. Keep the already loaded grid.
            if (_loading && _offset == 0) _shownKey = "";
            _cts.Cancel();
            _loading = false;
            Busy.IsActive = false;
            StopScrub();
            CancelVoice();
            PicturesNow();
        };
    }

    private bool _ready, _fromSnapshot;

    /// <summary>The last launch's first page, shown until the engine has started (see MainWindow.BootAsync).</summary>
    public static LibrarySnapshot? Seed { get; set; }

    private void SeedFromSnapshot()
    {
        if (_fromSnapshot || Seed is not { } snap) return;
        _fromSnapshot = true;
        _stats = new LibraryStats { Total = snap.Total, Kinds = new Dictionary<string, int>(snap.Kinds) };
        _total = snap.Total;
        _tiles.AddRange(snap.Items.Select(item => new TileVm(item, null)).ToList());
        UpdateTitle();
        UpdateInsets();
    }

    /// <summary>The engine is up: do what Loaded does when there is no snapshot, replacing the snapshot tiles without a blank frame.</summary>
    public async Task GoLiveAsync()
    {
        if (_ready) return;
        _timer.Start();
        _ready = true;
        if (!_fromSnapshot) { await RefreshFacetsAsync(); await ApplyWantedAsync(true); return; }
        // The pictures are already up. The live page and the sidebar's counts are fetched side by side.
        await Task.WhenAll(RefreshFacetsAsync(), ApplyWantedAsync(true));
        UpdateTitle();
        if (_tiles.Count > 0) SaveSnapshot(_tiles.Where(t => !t.Loose).Take(LibrarySnapshot.MaxItems).Select(t => t.Item).ToList());
    }

    /// <summary>The window is back on screen: catch up at once instead of at the next status check.</summary>
    public void Wake() { if (_ready && IsLoaded) _ = PollAsync(); }

    private Task _snapshotWrite = Task.CompletedTask;
    private void SaveSnapshot(List<FileItem> items)
    {
        if (_title.Length > 0 || _tags.Count > 0 || _similarTo > 0 || _imagePath is not null || _q.ToQueryString(1, 0) != new FileQuery().ToQueryString(1, 0)) return;
        var snap = new LibrarySnapshot { Sources = [.. _sources], ThumbsDir = TileVm.DiskThumbs, Total = _total, Kinds = new Dictionary<string, int>(_stats.Kinds), Spaces = _projects.Count, Items = items.Take(LibrarySnapshot.MaxItems).ToList() };
        var paths = AppRuntime.Current.Paths;
        _snapshotWrite = _snapshotWrite.ContinueWith(_ => LibrarySnapshot.Save(paths, snap), TaskScheduler.Default);
    }

    // The toolbar band floats over the tiles, so everything beneath starts just below it, however tall it gets
    // (active filter chips can wrap onto more lines).
    private double _bandH = 88;

    /// <summary>Tiles start below the toolbar band and, when it shows, the suggestions strip.</summary>
    private void UpdateInsets()
    {
        var strip = SuggestStrip.Visibility == Visibility.Visible ? SuggestStrip.ActualHeight + 8 : 0;
        SuggestStrip.Margin = new Thickness(0, _bandH + 4, 0, 0);
        TileRepeater.Margin = new Thickness(0, _bandH + 4 + strip, 0, 24);
        Rail.Margin = new Thickness(0, _bandH + 12, -12, 18);
    }

    private void SuggestStrip_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateInsets();

    private void TopBand_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var h = Math.Ceiling(e.NewSize.Height + TopBand.Margin.Top);
        _bandH = h;
        UpdateInsets();
        Detail.Margin = new Thickness(16, h + 4, 0, 16);
        Toast.Margin = new Thickness(0, h + 8, 0, 0);
    }

    private void AddAccelerator(VirtualKey key, VirtualKeyModifiers mods, Func<Task> action, bool evenInTextBox)
    {
        var a = new KeyboardAccelerator { Key = key, Modifiers = mods };
        a.Invoked += async (_, e) =>
        {
            if (!evenInTextBox && FocusManager.GetFocusedElement(XamlRoot) is TextBox) return;
            e.Handled = true;
            if (AppRuntime.Current.Api is null) return;      // launch snapshot: nothing works until the engine is up
            await action();
        };
        a.ScopeOwner = null;
        KeyboardAccelerators.Add(a);
    }

    /// <summary>Development aid: puts the pointer on the timeline, or scrolls by middle click, without a pointer.</summary>
    /// <summary>Screenshot helper: opens one of the toolbar's menus, or the first found project.</summary>
    internal async Task DevOpenAsync(string what)
    {
        await Task.Delay(3000);
        if (what == "menu-project")
        {
            var found = (await Api.GetDiscoverAsync()).Groups.FirstOrDefault(g => g.IsProject);
            if (found is not null) await GoAsync(() => { _q = new FileQuery { Discover = found.Key }; _title = found.Title; });
            return;
        }
        var button = what == "menu-filters" ? FiltersBtn : what == "menu-sort" ? SortBtn : LayoutBtn;
        button.Flyout.ShowAt(button);
    }

    internal async Task DevTimelineAsync(string what)
    {
        await Task.Delay(2500);
        if (what == "timeline") { Rail.DevPoint(0.35, false); return; }
        if (what == "timeline-jump")
        {
            foreach (var at in new[] { 0.35, 1.0, 0.6 })
            {
                var clock = Stopwatch.StartNew();
                Rail.DevPoint(at, true);
                await Task.Delay(30);
                while (_jumping) await Task.Delay(10);
                var top = Layout.IndexAt(TileScroll.VerticalOffset);
                App.Log("timeline-jump", null, $"to {at}: {clock.ElapsedMilliseconds} ms, {_tiles.Count} tiles, first on screen {top} of {_total}, {_tiles[top].Item.Modified:yyyy-MM-dd}, memory {Environment.WorkingSet >> 20} MB");
                await Task.Delay(1500);
            }
            return;
        }
        if (what == "timeline-drag")
        {
            // A drag down the whole ruler and half of the way back, one step per frame, then a rest.
            FrameWatch.Mark("drag");
            for (var i = 0; i <= 180; i++) { Rail.DevPoint(i <= 120 ? i / 120.0 : 1 - (i - 120) / 120.0, true); await Task.Delay(16); }
            while (_jumping) await Task.Delay(10);
            var built = Layout.Built.Where(i => i < _tiles.Count).ToList();
            App.Log("timeline-drag", null, $"stopped with {built.Count} tiles, colours only {TileVm.ColoursOnly}, pictures in {built.Count(i => _tiles[i].ThumbOpacity > 0)}");
            await Task.Delay(700);
            FrameWatch.Mark("drag done");
            built = Layout.Built.Where(i => i < _tiles.Count).ToList();
            App.Log("timeline-drag", null, $"0.7 s later {built.Count} tiles, colours only {TileVm.ColoursOnly}, with a picture {built.Count(i => _tiles[i].Item.HasThumb && !_tiles[i].IsWord)}, faded in {built.Count(i => _tiles[i].ThumbOpacity > 0)}");
            return;
        }
        var auto = App.Window!.AutoScroll;
        if (AutoScroll.Under(TileRepeater.TryGetElement(0)) is not { } list) { App.Log("autoscroll", null, "no list under the pointer"); return; }
        auto.Start(list, new(700, 400));
        foreach (var away in new[] { 5, 60, 200, 420, -300 })
        {
            auto.DevPoint(new(700, 400 + away));
            var from = list.VerticalOffset;
            await Task.Delay(700);
            App.Log("autoscroll", null, $"{away} px away: {(list.VerticalOffset - from) / 0.7:0} px a second");
        }
        await Task.Delay(1500);
        auto.Stop();
        var rest = list.VerticalOffset;
        await Task.Delay(300);
        App.Log("autoscroll", null, $"stopped: {list.VerticalOffset == rest}");
    }

    private static TileMode ParseMode(string s) => s switch { "rows" => TileMode.Rows, "contact" => TileMode.Contact, "story" => TileMode.Story, _ => TileMode.Masonry };

    /// <summary>Fills the sidebar's filters without showing the page (the shell builds the Library first, even for another page).</summary>
    public async Task PrimeAsync() { if (!_ready) await RefreshFacetsAsync(); }

    // ------------------------------------------------------------------ loading
    private async Task RefreshFacetsAsync()
    {
        try
        {
            // All at once (they used to run one after another); the source counts come with the view's own refresh.
            var stats = Api.GetStatsAsync(); var roots = Api.GetRootsAsync(); var colors = Api.GetColorsAsync(); var moods = Api.GetMoodsAsync();
            var projects = Api.GetProjectsAsync(); var tags = Api.GetTagsAsync(); var labels = Api.GetLabelsAsync();
            await Task.WhenAll(stats, roots, colors, moods, projects, tags, labels);
            _stats = stats.Result; _roots = roots.Result; LeaveOut.Roots = _roots.Select(r => r.Path).ToList(); WatchRoots(); _colors = colors.Result; _moods = moods.Result;
            App.Window?.SetCount("library", _stats.Total > 0 ? _stats.Total.ToString("N0") : "");
            _projects = projects.Result; _tagList = tags.Result.Tags; _labelList = labels.Result.Labels;
        }
        catch (Exception ex) { FileMind.Core.Diag.Log("Library.panels", ex); }
        RebuildPanels();
    }

    /// <summary>A display preference changed (for example the smallest size shown): the next visit reloads, and so does this one if it is open.</summary>
    public void RefreshAfterPrefs() { _ = ReloadAsync(); _ = RefreshHiddenAsync(); }

    /// <summary>A folder was left out or came back. Someone who is looking into it goes home: it is empty now.</summary>
    internal void RefreshAfterLeaveOut(string? gone)
    {
        if (gone is not null && _q.DirectoryPath is { } here && (here + "\\").StartsWith(gone.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) App.Window?.GoHome();
        else _ = ReloadAsync();
        _ = RefreshFacetsAsync();
    }

    private async Task RefreshHiddenAsync()
    {
        try { _stats = await Api.GetStatsAsync(); RebuildPanels(); UpdateTitle(); }
        catch (Exception ex) { App.Log("hidden", ex, ex.Message); }
    }

    /// <summary>Says how many files are being kept out of sight, so a missing picture is never a mystery. One click shows them for now.</summary>
    private void ShowHiddenNote()
    {
        HiddenNote.Visibility = _stats.Hidden > 0 ? Visibility.Visible : Visibility.Collapsed;
        HiddenNote.Content = _stats.ShowHidden ? $"Showing {_stats.Hidden:N0} hidden files · Hide again" : $"{_stats.Hidden:N0} hidden";
        ToolTipService.SetToolTip(HiddenNote, _stats.ShowHidden ? "Leave them out again" : "You chose to hide these in Filters. Click to show them for now.");
    }

    private async void HiddenNote_Click(object sender, RoutedEventArgs e)
    {
        try { await Api.SetHideRulesAsync(showHidden: !_stats.ShowHidden); RefreshAfterPrefs(); }
        catch (Exception ex) { App.Log("hidden", ex, ex.Message); ShowToast("That didn't work just now."); }
    }

    private async Task ReloadAsync()
    {
        StopScrub();
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        _shownKey = Snapshot().Key;
        // What is on screen stays until its replacement is here, so changing a question or a filter never flashes an empty page.
        _kept = !_fromSnapshot && _tiles.Count > 0;
        if (_kept) _ = DimKeptAsync(_cts.Token);
        _offset = 0;
        _more = true;
        _loading = false;
        _lastChecked = -1;
        _imageHits = [];
        SetFocus(null);
        EmptyCard.Visibility = FirstRun.Visibility = Visibility.Collapsed;
        RebuildPanels();
        _ = RefreshSuggestionsAsync(_cts.Token);
        _ = RefreshTimelineAsync(_cts.Token);
        await LoadMoreAsync(_cts.Token);
    }

    /// <summary>The search model is still loading: names, dates and colours have an answer already. The full one takes its place.</summary>
    private void ShowEarly(SearchResult early)
    {
        ShowUnderstood(early.Understood);
        if (early.Files.Count == 0) return;
        Replace();
        _tiles.AddRange(early.Files.Select(NewTile).ToList());
        Busy.IsActive = false;
        _kept = true; _keptRound++;                           // these stay until the full answer is here, however long it takes
        UpdateTitle();
        Summary.Text = "Matches by name, date and colour. Looking inside the files…";
    }

    private bool _kept;
    private int _keptRound;

    /// <summary>The replacement takes its time (the search model is still loading): the old files step back instead of leaving an empty page.</summary>
    private async Task DimKeptAsync(CancellationToken ct)
    {
        var round = ++_keptRound;
        try { await Task.Delay(300, ct); } catch (OperationCanceledException) { return; }
        if (!_kept || round != _keptRound || ct.IsCancellationRequested) return;
        TileRepeater.Opacity = 0.3;
        TileRepeater.IsHitTestVisible = false;                // they are on their way out: nothing to open by accident
        Busy.IsActive = _loading;
    }

    /// <summary>Takes the earlier tiles away in the same moment the new ones go in.</summary>
    private void Replace()
    {
        if (!_fromSnapshot && !_kept) return;
        _tiles.Clear();
        ShowTiles();
    }

    /// <summary>The new list begins much like the one on screen (the launch pictures and the live library, a file more or less):
    /// the tiles that stay are left alone with their pictures, and only the others are drawn.</summary>
    private bool KeepWhatStays(List<FileItem> items)
    {
        if (_offset != 0 || !_fromSnapshot && !_kept || !IsPlainBrowse || _tiles.Count == 0) return false;
        const int Seen = 40;
        var here = _tiles.Take(Seen).Where(t => !t.HasWhy && !t.Open && !t.Loose).Select(t => t.Item.Id).ToHashSet();
        if (items.Take(Seen).Count(f => here.Contains(f.Id)) < Math.Min(Seen, items.Count) * 0.7) return false;
        var tiles = items.DistinctBy(f => f.Id).Select(NewTile).ToList();
        var first = Math.Min(_tiles.Count, tiles.Count);
        ListSync.Merge(_tiles, tiles.GetRange(0, first), t => t.Item.Id, Differs);
        while (_tiles.Count > first) _tiles.RemoveAt(_tiles.Count - 1);
        foreach (var t in _tiles) (t.AnyChecked, t.Checked, t.Open) = (_sel.Count > 0, _sel.Contains(t.Item.Id), false);
        _tiles.AddRange(tiles.GetRange(first, tiles.Count - first));
        ShowTiles();
        return true;
    }

    private void ShowTiles()
    {
        TileRepeater.Opacity = 1;
        TileRepeater.IsHitTestVisible = true;
        if (_kept && _pendingScroll < 0) _pendingScroll = 0;
        _fromSnapshot = _kept = false;
    }

    // ------------------------------------------------------------------ guide lines around the pointer
    private Guides? _guides;

    internal void TrackGuides(Windows.Foundation.Point at)
    {
        if (!IsLoaded) return;
        if (at.Y < _bandH) { HideGuides(); return; }      // on the toolbar: the tiles are behind it
        _guides ??= new Guides(GuideHost, FindTiles);
        _guides.Move(at);
    }

    internal void HideGuides() => _guides?.Hide();
    internal UIElement GuideLayer => GuideHost;

    private void FindTiles(Windows.Foundation.Rect area, List<GuideBox> into)
    {
        if (_tiles.Count == 0 || TileRepeater.Visibility != Visibility.Visible) return;
        var from = TileRepeater.TransformToVisual(GuideHost).TransformPoint(default);
        foreach (var (i, r) in Layout.Near(new(area.X - from.X, area.Y - from.Y, area.Width, area.Height)))
            if (i < _tiles.Count) into.Add(new(new(r.X + from.X, r.Y + from.Y, r.Width, r.Height), 6, _tiles[i].Item.DimensionsText));
    }

    // ------------------------------------------------------------------ the timeline at the right edge
    private const int FarPage = 4000;
    private Timeline? _timeline;
    private int _jumpTo = -1;
    private bool _jumping;

    /// <summary>The months of this list. Search results and lists in another order have none, and then the ruler is not there.</summary>
    private async Task RefreshTimelineAsync(CancellationToken ct)
    {
        try
        {
            var dated = IsPlainBrowse && _q.Sort == "mtime";
            if (!dated) { _timeline = null; Rail.SetMonths(null); return; }
            var months = await Api.GetTimelineAsync(_q, ct);
            if (ct.IsCancellationRequested) return;
            _timeline = months;
            Rail.SetMonths(months);
            FollowTimeline(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("timeline", ex, ex.Message); _timeline = null; Rail.SetMonths(null); }
    }

    /// <summary>The gallery's full height (with what is not loaded yet guessed from what is) and how much of it fits on screen.</summary>
    private (double Extent, double View) GallerySize()
    {
        var loaded = Layout.Height * (_more && _tiles.Count > 0 ? Math.Max(1, _total / (double)_tiles.Count) : 1);
        return (loaded + TileRepeater.Margin.Bottom, Math.Max(1, TileScroll.ViewportHeight - TileRepeater.Margin.Top));
    }

    private void FollowTimeline(bool moving)
    {
        if (_timeline is null || _tiles.Count == 0) return;
        var (extent, view) = GallerySize();
        Rail.Follow(Layout.IndexAt(Timeline.LineAt(TileScroll.VerticalOffset, extent, view)), moving);
    }

    /// <summary>While the pointer rests on the ruler the rest of the list is fetched ahead, so the click that follows is instant.</summary>
    private async void Rail_Opened()
    {
        var ct = _cts.Token;
        await Task.Delay(120);
        while (Rail.IsOpen && _more && _timeline is not null && !ct.IsCancellationRequested)
        {
            var had = _tiles.Count;
            await LoadMoreAsync(ct, FarPage);
            if (_tiles.Count == had) break;
        }
    }

    /// <summary>Goes to a place in the list. Everything up to it is fetched first, in big pages; while that happens the newest wish wins.</summary>
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(80) };

    /// <summary>The ruler is moving far, or the list flies by: tiny pictures only. Once it rests, the sharp ones of where it stopped fade in.</summary>
    private void ColoursFirst()
    {
        TileVm.ColoursOnly = true;
        _rest.Stop();
        _rest.Start();
    }

    private void PicturesNow()
    {
        _rest.Stop();
        if (!TileVm.ColoursOnly) return;
        TileVm.ColoursOnly = false;
        foreach (var i in Layout.Built.Where(i => i < _tiles.Count).ToList()) _tiles[i].ShowPicture();
        TileRepeater.InvalidateMeasure();        // and the rows just outside the window
    }

    private async void Rail_Jump(int index)
    {
        _jumpTo = index;
        ColoursFirst();
        if (_jumping) return;
        _jumping = true;
        try
        {
            var ct = _cts.Token;
            while (_jumpTo >= 0 && !ct.IsCancellationRequested)
            {
                var want = _jumpTo;
                if (want >= _tiles.Count - PageSize && _more)
                {
                    var had = _tiles.Count;
                    await LoadMoreAsync(ct, Math.Clamp(want + 2 * PageSize - had, PageSize, FarPage));
                    if (want >= _tiles.Count && _more && _tiles.Count > had) continue;
                }
                if (ct.IsCancellationRequested) break;
                if (_jumpTo != want) continue;
                _jumpTo = -1;
                TileScroll.UpdateLayout();
                if (Layout.RectOf(Math.Min(want, _tiles.Count - 1)) is not { } at) break;
                var (extent, view) = GallerySize();
                ScrollTo(Timeline.OffsetFor(at.Y, extent, view));
                await Task.Delay(8);                      // one frame, so a quick drag doesn't queue up jumps nobody sees
            }
        }
        catch (Exception ex) { App.Log("timeline-jump", ex, ex.Message); }
        finally { _jumping = false; _jumpTo = -1; }
    }

    // ------------------------------------------------------------------ suggestions for an open space
    private List<FileItem> _suggested = [];
    private static bool _suggestCollapsed;

    private void HideSuggest()
    {
        _suggested = [];
        SuggestRow.Children.Clear();
        SuggestStrip.Visibility = Visibility.Collapsed;
        UpdateInsets();
    }

    private async Task RefreshSuggestionsAsync(CancellationToken ct)
    {
        var pid = _q.Project;
        if (pid is null || !IsPlainBrowse || _projects.FirstOrDefault(p => p.Id == pid)?.Smart == true) { HideSuggest(); return; }
        try
        {
            var list = await Api.GetSpaceSuggestionsAsync(pid.Value, 12, ct);
            if (ct.IsCancellationRequested || _q.Project != pid) return;
            _suggested = list;
            BuildSuggest();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("suggest", ex, ex.Message); if (!ct.IsCancellationRequested) HideSuggest(); }
    }

    private void BuildSuggest()
    {
        SuggestRow.Children.Clear();
        if (_suggested.Count == 0) { HideSuggest(); return; }
        SuggestCount.Text = _suggested.Count.ToString("N0");
        SuggestTitle.Text = _projects.FirstOrDefault(p => p.Id == _q.Project) is { Person: true } who ? $"Is this {who.Name} too?" : "Suggested for this space";
        foreach (var f in _suggested) SuggestRow.Children.Add(SuggestTile(f));
        SuggestScroll.Visibility = SuggestAllBtn.Visibility = _suggestCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SuggestChevron.Kind = _suggestCollapsed ? "chevdown" : "chevup";
        SuggestStrip.Visibility = Visibility.Visible;
        UpdateInsets();
    }

    private FrameworkElement SuggestTile(FileItem f)
    {
        const double S = 78;
        var g = new Grid { Width = S, Height = S, CornerRadius = new CornerRadius(6), Background = Ui.Brush("GlassFillStrongBrush") };
        if (f.HasThumb) g.Children.Add(new Image { Source = new BitmapImage { DecodePixelHeight = 160, UriSource = TileVm.PreviewUri(f, Api) }, Stretch = Stretch.UniformToFill });
        else g.Children.Add(new LineIcon { Kind = f.Kind switch { "audio" => "music", "video" => "video", _ => "file" }, Size = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 });
        g.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Height = 34, VerticalAlignment = VerticalAlignment.Bottom, Fill = Ui.Brush("TileScrimBrush"), IsHitTestVisible = false });
        Button Round(string icon, Brush? bg, string tip, HorizontalAlignment h)
        {
            var b = new Button { Width = 24, Height = 24, Padding = new Thickness(0), CornerRadius = new CornerRadius(12), Background = bg ?? new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)),
                BorderThickness = new Thickness(0), HorizontalAlignment = h, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(5),
                Content = new LineIcon { Kind = icon, Size = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) } };
            ToolTipService.SetToolTip(b, tip);
            AutomationProperties.SetName(b, tip);
            return b;
        }
        var yes = Round("check", Ui.Brush("AccentBrush"), "Add to this space", HorizontalAlignment.Left);
        var no = Round("close", null, "Not this one", HorizontalAlignment.Right);
        yes.Click += async (_, _) => await AcceptSuggestionsAsync(f.Takes ?? [f.Id]);
        no.Click += async (_, _) => await DismissSuggestionAsync(f.Takes ?? [f.Id]);
        g.Children.Add(yes); g.Children.Add(no);
        if (f.Takes is { Count: > 1 } takes)
            g.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4), Padding = new Thickness(5, 0, 5, 0), CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)), IsHitTestVisible = false, Child = new TextBlock { Text = takes.Count.ToString("N0"), FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
            });
        ToolTipService.SetToolTip(g, f.Takes is { Count: > 1 } all ? $"{f.Name} and {all.Count - 1:N0} more that look{(all.Count == 2 ? "s" : "")} the same" : f.Name);
        return g;
    }

    private async Task AcceptSuggestionsAsync(IReadOnlyList<int> ids)
    {
        if (_q.Project is not { } pid || ids.Count == 0) return;
        try
        {
            await Api.AddToProjectAsync(pid, ids);
            await RefreshFacetsAsync();
            await ReloadAsync();          // the tiles and the suggestions both refresh
        }
        catch (Exception ex) { App.Log("suggest-add", ex, ex.Message); ShowToast("Couldn't add that."); }
    }

    private async Task DismissSuggestionAsync(IReadOnlyList<int> ids)
    {
        if (_q.Project is not { } pid) return;
        try
        {
            await Api.DismissSuggestionsAsync(pid, ids);
            await RefreshSuggestionsAsync(_cts.Token);      // a new one takes its place if there is another good match
        }
        catch (Exception ex) { App.Log("suggest-dismiss", ex, ex.Message); ShowToast("Couldn't do that."); }
    }

    private async void SuggestAll_Click(object sender, RoutedEventArgs e) => await AcceptSuggestionsAsync(_suggested.SelectMany(f => f.Takes ?? [f.Id]).ToList());

    private void SuggestToggle_Click(object sender, RoutedEventArgs e) { _suggestCollapsed = !_suggestCollapsed; BuildSuggest(); }

    private Task _load = Task.CompletedTask;

    /// <summary>Fetches the next tiles. While a page is on its way this waits for that one instead of asking twice.</summary>
    private Task LoadMoreAsync(CancellationToken ct, int take = PageSize)
    {
        if (_loading) return _load;
        return !_more || ct.IsCancellationRequested ? Task.CompletedTask : _load = LoadPageAsync(ct, take);
    }

    private async Task LoadPageAsync(CancellationToken ct, int take)
    {
        _loading = true;
        Busy.IsActive = _tiles.Count == 0;
        try
        {
            List<FileItem> items;
            List<UnderstoodChip>? understood = null;
            if (_imagePath is not null)
            {
                items = await Api.SearchByImageAsync(_imagePath, _q, RefineWords(), null, ct);
                ct.ThrowIfCancellationRequested();
                _more = false;
            }
            else if (_similarTo > 0)
            {
                items = await Api.SimilarAsync(_similarTo, _q, 200, RefineWords(), null, ct: ct);
                ct.ThrowIfCancellationRequested();
                _more = false;
            }
            else if (_tags.Count > 0)
            {
                var found = _offset > 0 ? await Api.SearchWithChipsAsync(_tags.Select(t => t.Query), _q, PageSize, _offset, ct)
                    : await Api.SearchWithChipsAsync(_tags.Select(t => t.Query), _q, PageSize, early => { if (!ct.IsCancellationRequested) ShowEarly(early); }, ct);
                ct.ThrowIfCancellationRequested();
                (items, understood) = (found.Files, found.Understood);
                _more = items.Count == PageSize;
            }
            else
            {
                var page = await Api.GetFilesAsync(_q, take, _offset, ct);
                ct.ThrowIfCancellationRequested();
                items = page.Files;
                _total = page.Total; _every = page.Every ?? page.Total;
                _more = _offset + items.Count < page.Total;
            }
            if (ct.IsCancellationRequested) return;
            if (!KeepWhatStays(items))
            {
                Replace();
                // The list can have moved by a file or two since the last page was read; nothing is shown twice.
                var shown = _tiles.Select(t => t.Item.Id).ToHashSet();
                _tiles.AddRange(items.Where(item => shown.Add(item.Id)).Select(NewTile).ToList());
            }
            if (_offset == 0) { SaveSnapshot(items); ShowUnderstood(understood); }
            if (_offset == 0 && !IsPlainBrowse) _ = FillRefineAsync();
            _offset += items.Count;
            UpdateTitle();
            ShowEmptyIfNeeded();
            if (_offset == items.Count) BootClock.Done(items.Count > 0 ? "tiles" : "empty");
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            _more = false;
            Replace();
            ShowEmpty(e is EngineException ? "That didn't work" : "Can't reach the engine", e.Message, false);
        }
        finally
        {
            if (!ct.IsCancellationRequested) { _loading = false; Busy.IsActive = false; RestoreScroll(); }
        }
    }

    private TileVm NewTile(FileItem item) =>
        new(item, Api) { AnyChecked = _sel.Count > 0, AlwaysName = Layout.Mode == TileMode.Story || Settings.ShowNames, Checked = _sel.Contains(item.Id) };

    private static bool Differs(TileVm was, TileVm now) => was.Item.Mtime != now.Item.Mtime || was.Item.Size != now.Item.Size || was.Item.ThumbFile != now.Item.ThumbFile
        || was.Item.Label != now.Item.Label || was.Item.IsFavourite != now.Item.IsFavourite || was.HasWhy || now.HasWhy || was.Item.Path != now.Item.Path || (was.Item.Takes?.Count ?? 0) != (now.Item.Takes?.Count ?? 0) || was.Loose != now.Loose;

    private bool _behind;

    /// <summary>Brings the grid up to date without clearing it: files that stay keep their tile and their picture.</summary>
    private async Task RefreshQuietlyAsync()
    {
        if (!IsPlainBrowse) return;
        if (_loading || _fromSnapshot || _kept || _tiles.Count == 0) { await ReloadAsync(); return; }
        // Further down the page nothing moves under the pointer; what is new is added on the way back up.
        if (TileScroll.VerticalOffset > TileScroll.ViewportHeight) { _behind = true; return; }
        _behind = false;
        var ct = _cts.Token;
        try
        {
            var page = await Api.GetFilesAsync(_q, PageSize, 0, ct);
            if (ct.IsCancellationRequested || _loading) return;
            ListSync.Merge(_tiles, TilesFor(page.Files), t => t.Item.Id, Differs);
            _offset = Counted; _total = page.Total; _every = page.Every ?? page.Total; _more = _offset < _total;
            _ = RefreshTimelineAsync(ct);
            SaveSnapshot(page.Files);
            UpdateTitle();
            ShowEmptyIfNeeded();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("quiet-refresh", ex, ex.Message); }
    }

    private void TileScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_behind && TileScroll.VerticalOffset < 40) _ = RefreshQuietlyAsync();
        FollowTimeline(true);
        _guides?.Pause();
        if (!_more || _loading) return;
        if (TileScroll.ExtentHeight - TileScroll.VerticalOffset - TileScroll.ViewportHeight < 1500)
            _ = LoadMoreAsync(_cts.Token);
    }

    /// <summary>With a reference picture, file or sound active, the words typed are not a separate search: they refine it.</summary>
    private string RefineWords() => _imagePath is null && _similarTo <= 0 ? "" : string.Join(" ", _tags.Select(t => t.Query).Where(q => !q.StartsWith("voice:")));

    private string RefineSuffix() => RefineWords().Length > 0 ? " + " + string.Join(" + ", _tags.Select(t => $"“{t.Label}”")) : "";

    private void UpdateTitle()
    {
        ShowHiddenNote();
        if (_imagePath is not null) { SetPageTitle("Looks (or sounds) like your file"); Summary.Text = $"{_tiles.Count:N0} closest matches" + RefineSuffix(); return; }
        if (_similarTo > 0) { SetPageTitle("Similar files"); Summary.Text = $"More like “{_similarName}”" + RefineSuffix(); return; }
        if (_tags.Count > 0) { SetPageTitle("Results"); Summary.Text = _tiles.Count > 0 ? "Best matches first" : ""; return; }
        string title = _title;
        if (title.Length == 0)
        {
            if (_q.Project is { } pid) title = _projects.FirstOrDefault(p => p.Id == pid)?.Name ?? "Space";
            else if (_q.DirectoryPath is { } dir) title = Path.GetFileName(dir) is { Length: > 0 } leaf ? leaf : dir;
            else if (_q.Root is { } rid) title = Path.GetFileName(_roots.FirstOrDefault(r => r.Id == rid)?.Path.TrimEnd('\\', '/') ?? "") is { Length: > 0 } n ? n : "Folder";
            else if (_q.Unassigned) title = "Unsorted";
            else if (_q.Source is { } s) title = _sources.FirstOrDefault(x => x.Key == s)?.Label ?? "Source";
            else title = "Library";
        }
        SetPageTitle(title);
        if (_q.IsNarrowed) Summary.Text = $"{Math.Max(_every, _total):N0} files";
        else
        {
            var parts = new List<string>();
            void Add(string key, string word) { if (_stats.Kinds.TryGetValue(key, out var n) && n > 0) parts.Add($"{n:N0} {word}"); }
            Add("image", "photos"); Add("video", "videos"); Add("audio", "sounds");
            Summary.Text = parts.Count > 0 ? string.Join(" · ", parts) : "Nothing here yet";
        }
    }

    private string _pageTitle = "Library";

    private void SetPageTitle(string title) { _pageTitle = title; PushTitle(); }

    /// <summary>The title lives in the shell's top bar; it is only written there while the Library is the page on screen.</summary>
    private void PushTitle()
    {
        PageTitle.Text = _pageTitle;
        if (!IsLoaded || App.Window is not { } w) return;
        PageTitle.Text = _pageTitle;
        w.SyncNav();
    }

    private void ShowEmptyIfNeeded()
    {
        if (_tiles.Count > 0) { EmptyCard.Visibility = FirstRun.Visibility = Visibility.Collapsed; return; }
        if (_roots.Count == 0) ShowEmpty("Add a folder to begin", "Choose a folder of photos, videos or sounds. File Mind reads it on this PC and nothing is uploaded.", true);
        else if (_wasIndexing) ShowEmpty("Reading your files…", "Files appear here as soon as they have been read.", false);
        else if (_tags.Count > 0 || _similarTo > 0 || _imagePath is not null) ShowEmpty("Nothing matched", "Try describing it differently, or loosen a filter.", false);
        else ShowEmpty("No files like that yet", "Clear a filter, or add another folder.", false);
    }

    private void ShowEmpty(string title, string body, bool offerAdd)
    {
        if (offerAdd) { ShowFirstRun(); return; }
        FirstRun.Visibility = Visibility.Collapsed;
        EmptyTitle.Text = title;
        EmptyBody.Text = body;
        EmptyAction.Visibility = Visibility.Collapsed;
        EmptyCard.Visibility = Visibility.Visible;
    }

    public void DevFirstRun() { TileRepeater.Visibility = Visibility.Collapsed; ShowFirstRun(); }

    private void ShowFirstRun()
    {
        EmptyCard.Visibility = Visibility.Collapsed;
        FirstRun.Children.Clear();
        FirstRun.Children.Add(Hero.Backdrop(false));
        var column = new StackPanel { Spacing = 14, MaxWidth = 430, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(22, 60, 22, 26) };
        column.Children.Add(Hero.Mark(62));
        column.Children.Add(new TextBlock { Text = "Add a folder to begin", FontSize = 26,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextAlignment = TextAlignment.Center });
        column.Children.Add(new TextBlock { Text = "File Mind reads it on this PC, with everything inside it. Nothing is uploaded.",
            Style = Ui.Style("SecondaryText"), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var go = new Button { Style = Ui.Style("GlassAccentButton"), Content = "Choose a folder", Height = 38, Padding = new Thickness(24, 0, 24, 0),
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        go.Click += AddFolder_Click;
        column.Children.Add(go);
        var tour = new HyperlinkButton { Content = "Show the welcome tour", HorizontalAlignment = HorizontalAlignment.Center };
        tour.Click += async (_, _) => { if (App.Window is { } w) await w.ShowTourAsync(); };
        column.Children.Add(tour);
        FirstRun.Children.Add(column);
        FirstRun.Visibility = Visibility.Visible;
    }

    /// <summary>A short message from outside the page (for example, an update is ready).</summary>
    public void Notice(string text) => DispatcherQueue.TryEnqueue(() => ShowToast(text));

    private void ShowToast(string text)
    {
        Toast.Message = text;
        Toast.IsOpen = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ------------------------------------------------------------------ indexing status
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
    private bool _checkMissing = true, _polling;
    private long _removed;
    private long _retryWatch;

    private void WatchRoots()
    {
        var paths = _roots.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in _watchers.Keys.Where(p => !paths.Contains(p)).ToList())
        {
            _watchers[path].Dispose();
            _watchers.Remove(path);
        }
        var queue = DispatcherQueue;
        foreach (var path in paths)
        {
            if (_watchers.ContainsKey(path)) continue;
            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(path)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    IncludeSubdirectories = true,
                    // A busy tree (a build, a big copy) overruns the default 8 KB and the watcher gives up.
                    InternalBufferSize = 64 * 1024,
                };
                void Added(object sender, FileSystemEventArgs args) => queue.TryEnqueue(() =>
                {
                    // Files arrive in bursts (a camera import, a download). Wait for the folder to go
                    // quiet, then read it again, so new files show up without restarting the app.
                    if (!MediaExt.Contains(Path.GetExtension(args.FullPath))) return;
                    _newIn.Add(path);
                    _newFilesAt = Environment.TickCount64;
                });
                watcher.Created += Added;
                watcher.Renamed += Added;
                watcher.Deleted += (_, args) => Went(args.FullPath);
                watcher.Renamed += (_, args) => Went(args.OldFullPath);
                watcher.Error += (_, _) => queue.TryEnqueue(() =>
                {
                    _checkMissing = true;
                    if (_watchers.TryGetValue(path, out var failed) && failed == watcher)
                    {
                        _watchers.Remove(path);
                        failed.Dispose();
                    }
                });
                watcher.EnableRaisingEvents = true;
                _watchers[path] = watcher;
                _checkMissing = true;
            }
            catch (Exception ex)
            {
                watcher?.Dispose();
                Diag.Log("Library.watch", ex);
            }
        }
    }

    // ---- files that went away: their tiles go at once, and the index forgets them a moment later ----
    private readonly HashSet<string> _gone = new(StringComparer.OrdinalIgnoreCase);      // filled on the watchers' own threads: lock it
    private readonly HashSet<string> _forget = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _hidden = [];
    private readonly DispatcherTimer _goneTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    // Some apps save by deleting the old file and writing it again. Forgetting it straight away would lose its labels and tags.
    private readonly DispatcherTimer _forgetTimer = new() { Interval = TimeSpan.FromSeconds(3) };

    private void Went(string path)
    {
        // A file of a kind that is never indexed: a build or a browser deletes these all day. (A folder has no such ending.)
        var ext = Path.GetExtension(path);
        if (ext.Length is > 1 and < 7 && !MediaExt.Contains(ext) && ext.Skip(1).Any(char.IsLetter) && ext.Skip(1).All(char.IsLetterOrDigit)) return;
        bool first;
        lock (_gone) { first = _gone.Count == 0; _gone.Add(path); }
        // Not TryEnqueue(_goneTimer.Start): Windows would take the timer itself for the callback, and that ends the app.
        if (first) DispatcherQueue.TryEnqueue(() => _goneTimer.Start());
    }

    private async Task HideGoneAsync()
    {
        _goneTimer.Stop();
        HashSet<string> gone;
        lock (_gone) { gone = new(_gone, StringComparer.OrdinalIgnoreCase); _gone.Clear(); }
        if (gone.Count == 0) return;
        _forget.UnionWith(gone);
        _forgetTimer.Stop(); _forgetTimer.Start();
        bool Inside(string file)
        {
            for (var p = file; p is not null; p = Path.GetDirectoryName(p)) if (gone.Contains(p)) return true;
            return false;
        }
        var there = _tiles.Where(t => t.Item.Seq is null).Select(t => (t.Item.Id, t.Item.Path)).ToList();
        var ids = await Task.Run(() => there.Where(t => Inside(t.Path) && !File.Exists(t.Path)).Select(t => t.Id).ToHashSet());
        if (ids.Count == 0) return;
        _hidden.UnionWith(ids);
        TakeTiles(ids);
    }

    private async Task ForgetGoneAsync()
    {
        _forgetTimer.Stop();
        if (_forget.Count == 0 || AppRuntime.Current.Api is null) return;
        if (_forget.Count > 4000) { _forget.Clear(); _hidden.Clear(); _checkMissing = true; return; }      // that many at once: looking at everything is quicker
        var paths = _forget.ToList();
        _forget.Clear();
        try
        {
            var r = await Api.ReconcileAsync(paths);
            if (r.Busy) { _forget.UnionWith(paths); _forgetTimer.Start(); return; }
            await TakeAsync(r);
            var back = _hidden.Except(r.Ids).Any();      // written again in the meantime
            _hidden.Clear();
            if (back) await RefreshQuietlyAsync();
        }
        catch (Exception ex) { App.Log("forget", ex, ex.Message); _hidden.Clear(); _checkMissing = true; }
    }

    /// <summary>These files have left the index. Only their tiles go: the place in the list and the other pictures stay as they are.</summary>
    public async Task TakeAsync(Reconciled r)
    {
        if (_removed == r.Since) _removed = r.Epoch;      // dealt with here, so the next status check doesn't refresh the page for it
        if (r.Ids.Count == 0) return;
        TakeTiles(r.Ids.ToHashSet());
        if (!_ready) return;
        await RefreshFacetsAsync();
        if (_tiles.Count > 0 && !_fromSnapshot && IsPlainBrowse && !_q.IsNarrowed) SaveSnapshot(_tiles.Where(t => !t.Loose).Take(LibrarySnapshot.MaxItems).Select(t => t.Item).ToList());
        else
        {
            var paths = AppRuntime.Current.Paths;
            _snapshotWrite = _snapshotWrite.ContinueWith(_ => LibrarySnapshot.Invalidate(paths), TaskScheduler.Default);
        }
        UpdateTitle();
    }

    /// <summary>Something was taken back: the tiles that are here change in place, so the page neither jumps nor flashes.</summary>
    public async Task AfterUndoAsync(UndoStep step)
    {
        if (!_ready) return;
        var ct = _cts.Token;
        try
        {
            if (step.Marks)
            {
                var here = _tiles.Where(t => step.Ids.Contains(t.Item.Id)).ToDictionary(t => t.Item.Id);
                foreach (var some in here.Keys.Chunk(500))
                    foreach (var f in (await Api.ResolveAsync(some)).Files)
                        if (here.GetValueOrDefault(f.Id) is { } tile) { tile.Item.Tags.Clear(); tile.Item.Tags.AddRange(f.Tags); tile.SetLabel(f.Label); tile.MarksChanged(); }
                _labelList = (await Api.GetLabelsAsync()).Labels; _tagList = (await Api.GetTagsAsync()).Tags;
                BuildLabelChips(); SyncFavButton();
                if (_q.Label is null && _q.Sort != "label" && _q.Tag is null) return;
            }
            else await RefreshFacetsAsync();
            var asked = _tags.Count > 0 || _similarTo > 0 || _imagePath is not null;
            if (!IsLoaded) { _shownKey = ""; return; }                                              // shown anew on the way back
            if (asked || _loading || _kept || _fromSnapshot || _tiles.Count > FarPage) { _pendingScroll = ScrollOffset; await ReloadAsync(); return; }
            var page = await Api.GetFilesAsync(_q, Math.Max(PageSize, Counted + step.Ids.Count), 0, ct);
            if (ct.IsCancellationRequested || _loading) return;
            ListSync.Merge(_tiles, TilesFor(page.Files), t => t.Item.Id, Differs);
            _offset = Counted; _total = page.Total; _every = page.Every ?? page.Total; _more = _offset < _total;
            _ = RefreshTimelineAsync(ct);
            UpdateTitle();
            ShowEmptyIfNeeded();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("after-undo", ex, ex.Message); }
    }

    private void TakeTiles(HashSet<int> ids)
    {
        if (_focused is { } focused && ids.Contains(focused.Item.Id)) SetFocus(null);
        if (_hovered is { } hovered && ids.Contains(hovered.Item.Id)) StopScrub();
        var picked = _sel.Count;
        _sel.ExceptWith(ids);
        var files = _tiles.Where(t => !t.Loose).Sum(t => t.Item.Takes?.Count(ids.Contains) ?? (ids.Contains(t.Item.Id) ? 1 : 0));
        _every = Math.Max(0, _every - files);
        var stay = LetTakesGo(ids) + _tiles.Count(t => t.Loose && ids.Contains(t.Item.Id));       // tiles that go without a place in the list going
        var taken = ListSync.Remove(_tiles, ids, t => t.Item.Id) - stay;
        if (picked != _sel.Count) AfterSelectionChange();
        if (files == 0) return;
        _lastChecked = -1;
        _offset = Math.Max(0, _offset - taken);
        _total = Math.Max(0, _total - taken);
        UpdateTitle();
        if (_ready) _ = RefreshTimelineAsync(_cts.Token);
        if (_tiles.Count == 0 && _more) _ = LoadMoreAsync(_cts.Token);
        else ShowEmptyIfNeeded();
    }

    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            if (_watchers.Count < _roots.Count && Environment.TickCount64 >= _retryWatch)
            {
                _retryWatch = Environment.TickCount64 + 30000;
                WatchRoots();
            }
            if (_checkMissing && _roots.Count > 0 && !_wasIndexing)
            {
                _checkMissing = false;
                try
                {
                    var r = await Api.ReconcileAsync();
                    if (r.Busy) _checkMissing = true;
                    else await TakeAsync(r);
                }
                catch { _checkMissing = true; throw; }
            }
            var s = await Api.GetStatusAsync();
            if (!IsLoaded) return;
            if (_removed != s.Removed && !s.Running)
            {
                // Something was removed elsewhere (a folder taken out in Settings): which files is not known here.
                _removed = s.Removed;
                ClearSelection();
                var paths = AppRuntime.Current.Paths;
                _snapshotWrite = _snapshotWrite.ContinueWith(_ => LibrarySnapshot.Invalidate(paths), TaskScheduler.Default);
                await RefreshFacetsAsync();
                _shownKey = "";
                if (!IsLoaded) return;
                _pendingScroll = ScrollOffset;
                await ReloadAsync();
                _wasIndexing = s.Running;
            }
            _timer.Interval = s.Running ? PollBusy : PollIdle;
            if (_newFilesAt > 0 && !s.Running && Environment.TickCount64 - _newFilesAt > 4000)
            {
                _newFilesAt = 0;
                var folders = _roots.Where(r => _newIn.Contains(r.Path)).ToList();
                _newIn.Clear();
                foreach (var root in folders)
                {
                    try { await Api.ReindexAsync(root.Id); }
                    catch (Exception ex) { App.Log("watch-reindex", ex, ex.Message); }
                }
            }
            IndexStrip.Visibility = s.Running ? Visibility.Visible : Visibility.Collapsed;
            if (s.Running)
            {
                IndexText.Text = s.Phase == "paused" ? s.Message : s.Total > 0 ? $"Reading {s.Done:N0} of {s.Total:N0}" : "Looking for files…";
                IndexBar.IsIndeterminate = s.Total <= 0;
                if (s.Total > 0) IndexBar.Value = Math.Clamp((double)s.Done / s.Total, 0, 1);
                if (_tiles.Count == 0 && s.Done > 0 && IsPlainBrowse) await ReloadAsync();
            }
            else if (_wasIndexing)
            {
                await RefreshFacetsAsync();
                await RefreshQuietlyAsync();
            }
            _wasIndexing = s.Running;
        }
        catch (Exception ex) { FileMind.Core.Diag.Log("Library.indexing-poll", ex); }
        finally { _polling = false; }
    }

    private bool IsPlainBrowse => _tags.Count == 0 && _similarTo == 0 && _imagePath is null;

    private async void PauseIndex_Click(object sender, RoutedEventArgs e)
    {
        try { await Api.StopIndexingAsync(); ShowToast("Paused. Reading resumes next time you add or re-read a folder."); } catch (Exception ex) { ShowToast(ex.Message); }
    }

    // ------------------------------------------------------------------ navigation (back / forward)
    private LibraryState Snapshot() => new(_q.Clone(), [.. _tags], _similarTo, _similarName, _imagePath, _title);

    private void Restore(LibraryState s)
    {
        _q = s.Q.Clone(); _tags = [.. s.Tags]; _similarTo = s.Similar; _similarName = s.SimilarName; _imagePath = s.ImagePath; _title = s.Title;
        ShowQuery();
        SyncDetailFields();
    }

    /// <summary>Every change of the Library view becomes a place in the app's history.</summary>
    private async Task GoAsync(Action change)
    {
        change();
        if (_tags.Count == 0) _q.ClearSoft();
        _q.KeepTakenBack(_tags.Select(t => t.Query));
        if (App.Window is { } window) window.GoLibrary(Snapshot());
        else await ReloadAsync();
    }

    // ------------------------------------------------------------------ search
    private async void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && _historyList != null) { CloseHistory(); e.Handled = true; return; }
        if (e.Key == VirtualKey.Down && _historyList == null) { e.Handled = true; await HistoryAsync(); return; }
        CloseHistory();
        var text = SearchBox.Text.Trim();
        if (e.Key == VirtualKey.Enter && text.Length > 0)
        {
            e.Handled = true;
            if (_tags.Count == 1 && text == _tags[0].Label) return;          // that is what is on screen
            await ApplySmartAsync(text);
        }
        else if (e.Key is VirtualKey.Back or VirtualKey.Enter && text.Length == 0 && _tags.Count > 0)
        {
            await GoAsync(() => _tags.Clear());
        }
        else if (e.Key == VirtualKey.Escape && (_tags.Count > 0 || _similarTo > 0 || _imagePath is not null))
        {
            await ClearQueryAsync();
        }
        else if (e.Key == VirtualKey.Escape) SearchBox.Text = "";
    }

    private async Task ClearQueryAsync()
    {
        SearchBox.Text = _boxQuery = "";
        if (_tags.Count > 0 || _similarTo > 0 || _imagePath is not null) await GoAsync(() => { _tags.Clear(); _similarTo = 0; _imagePath = null; });
    }

    private async void SearchClear_Click(object sender, RoutedEventArgs e)
    {
        await ClearQueryAsync();
        SearchBox.Focus(FocusState.Programmatic);
    }

    /// <summary>The search that is on, as the text of the box: a new one takes its place. What someone is typing is left alone.</summary>
    private void ShowQuery()
    {
        var now = _tags.Count == 1 ? _tags[0].Label : "";
        if (now == _boxQuery) return;
        SearchBox.Text = _boxQuery = now;
        SearchBox.SelectionStart = now.Length;
    }
    private string _boxQuery = "";

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchClear.Visibility = SearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SearchBox_Focus(object sender, RoutedEventArgs e)
    {
        var on = SearchBox.FocusState != FocusState.Unfocused;
        SearchPill.BorderBrush = Ui.Brush(on ? "AccentBrush" : "FieldBorderBrush");
    }

    /// <summary>Screenshot helper only: the first photo as a reference, with words added.</summary>
    public async Task DevReferenceAsync()
    {
        var first = _tiles.FirstOrDefault(t => t.Item.Kind == "image") ?? _tiles.FirstOrDefault();
        if (first is null) return;
        await GoAsync(() => { _similarTo = first.Item.Id; _similarName = first.Name; _tags = [("at night", "at night")]; _title = ""; });
    }

    private bool _listening;

    private void UpdateHint() => SearchHint.Text = _listening ? "Listening… say what you are looking for"
        : _imagePath is not null || _similarTo > 0 ? "Add words to refine…" : "Search your files…";

    /// <summary>The reference as a small chip at the left of the pill: its thumbnail, and × to drop it.</summary>
    private FrameworkElement? ReferenceChip()
    {
        if (_imagePath is null && _similarTo <= 0) return null;
        FrameworkElement thumb;
        try
        {
            string[] pics = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".avif"];
            if (_similarTo > 0) thumb = new Image { Source = new BitmapImage(Api.ThumbUri(_similarTo)) { DecodePixelHeight = 44 }, Stretch = Stretch.UniformToFill };
            else if (pics.Contains(Path.GetExtension(_imagePath!).ToLowerInvariant())) thumb = new Image { Source = new BitmapImage(new Uri(_imagePath!)) { DecodePixelHeight = 44 }, Stretch = Stretch.UniformToFill };
            else thumb = new LineIcon { Kind = "sound", Size = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        catch (Exception) { thumb = new LineIcon { Kind = "search", Size = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; }
        var box = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(4), Child = thumb, Background = Ui.Brush("GlassFillStrongBrush"), VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(box);
        row.Children.Add(new LineIcon { Kind = "close", Size = 10, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = row, Style = Ui.Style("GlassButton"), Padding = new Thickness(3, 2, 8, 2), CornerRadius = new CornerRadius(7), Background = Ui.Brush("AccentTintBrush"), Height = 28 };
        ToolTipService.SetToolTip(b, "Remove the reference picture");
        AutomationProperties.SetName(b, "Remove the reference picture");
        b.Click += async (_, _) => await GoAsync(() => { _similarTo = 0; _imagePath = null; });
        return b;
    }

    private void RebuildTags()
    {
        QueryTags.Children.Clear();
        if (ReferenceChip() is { } refChip) QueryTags.Children.Add(refChip);
        UpdateHint();
        ShowQuery();
        for (var i = 0; i < _tags.Count && _tags.Count > 1; i++)       // only spaces saved earlier hold several
        {
            var index = i;
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            label.Children.Add(new TextBlock { Text = _tags[i].Label, FontSize = 12, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis });
            label.Children.Add(new LineIcon { Kind = "close", Size = 11 });
            var b = new Button { Content = label, Style = Ui.Style("GlassButton"), Padding = new Thickness(10, 3, 10, 3), CornerRadius = new CornerRadius(5), Background = Ui.Brush("AccentTintBrush") };
            Ui.Name(b, "Remove ");
            b.Click += async (_, _) => await GoAsync(() => _tags.RemoveAt(index));
            QueryTags.Children.Add(b);
        }
        // Soft hints ("Around March") only rank text results, so they belong to a text search; they look quieter than a filter: an outline, no fill.
        if (_tags.Count == 0 && _q.Soft is not null) _q.ClearSoft();
        foreach (var soft in _q.SoftChips)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            label.Children.Add(new TextBlock { Text = soft, FontSize = 12, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
            label.Children.Add(new LineIcon { Kind = "close", Size = 10, Foreground = Ui.Brush("GlassTextTertiaryBrush") });
            var b = new Button { Content = label, Style = Ui.Style("GlassButton"), Padding = new Thickness(10, 3, 10, 3), CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            Ui.Name(b);
            ToolTipService.SetToolTip(b, "A hint: matches that fit rank higher, nothing is left out. Click to remove.");
            AutomationProperties.SetName(b, soft + ", a hint. Remove");
            b.Click += async (_, _) => await GoAsync(() => _q.ClearSoft());
            QueryTags.Children.Add(b);
        }
    }

    /// <summary>Lets Discover jump straight to a search box ready for typing.</summary>
    public void FocusSearch() => SearchBox.Focus(FocusState.Programmatic);

    public async void ImageSearch_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".heif", ".avif", ".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v", ".mp3", ".wav", ".m4a", ".flac", ".ogg" }) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        await GoAsync(() => { _imagePath = file.Path; _tags.Clear(); _similarTo = 0; _title = ""; });
    }


    // ------------------------------------------------------------------ voice, and dropping files in
    private readonly SpeechInput _speech = new();
    private bool _voiceCancelled;
    private int _thoughts;

    /// <summary>Tap to talk (or Alt+V). The words appear as you speak and every pause searches. What is said after that is a new
    /// search. It ends when it stays quiet for a few seconds, on another tap, on Esc, or with "that's it".</summary>
    public async void ToggleVoice()
    {
        if (_listening) { _speech.Stop(); return; }
        _listening = true; _voiceCancelled = false; _thoughts = 0;
        VoiceIcon.Foreground = Ui.Brush("AccentFillBrush");
        SearchBox.Text = "";
        Anim.Voice(VoiceGlow, 0);
        Ui.Tip(VoiceBtn, "Listening… tap to finish");
        UpdateHint();
        void Heard(string stable, string tentative) => DispatcherQueue.TryEnqueue(() => { if (_listening && (stable + " " + tentative).Trim() is { Length: > 0 } words) SearchBox.Text = words; });
        void Loud(double level) => DispatcherQueue.TryEnqueue(() => { if (_listening) Anim.Voice(VoiceGlow, level); });
        void Thought(SpeechResult r) => DispatcherQueue.TryEnqueue(async () => { if (_listening && !_voiceCancelled) await TakeThoughtAsync(r); });
        _speech.Partial += Heard; _speech.Level += Loud; _speech.Thought += Thought;
        SpeechResult? result = null;
        try { result = await _speech.ListenAsync(keep: true); }
        catch (SpeechException ex) { await VoiceProblemAsync(ex); }
        catch (Exception ex) { App.Log("voice", ex, ex.Message); ShowToast("Voice search didn't work this time."); }
        finally
        {
            _speech.Partial -= Heard; _speech.Level -= Loud; _speech.Thought -= Thought;
            _listening = false;
            VoiceIcon.ResetColor(); Anim.Voice(VoiceGlow, null);
            Ui.Tip(VoiceBtn, "Search by voice (Alt+V)");
            UpdateHint();
        }
        SearchBox.Text = _boxQuery;
        if (result is null || _voiceCancelled || !IsLoaded) return;
        if (result.Text.Trim(' ', '.').Length > 0) await TakeThoughtAsync(result);
        else if (_thoughts == 0) ShowToast("Didn't catch that. Try again (Alt+V).");
    }

    /// <summary>Development aid: thoughts as if they had been spoken, three seconds apart.</summary>
    public async Task DevSayAsync(string[] thoughts)
    {
        foreach (var said in thoughts)
        {
            FrameWatch.Mark("said " + said);
            if (said == "yes") { App.Window?.DevAccept(); await Task.Delay(3000); continue; }
            await TakeThoughtAsync(new SpeechResult(said, await Api.UnderstandAsync(said)));
            await Task.Delay(3000);
        }
    }

    /// <summary>One finished sentence: a new search, or something said to File Mind ("start over").</summary>
    private async Task TakeThoughtAsync(SpeechResult thought)
    {
        var said = thought.Text.Trim().TrimEnd('.', ' ');
        if (said.Length == 0 || !IsLoaded) return;
        _thoughts++;
        SearchBox.Text = _boxQuery;
        UpdateHint();
        switch (thought.Understood?.Command)
        {
            case "clear": await ClearAllAsync(); break;
            case "back": if (_tags.Count > 0 && App.Window is { } window) await window.GoBackAnyAsync(); break;
            case "done": break;
            case "space" when thought.Understood.Name is { Length: > 0 } name: await PutInSpaceAsync(name); break;
            default: await ApplySmartAsync(said); break;
        }
    }

    /// <summary>"Put them in a space called Farm": the selected files. With nothing selected it asks before taking everything found.</summary>
    private async Task PutInSpaceAsync(string name)
    {
        if (_sel.Count == 0)
        {
            var all = IsPlainBrowse ? Math.Max(_every, _total) : _tiles.Count;
            if (all == 0) ShowToast("There is nothing here to put in a space.");
            else if (IsPlainBrowse && !_q.IsNarrowed) ShowToast($"Select the files for “{name}” first, then say it again.");
            else App.Window?.Offer($"Nothing is selected. Put {(all == 1 ? "the one file" : $"all {all:N0} files")} here in “{name}”?", "Put in", async () =>
            {
                await SelectAllAsync();
                if (_sel.Count > 0) await PutInSpaceAsync(name);
            });
            return;
        }
        try
        {
            var there = _projects.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase));
            if (there is { Smart: true }) { ShowToast($"“{there.Name}” is a live space. It fills itself from its search."); return; }
            if (there is null) await Api.CreateProjectAsync(name, _sel);
            else if (await Api.AddToProjectAsync(there.Id, _sel) == 0) ShowToast($"Already in “{there.Name}”.");
            ClearSelection();
            await RefreshFacetsAsync();
        }
        catch (Exception ex) { App.Log("voice-space", ex, ex.Message); ShowToast($"Couldn't put them in “{name}”."); }
    }

    private void Voice_Click(object sender, RoutedEventArgs e) => ToggleVoice();
    private void Voice_Near(object sender, PointerRoutedEventArgs e) => SpeechInput.GetReady();

    public void CancelVoice() { if (_listening) { _voiceCancelled = true; _speech.Cancel(); } }

    private async Task VoiceProblemAsync(SpeechException ex)
    {
        switch (ex.Code)
        {
            case "mic_denied":
                ShowToast("Microphone is off for desktop apps. Opening Windows settings…");
                await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-microphone"));
                break;
            case "no_mic": ShowToast("No microphone found."); break;
            case "starting": ShowToast("File Mind is still starting. Try again in a moment."); break;
            case "speech_privacy":
                ShowToast("Windows speech needs 'Online speech recognition' turned on. Opening Windows settings…");
                await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-speech"));
                break;
            case "model_missing":
                try
                {
                    await Api.PrepareVoiceModelAsync();
                    ShowToast("Voice needs a one-time download (about 485 MB). It will be ready in a minute or two, or pick Windows speech in Settings.");
                }
                catch (Exception e) { App.Log("voice-model", e, e.Message); ShowToast("Couldn't start the voice download."); }
                break;
            default: ShowToast("Voice search didn't work this time."); break;
        }
    }

    private void Host_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems) && !e.DataView.Contains(StandardDataFormats.Text)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Find things like this";
        e.DragUIOverride.IsGlyphVisible = false;
    }

    /// <summary>Drop a picture, clip or sound to find what looks or sounds like it; a text file or snippet becomes a search; a folder is added.</summary>
    private async void Host_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                if (items.OfType<StorageFolder>().FirstOrDefault() is { } folder)
                {
                    await Api.AddRootAsync(folder.Path);
                    ShowToast($"Added “{folder.Name}” — reading it now");
                    await RefreshFacetsAsync();
                    return;
                }
                if (items.OfType<StorageFile>().FirstOrDefault() is not { } file) return;
                var ext = file.FileType.ToLowerInvariant();
                string[] text = [".txt", ".md", ".csv", ".log", ".srt", ".vtt", ".tsv"];
                if (text.Contains(ext))
                {
                    var words = (await FileIO.ReadTextAsync(file)).Trim();
                    words = words.Length > 280 ? words[..280] : words;
                    if (words.Length == 0) { ShowToast("That file is empty."); return; }
                    await GoAsync(() => { _tags = [(file.DisplayName, words)]; _similarTo = 0; _imagePath = null; _title = ""; });
                    return;
                }
                string[] media = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".heif", ".avif", ".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v", ".mpeg", ".mpg", ".mp3", ".wav", ".m4a", ".flac", ".ogg", ".aac", ".opus"];
                if (!media.Contains(ext)) { ShowToast("File Mind can search by pictures, clips, sounds and text files."); return; }
                await GoAsync(() => { _imagePath = file.Path; _tags.Clear(); _similarTo = 0; _title = ""; });
            }
            else if (e.DataView.Contains(StandardDataFormats.Text))
            {
                var words = (await e.DataView.GetTextAsync()).Trim();
                if (words.Length == 0) return;
                words = words.Length > 280 ? words[..280] : words;
                await GoAsync(() => { _tags = [(words, words)]; _similarTo = 0; _imagePath = null; _title = ""; });
            }
        }
        catch (Exception ex) { App.Log("drop", ex, ex.Message); ShowToast("Couldn't search with that."); }
    }
    // ------------------------------------------------------------------ toolbar
    private static readonly Dictionary<string, string> SortNames = new() { ["mtime"] = "Newest", ["name"] = "Name", ["size"] = "Largest", ["color"] = "Rainbow" };

    /// <summary>The Sort and Layout menus tick what is on now.</summary>
    private void ToolbarMenu_Opening(object? sender, object e)
    {
        if (sender is not MenuFlyout menu) return;
        foreach (var item in menu.Items.OfType<RadioMenuFlyoutItem>())
            item.IsChecked = item.GroupName switch
            {
                "sort" => (string)item.Tag == _q.Sort,
                "layout" => ParseMode((string)item.Tag) == Layout.Mode,
                _ => (string)item.Tag == (Settings.TileGap <= 6 ? "compact" : "comfortable"),
            };
    }

    private async void Sort_Click(object sender, RoutedEventArgs e)
    {
        var sort = (string)((MenuFlyoutItem)sender).Tag;
        await GoAsync(() => _q.Sort = sort);
    }


    private void Layout_Click(object sender, RoutedEventArgs e)
    {
        var mode = (string)((MenuFlyoutItem)sender).Tag;
        Settings.Layout = mode;
        Settings.Save(AppRuntime.Current.Paths);
        Layout.Mode = ParseMode(mode);
        foreach (var t in _tiles) t.AlwaysName = Layout.Mode == TileMode.Story || Settings.ShowNames;
    }

    /// <summary>Re-reads layout, tile size, spacing and file-name settings after Settings changed them.</summary>
    public void ApplyLook()
    {
        Layout.Target = Settings.TileSize; Layout.Gap = Settings.TileGap;
        Layout.Mode = ParseMode(Settings.Layout);
        foreach (var t in _tiles) t.AlwaysName = Layout.Mode == TileMode.Story || Settings.ShowNames;
    }

    private void SizeDown_Click(object sender, RoutedEventArgs e) => SetSize(Settings.TileSize - 40);
    private void SizeUp_Click(object sender, RoutedEventArgs e) => SetSize(Settings.TileSize + 40);

    private void SetSize(double size)
    {
        Settings.TileSize = Math.Clamp(size, 140, 560);
        Settings.Save(AppRuntime.Current.Paths);
        Layout.Target = Settings.TileSize; Layout.Gap = Settings.TileGap;
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e) => await AddFolderAsync();

    internal async Task AddFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        try
        {
            await Api.AddRootAsync(folder.Path);
            _wasIndexing = true;
            await RefreshFacetsAsync();
            if (IsLoaded) { await ReloadAsync(); ShowToast("Reading that folder now."); }
            else _shownKey = "";
        }
        catch (Exception ex) { if (!IsLoaded) throw; ShowEmpty("Couldn't add that folder", ex.Message, false); }
    }

    /// <summary>The folders chosen in the welcome tour.</summary>
    internal async Task AddFoldersAsync(IReadOnlyList<string> folders)
    {
        var added = 0;
        string? wrong = null;
        foreach (var f in folders)
        {
            try { await Api.AddRootAsync(f); added++; }
            catch (Exception ex) { App.Log("welcome", ex, ex.Message); wrong = $"{Path.GetFileName(f)}: {ex.Message}"; }
        }
        try
        {
            if (added > 0)
            {
                _wasIndexing = true;
                await RefreshFacetsAsync();
                if (IsLoaded) await ReloadAsync(); else _shownKey = "";
            }
            if (IsLoaded && (wrong is not null || added > 0)) ShowToast(wrong ?? (added == 1 ? "Reading that folder now." : $"Reading {added} folders now."));
        }
        catch (Exception ex) { App.Log("welcome", ex, ex.Message); }
    }

    // ------------------------------------------------------------------ filter panel
    private FrameworkElement Chip(string text, bool on, Func<Task> click, string? dot = null, int? count = null, string? tooltip = null, bool compact = false)
    {
        // A cell of a two-column grid: dot and name on the left, the count on the right, all inside one equal-width chip.
        tooltip ??= text;
        text = Short(text);
        var row = new Grid { ColumnSpacing = compact ? 3 : 5, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = dot is null ? new GridLength(0) : GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (dot is not null) row.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Brush(dot), VerticalAlignment = VerticalAlignment.Center });
        var label = new TextBlock { Text = text, FontSize = compact ? 12 : 12.5, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1); row.Children.Add(label);
        if (count is { } n) { var ct = new TextBlock { Text = n.ToString("N0"), FontSize = 12, Foreground = Ui.Brush("GlassTextTertiaryBrush"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right }; Grid.SetColumn(ct, 2); row.Children.Add(ct); }
        var b = new ToggleButton { Content = row, IsChecked = on, Style = Ui.Style("GlassChip"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = compact ? new Thickness(5, 0, 5, 0) : new Thickness(8, 0, 8, 0), MinHeight = 28, Height = 28, CornerRadius = new CornerRadius(6) };
        Ui.Name(b);
        b.Click += async (_, _) => await click();
        ToolTipService.SetToolTip(b, tooltip);
        return b;
    }

    // Long names get a shorter form so a chip in the two-column grid never has to cut a word; the tooltip keeps the full name.
    private static readonly Dictionary<string, string> ShortNames = new()
    {
        ["HD or better"] = "HD+", ["Widescreen"] = "Wide", ["Under 30 s"] = "< 30 s", ["Over 1 min"] = "> 1 min", ["Over 20 MB"] = "> 20 MB", ["Over 500 MB"] = "> 500 MB",
        ["This week"] = "Week", ["This month"] = "Month", ["This year"] = "Year", ["Nano Banana / Gemini"] = "Nano Banana", ["Google Flow / Veo"] = "Flow / Veo",
        ["Hailuo / MiniMax"] = "Hailuo", ["Camera & phone"] = "Camera", ["creation_… exports"] = "creation_…", ["Midjourney"] = "Midjourney",
    };
    private static string Short(string t) => ShortNames.GetValueOrDefault(t, t);

    private static Windows.UI.Color Hex(string h)
    {
        h = h.TrimStart('#');
        return Color.FromArgb(255, Convert.ToByte(h[..2], 16), Convert.ToByte(h[2..4], 16), Convert.ToByte(h[4..6], 16));
    }

    private static LinearGradientBrush Gradient(double angle, params string[] stops)
    {
        var g = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0.2), EndPoint = new Windows.Foundation.Point(1, 0.8) };
        for (var i = 0; i < stops.Length; i++) g.GradientStops.Add(new GradientStop { Color = Hex(stops[i]), Offset = stops.Length == 1 ? 0 : i / (double)(stops.Length - 1) });
        return g;
    }

    /// <summary>A look or mood as a chip tinted with the look itself; the text is dark or light so it stays readable.</summary>
    private FrameworkElement MoodChip(MoodEntry m, bool on)
    {
        var (brush, text) = m.Key switch
        {
            "pastel" => (Gradient(0, "#FFD6E8", "#D6E6FF", "#D9F5E4"), "#2A2A33"),
            "neon" => (Gradient(0, "#FF2BD6", "#7A3CFF", "#19E6FF"), "#FFFFFF"),
            "golden" => (Gradient(0, "#FFE29A", "#FFB347", "#F27D2B"), "#3A2108"),
            "moody" => (Gradient(0, "#1B2A44", "#10131C", "#262A33"), "#F2F3F7"),
            "bw" => (Gradient(0, "#8E8E8E", "#5A5A5A", "#2B2B2B"), "#FFFFFF"),
            "vivid" => (Gradient(0, "#FF3B6B", "#FFB000", "#2CD36F", "#2D7BFF"), "#FFFFFF"),
            "minimal" => (Gradient(0, "#FFFFFF", "#F1F1EE"), "#2A2A2E"),
            "earthy" => (Gradient(0, "#8A8F4B", "#B88A5A", "#B5573A"), "#FFFFFF"),
            "teal_orange" => (Gradient(0, "#0E7C86", "#2B8E92", "#F08A3C"), "#FFFFFF"),
            "dreamy" => (Gradient(0, "#CDB8F5", "#F3C4E4", "#FBE3F1"), "#2E2540"),
            _ => (Gradient(0, "#DDDDDD", "#BBBBBB"), "#222222"),
        };
        var label = new TextBlock { Text = m.Label, FontSize = 12.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = new SolidColorBrush(Hex(text)), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center };
        var b = new ToggleButton
        {
            Content = label, IsChecked = on, Style = Ui.Style("GlassChip"), Background = brush, BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0x80, 0x80, 0x80)), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 0, 10, 0), MinHeight = 30, Height = 30, CornerRadius = new CornerRadius(7),
        };
        b.Click += async (_, _) => await ToggleMood(m);
        ToolTipService.SetToolTip(b, m.Label);
        return b;
    }

    /// <summary>A file-type filter as an icon tile: icon above, name and count below.</summary>
    private readonly Dictionary<string, (ToggleButton Tile, TextBlock Count)> _types = [];

    private void UpdateTypes()
    {
        TypeTile("All", "f-all", "all");
        TypeTile("Photos", "f-photo", "image");
        TypeTile("Videos", "f-video", "video");
        TypeTile("Sounds", "f-music", "audio");
        TypeTile("Docs", "f-file", "doc");
        TypeTile("Text", "f-text", "text");
        if (_stats.Kinds.GetValueOrDefault("code") > 0 || _q.Kind == "code") TypeTile("Code", "f-text", "code");
        foreach (var (key, controls) in _types)
        {
            var count = key != "all" ? _stats.Kinds.GetValueOrDefault(key) :
                FileQuery.DefaultMediaOnly ? _stats.Kinds.GetValueOrDefault("image") + _stats.Kinds.GetValueOrDefault("video") : _stats.Total;
            controls.Tile.IsChecked = _q.Kind == key;
            controls.Count.Text = _stats.Total == 0 ? "—" : count.ToString("N0");
        }
    }

    private void TypeTile(string label, string icon, string kind)
    {
        if (_types.ContainsKey(kind)) return;
        var col = new StackPanel { Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center };
        col.Children.Add(new LineIcon { Kind = icon, Size = 16, HorizontalAlignment = HorizontalAlignment.Center });
        col.Children.Add(new TextBlock { Text = label, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Center });
        var number = new TextBlock { FontSize = 12, Opacity = 0.78, HorizontalAlignment = HorizontalAlignment.Center };
        col.Children.Add(number);
        var b = new ToggleButton { Content = col, Style = Ui.Style("GlassChip"), HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(4, 6, 4, 5), CornerRadius = new CornerRadius(7) };
        Ui.Name(b);
        b.Click += async (_, _) => { await SetKind(kind); UpdateTypes(); };
        _types.Add(kind, (b, number));
        TypeChips.Children.Add(b);
    }

    private static SolidColorBrush Brush(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 6) hex = "FF" + hex;
        if (hex.Length != 8) return new SolidColorBrush(Microsoft.UI.Colors.Gray);
        return new SolidColorBrush(Color.FromArgb(Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16), Convert.ToByte(hex[6..8], 16)));
    }

    private int _sideRows = 3;
    private bool _expandedSources;
    private (List<SourceEntry> Sources, string? Selected, int Rows, bool Expanded)? _sourceView;

    /// <summary>The Sources chips: the sources in view, the active one first, six at first.</summary>
    private void BuildSourceChips()
    {
        if (_sourceView == (_sources, _q.Source, _sideRows, _expandedSources)) return;
        _sourceView = (_sources, _q.Source, _sideRows, _expandedSources);
        SourceExtra.Children.Clear();
        SourceExtra.Visibility = Visibility.Collapsed;
        var srcAll = _sources.Where(x => x.Count > 0 || _q.Source == x.Key).OrderByDescending(x => x.Key == _q.Source).ThenByDescending(x => x.Count).ToList();
        var srcShown = srcAll.Take(_sideRows * 2).ToList();
        var srcChips = srcShown.Select(x =>
            Chip(x.Label, _q.Source == x.Key, () => GoAsync(() => { _q.Source = _q.Source == x.Key ? null : x.Key; _q.Pattern = null; _title = ""; }), x.Color, x.Count, x.Label, compact: true)).ToList();
        if (srcAll.Count > srcShown.Count)
        {
            var more = new HyperlinkButton { Content = !_expandedSources ? $"Show {srcAll.Count - srcShown.Count} more" : "Show less", FontSize = 12, Padding = new Thickness(4) };
            void Expand(bool expanded)
            {
                _expandedSources = expanded;
                NameRows.Visibility = Visibility.Collapsed;
                BuildSourceChips();
                FitSidebar(true);
            }
            more.Click += (_, _) => Expand(!_expandedSources);
            if (_expandedSources)
            {
                var extra = new WrapPanel { Columns = 2, Spacing = 6 };
                foreach (var source in srcAll.Skip(srcShown.Count))
                    extra.Children.Add(Chip(source.Label, false, () => GoAsync(() =>
                    {
                        _expandedSources = false;
                        _q.Source = source.Key;
                        _q.Pattern = null;
                        _title = "";
                    }), source.Color, source.Count, source.Label, compact: true));
                SourceExtra.Children.Add(extra);
                SourceExtra.Visibility = Visibility.Visible;
            }
            srcChips.Add(more);
        }
        var byName = new HyperlinkButton { FontSize = 12, Padding = new Thickness(6, 4, 6, 4), Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new LineIcon { Kind = "text", Size = 12 }, new TextBlock { Text = "By file name" } } } };
        Ui.Name(byName);
        byName.Click += NameGroups_Click;
        srcChips.Add(byName);
        SourceChips.ItemsSource = srcChips;
    }

    private void FitSidebar(bool reset)
    {
        if (SideScroll.ViewportHeight <= 0 || SectionStack.ActualHeight <= 0) return;
        // Filters always retains the full palette, even on short displays.
        if (reset && _sideRows < 3) { _sideRows = 3; BuildSourceChips(); }
        QuickColours.Visibility = Visibility.Visible;
        if (_expandedSources || NameRows.Visibility == Visibility.Visible)
        {
            // Only the overflow list can pan on short displays. Keep navigation fixed.
            SectionStack.UpdateLayout();
            var fixedHeight = SectionStack.ActualHeight - ExtraViewport.ActualHeight;
            ExtraViewport.MaxHeight = Math.Max(64, SideScroll.ActualHeight - fixedHeight - 2);
        }
        SectionStack.UpdateLayout();
        if (SectionStack.ActualHeight > SideScroll.ViewportHeight + 1)
            QuickColours.Visibility = Visibility.Collapsed;
        for (var i = 0; i < 3; i++)
        {
            SectionStack.UpdateLayout();
            if (SectionStack.ActualHeight <= SideScroll.ViewportHeight + 1 || _sideRows <= 1) break;
            _sideRows--;
            BuildSourceChips();
        }
    }

    private readonly Dictionary<string, object> _drawn = [];
    private bool _sidebarChanged = true;

    /// <summary>Whether this part of the sidebar already shows these facts. Every search and filter comes through here, and
    /// building the parts anew each time costs a few frames.</summary>
    private bool Drawn(string part, object facts)
    {
        if (_drawn.TryGetValue(part, out var shown) && shown.Equals(facts)) return true;
        _drawn[part] = facts;
        _sidebarChanged = true;
        return false;
    }

    private void RebuildPanels()
    {
        _syncing = true;
        try
        {
            RebuildTags();
            SortText.Text = SortNames.GetValueOrDefault(_q.Sort, "Newest");

            UpdateTypes();

            // colours: three rows of swatches (the last is a free colour picker). Hover changes nothing in size or layout.
            if (!Drawn("colours", (_colors, _q.Color, _q.Near)))
            {
                var shown = _colors.Where(c => c.Count > 0 || _q.Color == c.Key).ToList();
                var swatches = shown.Select(ColourButton).ToList();
                swatches.Add(CustomColourSwatch());
                ColorDots.ItemsSource = swatches;
            }

            BuildQuickColours();

            if (!Drawn("moods", (_moods, string.Join('|', _moods.Where(m => _tags.Any(t => t.Query == m.Query)).Select(m => m.Query)))))
                MoodChips.ItemsSource = _moods.Select(m => MoodChip(m, _tags.Any(t => t.Query == m.Query))).ToList();

            BuildSourceChips();



            // spaces picker in the action bar
            if (!Drawn("spaces", _projects))
            {
                var picked = (SpacePick.SelectedItem as ComboBoxItem)?.Tag;
                SpacePick.Items.Clear();
                foreach (var p in _projects.Where(p => !p.Smart))
                {
                    var item = new ComboBoxItem { Content = p.Name, Tag = p.Id };
                    SpacePick.Items.Add(item);
                    if (picked is int id && id == p.Id) SpacePick.SelectedItem = item;
                }
            }

            // folders
            if (!Drawn("folders", (_roots, _q.Root)))
            {
                FolderList.Children.Clear();
                foreach (var r in _roots)
                {
                    var root = r;
                    var name = Path.GetFileName(r.Path.TrimEnd('\\', '/'));
                    if (string.IsNullOrEmpty(name)) name = r.Path;
                    var chip = Chip(name, _q.Root == r.Id, () => GoAsync(() => { _q.DirectoryPath = null; _q.Root = _q.Root == root.Id ? null : root.Id; _title = ""; }), null, r.Files, r.Path, true);
                    var reindex = new Button { Style = Ui.Style("GlassButton"), Padding = new Thickness(7, 3, 7, 3), CornerRadius = new CornerRadius(4), Content = new LineIcon { Kind = "refresh", Size = 12 } };
                    Ui.Tip(reindex, $"Read {name} again");
                    reindex.Click += async (_, _) => { try { await Api.ReindexAsync(root.Id); _wasIndexing = true; ShowToast("Reading again…"); } catch (Exception ex) { ShowToast(ex.Message); } };
                    var forget = new Button { Style = Ui.Style("GlassButton"), Padding = new Thickness(7, 3, 7, 3), CornerRadius = new CornerRadius(4), Content = new LineIcon { Kind = "close", Size = 12 } };
                    Ui.Tip(forget, $"Forget {name} (your files are not touched)");
                    forget.Click += async (_, _) => await ForgetFolderAsync(root);
                    var line = new Grid { ColumnSpacing = 4 };
                    line.ColumnDefinitions.Add(new ColumnDefinition());
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    chip.HorizontalAlignment = HorizontalAlignment.Stretch;
                    Grid.SetColumn(reindex, 1); Grid.SetColumn(forget, 2);
                    line.Children.Add(chip); line.Children.Add(reindex); line.Children.Add(forget);
                    FolderList.Children.Add(line);
                }
            }

            if (!Drawn("labels", (_tagList, _labelList, _q.Tag, _q.Label))) BuildLabelChips();
            if (IsPlainBrowse) _ = FillRefineAsync();        // a search counts its own results, once they are here
            if (_sidebarChanged) { _sidebarChanged = false; DispatcherQueue.TryEnqueue(() => FitSidebar(false)); }

            RebuildActiveChips();
        }
        finally { _syncing = false; }
    }

    private static readonly (string Key, string Hex)[] QuickHues =
    [
        ("red", "#E34D54"), ("orange", "#F48B41"), ("yellow", "#EBC342"),
        ("green", "#43AF79"), ("teal", "#1B9F97"), ("cyan", "#40C3E0"), ("blue", "#418AEA"), ("navy", "#243665"),
        ("purple", "#9165DB"), ("magenta", "#CF3AAE"), ("pink", "#EF85AD"), ("brown", "#925939"),
        ("white", "#F7F7F4"), ("grey", "#9A9FA9"), ("black", "#161719")
    ];
    private (string? Color, string? Near)? _lastPalette;
    private void BuildQuickColours()
    {
        if (_lastPalette == (_q.Color, _q.Near)) return;
        _lastPalette = (_q.Color, _q.Near);
        var buttons = new List<Button>();
        foreach (var (key, hex) in QuickHues)
        {
            var button = SwatchButton(key, Brush(hex), _q.Color == key);
            button.Click += async (_, _) => await GoAsync(() => { _q.Color = _q.Color == key ? null : key; _q.Near = null; });
            if (_q.Color == key) button.Content = new FontIcon { Glyph = "\uE73E", FontSize = 13,
                Foreground = Brush(key is "white" or "yellow" or "orange" ? "#151515" : "#FFFFFF") };
            buttons.Add(button);
        }
        buttons.Add((Button)CustomColourSwatch());
        QuickDots.ItemsSource = buttons;
    }

    private static Button SwatchButton(string name, Microsoft.UI.Xaml.Media.Brush fill, bool selected)
    {
        var button = new Button
        {
            Width = 22, Height = 22, MinWidth = 0, MinHeight = 0, Style = Ui.Style("GlassButton"),
            Padding = new Thickness(0), CornerRadius = new CornerRadius(11),
            Background = fill, HorizontalAlignment = HorizontalAlignment.Center,
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = Ui.Brush(selected ? "AccentBrush" : "GlassStrokeBrush")
        };
        AutomationProperties.SetName(button, selected ? $"{name}, selected" : name);
        ToolTipService.SetToolTip(button, name);
        return button;
    }

    private FrameworkElement ColourButton(ColorSwatch colour)
    {
        var selected = _q.Color == colour.Key;
        var button = SwatchButton($"{colour.Label} · {colour.Count:N0}", Brush(colour.Swatch), selected);
        if (selected)
            button.Content = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Microsoft.UI.Colors.White),
                BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Black), BorderThickness = new Thickness(1) };
        button.Click += async (_, _) => await GoAsync(() =>
        {
            _q.Color = _q.Color == colour.Key ? null : colour.Key;
            _q.Near = null;
        });
        return button;
    }

    /// <summary>The last swatch: a rainbow that opens a colour picker; the pick searches by "near this colour" like clicking the strip in the viewer.</summary>
    private FrameworkElement CustomColourSwatch()
    {
        var rainbow = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        var cols = new[] { "#FF3B30", "#FFB000", "#34C759", "#00C7BE", "#2D7BFF", "#AF52DE" };
        for (var i = 0; i < cols.Length; i++) rainbow.GradientStops.Add(new GradientStop { Color = Hex(cols[i]), Offset = i / (double)(cols.Length - 1) });
        var dot = SwatchButton("Pick any colour", rainbow, _q.Near is not null);
        dot.Content = new LineIcon { Kind = "plus", Size = 13, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
        dot.Click += (_, _) =>
        {
            var picker = new ColorPicker { IsAlphaEnabled = false, IsMoreButtonVisible = false, IsColorSliderVisible = true, IsHexInputVisible = true, ColorSpectrumShape = ColorSpectrumShape.Ring };
            var apply = new Button { Content = "Find this colour", Style = Ui.Style("GlassAccentButton"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 8, 0, 0) };
            var panel = new StackPanel { Children = { picker, apply } };
            var flyout = new Flyout { Content = panel, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Right }.Inside();
            apply.Click += async (_, _) =>
            {
                flyout.Hide();
                var c = picker.Color;
                await GoAsync(() => { _q.Near = $"#{c.R:X2}{c.G:X2}{c.B:X2}"; _q.Color = null; });
            };
            flyout.ShowAt(dot);
        };
        return dot;
    }

    private static readonly string[] RingColours = ["#F2552C", "#3B82F6", "#22A559", "#8B5CF6", "#F59E0B", "#EC4899", "#14B8A6", "#64748B"];
    internal static string SpaceRing(int id) => RingColours[Math.Abs(id) % RingColours.Length];

    private List<UnderstoodChip> _understood = [];
    private string[] _understoodIn = [];

    /// <summary>Shows what was read out of the words, each with a way to take it back.</summary>
    private void ShowUnderstood(List<UnderstoodChip>? chips)
    {
        if (chips is not { Count: > 0 } && _understood.Count == 0) return;
        _understood = chips?.Where(c => c.Key != "text" && c.Question < _tags.Count).ToList() ?? [];
        _understoodIn = [.. _tags.Select(t => t.Query)];
        RebuildActiveChips();
    }

    private void RebuildActiveChips()
    {
        var chips = new List<FrameworkElement>();
        void Active(string text, Action remove)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            row.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new LineIcon { Kind = "close", Size = 9, VerticalAlignment = VerticalAlignment.Center  });
            var b = new Button { Content = row, Style = Ui.Style("GlassButton"), Padding = new Thickness(8, 0, 8, 0), Height = 22, CornerRadius = new CornerRadius(5), Background = Ui.Brush("AccentTintBrush") };
            Ui.Name(b, "Remove ");
            b.Click += async (_, _) => await GoAsync(remove);
            chips.Add(b);
        }
        if (_q.Kind != "all") Active(_q.Kind switch { "image" => "Photos", "video" => "Videos", "audio" => "Sounds", "doc" => "Docs", "text" => "Text", _ => _q.Kind }, () => _q.Kind = "all");
        if (_q.Color is { } c) Active("Colour: " + (_colors.FirstOrDefault(x => x.Key == c)?.Label ?? c), () => _q.Color = null);
        if (_q.Near is { } n) Active("Near " + n, () => _q.Near = null);
        if (_q.Source is { } s) Active(_sources.FirstOrDefault(x => x.Key == s)?.Label ?? (s == "non_generated" ? "Exclude known generators" : s), () => _q.Source = null);
        if (_q.DirectoryPath is { } dir) Active("Folder: " + (Path.GetFileName(dir) is { Length: > 0 } folderName ? folderName : dir), () => { _q.DirectoryPath = null; _title = ""; });
        if (_q.Root is { } r) Active("Folder: " + (Path.GetFileName(_roots.FirstOrDefault(x => x.Id == r)?.Path.TrimEnd('\\', '/') ?? "") is { Length: > 0 } nm ? nm : "folder"), () => _q.Root = null);
        if (_q.Project is { } p) Active("Space: " + (_projects.FirstOrDefault(x => x.Id == p)?.Name ?? "space"), () => _q.Project = null);
        if (_q.Unassigned) Active("Unsorted", () => _q.Unassigned = false);
        if (_q.Pattern is { } pat) Active("Names like “" + pat + "”", () => _q.Pattern = null);
        if (_q.Discover is not null) Active(_title.Length > 0 ? _title : "Discover group", () => { _q.Discover = null; _title = ""; });
        foreach (var (k, v) in _q.DetailFilters()) Active(DetailLabel(k, v), () => ClearDetail(k));
        if (_tags.Count == 0) _understood = [];
        foreach (var clue in _understood)
        {
            var (said, question) = (clue, _understoodIn[clue.Question]);
            if (!_tags.Any(t => t.Query == question)) continue;
            Active(ClueText(said), () => _q.TakeBack(said, question));
            var chip = (Button)chips[^1];
            // An outline: it only moves the files that fit to the front. A filled one leaves out everything else.
            if (said.Soft || said.Key is "date" or "color" or "mood" or "place") { chip.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); ToolTipService.SetToolTip(chip, "Files that fit this come first. Click to leave it out."); }
            else ToolTipService.SetToolTip(chip, "Only files that fit this. Click to leave it out.");
            AutomationProperties.SetName(chip, ClueText(said) + ". Leave this out");
        }
        if (string.Equals(_q.Tag, TagInfo.Favourite, StringComparison.OrdinalIgnoreCase)) Active("\u2605 Favourites", () => _q.Tag = null);
        foreach (var label in ActiveLabels())
        {
            var l = label;
            Active("Label: " + (LabelInfo.All.FirstOrDefault(x => x.Name == l).Title ?? l), () => { var set = ActiveLabels(); set.Remove(l); _q.Label = set.Count == 0 ? null : string.Join(',', set); });
        }
        if (chips.Count >= 2)
        {
            var clear = new HyperlinkButton { Content = "Clear all", FontSize = 12, Padding = new Thickness(6, 0, 6, 0), Height = 22 };
            clear.Click += (_, _) => ClearFilters_Click(this, new RoutedEventArgs());
            chips.Add(clear);
        }
        ActiveChips.ItemsSource = chips;
        ClearFiltersBtn.Visibility = _q.IsNarrowed ? Visibility.Visible : Visibility.Collapsed;
        var count = FilterCount();
        FilterBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FilterBadgeText.Text = count.ToString();
    }

    private static string ClueText(UnderstoodChip c) => c.Key switch { "without" => "Without " + c.Value, "place" => "In " + c.Value, "favourite" => "\u2605 Favourites", _ => c.Value };

    private static string DetailLabel(string key, object v) => key switch
    {
        "after" => "From " + Dates.Day((double)v),
        "before" => "Until " + Dates.Day((double)v),
        "min_size" => $"Over {(long)v / 1e6:0.#} MB",
        "max_size" => $"Under {(long)v / 1e6:0.#} MB",
        "min_width" => $"Width ≥ {v}px",
        "min_height" => $"Height ≥ {v}px",
        "min_pixels" => (long)v >= 3840L * 2160 ? "4K or higher" : (long)v >= 1920L * 1080 ? "Full HD or higher" : $"≥ {(long)v / 1e6:0.#} MP",
        "min_duration" => $"Longer than {v} s",
        "max_duration" => $"Shorter than {v} s",
        "min_fps" => $"{v} fps or higher",
        "aspect" => char.ToUpper(((string)v)[0]) + ((string)v)[1..],
        "codec" => ((string)v).ToUpperInvariant(),
        _ => key,
    };

    private void ClearDetail(string key)
    {
        switch (key)
        {
            case "after": _q.After = null; break;
            case "before": _q.Before = null; break;
            case "min_size": _q.MinSize = null; break;
            case "max_size": _q.MaxSize = null; break;
            case "min_width": _q.MinWidth = null; break;
            case "min_height": _q.MinHeight = null; break;
            case "min_pixels": _q.MinPixels = null; break;
            case "min_duration": _q.MinDuration = null; break;
            case "max_duration": _q.MaxDuration = null; break;
            case "min_fps": _q.MinFps = null; break;
            case "aspect": _q.Aspect = null; break;
            case "codec": _q.Codec = null; break;
        }
        SyncDetailFields();
    }

    private Task SetKind(string kind) => kind == "all" ? ClearAllAsync() : GoAsync(() => _q.Kind = _q.Kind == kind ? "all" : kind);

    private Task ToggleMood(MoodEntry m) => GoAsync(() =>
    {
        _tags = _tags.Any(t => t.Query == m.Query) ? [] : [(m.Label, m.Query)];
        _similarTo = 0; _imagePath = null; _title = "";
    });

    private async void ClearFilters_Click(object sender, RoutedEventArgs e) => await ClearAllAsync();

    private void Exact_Click(object sender, RoutedEventArgs e) => ExactPanel.Visibility = ExactToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    private async Task ClearAllAsync() => await GoAsync(() =>
    {
        _q = new FileQuery { Sort = _q.Sort };
        _tags.Clear(); _similarTo = 0; _imagePath = null; _title = "";
        SyncDetailFields();
    });

    private async Task ForgetFolderAsync(RootFolder root)
    {
        var name = Path.GetFileName(root.Path.TrimEnd('\\', '/'));
        if (!await AskAsync("Forget this folder?", $"“{name}” will leave File Mind. Your files are not touched or deleted.", "Forget")) return;
        try
        {
            await Api.RemoveRootAsync(root.Id);
            if (_q.Root == root.Id) _q.Root = null;
            await RefreshFacetsAsync();
            await ReloadAsync();
        }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    private async void NameGroups_Click(object sender, RoutedEventArgs e)
    {
        if (NameRows.Visibility == Visibility.Visible)
        {
            NameRows.Visibility = Visibility.Collapsed;
            FitSidebar(true);
            return;
        }
        if (_expandedSources) { _expandedSources = false; BuildSourceChips(); }
        List<NameGroup> groups;
        try { groups = await Api.GetNameGroupsAsync(); }
        catch (Exception ex) { ShowToast(ex.Message); return; }
        if (groups.Count == 0) { ShowToast("No repeated file names found"); return; }

        NameRows.Children.Clear();
        foreach (var g in groups)
                NameRows.Children.Add(Chip(g.Pattern, _q.Pattern == g.Pattern, () => GoAsync(() =>
                {
                    _q.Pattern = _q.Pattern == g.Pattern ? null : g.Pattern;
                    _q.Source = null;
                    _title = "";
                }), count: g.Count, tooltip: string.Join(", ", g.Names), compact: true));
        NameRows.Visibility = Visibility.Visible;
        FitSidebar(true);
    }

    // ------------------------------------------------------------------ refine
    // The hard facts about files (quality, shape, length, size, date), grouped and counted over what is on screen.
    // An option that would show nothing, or would not narrow anything, is not offered; a chosen one always stays.
    private int _refineGen;

    private bool FacetOn(string key)
    {
        var now = DateTimeOffset.UtcNow;
        bool Ago(int d) => _q.After is { } a && Math.Abs(a - now.AddDays(-d).ToUnixTimeSeconds()) < 86400;
        return key switch
        {
            "4k" => _q.MinPixels == 3840L * 2160, "hd" => _q.MinPixels == 1920L * 1080,
            "portrait" or "square" or "wide" => _q.Aspect == key,
            "short" => _q.MaxDuration == 30, "long" => _q.MinDuration == 60, "60fps" => _q.MinFps == 50,
            "big" => _q.MinSize == 20_000_000, "huge" => _q.MinSize == 500_000_000,
            "today" => Ago(1), "week" => Ago(7), "month" => Ago(30), "year" => Ago(365), _ => false,
        };
    }

    private void ToggleFacet(string key)
    {
        var on = FacetOn(key);
        double Since(int d) => DateTimeOffset.UtcNow.AddDays(-d).ToUnixTimeSeconds();
        switch (key)
        {
            case "4k": _q.MinPixels = on ? null : 3840L * 2160; break;
            case "hd": _q.MinPixels = on ? null : 1920L * 1080; break;
            case "portrait" or "square" or "wide": _q.Aspect = on ? null : key; break;
            case "short": _q.MaxDuration = on ? null : 30; break;
            case "long": _q.MinDuration = on ? null : 60; break;
            case "60fps": _q.MinFps = on ? null : 50; break;
            case "big": _q.MinSize = on ? null : 20_000_000; break;
            case "huge": _q.MinSize = on ? null : 500_000_000; break;
            case "today": _q.After = on ? null : Since(1); break;
            case "week": _q.After = on ? null : Since(7); break;
            case "month": _q.After = on ? null : Since(30); break;
            case "year": _q.After = on ? null : Since(365); break;
        }
    }

    private async Task RefreshSourcesAsync(Dictionary<string, object?> scope, int gen)
    {
        try
        {
            var found = await Api.GetSourcesAsync(scope.Where(kv => kv.Value is not null && kv.Key != "source").ToDictionary(kv => kv.Key, kv => kv.Value));
            if (gen != _refineGen) return;
            if (_sources.Count == found.Count && _sources.Zip(found).All(pair =>
                pair.First.Key == pair.Second.Key && pair.First.Count == pair.Second.Count &&
                pair.First.Label == pair.Second.Label && pair.First.Color == pair.Second.Color)) return;
            _sources = found;
            if (!_fromSnapshot && IsPlainBrowse && !_q.IsNarrowed && _tiles.Count > 0)
                SaveSnapshot(_tiles.Where(t => !t.Loose).Take(LibrarySnapshot.MaxItems).Select(t => t.Item).ToList());
            BuildSourceChips(); DispatcherQueue.TryEnqueue(() => FitSidebar(false));
        }
        catch (Exception ex) { App.Log("sources", ex, null); }
    }

    private string _refineSig = "";

    private async Task FillRefineAsync()
    {
        var scope = new Dictionary<string, object?>
        {
            ["kind"] = _q.Kind == "all" ? null : _q.Kind, ["root"] = _q.Root, ["directory"] = _q.DirectoryPath, ["project"] = _q.Project,
            ["unassigned"] = _q.Unassigned ? true : null, ["color"] = _q.Color, ["near"] = _q.Near,
            ["source"] = _q.Source, ["pattern"] = _q.Pattern, ["discover"] = _q.Discover, ["tag"] = _q.Tag, ["label"] = _q.Label,
            ["media"] = _q.MediaOnlyActive ? true : null,
        };
        IEnumerable<int>? ids = IsPlainBrowse ? null : _tiles.Select(t => t.Item.Id).ToList();
        // The same view again (a re-sort, a selection, a label on one file) needs no new counts from the engine.
        var sig = string.Join("|", scope.Where(kv => kv.Value is not null).Select(kv => kv.Key + "=" + kv.Value)) + "#" + _stats.Total
                  + (ids is null ? "" : "#" + _tiles.Count + ":" + (_tiles.Count > 0 ? _tiles[0].Item.Id + "," + _tiles[^1].Item.Id : ""));
        if (sig == _refineSig && RefineGroups.Children.Count + SourceChips.Children.Count > 0) return;
        var gen = ++_refineGen;
        _refineSig = sig;
        _ = RefreshSourcesAsync(scope, gen);
        FacetResult r;
        try { r = await Api.GetFacetsAsync(scope.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value), ids); }
        catch (Exception ex) { App.Log("facets", ex, null); return; }
        if (gen != _refineGen) return;

        RefineGroups.Children.Clear();
        foreach (var group in r.Facets.GroupBy(f => f.Group).OrderBy(g => g.Key == "Date" ? 0 : 1))
        {
            var shown = group.Where(f => FacetOn(f.Key) || (f.Count > 0 && f.Count < r.Total)).ToList();
            if (shown.Count == 0) continue;
            // Each group: a label line (coloured dot and name) above its chips in two equal columns.
            var hint = group.Key switch { "Quality" => "#3B82F6", "Shape" => "#8B5CF6", "Length" => "#22A559", "Motion" => "#EC4899", "File size" => "#F59E0B", _ => "#14B8A6" };
            var wrap = new WrapPanel { Spacing = 6, Columns = 2 };
            foreach (var f in shown)
            {
                var key = f.Key;
                wrap.Children.Add(Chip(f.Label, FacetOn(key), () => GoAsync(() => { ToggleFacet(key); _title = ""; SyncDetailFields(); }),
                    hint, f.Count, $"{f.Hint} · {f.Count:N0} of {r.Total:N0}"));
            }
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Margin = new Thickness(2, 0, 0, 0) };
            head.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Brush(hint), VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(new TextBlock { Text = group.Key, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Ui.Brush("GlassTextSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center });
            var block = new StackPanel { Spacing = 8 };
            head.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); Foldable(head, "refine:" + group.Key, f => wrap.Visibility = f ? Visibility.Collapsed : Visibility.Visible); block.Children.Add(head); block.Children.Add(wrap);
            RefineGroups.Children.Add(block);
        }
        RefineEmpty.Visibility = RefineGroups.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ colour labels and favourites
    private List<TagInfo> _tagList = [];
    private List<LabelInfo> _labelList = [];

    private HashSet<string> ActiveLabels() => (_q.Label ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();

    private void BuildLabelChips()
    {
        LabelChips.Children.Clear();
        var favCount = _tagList.FirstOrDefault(t => t.Name == TagInfo.Favourite)?.Count ?? 0;
        var favOn = string.Equals(_q.Tag, TagInfo.Favourite, StringComparison.OrdinalIgnoreCase);
        LabelChips.Children.Add(Chip("\u2605  Favourites", favOn,
            () => GoAsync(() => { _q.Tag = favOn ? null : TagInfo.Favourite; _title = ""; }), null, favCount));
        var active = ActiveLabels();
        foreach (var (name, title, hex) in LabelInfo.All)
        {
            var count = _labelList.FirstOrDefault(l => l.Name == name)?.Count ?? 0;
            if (count == 0 && !active.Contains(name)) continue;
            var n = name;
            LabelChips.Children.Add(Chip(title, active.Contains(name), () => GoAsync(() =>
            {
                var set = ActiveLabels(); if (!set.Remove(n)) set.Add(n);
                _q.Label = set.Count == 0 ? null : string.Join(',', set); _title = "";
            }), hex, count));
        }
    }

    /// <summary>The colour choices for these files: a dot per colour, ticked when they all carry it, and "No label".</summary>
    private void AddLabelItems(IList<MenuFlyoutItemBase> into, IReadOnlyList<FileItem> items)
    {
        var ids = items.Select(i => i.Id).ToList();
        foreach (var (name, title, hex) in LabelInfo.All)
        {
            var on = items.All(i => i.Label == name);
            var m = new ToggleMenuFlyoutItem { Text = title, IsChecked = on, Icon = new FontIcon { Glyph = "\u25CF", Foreground = Brush(hex) } };
            m.Click += async (_, _) => await ApplyLabelAsync(ids, on ? null : name);
            into.Add(m);
        }
        var none = new MenuFlyoutItem { Text = "No label", Icon = new FontIcon { Glyph = "\uE711" } };
        none.Click += async (_, _) => await ApplyLabelAsync(ids, null);
        into.Add(none);
    }

    private async Task ApplyLabelAsync(IReadOnlyCollection<int> ids, string? label)
    {
        try
        {
            _labelList = (await Api.SetLabelAsync(ids, label)).Labels;
            foreach (var t in _tiles.Where(t => ids.Contains(t.Item.Id))) t.SetLabel(label);
            BuildLabelChips();
            if (_q.Label is not null || _q.Sort == "label") await ReloadAsync();
        }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    private void LabelSel_Click(object sender, RoutedEventArgs e)
    {
        var items = SelectedItems();
        if (items.Count == 0) return;
        var menu = new MenuFlyout().Inside();
        AddLabelItems(menu.Items, items);
        menu.ShowAt((FrameworkElement)sender);
    }

    private List<FileItem> SelectedItems() => _tiles.Where(t => _sel.Contains(t.Item.Id)).Select(t => t.Item).ToList();

    private async Task ApplyTagsAsync(IReadOnlyCollection<int> ids, string? add, string? remove)
    {
        try
        {
            _tagList = (await Api.TagFilesAsync(ids, add is null ? null : [add], remove is null ? null : [remove])).Tags;
            foreach (var t in _tiles.Where(t => ids.Contains(t.Item.Id)))
            {
                if (add is not null && !t.Item.Tags.Contains(add, StringComparer.OrdinalIgnoreCase)) t.Item.Tags.Add(add);
                if (remove is not null) t.Item.Tags.RemoveAll(x => string.Equals(x, remove, StringComparison.OrdinalIgnoreCase));
                t.MarksChanged();
            }
            BuildLabelChips();
            SyncFavButton();
        }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    private void SyncFavButton()
    {
        var items = SelectedItems();
        var all = items.Count > 0 && items.All(i => i.IsFavourite);
        FavText.Text = all ? "Unfavourite" : "Favourite";
        if (all) FavIcon.Foreground = Ui.Brush("AccentBrush"); else FavIcon.ResetColor();
    }

    private async void Favourite_Click(object sender, RoutedEventArgs e)
    {
        var items = SelectedItems();
        if (items.Count == 0) return;
        var ids = items.Select(i => i.Id).ToList();
        await (items.All(i => i.IsFavourite) ? ApplyTagsAsync(ids, null, TagInfo.Favourite) : ApplyTagsAsync(ids, TagInfo.Favourite, null));
    }

    private async void History_Click(object sender, RoutedEventArgs e) => await HistoryAsync();

    private Task ApplySmartAsync(string input)
    {
        Remember(_recentQueries, input);
        // A new search takes the place of the last one. Only the engine interprets its meaning.
        return GoAsync(() => { _tags = [(input, input)]; _title = ""; });
    }

    private void SyncDetailFields()
    {
        var was = _syncing;
        _syncing = true;
        try
        {
            FFrom.Date = _q.After is { } a ? DateTimeOffset.FromUnixTimeSeconds((long)a).ToLocalTime() : null;
            FThrough.Date = _q.Before is { } b ? DateTimeOffset.FromUnixTimeSeconds((long)b - 1).ToLocalTime() : null;
            FMinMb.Value = _q.MinSize is { } mn ? mn / 1e6 : double.NaN;
            FMaxMb.Value = _q.MaxSize is { } mx ? mx / 1e6 : double.NaN;
            FMinW.Value = _q.MinWidth ?? double.NaN;
            FMinH.Value = _q.MinHeight ?? double.NaN;
            FMinLen.Value = _q.MinDuration ?? double.NaN;
            FMaxLen.Value = _q.MaxDuration ?? double.NaN;
            FMinFps.Value = _q.MinFps ?? double.NaN;
            FAspect.SelectedIndex = Math.Max(0, new[] { "", "landscape", "portrait", "square", "wide" }.ToList().IndexOf(_q.Aspect ?? ""));
            FCodec.SelectedIndex = Math.Max(0, new[] { "", "h264", "hevc", "av1", "vp9", "prores" }.ToList().IndexOf(_q.Codec ?? ""));
        }
        finally { _syncing = was; }
    }

    private void Detail_Changed(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args) { if (!_syncing) { _detailDebounce.Stop(); _detailDebounce.Start(); } }
    private void Detail_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) { if (!_syncing) { _detailDebounce.Stop(); _detailDebounce.Start(); } }
    private void Detail_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_syncing) { _detailDebounce.Stop(); _detailDebounce.Start(); } }

    private async Task ApplyDetailFieldsAsync()
    {
        static double? N(NumberBox b) => double.IsNaN(b.Value) ? null : b.Value;
        static string? Tag(ComboBox c) => (c.SelectedItem as ComboBoxItem)?.Tag as string is { Length: > 0 } t ? t : null;
        void Fill(FileQuery q)
        {
            q.After = FFrom.Date is { } f ? f.LocalDateTime.Date.Subtract(DateTime.UnixEpoch.ToLocalTime()).TotalSeconds : null;
            q.Before = FThrough.Date is { } t ? t.LocalDateTime.Date.AddDays(1).Subtract(DateTime.UnixEpoch.ToLocalTime()).TotalSeconds : null;
            q.MinSize = N(FMinMb) is { } a ? (long)(a * 1e6) : null;
            q.MaxSize = N(FMaxMb) is { } b ? (long)(b * 1e6) : null;
            q.MinWidth = N(FMinW) is { } w ? (int)w : null;
            q.MinHeight = N(FMinH) is { } h ? (int)h : null;
            q.MinDuration = N(FMinLen);
            q.MaxDuration = N(FMaxLen);
            q.MinFps = N(FMinFps);
            q.Aspect = Tag(FAspect);
            q.Codec = Tag(FCodec);
        }
        // Controls announce themselves when the sidebar first shows them; nothing changed, so nothing to reload.
        var probe = _q.Clone(); Fill(probe);
        if (probe.DetailFilters().Count == _q.DetailFilters().Count && probe.DetailFilters().All(kv => _q.DetailFilters().TryGetValue(kv.Key, out var v) && Equals(v, kv.Value))) return;
        await GoAsync(() => Fill(_q));
    }

    // ------------------------------------------------------------------ tiles: click, check, hover, open, drag
    private static bool Held(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static TileVm? Vm(object sender)
    {
        DependencyObject? d = sender as DependencyObject;
        while (d is not null)
        {
            if (d is FrameworkElement { Tag: TileVm vm }) return vm;
            d = VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    private void Tile_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (Vm(sender) is not { } t) return;
        if (_hovered != t) StopScrub();
        t.Hover = true; _hovered = t;
        if (!Settings.PointerGuides) Anim.Lift(sender as UIElement, up: true);      // the lines mark it instead
    }

    private void Tile_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (Vm(sender) is not { } t) return;
        t.Hover = false;
        if (_hovered == t) StopScrub();
        Anim.Lift(sender as UIElement, up: false);
    }

    /// <summary>Right-click a tile: the usual things to do with it. Over a ticked tile the menu acts on every ticked file.</summary>
    /// <summary>Puts the words in a picture on the clipboard, read by Windows' own text recognition.</summary>
    private async Task CopyTextAsync(FileItem item)
    {
        try
        {
            var text = (await TextInImage.ReadAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(item.Path))).Text;
            if (text.Length == 0) { ShowToast("No text to read here."); return; }
            var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            data.SetText(text);
            Clipboard.SetContent(data);
            try { Clipboard.Flush(); } catch (Exception fx) { App.Log("copy-text", fx, "flush: " + fx.Message); }
            var lines = text.Split('\n').Length;
            ShowToast(lines == 1 ? "Text copied" : $"{lines} lines of text copied");
        }
        catch (FileNotFoundException) { ShowToast("That file has moved."); }
        catch (InvalidOperationException ex) { ShowToast(ex.Message); }
        catch (Exception ex) { App.Log("copy-text", ex, ex.Message); ShowToast("Couldn't read the text."); }
    }

    private void Tile_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (Vm(sender) is not { } tile) return;
        e.Handled = true;
        ShowTileMenu(tile, (FrameworkElement)sender, e.GetPosition((FrameworkElement)sender));
    }

    private void ShowTileMenu(TileVm tile, FrameworkElement on, Windows.Foundation.Point at)
    {
        var many = tile.Checked && _sel.Count > 1;
        var items = many ? SelectedItems() : [tile.Item];
        var ids = items.Select(i => i.Id).ToList();
        var menu = new MenuFlyout().Inside();
        MenuFlyoutItem Item(string text, string glyph, Action run, string? keys = null)
        {
            var m = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            if (keys is not null) m.KeyboardAcceleratorTextOverride = keys;
            m.Click += (_, _) => run();
            menu.Items.Add(m);
            return m;
        }
        if (!many)
        {
            Item("Open", "", () => App.Window?.OpenViewer(new ViewerRequest(tile.Item, _tiles.Select(t => t.Item).ToList())), "Enter");
            Item("Show in folder", "", () =>
            {
                if (!File.Exists(tile.Item.Path)) { ShowToast("That file has moved."); return; }
                Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{tile.Item.Path}\"", UseShellExecute = false });
            });
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        Item("Add to tray", "\uE710", () => Collect(items));
        if (!many && OtherTakes(tile) is { Count: > 0 } others)
        {
            Item(tile.Open || tile.Loose ? "Close the stack" : $"Show all {others.Count + 1:N0} {tile.TakesWord}", "\uE81E", () => _ = ToggleStackAsync(tile));
            Item(others.Count == 1 ? "Keep this, bin the other" : $"Keep this, bin the other {others.Count:N0}", "\uE73E", () => _ = KeepOnlyAsync(tile));
        }
        if (items.Count == 2 && items.All(i => i.Kind is "image" or "video"))
            Item("Compare", "\uE8A9", () => _ = CompareAsync(items));
        Item(many ? $"Copy {items.Count:N0} files" : "Copy file", "", () => _ = CopyItemsAsync(items, false), "Ctrl+C");
        Item(many ? "Copy paths" : "Copy path", "", () => _ = CopyItemsAsync(items, true), "Ctrl+Shift+C");
        menu.Items.Add(new MenuFlyoutSeparator());
        var fav = items.All(i => i.IsFavourite);
        Item(fav ? "Remove from Favourites" : "Add to Favourites", fav ? "" : "", () => _ = fav ? ApplyTagsAsync(ids, null, TagInfo.Favourite) : ApplyTagsAsync(ids, TagInfo.Favourite, null));
        if (!many) Item("Find similar", "", () => _ = GoAsync(() => { _similarTo = tile.Item.Id; _similarName = tile.Name; _tags.Clear(); _imagePath = null; _title = ""; }));
        if (_projects.Count > 0)
        {
            var sub = new MenuFlyoutSubItem { Text = "Add to space", Icon = new FontIcon { Glyph = "" } };
            foreach (var p in _projects)
            {
                var pid = p.Id;
                var s = new MenuFlyoutItem { Text = p.Name };
                s.Click += async (_, _) =>
                {
                    try { await Api.AddToProjectAsync(pid, ids); await RefreshFacetsAsync(); }
                    catch (Exception ex) { ShowToast(ex.Message); }
                };
                sub.Items.Add(s);
            }
            menu.Items.Add(sub);
        }
        if (!many && Path.GetDirectoryName(tile.Item.Path) is { } folder && LeaveOut.Item(folder) is { } leave) menu.Items.Add(leave);
        menu.Items.Add(new MenuFlyoutSeparator());
        Item(many ? $"Delete {items.Count:N0} files" : "Delete", "", () => _ = DeleteIdsAsync(ids), "Del");
        menu.ShowAt(on, at);
    }

    private void Tile_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (Vm(sender) is not { } tile) return;
        if (!IsLoaded || App.Window?.Content is null) return;
        e.Handled = true;
        var index = _tiles.IndexOf(tile);
        if (Held(VirtualKey.Shift) && _lastChecked >= 0)
        {
            var (lo, hi) = (Math.Min(_lastChecked, index), Math.Max(_lastChecked, index));
            for (var i = lo; i <= hi; i++) SetChecked(_tiles[i], true);
            AfterSelectionChange();
        }
        else if (Held(VirtualKey.Control) || _sel.Count > 0) ToggleCheck(tile);
        else OpenTile(tile);
    }

    private void Check_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (Vm(sender) is { } tile)
        {
            if (Held(VirtualKey.Shift) && _lastChecked >= 0)
            {
                var index = _tiles.IndexOf(tile);
                var (lo, hi) = (Math.Min(_lastChecked, index), Math.Max(_lastChecked, index));
                for (var i = lo; i <= hi; i++) SetChecked(_tiles[i], true);
                AfterSelectionChange();
            }
            else ToggleCheck(tile);
        }
    }

    internal void ToggleCheck(TileVm tile)
    {
        SetChecked(tile, !tile.Checked);
        _lastChecked = _tiles.IndexOf(tile);
        AfterSelectionChange();
    }

    private void SetChecked(TileVm tile, bool on)
    {
        tile.Checked = on;
        if (on) _sel.Add(tile.Item.Id); else _sel.Remove(tile.Item.Id);
    }

    private void AfterSelectionChange()
    {
        var any = _sel.Count > 0;
        foreach (var t in _tiles) t.AnyChecked = any;
        var barWasHidden = ActionBar.Visibility != Visibility.Visible;
        ActionBar.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (any && barWasHidden) Anim.In(ActionGlass, 120);
        if (any) SyncFavButton();
        SelCount.Text = $"{_sel.Count:N0} selected";
        RemoveFromSpaceBtn.Visibility = _q.Project is not null ? Visibility.Visible : Visibility.Collapsed;
        var person = _q.Discover == PeopleKey;
        PersonBtn.Visibility = person ? Visibility.Visible : Visibility.Collapsed;
        SpacePick.Visibility = AddToSpaceBtn.Visibility = NewSpaceBtn.Visibility = person ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The theme with people in the picture, which is where one person's pictures are picked from.</summary>
    internal const string PeopleKey = "theme:people";

    /// <summary>The ticked pictures show one person: they go under a name, and File Mind offers more that look like them.</summary>
    private async void Person_Click(object sender, RoutedEventArgs e)
    {
        if (await PromptAsync("Who is this?", "Name") is { } name) await PersonAsync(name);
    }

    /// <summary>Screenshot helper: the first three pictures with people, under a name.</summary>
    internal async Task DevPersonAsync()
    {
        for (var i = 0; i < 60; i++) { await Task.Delay(1000); if ((await Api.GetDiscoverAsync()).Groups.Any(g => g.Key == PeopleKey)) break; }
        App.Log("dev-person", null, "the themes are ready");
        await GoAsync(() => { _q = new FileQuery { Discover = PeopleKey }; _title = "Pick a few pictures of one person"; });
        await Task.Delay(1500);
        foreach (var t in _tiles.Take(3).ToList()) ToggleCheck(t);
        await Task.Delay(3000);
        await PersonAsync("Asha");
    }

    internal async Task PersonAsync(string name)
    {
        try
        {
            var there = _projects.FirstOrDefault(p => p.Person && string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase));
            var id = there?.Id ?? await Api.CreateProjectAsync(name, _sel, person: true);
            if (there is not null) await Api.AddToProjectAsync(id, _sel);
            ClearSelection();
            await RefreshFacetsAsync();
            await GoAsync(() => { _q = new FileQuery { Project = id, Sort = _q.Sort }; _tags.Clear(); _title = there?.Name ?? name; });
        }
        catch (Exception ex) { App.Log("person", ex, ex.Message); ShowToast($"Couldn't save the pictures under “{name}”."); }
    }

    private void ClearSelection()
    {
        if (_sel.Count == 0) { SetFocus(null); return; }
        _sel.Clear();
        foreach (var t in _tiles) t.Checked = false;
        _lastChecked = -1;
        AfterSelectionChange();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e) => ClearSelection();
    private async void SelectAll_Click(object sender, RoutedEventArgs e) => await SelectAllAsync();

    private async Task SelectAllAsync()
    {
        try
        {
            if (IsPlainBrowse)
                foreach (var id in await Api.GetFileIdsAsync(_q)) _sel.Add(id);
            else
                foreach (var t in _tiles) _sel.Add(t.Item.Id);
        }
        catch (Exception ex) { ShowToast(ex.Message); }
        foreach (var t in _tiles) t.Checked = _sel.Contains(t.Item.Id);
        AfterSelectionChange();
    }

    // ------------------------------------------------------------------ the inspector
    private void SetFocus(TileVm? tile)
    {
        if (_focused is not null) _focused.Focused = false;
        _focused = tile;
        if (tile is null)
        {
            DetailColumn.Width = new GridLength(0);
            Detail.Visibility = Visibility.Collapsed;
            return;
        }
        tile.Focused = true;
        var f = tile.Item;
        DetailColumn.Width = new GridLength(350);
        Detail.Visibility = Visibility.Visible;
        DName.Text = f.Name;
        DPath.Text = f.Path;
        DMeta.Text = string.Join(" · ", new[] { f.Kind switch { "image" => "Photo", "video" => "Video", "audio" => "Sound", _ => f.Kind },
                                                f.DimensionsText, f.DurationText, f.Fps is > 0 ? $"{f.Fps:0.#} fps" : "", f.Codec?.ToUpperInvariant() ?? "", f.SizeText, Dates.Day(f.Modified) }
                                       .Where(s => !string.IsNullOrEmpty(s)));
        PreviewGlyph.Kind = tile.IconKind;
        PreviewGlyph.Visibility = f.HasThumb ? Visibility.Collapsed : Visibility.Visible;
        PlayBtn.Visibility = f.Kind is "video" or "audio" ? Visibility.Visible : Visibility.Collapsed;
        TranscriptBtn.Visibility = f.Kind is "video" or "audio" ? Visibility.Visible : Visibility.Collapsed;
        DColorsBox.Visibility = Visibility.Collapsed;
        DSpacesBox.Visibility = Visibility.Collapsed;
        if (f.Kind == "image")
        {
            var full = new BitmapImage { DecodePixelWidth = 700, UriSource = LocalFiles.UriOf(f.Path) ?? Api.FileUri(f.Id) };
            full.ImageFailed += (_, _) => Preview.Source = tile.Thumb;   // formats the system cannot decode fall back to the thumbnail
            Preview.Source = full;
        }
        else Preview.Source = tile.Thumb;
        _ = LoadInfoAsync(tile);
    }

    private async Task LoadInfoAsync(TileVm tile)
    {
        try
        {
            var info = await Api.GetInfoAsync(tile.Item.Id);
            if (_focused != tile) return;
            DColors.Children.Clear();
            foreach (var hex in info.Colors.Take(8))
            {
                var h = hex;
                var dot = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(5), Background = Brush(hex), BorderBrush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), BorderThickness = new Thickness(1) };
                ToolTipService.SetToolTip(dot, "Find files near " + hex);
                DColors.Children.Add(Pressable.Around(dot, () => "Find files near the colour " + hex, () => _ = GoAsync(() => { _q.Near = h.StartsWith('#') ? h : "#" + h; _q.Color = null; })));
            }
            DColorsBox.Visibility = info.Colors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DSpaces.ItemsSource = info.Projects.Select(p =>
            {
                var b = new Button { Content = p.Name, Style = Ui.Style("GlassButton"), Padding = new Thickness(11, 4, 11, 4), FontSize = 12, CornerRadius = new CornerRadius(5) };
                b.Click += async (_, _) => await GoAsync(() => { _q = new FileQuery { Project = p.Id }; _tags.Clear(); _similarTo = 0; _title = ""; });
                return (FrameworkElement)b;
            }).ToList();
            DSpacesBox.Visibility = info.Projects.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (info.Dimensions is { Count: 2 } d && tile.Item.DimensionsText.Length == 0) DMeta.Text = $"{d[0]} × {d[1]} · " + DMeta.Text;
        }
        catch (Exception ex) { FileMind.Core.Diag.Log("Library.details", ex); }
    }

    // ------------------------------------------------------------------ working with the original file
    private static async Task<StorageFile?> FileAsync(string path)
    {
        try { return await StorageFile.GetFileFromPathAsync(path); }
        catch (Exception) { return null; }
    }

    /// <summary>Opens the original in whatever the user's default app for it is.</summary>
    private bool OpenOriginal(string path)
    {
        if (!File.Exists(path)) { ShowToast("That file has moved. It is no longer where File Mind found it."); return false; }
        try
        {
            var started = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            App.Trace($"open ok: {path} (pid {started?.Id.ToString() ?? "reused app"})");
            return true;
        }
        catch (Exception ex)
        {
            App.Log("Open", ex, path);
            ShowToast("Couldn't open it: " + ex.Message);
            return false;
        }
    }

    /// <summary>Dragging a tile hands the real file(s) to whatever it is dropped on: Explorer, Photoshop, After Effects, CapCut…</summary>
    private async void Tile_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var tile = Vm(sender);
            if (tile is null) { args.Cancel = true; return; }
            var paths = tile.Checked && _sel.Count > 1
                ? _tiles.Where(t => t.Checked).Select(t => t.Item.Path).Take(60).ToList()
                : [tile.Item.Path];
            var files = new List<IStorageItem>();
            foreach (var p in paths) if (await FileAsync(p) is { } f) files.Add(f);
            if (files.Count == 0) { args.Cancel = true; return; }
            args.Data.SetStorageItems(files);
            args.Data.RequestedOperation = DataPackageOperation.Copy;
        }
        finally { deferral.Complete(); }
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_focused is { } tile && OpenOriginal(tile.Item.Path)) _ = Api.NoteOpenedAsync(tile.Item.Id);
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (_focused is null) return;
        if (!File.Exists(_focused.Item.Path)) { ShowToast("That file has moved."); return; }
        // Explorer wants the whole thing as one quoted argument: /select,"C:\path with spaces\file.png"
        Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{_focused.Item.Path}\"", UseShellExecute = false });
    }

    /// <summary>Ctrl+C puts the selected files on the clipboard (paste them into any folder or app); with Shift, their paths.</summary>
    private async Task CopySelectedAsync(bool paths)
    {
        var items = _tiles.Where(t => t.Checked).Select(t => t.Item).ToList();
        if (items.Count == 0 && _focused is not null) items.Add(_focused.Item);
        await CopyItemsAsync(items, paths);
    }

    private async Task CopyItemsAsync(List<FileItem> items, bool paths)
    {
        if (items.Count == 0) return;
        try
        {
            var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            if (paths) data.SetText(string.Join(Environment.NewLine, items.Select(i => i.Path)));
            else
            {
                var files = new List<IStorageItem>();
                foreach (var i in items.Where(i => File.Exists(i.Path))) files.Add(await StorageFile.GetFileFromPathAsync(i.Path));
                if (files.Count == 0) { ShowToast("Those files have moved."); return; }
                data.SetStorageItems(files);
            }
            Clipboard.SetContent(data);
            try { Clipboard.Flush(); } catch (Exception) { }
            ShowToast(paths ? (items.Count == 1 ? "Path copied." : $"Copied {items.Count:N0} paths.") : (items.Count == 1 ? "Copied. Paste it anywhere." : $"Copied {items.Count:N0} files. Paste them anywhere."));
        }
        catch (Exception ex) { App.Log("copy", ex, ex.Message); ShowToast("Couldn't copy that."); }
    }

    /// <summary>Enter opens the one selected file in the viewer.</summary>
    private void OpenSelected()
    {
        if (KeyTile is { } on) { OpenTile(on); return; }
        var picked = _tiles.Where(t => t.Checked).ToList();
        if (picked.Count != 1) return;
        App.Window?.OpenViewer(new ViewerRequest(picked[0].Item, _tiles.Select(t => t.Item).ToList()));
    }

    private void CopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (_focused is null) return;
        var data = new DataPackage();
        data.SetText(_focused.Item.Path);
        Clipboard.SetContent(data);
        ShowToast("Path copied.");
    }

    private async void Similar_Click(object sender, RoutedEventArgs e)
    {
        if (_focused is null) return;
        var id = _focused.Item.Id; var name = _focused.Name;
        await GoAsync(() => { _similarTo = id; _similarName = name; _tags.Clear(); _imagePath = null; _title = ""; });
    }

    private async void Transcript_Click(object sender, RoutedEventArgs e)
    {
        if (_focused is null) return;
        var id = _focused.Item.Id;
        var body = new TextBlock { Text = "Reading what is said…", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var open = true;
        _ = Dialogs.ShowAsync(XamlRoot, "What is said", new ScrollViewer { MaxHeight = 420, Content = body }, null, "Close", width: 520).ContinueWith(_ => open = false);
        try
        {
            var state = await Api.GetTranscriptAsync(id);
            if (string.IsNullOrEmpty(state.Text)) state = await Api.StartTranscriptAsync(id);
            while (open && string.IsNullOrEmpty(state.Text) && state.Error is null && state.Status is not ("done" or "failed" or "none"))
            {
                await Task.Delay(1500);
                state = await Api.GetTranscriptAsync(id);
            }
            if (open) body.Text = state.Text is { Length: > 0 } ? state.Text : state.Error ?? "Nothing was said, or it could not be read.";
        }
        catch (Exception ex) { if (open) body.Text = ex.Message; }
    }

    // ------------------------------------------------------------------ actions on the selection
    private async Task<bool> AskAsync(string title, string body, string primary)
    {
        return await Dialogs.ShowAsync(XamlRoot, title, Dialogs.Text(body), primary, "Cancel", enterConfirms: false);
    }

    private async Task<string?> PromptAsync(string title, string placeholder, string initial = "")
    {
        var box = new TextBox { PlaceholderText = placeholder, Text = initial };
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        return await Dialogs.ShowAsync(XamlRoot, title, box, "Save", width: 400) && box.Text.Trim().Length > 0 ? box.Text.Trim() : null;
    }

    private async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Desktop };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private async void AddToSpace_Click(object sender, RoutedEventArgs e)
    {
        if (SpacePick.SelectedItem is not ComboBoxItem { Tag: int pid }) { ShowToast("Choose a space first."); return; }
        try { await Api.AddToProjectAsync(pid, _sel); ClearSelection(); await RefreshFacetsAsync(); }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    private async void NewSpaceFromSel_Click(object sender, RoutedEventArgs e)
    {
        var name = await PromptAsync("New space", "Name this space");
        if (name is null) return;
        try { await Api.CreateProjectAsync(name, _sel); ClearSelection(); await RefreshFacetsAsync(); }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    private async void RemoveFromSpace_Click(object sender, RoutedEventArgs e)
    {
        if (_q.Project is not { } pid) return;
        try { await Api.RemoveFromProjectAsync(pid, _sel); ClearSelection(); await RefreshFacetsAsync(); await ReloadAsync(); }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // The dialog needs to know what each file is: tiles say so, and the engine for what is selected further down or in a stack.
            var items = SelectedItems();
            foreach (var chunk in _sel.Except(items.Select(i => i.Id)).ToList().Chunk(500)) items.AddRange((await Api.ResolveAsync(chunk)).Files);
            var queued = await ExportDialog.ShowAsync(XamlRoot, items);
            if (queued > 0) ClearSelection();
        }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    private async void CopyTo_Click(object sender, RoutedEventArgs e) => await CopyMoveAsync("copy");
    private async void MoveTo_Click(object sender, RoutedEventArgs e) => await CopyMoveAsync("move");

    private async Task CopyMoveAsync(string action)
    {
        var dest = await PickFolderAsync();
        if (dest is null) return;
        try
        {
            await Api.FileActionAsync(action, _sel, dest);
            ClearSelection();
            if (action == "move") await ReloadAsync();
        }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e) => await DeleteSelectedAsync();

    private Task DeleteSelectedAsync() => DeleteIdsAsync(_sel.ToList());

    private async Task DeleteIdsAsync(List<int> ids, string? title = null, string? body = null, string verb = "Delete", bool ask = true)
    {
        if (ids.Count == 0) return;
        var targets = ids.ToHashSet();
        var here = _tiles.Where(t => targets.Contains(t.Item.Id)).ToList();
        // A closed stack goes one take at a time: say so, or it looks as if all of them went.
        var stays = here.Any(t => t.IsStack && !t.Open && t.Item.Takes!.Any(i => !targets.Contains(i))) ? " The other takes in a stack stay." : "";
        if (ask && !await AskAsync(title ?? $"Delete {ids.Count:N0} item{(ids.Count == 1 ? "" : "s")}?", body ?? SequenceInfo.DeleteWarning(here.Select(t => t.Item)) + stays, verb)) return;
        try
        {
            var went = await Api.DeleteFilesAsync(ids);
            ClearSelection();
            await TakeAsync(went);
        }
        catch (Exception ex) { ShowToast(ex.Message); }
    }
}
