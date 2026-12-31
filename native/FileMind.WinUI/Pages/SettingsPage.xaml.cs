using Microsoft.UI.Xaml.Automation;
using System.Diagnostics;
using FileMind.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace FileMind.Pages;

public sealed partial class SettingsPage : Page
{
    private static readonly (string Key, string Label)[] Layouts =
        [("masonry", "Masonry"), ("rows", "Rows"), ("contact", "Contact sheet"), ("story", "Story")];

    private bool _ready;
    private AppSettings St => AppRuntime.Current.Settings;

    public SettingsPage()
    {
        InitializeComponent();
        // Keep the native controls and their disabled states, but share the live app accent.
        foreach (var key in new[] { "ToggleSwitchFillOn", "ToggleSwitchStrokeOn", "SliderThumbBackground", "SliderTrackValueFill" })
        {
            Resources[key] = Ui.Brush("AccentBrush");
            Resources[key + "PointerOver"] = Ui.Brush("AccentFillBrush");
            Resources[key + "Pressed"] = Ui.Brush("AccentOnStrokeBrush");
        }
        Loaded += async (_, _) => await FillAsync();
        CacheBudget.SelectedIndex = St.ThumbnailMB switch { 64 => 0, 256 => 2, 512 => 3, _ => 1 };
        GlassSlider.Value = St.Transparency * 100;
        ActivitySwitch.IsOn = St.RememberActivity;
        SuggestionSwitch.IsOn = St.SearchSuggestions;
        HoverSwitch.IsOn = St.GlassHover;
        IconMotionSwitch.IsOn = St.IconMotion;
        GuidesSwitch.IsOn = St.PointerGuides;
        GlassSwitch.IsOn = St.Glass; GlassSlider.IsEnabled = St.Glass;
        DriveOpen.IsEnabled = KeepSwitch.IsEnabled = DriveCatalogue.Drive == null;
        Economy.IsOn = St.BatterySaver;
        VoicePause.SelectedIndex = Array.IndexOf(PauseOptions, St.VoicePauseMs);
        VoiceLanguage.SelectedIndex = Math.Max(0, Array.IndexOf(VoiceCodes, St.TinyLanguage));
        VoiceEngineBox.SelectedIndex = St.VoiceEngine == "windows" ? 1 : 0; ShowVoiceNote();
        BuildOrder();
        SecStorage.SizeChanged += (_, _) => CheckStorageVisibility();
        RecentSwitch.IsEnabled = false;
        _ = GalleryRules.FillAsync(r =>
        {
            RecentSwitch.IsOn = DriveCatalogue.Drive == null && r.WindowsRecent;
            RecentSwitch.IsEnabled = DriveCatalogue.Drive == null;
        });
        _ = ShowTagFilesAsync();
        ShowHotkey(); KeepSwitch.IsOn = St.KeepRunning;
        SimilarChoice.SelectedIndex = St.SimilarFiles == "side" ? 1 : 0;
        SizeSlider.Value = St.TileSize;
        GapSlider.Value = St.TileGap;
        NamesSwitch.IsOn = St.ShowNames;
        VolumeSlider.Value = St.Volume * 100;
        BuildAll(); BuildSections();
        // Let the visible controls paint before WinUI measures offscreen templates.
        foreach (var card in _laterCards = [SecSidebar, SecViewer, SecSearch, SecEngine, SecUpdates, SecFolders, SecPrivacy, SecAbout, SecStorage])
            card.Visibility = Visibility.Collapsed;
        Loaded += (_, _) => RevealCards();
        _ready = true;
        Labels(); GlassValue.Text = $"{GlassSlider.Value:0} %";
    }

    private readonly Border[] _laterCards;
    private int _revealed;

