using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace FileMind;

public sealed partial class MainWindow : Window
{
    internal void DismissUpdate() => UpdateBanner.IsOpen = false;

    internal void OfferUpdate(string version)
    {
        if (!AppRuntime.Current.Settings.CheckUpdates || Updater.Pending?.Version != version) return;
        UpdateBanner.Title = $"File Mind {version} is available";
        UpdateBanner.Message = Updater.ManualDownload ? "Review the release and download the update from GitHub." : "An update is available in Settings.";
        UpdateBanner.IsOpen = true;
    }

    private async void ViewUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (Updater.Pending is not { } pending) return;
        try
        {
            if (Updater.ManualDownload) await Updater.InstallAsync(pending, null);
            else OpenSettings("Updates");
            UpdateBanner.IsOpen = false;
        }
        catch (Exception) { UpdateBanner.Message = "Could not open the update. Try Settings > Updates."; }
    }

    public MainWindow()
    {
        InitializeComponent();
        if (DriveCatalogue.Drive is { } disk) Title = $"File Mind | {disk} drive catalogue";
        _light = new Pages.PointerLight(Shell, ChromeGuides);
        Shell.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(TrackPointer), true);
        Shell.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => { _edges.Clear(); _light.Hide(); _guides?.Pause(); }), true);
        Shell.LayoutUpdated += (_, _) => { if (_edges.Count > 0) _edges.Clear(); };
        Shell.PointerExited += (_, _) => HideGuides();
        Shell.PointerCanceled += (_, _) => HideGuides();
        Shell.PointerCaptureLost += (_, _) => HideGuides();
        Activated += (_, args) => { if (args.WindowActivationState == WindowActivationState.Deactivated) { HideGuides(); AutoScroll?.Stop(); } };
        AutoScroll = Pages.AutoScroll.Attach(Root);
        _undoTimer.Tick += (_, _) => { _undoTimer.Stop(); UndoTray.IsOpen = false; };
        AppRuntime.Current.Undoable += () => DispatcherQueue.TryEnqueue(() => _ = OfferUndoAsync());
        SystemBackdrop = Backdrop(ThemeEngine.Find(AppRuntime.Current.Settings.Theme));

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        var bar = AppWindow.TitleBar;
        // The tall bar puts the window buttons on the same line as the page's toolbar, like a unified Mac toolbar.
        bar.PreferredHeightOption = TitleBarHeightOption.Tall;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = Colors.White;
        bar.ButtonInactiveForegroundColor = Color(0x80, 0xFF, 0xFF, 0xFF);

        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "filemind.ico"));
        RestorePlacement();
        AddShortcuts();
        AppWindow.Changed += (_, change) => { if (change.DidVisibilityChange || change.DidPresenterChange || change.DidSizeChange) SyncRest(); };
        VisibilityChanged += (_, _) => SyncRest();
        Windows.System.Power.PowerManager.PowerSupplyStatusChanged += PowerChanged;
        _rest.Tick += (_, _) => { _rest.Stop(); if (Resting) GiveBackMemory(); };
        AppRuntime.Current.Host.Died += () => DispatcherQueue.TryEnqueue(async () => await WatchEngineAsync());
        ApplyGlass();
        // The only accelerators are Ctrl+digits, Alt+arrows and Esc; none of them should pop a key-name tooltip over the page.
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        // Back and Forward everywhere: the mouse's side buttons, Alt+Left/Right, and the same in every page.
        Root.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            var pp = e.GetCurrentPoint(Root).Properties;
            if (pp.IsXButton1Pressed) { e.Handled = true; _ = GoBackAnyAsync(); }
            else if (pp.IsXButton2Pressed) { e.Handled = true; _ = GoForwardAnyAsync(); }
        }), true);
        Root.SizeChanged += (_, e) =>
        {
            SettingsPanel.Width = FileMind.Core.PanelLayout.Width(e.NewSize.Width);
            QueueTitleRegions();
        };
        Pages.Anim.HookPress(Root);
        SmoothClock.Follow(Root);
        SmoothClock.Stir();                               // the start is one long animation
        // Follow Windows when it changes between light and dark or gets a new accent colour.
        _ui.ColorValuesChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            var st = AppRuntime.Current.Settings;
            if (st.Theme == "system" || st.Accent == "system" || ThemeEngine.HighContrast != _contrast || _contrast) ApplyGlass();
        });
        ContentFrame.Navigated += (_, e) =>
        {
            ContentFrame.BackStack.Clear();
            ContentFrame.ForwardStack.Clear();
            SyncRail(e.SourcePageType);
            SetActions(null);              // the new page puts its own buttons in the bar once it has loaded
            SetCenter(null);
            SyncNav();
        };
        Closed += (_, e) =>
        {
            SavePlacement();
            // Keep running in the notification area so Ctrl+Alt+Space still works; the tray menu quits for real.
            if (DriveCatalogue.Drive == null && !App.Quitting && AppRuntime.Current.Settings.KeepRunning && App.Launcher is not null)
            {
                e.Handled = true;
                AppWindow.Hide();
                return;
            }
            Windows.System.Power.PowerManager.PowerSupplyStatusChanged -= PowerChanged;
            App.Quit();
        };
        BootClock.Mark("window");
        Root.Loaded += async (_, _) => { BootClock.Mark("loaded"); await BootAsync(); };
    }

    private readonly Windows.UI.ViewManagement.UISettings _ui = new();
    private bool _contrast;
    internal Pages.AutoScroll AutoScroll { get; }       // middle-click scrolling, in every list of the window

    /// <summary>Minimised or in the notification area: nothing is drawn, so nothing is asked for and memory goes back to Windows.</summary>
    public bool Resting { get; private set; }
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMinutes(5) };

    private void PowerChanged(object? sender, object args) => DispatcherQueue.TryEnqueue(AdjustPower);

    internal async void AdjustPower()
    {
        var rt = AppRuntime.Current;
        if (rt.Api is not { } api) return;
        try
        {
            var battery = rt.Settings.BatterySaver && Windows.System.Power.PowerManager.PowerSupplyStatus ==
                Windows.System.Power.PowerSupplyStatus.NotPresent;
            await api.SetIndexSpeedAsync(battery || Resting ? "quiet" : rt.Settings.IndexSpeed);
        }
        catch (Exception ex) { App.Log("power", ex, null); }
    }

    private void SyncRest()
    {
        var away = !AppWindow.IsVisible || AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (away == Resting) return;
        Resting = away;
        AdjustPower();
        _rest.Stop();
        if (away) _rest.Start();
        else Pages.LibraryPage.Current?.Wake();
    }

    /// <summary>Away for several minutes. Not sooner: someone who switches between windows wants to find this one as they left it,
    /// and everything that is let go of here has to be read again.</summary>
    private static void GiveBackMemory()
    {
        Pages.TileVm.DropCache();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);

    }



    // ---- Top bar: back/forward, the page title and the page's own buttons. The 48 px strip drags the window, except the buttons ----
    private bool _regionsQueued;

    /// <summary>Title in the middle of the bar, with an optional quiet count or note after it.</summary>
    public void SetTitle(string title, string? note = null)
    {
        TitleText.Text = title;
        TitleNote.Text = note ?? "";
        QueueTitleRegions();
    }

    /// <summary>The right side of the bar: a page hands over small icon buttons (null clears them).</summary>
    public void SetActions(UIElement? actions)
    {
        if (ReferenceEquals(ActionsHost.Content, actions)) return;
        ActionsHost.Content = actions;
        ActionsHost.Margin = actions is null ? new Thickness(-10, 0, 0, 0) : new Thickness(0);   // an empty actions slot must not widen the gap to the window buttons
        QueueTitleRegions();
    }

    /// <summary>The middle of the bar: a page hands over a centrepiece (the search pill) that replaces the title; null brings the title back.</summary>
    public void SetCenter(UIElement? center)
    {
        if (!ReferenceEquals(CenterHost.Content, center)) CenterHost.Content = center;
        CenterHost.Visibility = center is null ? Visibility.Collapsed : Visibility.Visible;
        TitleStack.Visibility = center is null ? Visibility.Visible : Visibility.Collapsed;
        QueueTitleRegions();
    }

    private void SidebarClip_SizeChanged(object sender, SizeChangedEventArgs e) =>
        SidebarClip.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };

    /// <summary>Keeps the back and forward buttons in step with what Back would do right now.</summary>
    public void SyncNav()
    {
        var back = SettingsScrim.Visibility == Visibility.Visible || _history.CanGoBack;
        var fwd = SettingsScrim.Visibility != Visibility.Visible && _history.CanGoForward;
        BackBtn.IsEnabled = back; FwdBtn.IsEnabled = fwd;
    }

    private async void NavBack_Click(object sender, RoutedEventArgs e) { await GoBackAnyAsync(); SyncNav(); }
    private async void NavFwd_Click(object sender, RoutedEventArgs e) { await GoForwardAnyAsync(); SyncNav(); }

    public void RefreshTitleRegions() => QueueTitleRegions();

    private void QueueTitleRegions()
    {
        if (_regionsQueued) return;
        _regionsQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { _regionsQueued = false; UpdateTitleRegions(); });
    }

    private void UpdateTitleRegions()
    {
        try
        {
            if (Root.XamlRoot is null) return;
            var scale = Root.XamlRoot.RasterizationScale;
            var rects = new List<RectInt32>();
            void Add(FrameworkElement e)
            {
                if (!e.IsLoaded || e.Visibility != Visibility.Visible || e.ActualWidth <= 0) return;
                var b = e.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, e.ActualWidth, e.ActualHeight));
                if (b.Top >= TitleBar.Height || b.Bottom <= 0) return;
                rects.Add(new RectInt32((int)(b.X * scale), (int)(b.Y * scale), (int)Math.Ceiling(b.Width * scale), (int)Math.Ceiling(b.Height * scale)));
            }
            if (_tour is null && Shell.Visibility == Visibility.Visible && TopBar.Visibility == Visibility.Visible)
            {
                Add(NavButtons);
                // The actions host is as wide as its column; only what the page put in it takes clicks.
                if (ActionsHost.Content is FrameworkElement a) Add(a);
                if (CenterHost.Content is Panel cp) { foreach (var child in cp.Children) if (child is FrameworkElement ce) Add(ce); }
                else if (CenterHost.Content is FrameworkElement c) Add(c);
            }
            Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id)
                .SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, [.. rects]);
        }
        catch (Exception ex) { App.Log("title-regions", ex, ex.Message); }
    }

    /// <summary>Applies the user's glass opacity choices to the rail and page panel.</summary>
    /// <summary>Cheap update for the transparency slider: only colours change, so dragging is smooth (no backdrop swap,
    /// no rail rebuild).</summary>
    public void ApplyGlassLight()
    {
        try
        {
            var st = AppRuntime.Current.Settings;
            var p = ThemeEngine.Find(st.Theme);
            if (p.Key == "amoled" && !st.Glass) return;
            byte a(double v) => (byte)(Math.Clamp(v, 0.05, 1) * 255);
            ThemeEngine.Apply(st, Root);
            HideGuides();
            _light.Recolour();
            RailCard.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(a(ThemeEngine.RailOpacity(st)), p.Rail.R, p.Rail.G, p.Rail.B));
            PanelCard.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(a(ThemeEngine.PanelOpacity(st)), p.Panel.R, p.Panel.G, p.Panel.B));
        }
        catch (Exception ex) { App.Log("glass", ex, ""); }
    }

    private readonly GlassBackdrop _glass = new();

    /// <summary>The clear, thin acrylic behind the window (Mica on PCs without acrylic).</summary>
    private SystemBackdrop Backdrop(Palette p)
    {
        if (!DesktopAcrylicController.IsSupported()) return new MicaBackdrop();
        _glass.Update(p.Dark);
        return _glass;
    }

    // ---- What the pointer does: a light inside the control it is on, or guide lines around everything near it ----
    private readonly Pages.PointerLight _light;
    private Pages.Guides? _guides;                  // the gallery has its own: its lines pass under the toolbar

    private void TrackPointer(object sender, PointerRoutedEventArgs e)
    {
        var st = AppRuntime.Current.Settings;
        if (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch) return;
        if (st.PointerGuides) GuidesAt(e.GetCurrentPoint(Shell).Position);
        else if (st.GlassHover) _light.Track(e);
    }

    private void GuidesAt(Windows.Foundation.Point at)
    {
        _guides ??= new Pages.Guides(ChromeGuides, FindEdges);
        // No lines across a picture being looked at: there only the edges of the buttons and cards light up.
        _guides.Plain = ContentFrame.Content is Pages.ViewerPage && SettingsScrim.Visibility != Visibility.Visible;
        _guides.Move(at);
        if (ContentFrame.Content is not Pages.LibraryPage lib) return;
        if (SettingsScrim.Visibility == Visibility.Visible) lib.HideGuides();
        else lib.TrackGuides(Shell.TransformToVisual(lib.GuideLayer).TransformPoint(at));
    }

    public void HideGuides() { _edges.Clear(); _light.Hide(); _guides?.Hide(); Pages.LibraryPage.Current?.HideGuides(); }

    /// <summary>Buttons, fields and cards near the pointer. Where they are is only looked up again after something has moved.</summary>
    private void FindEdges(Windows.Foundation.Rect area, List<Pages.GuideBox> into)
    {
        void Add(FrameworkElement root, double top)
        {
            var whole = PlaceOf(root);
            if (!Touch(whole, area)) return;
            if (!_edges.TryGetValue(root, out var boxes)) _edges[root] = boxes = EdgesOf(root, whole, top);
            foreach (var b in boxes) if (Touch(b.Area, area)) into.Add(b);
        }
        if (SettingsScrim.Visibility == Visibility.Visible) { Add(SettingsPanel, 0); return; }
        if (RailCard.Visibility == Visibility.Visible) Add(RailCard, 0);
        if (TopBar.Visibility == Visibility.Visible) Add(TopBar, 0);
        if (ContentFrame.Content is Page page and not Pages.LibraryPage) Add(page, page is Pages.ViewerPage || TopBar.Visibility != Visibility.Visible ? 0 : TopBar.ActualHeight);
    }

    private readonly Dictionary<FrameworkElement, List<Pages.GuideBox>> _edges = [];

    private static bool Touch(Windows.Foundation.Rect a, Windows.Foundation.Rect b) => a.X <= b.Right && a.Right >= b.X && a.Y <= b.Bottom && a.Bottom >= b.Y;

    private Windows.Foundation.Rect PlaceOf(FrameworkElement e) => e.TransformToVisual(ChromeGuides).TransformBounds(new(0, 0, e.ActualWidth, e.ActualHeight));

    private List<Pages.GuideBox> EdgesOf(FrameworkElement root, Windows.Foundation.Rect whole, double top)
    {
        var found = new List<Pages.GuideBox>();
        foreach (var e in VisualTreeHelper.FindElementsInHostCoordinates(whole, root))
        {
            if (e is not FrameworkElement { Visibility: Visibility.Visible, ActualWidth: >= 16, ActualHeight: >= 16 } f || ReferenceEquals(f, root)) continue;
            double? round = f switch
            {
                Microsoft.UI.Xaml.Controls.Primitives.RepeatButton => null,
                // Words you can click have no edge to light.
                Microsoft.UI.Xaml.Controls.Primitives.ButtonBase or ComboBox => ((Control)f).BorderThickness.Left > 0 ? ((Control)f).CornerRadius.TopLeft : null,
                Border { BorderThickness.Left: > 0, CornerRadius.TopLeft: > 0, ActualWidth: >= 60 } b => b.CornerRadius.TopLeft,
                Grid { CornerRadius.TopLeft: > 0, ActualWidth: >= 60, ActualHeight: >= 40 } g => g.CornerRadius.TopLeft,
                _ => null,
            };
            if (round is not { } r) continue;
            var at = PlaceOf(f);
            // A control and the frame drawn inside it are one box; what has scrolled under the bar is out of sight.
            if (at.Y < top || found.Any(b => Math.Abs(b.Area.X - at.X) < 3 && Math.Abs(b.Area.Y - at.Y) < 3 && Math.Abs(b.Area.Right - at.Right) < 3 && Math.Abs(b.Area.Bottom - at.Bottom) < 3)) continue;
            found.Add(new(at, (float)r));
        }
        return found;
    }

    /// <summary>Development aid: glides the light to a place in the window, as a pointer would.</summary>
    private async Task DevGuidesAsync()
    {
        var plain = Environment.GetEnvironmentVariable("FILEMIND_DEV_LIGHT") is { Length: > 0 };
        (AppRuntime.Current.Settings.PointerGuides, AppRuntime.Current.Settings.GlassHover) = (!plain, plain);
        var parts = (Environment.GetEnvironmentVariable("FILEMIND_DEV_AT") ?? "760,400").Split(',');
        var to = new Windows.Foundation.Point(double.Parse(parts[0]), double.Parse(parts[1]));
        await Task.Delay(4000);
        if (plain)
        {
            if (Environment.GetEnvironmentVariable("FILEMIND_DEV_THEN") is { Length: > 0 } go) { Select(go); await Task.Delay(1500); }
            var spent = System.Diagnostics.Stopwatch.StartNew();
            var on = VisualTreeHelper.FindElementsInHostCoordinates(to, Shell).Select(x => _light.Lightable(x)).FirstOrDefault(x => x is not null);
            if (on is not null) _light.At(on, Shell.TransformToVisual(on).TransformPoint(to));
            App.Log("light", null, $"{on?.GetType().Name} {on?.ActualWidth:0}x{on?.ActualHeight:0}, {spent.Elapsed.TotalMilliseconds:0.0} ms");
            return;
        }
        for (var n = 0; n < 12; n++)
        {
            var spent = new System.Diagnostics.Stopwatch();
            double worst = 0;
            var dev = Environment.GetEnvironmentVariable("FILEMIND_DEV_THEN");
            if (n == 0 && dev is { Length: > 0 }) { Select(dev); await Task.Delay(1500); }
            for (var i = 0; i <= 30; i++)
            {
                var before = spent.Elapsed.TotalMilliseconds;
                spent.Start(); GuidesAt(new(to.X - 300 + 10 * i, to.Y - 90 + 3 * i)); spent.Stop();
                worst = Math.Max(worst, spent.Elapsed.TotalMilliseconds - before);
                await Task.Delay(16);
            }
            if (n < 3) App.Log("guides", null, $"{spent.Elapsed.TotalMilliseconds / 31:0.00} ms a move, worst {worst:0.0}");
            await Task.Delay(1500);
        }
    }

    public void ApplyGlass()
    {
        try
        {
            var st = AppRuntime.Current.Settings;
            byte a(double v) => (byte)(Math.Clamp(v, 0.05, 1) * 255);
            var p = ThemeEngine.Find(st.Theme);
            ThemeEngine.Apply(st, Root);
            _contrast = ThemeEngine.HighContrast;
            HideGuides();
            _light.Recolour();
            Pages.LibraryPage.Current?.ApplySurface();
            (ContentFrame.Content as Pages.ViewerPage)?.ApplySurface();
            App.Launcher?.ApplyTheme();
            var bar = AppWindow.TitleBar;
            var dark = p.Dark || _tour is not null;
            var fg = dark ? Colors.White : Windows.UI.Color.FromArgb(255, 24, 24, 28);
            bar.ButtonForegroundColor = fg; bar.ButtonHoverForegroundColor = fg; bar.ButtonPressedForegroundColor = fg;
            bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(0x80, fg.R, fg.G, fg.B);
            var hov = Windows.UI.Color.FromArgb(dark ? (byte)0x24 : (byte)0x1A, fg.R, fg.G, fg.B);
            bar.ButtonHoverBackgroundColor = hov; bar.ButtonPressedBackgroundColor = hov;
            var amoled = p.Key == "amoled" && !st.Glass;
            SystemBackdrop = !ThemeEngine.Liquid ? null : Backdrop(p);
            Root.Background = new SolidColorBrush(amoled ? Colors.Black : ThemeEngine.Liquid ? Colors.Transparent : p.Panel);
            if (amoled) { RailCard.Background = new SolidColorBrush(Colors.Black); PanelCard.Background = new SolidColorBrush(Colors.Black); BuildRail(); return; }
            RailCard.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(a(ThemeEngine.RailOpacity(st)), p.Rail.R, p.Rail.G, p.Rail.B));
            PanelCard.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(a(ThemeEngine.PanelOpacity(st)), p.Panel.R, p.Panel.G, p.Panel.B));
            BuildRail();
        }
        catch (Exception ex) { App.Log("glass", ex, ""); }
    }

    // Opens where it was closed, as long as that spot is still on a connected display.
    private void RestorePlacement()
    {
        var st = AppRuntime.Current.Settings;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int w = Math.Min(1400, area.Width), h = Math.Min(900, area.Height);
        int x = area.X + (area.Width - w) / 2, y = area.Y + (area.Height - h) / 2;
        if (st.WinX != int.MinValue && st.WinW >= 800 && st.WinH >= 560)
        {
            var rect = new RectInt32(st.WinX, st.WinY, st.WinW, st.WinH);
            if (DisplayArea.GetFromRect(rect, DisplayAreaFallback.None) is not null) (x, y, w, h) = (rect.X, rect.Y, rect.Width, rect.Height);
        }
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        if (st.WinMax && AppWindow.Presenter is OverlappedPresenter pr) pr.Maximize();
    }

    private void SavePlacement()
    {
        try
        {
            var st = AppRuntime.Current.Settings;
            var max = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
            st.WinMax = max;
            if (!max && AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized })
            {
                st.WinX = AppWindow.Position.X; st.WinY = AppWindow.Position.Y;
                st.WinW = AppWindow.Size.Width; st.WinH = AppWindow.Size.Height;
            }
            st.Save(AppRuntime.Current.Paths);
        }
        catch (Exception ex) { App.Log("placement", ex, null); }
    }

    // The shortcuts a Windows app is expected to have: Ctrl+1..4 for the destinations, Ctrl+, for settings.
    private void AddShortcuts()
    {
        void Add(Windows.System.VirtualKey key, string tag)
        {
            var a = new KeyboardAccelerator { Key = key, Modifiers = Windows.System.VirtualKeyModifiers.Control };
            a.Invoked += (_, e) => { if (_tour is null && Shell.Visibility == Visibility.Visible && Shell.IsHitTestVisible) Select(tag); e.Handled = true; };
            Root.KeyboardAccelerators.Add(a);
        }
        Add(Windows.System.VirtualKey.Number1, "library");
        Add(Windows.System.VirtualKey.Number2, "folders");
        Add(Windows.System.VirtualKey.Number3, "discover");
        Add(Windows.System.VirtualKey.Number4, "duplicates");
        Add(Windows.System.VirtualKey.K, "quick");
        Add((Windows.System.VirtualKey)188, "settings"); // Ctrl+,
        var undo = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Z, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        undo.Invoked += (sender, e) =>
        {
            if (FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or RichEditBox or PasswordBox) return;      // there it takes back typing
            e.Handled = true;
            if (UndoButton.Content is not "Undo" || !TakeOffer()) _ = UndoAsync(null);      // the notice in the corner is about the latest thing
        };
        Root.KeyboardAccelerators.Add(undo);
        void Nav(Windows.System.VirtualKey key, Func<Task> go)
        {
            var a = new KeyboardAccelerator { Key = key, Modifiers = Windows.System.VirtualKeyModifiers.Menu };
            a.Invoked += async (_, e) => { e.Handled = true; if (_tour is null) await go(); };
            Root.KeyboardAccelerators.Add(a);
        }
        Nav(Windows.System.VirtualKey.Left, GoBackAnyAsync);
        Nav(Windows.System.VirtualKey.Right, GoForwardAnyAsync);
        var esc = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        esc.Invoked += (_, e) => { if (SettingsScrim.Visibility == Visibility.Visible) { CloseSettings(); e.Handled = true; } };
        Root.KeyboardAccelerators.Add(esc);
    }

    public sealed record Place(string Page, Pages.LibraryState? Library = null, Pages.ViewerRequest? Viewer = null, double Scroll = 0);

    private static bool SamePlace(Place a, Place b) => a.Page == b.Page && a.Page switch
    {
        "library" => a.Library?.Key == b.Library?.Key,
        "viewer" => a.Viewer?.Item.Id == b.Viewer?.Item.Id,
        _ => true,
    };

    private readonly FileMind.Core.NavHistory<Place> _history = new(SamePlace);

    private void CaptureCurrent()
    {
        if (_history.Current is { Page: "library" } cur && ContentFrame.Content is Pages.LibraryPage lp && lp.IsLoaded)
            _history.ReplaceCurrent(cur with { Scroll = lp.ScrollOffset });
    }

    private void Go(Place place)
    {
        CaptureCurrent();
        _history.Visit(place);
        Show(place);
        SyncNav();
    }

    private void NavigateOnce<T>() where T : Page
    {
        if (ContentFrame.Content is not T)
            ContentFrame.Navigate(typeof(T), null, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
    }

    internal Pages.ViewerPage? DevViewer => ContentFrame.Content as Pages.ViewerPage;

    private void Show(Place place)
    {
        HideGuides();
        AutoScroll.Stop();
        FrameWatch.Mark(place.Page);
        switch (place.Page)
        {
            case "library":
                NavigateOnce<Pages.LibraryPage>();
                Pages.LibraryPage.Current?.Present(place.Library, place.Scroll);
                break;
            case "folders": NavigateOnce<Pages.FoldersPage>(); break;
            case "discover": NavigateOnce<Pages.DiscoverPage>(); break;
            case "spaces": NavigateOnce<Pages.SpacesPage>(); break;
            case "duplicates": NavigateOnce<Pages.DuplicatesPage>(); break;
            case "viewer" when place.Viewer is not null: ContentFrame.Navigate(typeof(Pages.ViewerPage), place.Viewer, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo()); break;
        }
        if (place.Page != "viewer") _current = place.Page;
        MarkNav(_current);
    }

    public void GoLibrary(Pages.LibraryState state)
    {
        if (AppRuntime.Current.Settings.RememberActivity && state.Q.DirectoryPath is { Length: > 0 } path)
        {
            var rt = AppRuntime.Current;
            var visits = rt.Settings.FolderVisits;
            visits[path] = visits.GetValueOrDefault(path) + 1;
            rt.Settings.FolderSeen[path] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            try { rt.Settings.Save(rt.Paths); } catch (Exception ex) { App.Log("folder-history", ex, path); }
        }
        Go(new Place("library", state));
    }
    public void OpenViewer(Pages.ViewerRequest request)
    {
        Go(new Place("viewer", Viewer: request));
    }

    /// <summary>Quick search handing a file over: bring the window up and open the file in the viewer,
    /// with the rest of its folder to step through.</summary>
    public async void OpenFromQuickSearch(Core.FileItem file)
    {
        try
        {
            App.ShowMain();
            var near = await AppRuntime.Current.Api!.GetFilesAsync(
                new Core.FileQuery { DirectoryPath = System.IO.Path.GetDirectoryName(file.Path), Sort = "mtime" }, 400, 0);
            var list = near.Files.Any(f => f.Id == file.Id) ? near.Files : [file];
            OpenViewer(new Pages.ViewerRequest(list.First(f => f.Id == file.Id), list));
        }
        catch (Exception ex)
        {
            App.Log("quick-search-open", ex, ex.Message);
            try { OpenViewer(new Pages.ViewerRequest(file, [file])); } catch (Exception) { }
        }
    }
    public void ViewerMoved(Pages.ViewerRequest request)
    {
        Pages.LibraryPage.Current?.RememberFile(request.Item);
        if (_history.Current is { Page: "viewer" } cur) _history.ReplaceCurrent(cur with { Viewer = request });
    }
    public void GoHome() => Go(new Place("library", Pages.LibraryState.Home(Pages.LibraryPage.Current?.CurrentSort ?? "mtime")));

    /// <summary>Back from wherever you are, returning to the Library's previous view and scroll position.</summary>
    public async Task GoBackAnyAsync()
    {
        if (SettingsScrim.Visibility == Visibility.Visible) { CloseSettings(); return; }
        CaptureCurrent();
        if (_history.Back() is { } place) Show(place);
        SyncNav();
        await Task.CompletedTask;
    }

    public async Task GoForwardAnyAsync()
    {
        if (SettingsScrim.Visibility == Visibility.Visible) return;
        CaptureCurrent();
        if (_history.Forward() is { } place) Show(place);
        SyncNav();
        await Task.CompletedTask;
    }

    private void SyncRail(Type page)
    {
        var tag = page == typeof(Pages.LibraryPage) ? "library" : page == typeof(Pages.FoldersPage) ? "folders" : page == typeof(Pages.DiscoverPage) ? "discover" : page == typeof(Pages.SpacesPage) ? "spaces" : page == typeof(Pages.DuplicatesPage) ? "duplicates" : null;
        if (tag is null || tag == _current) return;
        _current = tag;
        MarkNav(tag);
    }

    private static Windows.UI.Color Color(byte a, byte r, byte g, byte b) => Windows.UI.Color.FromArgb(a, r, g, b);

    private bool _booting, _devPageDone, _firstBoot = true;
    private int _restarts;
    private DateTime _lastRestart = DateTime.MinValue;

    private async Task BootAsync()
    {
        if (_booting) return;
        _booting = true;
        try
        {
            // Second launch onwards: show the last Library view straight away while the engine starts behind it.
            FileMind.Core.LibrarySnapshot? snap = null;
            if (_firstBoot && Environment.GetEnvironmentVariable("FILEMIND_DEV_PAGE") is not "opening")
                snap = await Task.Run(() => FileMind.Core.LibrarySnapshot.Load(AppRuntime.Current.Paths));
            _firstBoot = false;
            FrameWatch.Start();          // FILEMIND_DEV_FPS=1: write frame timings, so "smooth" can be checked
            if (Environment.GetEnvironmentVariable("FILEMIND_DEV_FPS") == "scroll")
            {
                var warm = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                warm.Tick += (_, _) => { warm.Stop(); Pages.LibraryPage.Current?.DevScrollExercise(); };
                warm.Start();
            }
            SetupFrame.Navigate(typeof(Pages.SetupPage));
            var setup = (Pages.SetupPage)SetupFrame.Content;
            // A new person gets the tour while the engine starts and its model downloads behind it.
            var dev = Environment.GetEnvironmentVariable("FILEMIND_DEV_PAGE");
            _ = int.TryParse(Environment.GetEnvironmentVariable("FILEMIND_DEV_STEP"), out var step);
            if (_tour is null && (dev == "welcome" || string.IsNullOrEmpty(dev) && AppRuntime.Current.Settings.WelcomeDue(snap is not null)))
                OpenTour(false, [], step);
            if (_tour is not null && dev == "welcome" && step == 0) _ = _tour.DevWalkAsync(int.TryParse(Environment.GetEnvironmentVariable("FILEMIND_DEV_EACH"), out var each) ? each : 3000, Environment.GetEnvironmentVariable("FILEMIND_DEV_FOLDER"));
            if (_tour is not null)
            {
                setup.Progress += (text, part) => { if (_tour is { } t) { t.Visibility = Visibility.Visible; t.Status(text, part); } };
                setup.Failed += () => { if (_tour is { } t) t.Visibility = Visibility.Collapsed; };
            }
            if (snap is not null)
            {
                Pages.TileVm.DiskThumbs = snap.ThumbsDir;
                Pages.LibraryPage.Seed = snap;
                setup.NeedsAttention += () => DispatcherQueue.TryEnqueue(() => SetupFrame.Visibility = Visibility.Visible);
                Shell.IsHitTestVisible = false;
                Shell.Visibility = Visibility.Visible;
                QueueTitleRegions();
                Select("library");
                SetCount("library", snap.Total > 0 ? snap.Total.ToString("N0") : "");
                BootClock.Mark("snapshot");
            }
            else SetupFrame.Visibility = Visibility.Visible;
            if (App.Launcher is null)
            {
                // The quick search window is built while the engine is still starting, once the first pictures are up.
                var soon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                soon.Tick += (_, _) => { soon.Stop(); App.StartLauncher(); };
                soon.Start();
            }
            await setup.RunAsync();
            if (Environment.GetEnvironmentVariable("FILEMIND_DEV_PAGE") == "opening") await Task.Delay(60000);   // screenshot helper: hold the opening screen
            try { Pages.TileVm.DiskThumbs = Path.Combine(AppRuntime.Current.StorageFolders().Data, "thumbs"); } catch (Exception) { }
            Shell.IsHitTestVisible = true;
            Shell.Visibility = Visibility.Visible;
            BootClock.Mark("shell");
            QueueTitleRegions();
            // The Library is created first, even when something else is shown, so its filters already sit in the sidebar.
            if (snap is null) Select("library");
            else RunDevPage();
            if (snap is not null) { try { if (Pages.LibraryPage.Current is { } lib) await lib.GoLiveAsync(); } catch (Exception ex) { App.Log("boot", ex, ex.Message); } }
            Pages.LibraryPage.Seed = null;
            if (_tour is { } tour) { tour.Status(null, null); tour.TakeFocus(); }
            await AddChosenFoldersAsync();
            Updater.StartBackground();
            OcrService.Start();
            // The opening screen fades away over the Library (about a quarter of a second); nothing waits for it.
            var opening = SetupFrame;
            Pages.Anim.Out(opening, 250, () => { opening.Visibility = Visibility.Collapsed; opening.Content = null; });
        }
        catch (Exception ex) { App.Log("boot", ex, ex.Message); }
        finally { _booting = false; }
        if (!AppRuntime.Current.Host.IsRunning) await WatchEngineAsync();      // it ended while the pages were being put up
    }

    // ---- The welcome tour, over everything ----
    private Pages.WelcomeTour? _tour;
    private IReadOnlyList<string> _chosen = [];

    private void OpenTour(bool again, IEnumerable<string> have, int step = 0)
    {
        var tour = _tour = new Pages.WelcomeTour(again, have, step);
        Canvas.SetZIndex(tour, 10);
        Root.Children.Add(tour);
        ApplyGlass();                 // the window buttons turn white
        QueueTitleRegions();
        tour.Finished += async folders =>
        {
            AppRuntime.Current.Settings.Welcome = "done";
            try { AppRuntime.Current.Settings.Save(AppRuntime.Current.Paths); } catch (Exception ex) { App.Log("welcome", ex, ex.Message); }
            _chosen = folders;
            var added = AddChosenFoldersAsync();       // when the engine is still starting, BootAsync does this once it is up
            Pages.Anim.Out(tour, 320, () =>
            {
                Root.Children.Remove(tour);
                if (ReferenceEquals(_tour, tour)) _tour = null;
                ApplyGlass();
                QueueTitleRegions();
            });
            await added;
        };
    }

    /// <summary>The tour again, from Settings.</summary>
    public async Task ShowTourAsync()
    {
        if (_tour is not null) return;
        IEnumerable<string> have = [];
        try { have = (await AppRuntime.Current.Api!.GetRootsAsync()).Select(r => r.Path); } catch (Exception ex) { App.Log("welcome", ex, ex.Message); }
        CloseSettings();
        OpenTour(true, have);
    }

    /// <summary>Hands the folders chosen in the tour to the engine, once both are there.</summary>
    private async Task AddChosenFoldersAsync()
    {
        if (_chosen.Count == 0 || Shell.Visibility != Visibility.Visible || Pages.LibraryPage.Current is not { } library) return;
        var folders = _chosen;
        _chosen = [];
        await library.AddFoldersAsync(folders);
    }

    /// <summary>If the engine process ever dies underneath the app, bring it back (up to three times a minute).</summary>
    private async Task WatchEngineAsync()
    {
        try
        {
            if (_booting || Shell.Visibility != Visibility.Visible) return;
            if (AppRuntime.Current.Host.IsRunning) return;
            if (DateTime.UtcNow - _lastRestart > TimeSpan.FromMinutes(1)) _restarts = 0;
            if (_restarts >= 3) return;
            _restarts++; _lastRestart = DateTime.UtcNow;
            App.Log("watchdog", null, $"engine is not running, restarting ({_restarts}/3)");
            await RestartEngineAsync();
        }
        catch (Exception ex) { App.Log("watchdog", ex, ex.Message); }
    }

    /// <summary>Back through the setup flow, for example after the engine edition was changed.</summary>
    public async Task RestartEngineAsync()
    {
        AppRuntime.Current.Host.Stop();
        ContentFrame.CacheSize = 0; ContentFrame.Content = null; ContentFrame.CacheSize = 10;   // drop cached pages that hold the old engine's data
        await BootAsync();
    }

    // ---- Undo: whatever a page does to files, the engine keeps the way back and this bar offers it ----
    private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(7) };
    private int _undoId, _newest;
    private string _newestText = "";
    private bool _undoing;

    private async Task OfferUndoAsync()
    {
        try
        {
            if (AppRuntime.Current.Api is not { } api) return;
            var step = await api.LatestUndoAsync();
            if (step.Id < _newest || (step.Id, step.Text) == (_newest, _newestText)) return;       // the last action changed nothing (they were in that space already)
            (_undoId, _newest, _newestText) = (step.Id, step.Id, step.Text);
            SayUndo(step.Text, true);
        }
        catch (Exception ex) { App.Log("undo-offer", ex, null); }
    }

    private Action? _offered;

    private void SayUndo(string text, bool offer) => Say(text, offer ? "Undo" : null, () => _ = UndoAsync(_undoId));

    internal Task DevUndoAsync() => UndoAsync(null);
    /// <summary>Screenshot helper: presses the button in the corner.</summary>
    internal void DevAccept() => TakeOffer();
    internal bool OfferOpen => UndoTray.IsOpen;

    /// <summary>Does what the notice in the corner offers, and puts the notice away.</summary>
    private bool TakeOffer()
    {
        if (!UndoTray.IsOpen || UndoButton.Visibility != Visibility.Visible || _offered is not { } act) return false;
        UndoTray.IsOpen = false;
        act();
        return true;
    }

    /// <summary>A line in the corner with one thing that can be done about it.</summary>
    public void Offer(string text, string button, Action act) => Say(text, button, act);

    private void Say(string text, string? button, Action act)
    {
        UndoTray.Message = text;
        _offered = act;
        UndoButton.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        UndoButton.Content = button;
        Pages.Ui.Tip(UndoButton, button == "Undo" ? "Undo (Ctrl+Z)" : button ?? "");
        UndoTray.IsOpen = true;
        _undoTimer.Stop(); _undoTimer.Start();
    }

    /// <summary>All files that were rejected, selected.</summary>
    public void ReviewRejected()
    {
        UndoTray.IsOpen = false;
        Pages.ViewerPage.RejectedNow.Clear();
        Pages.LibraryPage.Request = new Pages.LibraryRequest(new Core.FileQuery { Tag = Core.TagInfo.Rejected }, "Rejected");
        ShowLibrary();
        _ = Pages.LibraryPage.Current?.SelectOnArrivalAsync(Core.TagInfo.Rejected);
    }

    private void Undo_PointerEntered(object sender, PointerRoutedEventArgs e) => _undoTimer.Stop();
    private void Undo_PointerExited(object sender, PointerRoutedEventArgs e) => _undoTimer.Start();
    private void Undo_Click(object sender, RoutedEventArgs e) => TakeOffer();

    /// <summary>Takes back the latest thing that was done to files, or this one, and lets the page on screen show it.</summary>
    private async Task UndoAsync(int? id)
    {
        if (_undoing || _tour is not null || AppRuntime.Current.Api is not { } api) return;
        _undoing = true;
        try
        {
            var began = System.Diagnostics.Stopwatch.GetTimestamp();
            var step = await api.UndoAsync(id);
            if (step.Id == 0) { SayUndo("Nothing to undo.", false); return; }
            SayUndo(step.Outcome, false);
            if (ContentFrame.Content is Pages.ViewerPage viewer) await viewer.AfterUndoAsync(step);          // what is on screen first
            FrameWatch.Note($"undone after {System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms: {step.Text}");
            if (Pages.LibraryPage.Current is { } library) await library.AfterUndoAsync(step);
            if (ContentFrame.Content is Pages.DuplicatesPage duplicates && !step.Marks) await duplicates.ScanAsync();
            FrameWatch.Note($"everything up to date after {System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms");
        }
        catch (Exception ex) { App.Log("undo", ex, ex.Message); SayUndo("Couldn't undo that.", false); }
        finally { _undoing = false; }
    }

    // ---- Exports: a corner card that follows the engine's export queue until it is empty ----
    private readonly DispatcherTimer _exportTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _exportHooked, _exportBusy;
    private string? _exportLast;

    /// <summary>Called after exports are queued: shows the card and keeps it up to date until they finish.</summary>
    public void WatchExports()
    {
        if (!_exportHooked) { _exportHooked = true; _exportTimer.Tick += async (_, _) => await PollExportsAsync(); }
        ExportTray.Title = "Exporting"; ExportTray.Message = ""; ExportTray.Severity = InfoBarSeverity.Informational; ExportTray.IsClosable = false;
        ExportBar.Visibility = Visibility.Visible; ExportBar.IsIndeterminate = true;
        ExportAction.Content = "Cancel"; ExportAction.Visibility = Visibility.Visible; _exportDone = false;
        ExportTray.IsOpen = true;
        _exportTimer.Interval = TimeSpan.FromMilliseconds(80);           // a picture is ready at once; a film is asked about twice a second
        _exportTimer.Start();
        _ = PollExportsAsync();
    }

    private async Task PollExportsAsync()
    {
        if (_exportBusy || AppRuntime.Current.Api is not { } api) return;
        _exportBusy = true;
        if (_exportTimer.Interval.TotalMilliseconds < 500) _exportTimer.Interval = TimeSpan.FromMilliseconds(Math.Min(500, _exportTimer.Interval.TotalMilliseconds * 1.5));
        try
        {
            var jobs = await api.GetExportJobsAsync();
            var active = jobs.Where(j => j.Active).ToList();
            if (active.Count > 0)
            {
                var now = active.FirstOrDefault(j => j.Status != "queued") ?? active[0];
                ExportTray.Title = jobs.Count == 1 ? "Exporting" : $"Exporting {jobs.Count - active.Count + 1} of {jobs.Count}";
                ExportTray.Message = now.Status == "cancelling" ? "Stopping…" : now.Name;
                ExportBar.IsIndeterminate = now.Progress <= 0;
                ExportBar.Value = now.Progress;
                return;
            }
            _exportTimer.Stop();
            if (jobs.Count == 0) { ExportTray.IsOpen = false; return; }
            var done = jobs.Where(j => j.Status == "done").ToList();
            var failed = jobs.Where(j => j.Status == "error").ToList();
            ExportTray.Title = failed.Count > 0 ? (done.Count > 0 ? $"Exported {done.Count:N0}, {failed.Count:N0} failed" : "Export failed")
                : done.Count == 1 ? "Exported" : done.Count > 1 ? $"Exported {done.Count:N0} files" : "Export cancelled";
            ExportTray.Message = failed.Count > 0 ? $"{failed[0].Name}: {failed[0].Error}" : done.Count == 1 ? done[0].Name
                : done.Count > 1 ? Path.GetDirectoryName(done[^1].Output) ?? "" : "Nothing was saved.";
            _exportLast = done.Count > 0 ? done[^1].Output : null;
            ExportBar.Visibility = Visibility.Collapsed;
            ExportTray.Severity = failed.Count > 0 ? InfoBarSeverity.Error : done.Count > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
            _exportDone = true;
            ExportAction.Content = "Show in folder";
            ExportAction.Visibility = _exportLast is null ? Visibility.Collapsed : Visibility.Visible;
            ExportTray.IsClosable = true;
            await api.ClearExportsAsync();
        }
        catch (Exception ex) { App.Log("export-poll", ex, ex.Message); }
        finally { _exportBusy = false; }
    }

    private bool _exportDone;

    private async void ExportAction_Click(object sender, RoutedEventArgs e)
    {
        if (_exportDone) { ExportShow(); return; }
        try
        {
            if (AppRuntime.Current.Api is not { } api) return;
            foreach (var job in (await api.GetExportJobsAsync()).Where(j => j.Active)) await api.CancelExportAsync(job.Id);
        }
        catch (Exception ex) { App.Log("export-cancel", ex, ex.Message); }
    }

    private void ExportShow()
    {
        try
        {
            if (_exportLast is not null && File.Exists(_exportLast))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{_exportLast}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { App.Log("export-show", ex, ex.Message); }
        ExportTray.IsOpen = false;
    }

    private void ExportClose_Click(InfoBar sender, object args) => ExportTray.IsOpen = false;

    /// <summary>Pages put their own sidebar content (the Library's filters) into the rail through this.</summary>
    public void SetSidebar(UIElement? content)
    {
        if (ReferenceEquals(SidebarHost.Content, content)) return;
        SidebarHost.Content = content;

    }

    /// <summary>Full screen for the viewer: the window fills the display and the title bar and sidebar step aside.</summary>
    private OverlappedPresenter? _normalPresenter;
    public void SetImmersive(bool on)
    {
        try
        {
            if (on) _normalPresenter = AppWindow.Presenter as OverlappedPresenter;
            if (!on && _normalPresenter != null) AppWindow.SetPresenter(_normalPresenter);
            else AppWindow.SetPresenter(on ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
            TitleBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            RailColumn.Width = new GridLength(on ? 0 : 268);
            RailCard.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            TopBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            QueueTitleRegions();
        }
        catch (Exception ex) { App.Log("immersive", ex, ex.Message); }
    }

    /// <summary>Other pages hand the Library a request (set on LibraryPage.Request) and bring it to the front.</summary>
    public void ShowLibrary()
    {
        if (Pages.LibraryPage.Request is { } request) { Pages.LibraryPage.Request = null; GoLibrary(Pages.LibraryState.From(request)); }
        else GoHome();
    }
    public void ShowPage(string tag) => Select(tag);

    private void Rail_Click(object sender, RoutedEventArgs e) => Select((string)((FrameworkElement)sender).Tag);

    private void Select(string tag)
    {
        switch (tag)
        {
            case "library": ShowLibraryPage(); break;
            case "folders" or "discover" or "spaces" or "duplicates": Go(new Place(tag)); break;
            case "settings": OpenSettings(); break;
            case "quick": App.Launcher?.Toggle(); break;
        }
    }

    private void MarkNav(string tag)
    {
        if (tag == "spaces") tag = "discover";
        foreach (var item in Nav.MenuItems.OfType<NavigationViewItem>())
        {
            var selected = (string)item.Tag == tag;
            if (item.Content is Grid row && row.Children.LastOrDefault() is FontIcon icon)
                icon.Foreground = (Brush)Application.Current.Resources[selected ? "AccentBrush" : "GlassTextPrimaryBrush"];
            if (selected && !ReferenceEquals(Nav.SelectedItem, item)) Nav.SelectedItem = item;
        }
    }

    // The rail has four fixed destinations. Disable the stock pane's inner scroll viewers only.
    private void Nav_Loaded(object sender, RoutedEventArgs args)
    {
        static void DisableScroll(DependencyObject node)
        {
            if (node is ScrollViewer scroll)
            {
                scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
                scroll.VerticalScrollMode = ScrollMode.Disabled;
                scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
                scroll.HorizontalScrollMode = ScrollMode.Disabled;
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                DisableScroll(VisualTreeHelper.GetChild(node, i));
        }
        DisableScroll(Nav);
    }

    private void Nav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag is not string tag) return;
        Select(tag);
    }

    private string _current = "library";

    private static readonly (string Key, string Label)[] Destinations =
        [("library", "Library"), ("folders", "Folders"), ("discover", "Discover"), ("duplicates", "Duplicates")];

    private readonly Dictionary<string, TextBlock> _counts = [];

    /// <summary>Builds the sidebar destinations: an accent-coloured icon, the name, and a quiet count on the right.</summary>
    public void BuildRail()
    {
        if (Nav.MenuItems.Count != 0) { MarkNav(_current); return; }
        var glyphs = new Dictionary<string, string> { ["library"] = "", ["discover"] = "", ["folders"] = "", ["duplicates"] = "" };
        foreach (var (key, label) in Destinations)
        {
            var row = new Grid { ColumnSpacing = 11, Margin = new Thickness(-9, 0, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = label, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
            var count = new TextBlock { Text = "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)Application.Current.Resources["GlassTextTertiaryBrush"] };
            Grid.SetColumn((TextBlock)row.Children[0], 1);
            Grid.SetColumn(count, 2); row.Children.Add(count);
            _counts[key] = count;
            var icon = new FontIcon { Glyph = glyphs[key], FontSize = 15.5, Foreground = (Brush)Application.Current.Resources["AccentBrush"] };
            row.Children.Add(icon);
            var item = new NavigationViewItem { Tag = key, Content = row, MinHeight = 38, Height = 38, Padding = new Thickness(4, 0, 8, 0), CornerRadius = new CornerRadius(9) };
            if (key == "folders")
            {
                ToolTipService.SetToolTip(item, "Right-click for pinned folders");
                item.RightTapped += (_, e) =>
                {
                    e.Handled = true;
                    var menu = Pages.Ui.Inside(new MenuFlyout());
                    foreach (var path in AppRuntime.Current.Settings.PinnedFolders)
                    {
                        var entry = new MenuFlyoutItem { Text = path };
                        entry.Click += (_, _) =>
                        {
                            var query = new Core.FileQuery { DirectoryPath = path, Sort = Pages.LibraryPage.Current?.CurrentSort ?? "mtime" };
                            GoLibrary(Pages.LibraryState.From(new Pages.LibraryRequest(query, System.IO.Path.GetFileName(path))));
                        };
                        menu.Items.Add(entry);
                    }
                    if (menu.Items.Count == 0)
                        menu.Items.Add(new MenuFlyoutItem { Text = "Right-click a folder card to pin it", IsEnabled = false });
                    menu.ShowAt(item, e.GetPosition(item));
                };
            }
            Nav.MenuItems.Add(item);
        }
        MarkNav(_current);
    }

    /// <summary>Shows a count next to a destination ("" hides it). Pages call this when they learn a better number.</summary>
    public void SetCount(string key, string text) { if (_counts.TryGetValue(key, out var t)) t.Text = text; }

    private void Quick_Click(object sender, RoutedEventArgs e) => App.Launcher?.Toggle();

    private void ShowLibraryPage()
    {
        if (SettingsScrim.Visibility == Visibility.Visible) CloseSettings();
        GoHome();
        RunDevPage();
    }

    /// <summary>Goes through the pages and lists what a screen reader could not name.</summary>
    private async Task DevNamesAsync()
    {
        await Task.Delay(2500);
        NameCheck.Run("library", Root);
        foreach (var page in new[] { "folders", "discover", "spaces", "duplicates" }) { Select(page); await Task.Delay(2500); NameCheck.Run(page, Root); }
        Select("library"); await Task.Delay(1000);
        Pages.LibraryPage.Current?.DevOpenFirst(); await Task.Delay(2500); NameCheck.Run("viewer", Root);
        await GoBackAnyAsync(); await Task.Delay(800);
        OpenSettings(); await Task.Delay(1500); NameCheck.Run("settings", Root);
    }

    private void RunDevPage()
    {
        if (!_devPageDone && AppRuntime.Current.Api is not null)
        {
            // Screenshot helper: land on another page, with the Library already built behind it.
            var dev = Environment.GetEnvironmentVariable("FILEMIND_DEV_PAGE");
            if (!_devPageDone && dev == "nav-cycle")
            {
                _devPageDone = true;
                _ = CheckNavigationAsync();
            }
            else if (!_devPageDone && dev == "clicks" && Pages.LibraryPage.Current is { } bench)
            {
                _devPageDone = true;
                _ = Task.Delay(2500).ContinueWith(_ => DispatcherQueue.TryEnqueue(() => _ = ClickBench.RunAsync(bench.DevSteps(this, Select), () => bench.DevPicturesIn)));
            }
            else if (!_devPageDone && dev == "person")
            {
                _devPageDone = true;
                _ = Pages.LibraryPage.Current?.DevPersonAsync().ContinueWith(_ => DispatcherQueue.TryEnqueue(async () => { await Task.Delay(4000); Select("discover"); }));
            }
            else if (!_devPageDone && dev == "keys")
            {
                _devPageDone = true;
                _ = Pages.LibraryPage.Current?.DevKeysAsync();
            }
            else if (!_devPageDone && dev == "names")
            {
                _devPageDone = true;
                _ = DevNamesAsync();
            }
            else if (!_devPageDone && dev is "folders" or "discover" or "spaces" or "duplicates")
            {
                _devPageDone = true;
                _ = Pages.LibraryPage.Current?.PrimeAsync();
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Select(dev));
            }
            else if (!_devPageDone && dev == "voice")
            {
                // Test helper: starts listening on its own a few seconds after launch (the log shows what happened).
                _devPageDone = true;
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                t.Tick += (_, _) => { t.Stop(); Pages.LibraryPage.Current?.ToggleVoice(); };
                t.Start();
            }
            else if (!_devPageDone && dev is "selection-bar" or "sources-open" or "name-groups" or "documents" or "sounds" or "leave-out" or "history" or "workspace" or "compare" or "versions" or "transcripts" or "tray" or "index-options")
            {
                _devPageDone = true;
                _ = Pages.LibraryPage.Current?.DevWorkspaceAsync(dev);
            }
            else if (!_devPageDone && dev is "timeline" or "timeline-jump" or "timeline-drag" or "autoscroll")
            {
                _devPageDone = true;
                _ = Pages.LibraryPage.Current?.DevTimelineAsync(dev);
            }
            else if (!_devPageDone && dev is "stack" or "undo" or "bin" or "marks")
            {
                _devPageDone = true;
                _ = DevTakesAsync(dev);
            }
            else if (!_devPageDone && dev is "menu-layout" or "menu-sort" or "menu-filters" or "menu-project")
            {
                _devPageDone = true;
                _ = Pages.LibraryPage.Current?.DevOpenAsync(dev);
            }
            else if (!_devPageDone && dev == "guides")
            {
                _devPageDone = true;
                _ = DevGuidesAsync();
            }
            else if (!_devPageDone && dev == "tour-again")
            {
                _devPageDone = true;
                _ = Task.Delay(1500).ContinueWith(_ => DispatcherQueue.TryEnqueue(async () => { await ShowTourAsync(); if (_tour is { } t) await t.DevWalkAsync(400, null); }));
            }
            else if (!_devPageDone && dev == "text-layer")
            {
                // Screenshot helper: opens a picture and puts the words Windows found on top of it.
                _devPageDone = true;
                _ = CheckTextLayerAsync();
            }
            else if (!_devPageDone && dev == "viewer-speed")
            {
                _devPageDone = true;
                _ = CheckViewerSpeedAsync();
            }
            else if (!_devPageDone && dev == "viewer-return")
            {
                _devPageDone = true;
                _ = CheckViewerReturnAsync();
            }
            else if (!_devPageDone && dev == "library-scroll")
            {
                // Screenshot helper: scrolls the Library so the overlap between filters and destinations can be checked.
                _devPageDone = true;
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
                t.Tick += (_, _) => { t.Stop(); Pages.LibraryPage.Current?.DevScroll(); };
                t.Start();
            }
            else if (!_devPageDone && dev is "new-space" or "quick" or "quick-empty")
            {
                // Screenshot helper: opens the New space dialog, or the quick search window.
                _devPageDone = true;
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    if (dev == "new-space") { Select("spaces"); var t2 = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) }; t2.Tick += (_, _) => { t2.Stop(); (ContentFrame.Content as Pages.SpacesPage)?.DevNewSpace(); }; t2.Start(); }
                    else { if (dev == "quick") App.Launcher?.DevQuery("drum"); App.Launcher?.Toggle(); }
                };
                t.Start();
            }
            else if (!_devPageDone && dev is "settings" or "first-run")
            {
                // Screenshot helper: opens the Settings panel, or shows the first-run screen over the Library.
                _devPageDone = true;
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
                t.Tick += (_, _) => { t.Stop(); if (dev == "settings") OpenSettings(Environment.GetEnvironmentVariable("FILEMIND_DEV_THEN")); else Pages.LibraryPage.Current?.DevFirstRun(); };
                t.Start();
            }
            else if (!_devPageDone && dev == "library-say")
            {
                _devPageDone = true;
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                t.Tick += (_, _) => { t.Stop(); _ = Pages.LibraryPage.Current?.DevSayAsync((Environment.GetEnvironmentVariable("FILEMIND_DEV_SAY") ?? "").Split('|')); };
                t.Start();
            }
            else if (!_devPageDone && dev == "library-ref")
            {
                // Screenshot helper: shows a reference-picture search with words added to it.
                _devPageDone = true;
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
                t.Tick += (_, _) => { t.Stop(); _ = Pages.LibraryPage.Current?.DevReferenceAsync(); };
                t.Start();
            }
            else if (!_devPageDone && dev == "space-open")
            {
                // Screenshot helper: opens the first space in the Library so its suggestions strip can be captured.
                _devPageDone = true;
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
                t.Tick += async (_, _) =>
                {
                    t.Stop();
                    try
                    {
                        var first = (await AppRuntime.Current.Api!.GetProjectsAsync()).FirstOrDefault(p => !p.Smart);
                        if (first is null) return;
                        Pages.LibraryPage.Request = new Pages.LibraryRequest(new Core.FileQuery { Project = first.Id }, first.Name);
                        ShowLibrary();
                    }
                    catch (Exception ex) { App.Log("dev-space", ex, ex.Message); }
                };
                t.Start();
            }
            else if (!_devPageDone && dev is "viewer" or "viewer-mov" or "viewer-video" or "viewer-trim" or "viewer-export")
            {
                _devPageDone = true;
                _ = OpenDevViewerAsync(dev != "viewer");
                if (dev is "viewer-trim" or "viewer-export")
                {
                    var tt = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
                    tt.Tick += (_, _) => { tt.Stop(); if (dev == "viewer-export") (ContentFrame.Content as Pages.ViewerPage)?.DevExport(); else (ContentFrame.Content as Pages.ViewerPage)?.DevTrim(); };
                    tt.Start();
                }
            }
        }
    }

    private async Task CheckNavigationAsync()
    {
        try
        {
            await Task.Delay(2200);
            var rail = SidebarHost.Content;
            var pages = new Dictionary<string, object>();
            foreach (var name in new[] { "folders", "discover", "duplicates", "library", "folders", "discover", "duplicates", "library" })
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Select(name);
                var elapsed = clock.ElapsedMilliseconds;
                var cached = pages.TryGetValue(name, out var previous) && previous == ContentFrame.Content;
                pages[name] = ContentFrame.Content;
                App.Log("nav-cycle", null, $"{name} dispatch {elapsed}ms cached {cached} stable sidebar {ReferenceEquals(rail, SidebarHost.Content)}");
                await Task.Delay(640);
            }
        }
        catch (Exception ex) { App.Log("nav-cycle", ex, ex.Message); }
    }

    /// <summary>Screenshot helper: opens a stack, or marks a few files and takes it back.</summary>
    private async Task DevTakesAsync(string what)
    {
        try
        {
            await Task.Delay(int.TryParse(Environment.GetEnvironmentVariable("FILEMIND_DEV_WAIT"), out var wait) ? wait : 3000);
            if (ContentFrame.Content is not Pages.LibraryPage library) return;
            if (what == "stack") { await library.DevStackAsync(int.TryParse(Environment.GetEnvironmentVariable("FILEMIND_DEV_LEAST"), out var n) ? n : 3); return; }
            if (what == "marks")
            {
                library.DevOpenFirst();
                await Task.Delay(2500);
                if (ContentFrame.Content is not Pages.ViewerPage viewer) return;
                await viewer.DevMarksAsync(() => UndoAsync(null));
                await Task.Delay(1500);
                await GoBackAnyAsync();
                await Task.Delay(2500);
                ReviewRejected();
                return;
            }
            if (what == "bin") { await library.DevBinAsync(() => UndoAsync(null)); return; }
            await library.DevMarkAsync();
            await Task.Delay(4000);
            FrameWatch.Mark("undo");
            await UndoAsync(null);
            FrameWatch.Mark("undone");
        }
        catch (Exception ex) { App.Log("dev-takes", ex, ex.Message); }
    }

    private async Task CheckViewerReturnAsync()
    {
        try
        {
            await Task.Delay(3000);
            if (ContentFrame.Content is not Pages.LibraryPage library) return;
            library.DevScroll();
            await Task.Delay(700);
            var before = library.ScrollOffset;
            await OpenDevViewerAsync(false);
            await Task.Delay(1200);
            if (ContentFrame.Content is not Pages.ViewerPage viewer) throw new InvalidOperationException("Viewer did not open");
            await viewer.DevStepAsync();
            await GoBackAnyAsync();
            await Task.Delay(700);
            App.Log("viewer-return", null, $"same page: {ReferenceEquals(ContentFrame.Content, library)}, offset: {before} -> {library.ScrollOffset}");
        }
        catch (Exception ex) { App.Log("viewer-return", ex, ex.Message); }
    }

    /// <summary>Development aid: opens big photos and then clips one after another, and logs how long each took to appear.</summary>
    private async Task CheckViewerSpeedAsync()
    {
        try
        {
            await Task.Delay(3000);
            var api = AppRuntime.Current.Api!;
            foreach (var (kind, wide, steps, pause) in new[] { ("image", 2400, 24, 650), ("video", 0, 10, 900) })
            {
                var page = await api.GetFilesAsync(new Core.FileQuery { Kind = kind, MinWidth = wide > 0 ? wide : null }, steps + 1, 0);
                var times = new List<double>();
                Pages.ViewerPage.Timed = (_, ms) => times.Add(ms);
                OpenViewer(new Pages.ViewerRequest(page.Files[0], page.Files));
                await Task.Delay(1500);
                if (ContentFrame.Content is not Pages.ViewerPage viewer) return;
                for (var i = 0; i < steps; i++) { if (!viewer.DevNext()) break; await Task.Delay(pause); }
                var first = times.Count > 0 ? times[0] : 0; times.Sort();
                App.Log("viewer-speed", null, $"{kind}: {times.Count} shown, first {first:0} ms, median {(times.Count > 0 ? times[times.Count / 2] : 0):0}, p90 {(times.Count > 0 ? times[times.Count * 9 / 10] : 0):0}, worst {(times.Count > 0 ? times[^1] : 0):0}, memory {Environment.WorkingSet >> 20} MB");
                await GoBackAnyAsync();
                await Task.Delay(600);
            }
            Pages.ViewerPage.Timed = null;
        }
        catch (Exception ex) { App.Log("viewer-speed", ex, ex.Message); }
    }

    private async Task CheckTextLayerAsync()
    {
        try
        {
            await Task.Delay(3500);
            var api = AppRuntime.Current.Api!;
            var want = Environment.GetEnvironmentVariable("FILEMIND_DEV_TEXT_PATH");
            var page = await api.GetFilesAsync(new Core.FileQuery { Kind = "image" }, 400, 0);
            var pick = want is { Length: > 0 }
                ? page.Files.FirstOrDefault(f => f.Path.Equals(want, StringComparison.OrdinalIgnoreCase))
                : page.Files.FirstOrDefault();
            if (pick is null) { App.Log("text-layer", null, "no picture to open"); return; }
            OpenViewer(new Pages.ViewerRequest(pick, page.Files));
            await Task.Delay(1500);
            if (ContentFrame.Content is Pages.ViewerPage viewer) await viewer.DevReadTextAsync();
        }
        catch (Exception ex) { App.Log("text-layer", ex, ex.Message); }
    }

    /// <summary>Screenshot helper: opens the first library item (the first video with <paramref name="video"/>) in the viewer.</summary>
    private async Task OpenDevViewerAsync(bool video)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("FILEMIND_DEV_PAGE") == "viewer-mov" &&
                int.TryParse(Environment.GetEnvironmentVariable("FILEMIND_DEV_MOV_ID"), out var id))
            {
                var files = (await AppRuntime.Current.Api!.ResolveAsync([id])).Files;
                if (files.Count > 0) OpenViewer(new Pages.ViewerRequest(files[0], files));
                return;
            }
            var page = await AppRuntime.Current.Api!.GetFilesAsync(new Core.FileQuery { Kind = video ? "video" : "all" }, 40, 0);
            if (page.Files.Count > 0) OpenViewer(new Pages.ViewerRequest(page.Files[0], page.Files));
        }
        catch (Exception ex) { App.Log("dev-viewer", ex, ex.Message); }
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();
    private void CloseSettings_Click(object sender, RoutedEventArgs e) => CloseSettings();
    private void SettingsPanel_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => e.Handled = true;
    private void SettingsScrim_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => CloseSettings();

    /// <summary>Opens Settings, at one of its sections if one is named.</summary>
    internal void OpenSettings(string? section = null)
    {
        _settingsReturn = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Root.XamlRoot) as Control;
        SettingsFrame.Navigate(typeof(Pages.SettingsPage), section, new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
        SettingsFrame.BackStack.Clear();
        SettingsScrim.Visibility = Visibility.Visible;
        SettingsRail.IsChecked = true;
        ContentFrame.IsEnabled = false;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (SettingsScrim.Visibility == Visibility.Visible &&
                Microsoft.UI.Xaml.Input.FocusManager.FindFirstFocusableElement(SettingsPanel) is Control first)
                first.Focus(FocusState.Keyboard);
        });
        SyncNav();
    }

    private Control? _settingsReturn;

    private void CloseSettings()
    {
        SettingsRail.IsChecked = false;
        SettingsScrim.Visibility = Visibility.Collapsed;
        SettingsFrame.Content = null;
        ContentFrame.IsEnabled = true;
        if (_settingsReturn is { IsLoaded: true } prior) prior.Focus(FocusState.Keyboard);
        _settingsReturn = null;
        SyncNav();
    }
}