    private void RevealCards(bool all = false)
    {
        if (_revealed >= _laterCards.Length) return;
        var end = all ? _laterCards.Length : Math.Min(_laterCards.Length, _revealed + 2);
        while (_revealed < end)
        {
            var card = _laterCards[_revealed++];
            if (card == SecPrivacy) BuildPrivacy();
            card.Visibility = Visibility.Visible;
        }
        if (_revealed < _laterCards.Length)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (IsLoaded) RevealCards();
            });
    }

    private void Cache_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || CacheBudget.SelectedItem is not ComboBoxItem item) return;
        St.ThumbnailMB = int.Parse((string)item.Tag);
        TileVm.DropCache();
        Save();
    }

    private void Guides_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        St.PointerGuides = GuidesSwitch.IsOn;
        if (!St.PointerGuides) App.Window?.HideGuides();
        Save();
    }

    private void Similar_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        St.SimilarFiles = SimilarChoice.SelectedIndex == 1 ? "side" : "below";
        Save();
    }

    private void Speed_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || SpeedChoice.SelectedItem is not RadioButton r) return;
        St.IndexSpeed = (string)r.Tag;
        Save();
        App.Window?.AdjustPower();
    }

    // ---- the order of the Library's sidebar sections: drag a row to move it ----
    private void BuildOrder()
    {
        OrderList.Items.Clear();
        foreach (var key in LibraryPage.OrderedSectionKeys())
        {
            var name = LibraryPage.SidebarSections.First(s => s.Key == key).Name;
            var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(6, 8, 6, 8), Tag = key };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock { Text = "\uE76F", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("GlassTextTertiaryBrush") });
            var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1); row.Children.Add(label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, name);
            OrderList.Items.Add(row);
        }
    }

    private void Order_DragCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        var keys = OrderList.Items.OfType<FrameworkElement>().Select(r => (string)r.Tag).ToList();
        if (keys.SequenceEqual(LibraryPage.OrderedSectionKeys())) return;
        St.SidebarOrder = keys;
        Save(); LibraryPage.Current?.ApplySections();
    }

    private void OrderReset_Click(object sender, RoutedEventArgs e)
    {
        St.SidebarOrder = [];
        Save(); BuildOrder(); LibraryPage.Current?.ApplySections();
    }

    // A tile's name is always shown. The chosen tile gets the accent ring (set by the caller) and a small check in its corner.
    private static UIElement Tile(Border frame, bool selected, Brush accent)
    {
        if (!selected) return frame;
        var g = new Grid();
        g.Children.Add(frame);
        g.Children.Add(new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = accent, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 6, 0),
            Child = new TextBlock { Text = "\uE73E", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 10, Foreground = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        });
        return g;
    }

    private static TextBlock Label(string text, bool selected) => new()
    {
        Text = text, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        Foreground = Ui.Brush(selected ? "GlassTextPrimaryBrush" : "GlassTextSecondaryBrush"),
    };

    // ---- Section list: chips at the top that scroll to a card; the chip of the card in view is lit ----
    private readonly List<(string Name, FrameworkElement Card, ToggleButton Chip)> _sections = [];
    private bool _jumping;

    private void BuildPrivacy()
    {
        foreach (var (head, text) in Privacy.Parts.Select(p => (p.Head, p.Body)))
        {
            if (text.Length == 0) { PrivacyBody.Children.Add(new TextBlock { Text = head, Style = Ui.Style("SectionLabel"), Margin = new Thickness(0, 6, 0, 0) }); continue; }
            var t = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = (Style)Resources["Helper"], IsTextSelectionEnabled = true, FontSize = 13 };
            if (head.Length > 0)
            {
                t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = head + " ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Ui.Brush("GlassTextPrimaryBrush") });
            }
            t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text });
            PrivacyBody.Children.Add(t);
        }
    }

    private async void Licence_Click(object s, RoutedEventArgs e) => await ShowLegalAsync("Licence", Legal.LicenceFile);

    private async void Notices_Click(object s, RoutedEventArgs e) => await ShowLegalAsync("Third-party notices", Legal.NoticesFile);

    private async void Tour_Click(object s, RoutedEventArgs e) { if (App.Window is { } w) await w.ShowTourAsync(); }

    private void Source_Click(object s, RoutedEventArgs e) => Legal.OpenSource();

    /// <summary>Shows a shipped text file in a scrolling dialog, so the licence can be read without leaving the app.</summary>
    private async Task ShowLegalAsync(string title, string file)
    {
        if (Legal.Read(file) is not { } text) return;
        var body = new ScrollViewer
        {
            MaxHeight = 460,
            Content = new TextBlock
            {
                Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                FontSize = 12.5, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas, Cascadia Mono, monospace"),
                Foreground = Ui.Brush("GlassTextSecondaryBrush"),
            },
        };
        await Dialogs.ShowMessageAsync(XamlRoot, title, body);
    }

    private void BuildSections()
    {
        foreach (var (name, card) in new (string, FrameworkElement)[] { ("Appearance", SecAppearance), ("Library", SecLibrary), ("Search & voice", SecSearch), ("Updates", SecUpdates), ("Folders", SecFolders), ("Privacy", SecPrivacy), ("About", SecAbout) })
        {
            var chip = new ToggleButton { Style = Ui.Style("GlassChip"), Padding = new Thickness(12, 5, 12, 5), CornerRadius = new CornerRadius(6), Content = new TextBlock { Text = name, FontSize = 12.5 } };
            var c = card;
            chip.Click += (_, _) => JumpTo(c);
            _sections.Add((name, card, chip)); SectionNav.Children.Add(chip);
        }
        Highlight(SecAppearance);
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not string wanted || _sections.FirstOrDefault(s => s.Name == wanted).Card is not { } card) return;
        // The cards above it fill themselves first, and grow while they do.
        Loaded += async (_, _) => { await Task.Delay(250); if (IsLoaded) JumpTo(card); };
    }

    /// <summary>Scrolls a section's card to the top of the panel and marks its chip.</summary>
    private void JumpTo(FrameworkElement card)
    {
        if (_revealed < _laterCards.Length)
        {
            RevealCards(all: true);
            Scroller.UpdateLayout();
        }
        var y = card.TransformToVisual((UIElement)Scroller.Content).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
        if (card == SecStorage) StartStorage();
        _jumping = true;
        Scroller.ChangeView(null, Math.Max(0, y - 4), null, !Anim.On);
        Highlight(card);
    }

    private void Highlight(FrameworkElement current) { foreach (var s in _sections) s.Chip.IsChecked = ReferenceEquals(s.Card, current); }

    private void Scroller_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        CheckStorageVisibility();
        if (e.IsIntermediate && _jumping) return;
        _jumping = false;
        if (_sections.Count == 0) return;
        var off = Scroller.VerticalOffset;
        FrameworkElement cur = _sections[0].Card;
        foreach (var s in _sections)
            if (s.Card.Visibility == Visibility.Visible && s.Card.TransformToVisual((UIElement)Scroller.Content).TransformPoint(new Windows.Foundation.Point(0, 0)).Y <= off + 40) cur = s.Card;
        if (_revealed == _laterCards.Length && Scroller.ScrollableHeight - off < 4) cur = _sections[^1].Card;
        Highlight(cur);
    }

    private void BuildAll() { BuildThemes(); BuildSurfaces(); BuildAccents(); BuildLayouts(); }

    // ---- Quick search shortcut: click, then press the new combination ----
    private bool _recording;
    private bool _recordingVoice;
    private void ShowHotkey()
    {
        HotkeyBtn.Content = (App.ActiveHotkey ?? St.QuickSearchHotkey).Replace("+", "  +  ");
        VoiceHotkeyBtn.Content = (App.ActiveVoiceHotkey ?? St.VoiceHotkey).Replace("+", "  +  ");
    }
    private void VoiceHotkey_Click(object sender, RoutedEventArgs e)
    {
        _recording = true; _recordingVoice = true; VoiceHotkeyBtn.Content = "Press the new shortcut..."; HotkeyNote.Visibility = Visibility.Collapsed;
    }
    private void Hotkey_Click(object sender, RoutedEventArgs e)
    {
        _recording = true; _recordingVoice = false; HotkeyBtn.Content = "Press the new shortcut..."; HotkeyNote.Visibility = Visibility.Collapsed;
    }
    private void Hotkey_Lost(object sender, RoutedEventArgs e) { _recording = false; ShowHotkey(); }
    private void Hotkey_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (!_recording) return;
        var key = e.Key;
        if (key is Windows.System.VirtualKey.Control or Windows.System.VirtualKey.Shift or Windows.System.VirtualKey.Menu or Windows.System.VirtualKey.LeftWindows or Windows.System.VirtualKey.RightWindows) { e.Handled = true; return; }
        e.Handled = true;
        if (key == Windows.System.VirtualKey.Escape) { _recording = false; ShowHotkey(); return; }
        bool Down(Windows.System.VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var parts = new List<string>();
        if (Down(Windows.System.VirtualKey.Control)) parts.Add("Ctrl");
        if (Down(Windows.System.VirtualKey.Menu)) parts.Add("Alt");
        if (Down(Windows.System.VirtualKey.Shift)) parts.Add("Shift");
        var name = key == Windows.System.VirtualKey.Space ? "Space"
                 : key is >= Windows.System.VirtualKey.F1 and <= Windows.System.VirtualKey.F24 ? "F" + (key - Windows.System.VirtualKey.F1 + 1)
                 : key is >= Windows.System.VirtualKey.A and <= Windows.System.VirtualKey.Z or >= Windows.System.VirtualKey.Number0 and <= Windows.System.VirtualKey.Number9 ? ((char)(int)key).ToString() : null;
        if (name is null || parts.Count == 0) { HotkeyNote.Text = "Use a modifier (Ctrl, Alt or Shift) plus a letter, number, F-key or Space."; HotkeyNote.Visibility = Visibility.Visible; return; }
        parts.Add(name);
        var combo = string.Join("+", parts);
        _recording = false;
        if (_recordingVoice ? App.SetVoiceHotkey(combo) : App.SetHotkey(combo)) { if (_recordingVoice) St.VoiceHotkey = combo; else St.QuickSearchHotkey = combo; Save(); HotkeyNote.Visibility = Visibility.Collapsed; }
        else { HotkeyNote.Text = $"{combo.Replace("+", " + ")} is already used by another app. Pick a different one."; HotkeyNote.Visibility = Visibility.Visible; }
        ShowHotkey();
    }
    private void Activity_Toggled(object sender, RoutedEventArgs e) { if (!_ready) return; St.RememberActivity = ActivitySwitch.IsOn; Save(); }
    private void Suggestions_Toggled(object sender, RoutedEventArgs e) { if (!_ready) return; St.SearchSuggestions = SuggestionSwitch.IsOn; Save(); }
    private void Keep_Toggled(object sender, RoutedEventArgs e) { if (!_ready) return; St.KeepRunning = KeepSwitch.IsOn; Save(); }

    private async void Drive_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
            if (await picker.PickSingleFolderAsync() is { } f)
                DriveCatalogue.Launch(System.IO.Path.GetPathRoot(f.Path)!.TrimEnd('\\'));
        }
        catch (Exception ex) { BackupResult.Text = ex.Message; }
    }

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (AppRuntime.Current.Api is not { } api) return;
        ((Button)sender).IsEnabled = false;
        BackupResult.Text = "Creating and checking the database snapshot...";
        try { await api.BackupAsync(); BackupResult.Text = "Verified snapshot saved in data/backups."; }
        catch { BackupResult.Text = "Snapshot failed. Check available disk space and permissions."; }
        finally { ((Button)sender).IsEnabled = true; }
    }

    private async void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = "FileMind-diagnostics" };
            picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
            if (await picker.PickSaveFileAsync() is not { } file) return;
            using var process = Process.GetCurrentProcess();
            var report = System.Text.Json.JsonSerializer.Serialize(new
            {
                app = Updater.CurrentVersion.ToString(), windowsBuild = Environment.OSVersion.Version.Build,
                scalePercent = Math.Round(XamlRoot.RasterizationScale * 100),
                uiWorkingSetMiB = process.WorkingSet64 >> 20, uiManagedMiB = GC.GetTotalMemory(false) >> 20
            });
            await Windows.Storage.FileIO.WriteTextAsync(file, report);
        }
        catch { await new ContentDialog { XamlRoot = XamlRoot, Title = "Diagnostics could not be saved", CloseButtonText = "OK" }.ShowAsync(); }
    }

    private void Save() { try { St.Save(AppRuntime.Current.Paths); } catch (Exception ex) { FileMind.Core.Diag.Log("Settings.save", ex); } }

    private void Labels()
    {
        SizeLabel.Text = $"{St.TileSize:0}px";
        GapLabel.Text = $"{St.TileGap:0}px";
        VolumeLabel.Text = $"{St.Volume * 100:0}%";
    }

    // ---- Appearance ----
    // Each theme is a small picture of the window (sidebar, page, accent line), so you choose by look, not by name.
    private void BuildThemes()
    {
        GlassOptions.Visibility = St.Glass ? Visibility.Visible : Visibility.Collapsed;
        ThemeSummary.Text = St.Theme switch
        {
            "ink" => "Dark   ·   Warm charcoal with softer contrast.",
            "paper" => "Light   ·   Warm white with a cream sidebar.",
            "dark" => "Full Dark   ·   Cool graphite with deeper shadows.",
            "amoled" => St.Glass ? "AMOLED   ·   Turn off Glass for pure black." : "AMOLED   ·   Pure black canvas and sidebar.",
            "white" => "Pure White   ·   Crisp white with a pale grey sidebar.",
            _ => "Match Windows   ·   Switches between Dark and Light with Windows."
        };
        GlassSlider.IsEnabled = GlassSwitch.IsEnabled && St.Glass;
        ThemeChips.Children.Clear();
        var accent = (SolidColorBrush)Ui.Brush("AccentBrush")!;
        // The last tile follows Windows' own light or dark setting.
        foreach (var p in ThemeEngine.All.Append(ThemeEngine.Find("system") with { Key = "system", Name = "Match Windows" }))
        {
            var selected = p.Key == St.Theme;
            var ink = p.Dark ? Windows.UI.Color.FromArgb(0x55, 255, 255, 255) : Windows.UI.Color.FromArgb(0x40, 0, 0, 0);
            var pic = new Grid { Width = 104, Height = 64, ColumnSpacing = 0 };
            pic.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            pic.ColumnDefinitions.Add(new ColumnDefinition());
            var rail = new StackPanel { Background = new SolidColorBrush(p.Rail), Padding = new Thickness(6, 8, 6, 0), Spacing = 5 };
            rail.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = accent });
            for (var i = 0; i < 3; i++) rail.Children.Add(new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(ink) });
            var page = new Grid { Background = new SolidColorBrush(p.Panel), Padding = new Thickness(7) };
            var tiles = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
            tiles.ColumnDefinitions.Add(new ColumnDefinition()); tiles.ColumnDefinitions.Add(new ColumnDefinition());
            tiles.RowDefinitions.Add(new RowDefinition()); tiles.RowDefinitions.Add(new RowDefinition());
            for (var i = 0; i < 4; i++)
            {
                var t = new Border { CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(ink) };
                Grid.SetColumn(t, i % 2); Grid.SetRow(t, i / 2); tiles.Children.Add(t);
            }
            page.Children.Add(tiles);
            Grid.SetColumn(page, 1);
            pic.Children.Add(rail); pic.Children.Add(page);
            var frame = new Border { CornerRadius = new CornerRadius(6), Child = pic,
                BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = selected ? accent : Ui.Brush("GlassStrokeBrush") };
            var col = new StackPanel { Spacing = 6 };
            col.Children.Add(Tile(frame, selected, accent));
            col.Children.Add(Label(p.Name, selected));
            var btn = new Button { Content = col, Padding = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(btn, p.Name + " theme");
            btn.Click += (_, _) => { St.Theme = p.Key; Save(); App.Window?.ApplyGlass(); BuildThemes(); BuildSurfaces(); BuildAccents(); };
            ThemeChips.Children.Add(btn);
        }
    }

    // Two tiles: a small picture of a floating bar in each style, so the choice is visible before it is made.
    private void BuildSurfaces()
    {
        SurfaceRow.Children.Clear();
        var accent = (SolidColorBrush)Ui.Brush("AccentBrush")!;
        foreach (var (key, name) in new[] { ("frosted", "Frosted glass"), ("liquid", "Liquid glass") })
        {
            var selected = St.Surface == key;
            var liquid = key == "liquid";
            var back = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
            back.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0x3B, 0x5B, 0xDB), Offset = 0 });
            back.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 0xFF, 0x7A, 0x45), Offset = 1 });
            var stroke = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = liquid ? new Windows.Foundation.Point(0, 1) : new Windows.Foundation.Point(1, 1) };
            stroke.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(liquid ? (byte)0xF0 : (byte)0x70, 255, 255, 255), Offset = 0 });
            stroke.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(liquid ? (byte)0x30 : (byte)0x20, 255, 255, 255), Offset = 1 });
            var bar = new Border { Height = 26, Width = 76, CornerRadius = new CornerRadius(liquid ? 13 : 7), BorderThickness = new Thickness(1), BorderBrush = stroke,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(liquid ? (byte)0x30 : (byte)0x55, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            for (var i = 0; i < 3; i++) dots.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xE0, 255, 255, 255)) });
            bar.Child = dots;
            var pic = new Grid { Width = 128, Height = 64, Background = back };
            pic.Children.Add(bar);
            var frame = new Border { CornerRadius = new CornerRadius(6), Child = pic, BorderThickness = new Thickness(selected ? 2 : 1),
                BorderBrush = selected ? accent : Ui.Brush("GlassStrokeBrush") };
            var col = new StackPanel { Spacing = 6 };
            col.Children.Add(Tile(frame, selected, accent));
            col.Children.Add(Label(name, selected));
            var btn = new Button { Content = col, Padding = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(btn, name);
            btn.Click += (_, _) => { St.Surface = key; Save(); App.Window?.ApplyGlass(); BuildSurfaces(); };
            SurfaceRow.Children.Add(btn);
        }
    }

    private void BuildAccents()
    {
        AccentRow.Children.Clear();
        // Include the system accent as the final swatch.
        foreach (var hex in ThemeEngine.Accents.Append("system"))
        {
            var c = hex == "system" ? ThemeEngine.SystemAccent() : Windows.UI.Color.FromArgb(255, Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16));
            var selected = string.Equals(hex, St.Accent, StringComparison.OrdinalIgnoreCase);
            var b = new Button { Width = 28, Height = 28, Padding = new Thickness(0), CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(c),
                BorderBrush = new SolidColorBrush(selected ? (ThemeEngine.Find(St.Theme).Dark ? Colors.White : Windows.UI.Color.FromArgb(255, 24, 24, 28)) : Colors.Transparent), BorderThickness = new Thickness(2.5) };
            Ui.Tip(b, hex == "system" ? "Windows accent colour" : "Accent colour " + hex);
            b.Click += (_, _) => { St.Accent = hex; Save(); App.Window?.ApplyGlass(); BuildThemes(); BuildAccents(); };
            AccentRow.Children.Add(b);
        }
    }

    private Microsoft.UI.Xaml.DispatcherTimer? _glassSave;
    private void GlassSaveTick(object? s, object e) { _glassSave?.Stop(); Save(); }

    private void GlassSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        St.Glass = GlassSwitch.IsOn;
        Save(); App.Window?.ApplyGlass(); BuildThemes();
    }

    private void HoverSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        St.GlassHover = HoverSwitch.IsOn;
        Save(); App.Window?.ApplyGlass();
    }

    private void IconMotion_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        St.IconMotion = IconMotionSwitch.IsOn;
        Save();
    }

    private async Task ShowTagFilesAsync()
    {
        try { if (AppRuntime.Current.Api is { } api) NoteTagFiles(await api.GetTagsInFilesAsync()); }
        catch (Exception ex) { App.Log("settings-tags", ex, ex.Message); }
        TagFilesSwitch.Tag = true;                            // from here on a change is the person's
    }

    private void NoteTagFiles(TagsInFiles now)
    {
        if (TagFilesSwitch.IsOn != now.On) TagFilesSwitch.IsOn = now.On;
        static string Files(int n) => n == 1 ? "1 file" : $"{n:N0} files";
        TagFilesNote.Text = string.Join(" ", new[]
        {
            now.Written > 0 ? $"{Files(now.Written)} carry their tags{(now.On ? "" : "; they stay in there")}." : "",
            now.Waiting > 0 ? $"{now.Waiting:N0} to go." : "",
            now.Skipped > 0 ? $"{Files(now.Skipped)} left alone, because a change would break something in them (a signature, for example)." : "",
        }.Where(t => t.Length > 0));
        TagFilesNote.Visibility = TagFilesNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void TagFiles_Toggled(object sender, RoutedEventArgs e)
    {
        if (TagFilesSwitch.Tag is null || AppRuntime.Current.Api is not { } api) return;
        try
        {
            var on = TagFilesSwitch.IsOn;
            var now = await api.SetTagsInFilesAsync(on);
            NoteTagFiles(now);
            for (var i = 0; i < 600 && on && now.Waiting > 0 && IsLoaded && TagFilesSwitch.IsOn; i++)      // the count goes down while you watch
            {
                await Task.Delay(1000);
                NoteTagFiles(now = await api.GetTagsInFilesAsync());
            }
        }
        catch (Exception ex) { App.Log("settings-tags", ex, ex.Message); }
    }

    private async void Recent_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready || !RecentSwitch.IsEnabled || AppRuntime.Current.Api is not { } api) return;
        try { await api.UseWindowsRecentAsync(RecentSwitch.IsOn); } catch (Exception ex) { App.Log("settings-recent", ex, ex.Message); }
    }

    private static readonly int[] PauseOptions = [800, 1500, 2000, 3000, 5000];
    private void Pause_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || VoicePause.SelectedIndex < 0) return;
        St.VoicePauseMs = PauseOptions[VoicePause.SelectedIndex];
        Save();
    }

    private static readonly string[] VoiceCodes = ["en", "bn", "es", "it", "pt"];

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || VoiceLanguage.SelectedIndex < 0) return;
        St.TinyLanguage = VoiceCodes[VoiceLanguage.SelectedIndex];
        Save();
    }

    private void Economy_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        St.BatterySaver = Economy.IsOn;
        Save();
        App.Window?.AdjustPower();
    }

    private void ShowVoiceNote()
    {
        VoicePausePanel.Visibility = St.VoiceEngine == "windows" ? Visibility.Collapsed : Visibility.Visible;
        VoiceEngineNote.Text = St.VoiceEngine == "windows"
            ? "Windows may send voice searches to Microsoft. Audio transcription still uses local TinyASR."
            : "TinyASR runs locally. Choose the spoken language below.";
    }

    private void VoiceEngine_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        St.VoiceEngine = VoiceEngineBox.SelectedIndex == 1 ? "windows" : "tinyasr"; Save(); ShowVoiceNote();
    }

    private void Glass_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready) return;
        St.Transparency = GlassSlider.Value / 100;
        GlassValue.Text = $"{GlassSlider.Value:0} %";
        App.Window?.ApplyGlassLight();
        _glassSave ??= new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _glassSave.Tick -= GlassSaveTick; _glassSave.Tick += GlassSaveTick; _glassSave.Stop(); _glassSave.Start();
    }

    // ---- Library look ----
    private void BuildLayouts()
    {
        LayoutRow.Children.Clear();
        foreach (var (key, label) in Layouts)
        {
            var chip = new ToggleButton { Style = Ui.Style("GlassChip"), Content = label, IsChecked = key == St.Layout, Padding = new Thickness(13, 6, 13, 6), CornerRadius = new CornerRadius(6) };
            Ui.Name(chip);
            chip.Click += (_, _) => { St.Layout = key; Save(); LibraryPage.Current?.ApplyLook(); BuildLayouts(); };
            LayoutRow.Children.Add(chip);
        }
    }

    private void Look_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready) return;
        St.TileSize = SizeSlider.Value; St.TileGap = GapSlider.Value;
        Save(); Labels(); LibraryPage.Current?.ApplyLook();
    }

    private void Names_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        St.ShowNames = NamesSwitch.IsOn; Save(); LibraryPage.Current?.ApplyLook();
    }

    private void Volume_Changed(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready) return;
        St.Volume = VolumeSlider.Value / 100; Save(); Labels(); ViewerPage.SetDefaultVolume(St.Volume);
    }


    private void Ocr_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || OcrChoice.SelectedItem is not RadioButton r) return;
        St.OcrMode = (string)r.Tag; Save();
    }

    private void Stacks_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        St.StackTakes = FileQuery.Stacks = StacksSwitch.IsOn; Save(); LibraryPage.Current?.ListAgain();
    }

    private void MediaOnly_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        St.OnlyPicturesVideos = MediaOnlySwitch.IsOn; FileQuery.DefaultMediaOnly = MediaOnlySwitch.IsOn; Save();
    }

    private void Updates_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        St.CheckUpdates = UpdatesSwitch.IsOn; Save(); Updater.PreferenceChanged();
    }

    private void ShowUpdate(UpdateInfo info)
    {
        if (!UpdateService.HasInstaller(Updater.Mode, info))
        {
            UpdateStatus.Text = $"Version {info.Version} has no verified package for this installation.";
            UpdateInstallBtn.Visibility = Visibility.Collapsed;
            return;
        }
        UpdateStatus.Text = $"Version {info.Version} is available.";
        UpdateInstallBtn.Content = Updater.ReadyMsi is not null ? "Restart to update" : Updater.ManualDownload ? "View release on GitHub" : Updater.Mode switch { InstallMode.Winget => "Update with winget", _ => "Download and install" };
        if (Updater.ReadyMsi is not null) UpdateStatus.Text = $"Version {info.Version} is downloaded. It installs when you close File Mind, or now.";
        UpdateInstallBtn.Visibility = Updater.Mode == InstallMode.Store ? Visibility.Collapsed : Visibility.Visible;
        if (Updater.Mode == InstallMode.Store) UpdateStatus.Text += " The Microsoft Store will install it.";
    }

    private async void UpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        UpdateCheckBtn.IsEnabled = false; UpdateStatus.Text = "Checking…";
        try
        {
            if (Updater.Mode == InstallMode.Store) { UpdateStatus.Text = "Check for updates in Microsoft Store."; return; }
            if (!Updater.Available) { UpdateStatus.Text = "Updates are disabled for development builds."; return; }
            var info = await Updater.CheckAsync(true);
            if (info is null) { UpdateStatus.Text = $"File Mind {Updater.CurrentVersion} is up to date."; UpdateInstallBtn.Visibility = Visibility.Collapsed; }
            else ShowUpdate(info);
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = "Could not check for updates. Try again when connected.";
            App.Log("update-check", ex, ex.Message);
        }
        finally { UpdateCheckBtn.IsEnabled = true; }
    }

    private async void UpdateInstall_Click(object sender, RoutedEventArgs e)
    {
        if (Updater.ReadyMsi is not null) { Updater.RestartToUpdate(); return; }
        if (Updater.Pending is not { } info) return;
        UpdateInstallBtn.IsEnabled = false;
        var progress = new Progress<double>(p => UpdateStatus.Text = $"Downloading… {p:P0}");
        try { await Updater.InstallAsync(info, progress); }
        catch (Exception ex) { App.Log("update-install", ex, ex.Message); UpdateStatus.Text = ex.Message; }
        finally { UpdateInstallBtn.IsEnabled = true; }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        var d = new AppSettings();
        St.Glass = d.Glass;
        St.Theme = d.Theme; St.Surface = d.Surface; St.Accent = d.Accent; St.Transparency = d.Transparency;
        St.Layout = d.Layout; St.TileSize = d.TileSize; St.TileGap = d.TileGap; St.ShowNames = d.ShowNames; St.Volume = d.Volume; St.SimilarFiles = d.SimilarFiles;
        Save();
        _ready = false;
        GlassSwitch.IsOn = St.Glass;
        CacheBudget.SelectedIndex = St.ThumbnailMB switch { 64 => 0, 256 => 2, 512 => 3, _ => 1 };
        GlassSlider.Value = St.Transparency * 100;
        SizeSlider.Value = St.TileSize; GapSlider.Value = St.TileGap; NamesSwitch.IsOn = St.ShowNames; VolumeSlider.Value = St.Volume * 100;
        SimilarChoice.SelectedIndex = St.SimilarFiles == "side" ? 1 : 0;
        BuildAll(); _ready = true; Labels();
        App.Window?.ApplyGlass(); LibraryPage.Current?.ApplyLook(); LibraryPage.Current?.ApplySections(); ViewerPage.SetDefaultVolume(St.Volume);
    }

    // ---- Engine, folders, about ----
    private async Task FillAsync()
    {
        var rt = AppRuntime.Current;
        var gpu = await Task.Run(() => rt.Gpu);
        string? device = null;
        try { device = (await rt.Api!.GetModelAsync()).Device; } catch (Exception) { }

        Running.Text = rt.SourceLabel is not null
            ? $"Running from a {rt.SourceLabel}" + (device is null ? "." : $" on {device}.")
            : "Running" + (device is null ? "." : $" on {device}.");
        GpuLine.Text = $"This PC: {gpu.Headline}. {gpu.Reason}";

        NvidiaRadio.IsEnabled = gpu.CudaUsable;
        SpeedChoice.SelectedIndex = St.IndexSpeed switch { "quiet" => 0, "fast" => 2, _ => 1 };
        foreach (RadioButton r in Choice.Items)
            if ((string)r.Tag == rt.Settings.Engine) Choice.SelectedItem = r;
        if (Choice.SelectedItem is null) Choice.SelectedIndex = 0;

        var fromSource = rt.SourceLabel is not null;
        Apply.IsEnabled = !fromSource;
        ChoiceNote.Text = fromSource
            ? "This copy runs from a source checkout, so the choice only applies to installed builds."
            : "Switching to NVIDIA downloads GPU support (about 2.8 GB) the first time. AMD and Intel graphics run on the processor. Your library is kept.";

        try
        {
            var roots = await rt.Api!.GetRootsAsync();
            Roots.ItemsSource = roots.Select(r => $"{r.Path}   ·   {r.Files:N0} files").ToList();
        }
        catch (Exception ex) { FileMind.Core.Diag.Log("Settings.folders", ex); }

        About.Text = $"File Mind {Updater.CurrentVersion} (native)\nData: {rt.Paths.Root}\nInstalled as: {Updater.Mode switch { InstallMode.Store => "Microsoft Store (the Store updates it)", InstallMode.Winget => "winget", InstallMode.Msi => "installer (updates itself)", _ => "unzipped folder" }}";
        AboutAuthor.Text = $"Made by {Legal.Author}.  {Legal.Copyright}";
        AboutLicence.Text = Legal.Summary;
        LicenceBtn.IsEnabled = Legal.Read(Legal.LicenceFile) is not null;
        NoticesBtn.IsEnabled = Legal.Read(Legal.NoticesFile) is not null;
        UpdatesSwitch.IsOn = rt.Settings.CheckUpdates;
        MediaOnlySwitch.IsOn = rt.Settings.OnlyPicturesVideos;
        StacksSwitch.IsOn = rt.Settings.StackTakes;
        OcrChoice.SelectedIndex = rt.Settings.OcrMode switch { "all" => 1, "off" => 2, _ => 0 };
        UpdateCheckBtn.IsEnabled = Updater.Available && Updater.Mode != InstallMode.Store;
        UpdatesSwitch.IsEnabled = UpdateCheckBtn.IsEnabled;
        if (Updater.Mode == InstallMode.Store) UpdateStatus.Text = "Managed by Microsoft Store.";
        else if (!Updater.Available) UpdateStatus.Text = "Updates are off while running from a source checkout.";
        else if (Updater.Pending is { } p) ShowUpdate(p);
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var rt = AppRuntime.Current;
        rt.Settings.Engine = (Choice.SelectedItem as RadioButton)?.Tag as string ?? "auto";
        rt.Settings.Save(rt.Paths);
        Apply.IsEnabled = false;
        await App.Window!.RestartEngineAsync();
    }

    // ---- Storage: what is kept on disk, how big, and what can be cleared ----
    private bool _storageStarted;

    private void CheckStorageVisibility()
    {
        if (_storageStarted || !IsLoaded || SecStorage.ActualHeight == 0 || SecStorage.Visibility != Visibility.Visible) return;
        var top = SecStorage.TransformToVisual(Scroller).TransformPoint(new Windows.Foundation.Point()).Y;
        if (top < Scroller.ActualHeight + 240 && top >= -SecStorage.ActualHeight) StartStorage();
    }

    private async void StartStorage()
    {
        if (_storageStarted) return;
        _storageStarted = true;
        try { await BuildStorageAsync(); }
        catch (Exception ex)
        {
            _storageStarted = false;
            StorageTotal.Text = "Storage is unavailable. Check the drive and its permissions.";
            App.Log("storage", null, ex.GetType().Name);
        }
    }

    private async Task BuildStorageAsync()
    {
        var rt = AppRuntime.Current;
        var (data, models, runtime, logs) = rt.StorageFolders();
        var entries = StorageInfo.Describe(data, models, runtime, logs, rt.Paths.SettingsFile, AppContext.BaseDirectory.TrimEnd(System.IO.Path.DirectorySeparatorChar));
        await Task.Run(() => StorageInfo.Measure(entries, data, rt.Paths.SettingsFile));
        if (!IsLoaded) return;
        StorageList.Children.Clear();
        StorageTotal.Text = $"In total about {StorageInfo.Format(entries.Sum(e => e.Bytes))}.";
        foreach (var e in entries.Where(e => e.Bytes > 0 || e.Clearable))
        {
            var entry = e;
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(12, 9, 8, 9), CornerRadius = new CornerRadius(6), Background = Ui.Brush("GlassFillBrush") };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = entry.Name });
            text.Children.Add(new TextBlock { Text = entry.Purpose, Style = (Style)Resources["Helper"], TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = entry.Path, Style = (Style)Resources["Helper"], IsTextSelectionEnabled = true, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.7 });
            row.Children.Add(text);
            var size = new TextBlock { Text = StorageInfo.Format(entry.Bytes), VerticalAlignment = VerticalAlignment.Center, MinWidth = 64, TextAlignment = TextAlignment.Right };
            Grid.SetColumn(size, 1); row.Children.Add(size);
            var open = new Button { Style = Ui.Style("GlassButton"), Content = "Open", Padding = new Thickness(12, 5, 12, 5), VerticalAlignment = VerticalAlignment.Center };
            open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{entry.Path}\"") { UseShellExecute = false }); } catch (Exception ex) { App.Log("storage-open", ex, ex.Message); } };
            Grid.SetColumn(open, 2); row.Children.Add(open);
            if (entry.Clearable && entry.Bytes > 0)
            {
                var clear = new Button { Style = Ui.Style("GlassButton"), Content = "Clear", Padding = new Thickness(12, 5, 12, 5), VerticalAlignment = VerticalAlignment.Center };
                clear.Click += async (_, _) =>
                {
                    var dlg = new ContentDialog { XamlRoot = XamlRoot, Title = $"Clear {entry.Name.ToLowerInvariant()}?", Content = $"This frees {StorageInfo.Format(entry.Bytes)}. {entry.ClearNote} Your own files are not touched.", PrimaryButtonText = "Clear", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
                    if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
                    await Task.Run(() => StorageInfo.Clear(entry));
                    await BuildStorageAsync();
                };
                Grid.SetColumn(clear, 3); row.Children.Add(clear);
            }
            StorageList.Children.Add(row);
        }
    }
}
