using System.Collections.ObjectModel;
using System.Diagnostics;
using FileMind.Core;
using FileMind.Pages;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.System;

namespace FileMind.QuickSearch;

/// <summary>The Raycast-style launcher that appears over everything on the global shortcut: a query line with a type
/// filter, a compact result list on the left, a large preview with the file's details on the right, and a footer with
/// the actions and their keys. Created once at startup and only hidden, so it appears instantly.</summary>
public sealed class QuickSearchWindow : Window
{
    private const int Width_ = 840, CollapsedHeight = 62, ExpandedHeight = 500, Limit = 40, NameLimit = 14;

    private readonly TextBox _box;
    private readonly Button _mic;
    private readonly Border _micGlow;
    private readonly LineIcon _micIcon;
    private readonly ComboBox _kind;
    private readonly TextBlock _status;
    private readonly StackPanel _clues = new() { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
    private FileQuery _takenBack = new();
    private readonly ListView _list;
    private readonly ObservableCollection<FileItem> _rows = [];
    private readonly Grid _body, _footer;
    private readonly Border _divider, _preview;
    private readonly StackPanel _info;
    // Short: the name pass costs about 11 ms and needs no model, so there is little to gain by waiting.
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly SpeechInput _speech = new();
    private readonly GlassBackdrop _glass = new();
    private CancellationTokenSource? _searchCts;
    private string _lastQuery = "";
    private bool _listening, _shown, _activated, _liquidBackdrop;
    private long _shownAt;
    private readonly Border _frame;

    public IntPtr Hwnd { get; }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    // A keycap like Raycast's: a small filled square with the key on it.
    private static Border Key(string text) => new()
    {
        Background = Res("GlassFillStrongBrush"), CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 2, 7, 2), MinWidth = 22,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Res("GlassTextPrimaryBrush") },
    };

    private static TextBlock Label(string text, bool strong = false)
    {
        var t = new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        if (strong) { t.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; t.Foreground = Res("GlassTextPrimaryBrush"); } else t.Foreground = Res("GlassTextSecondaryBrush");
        return t;
    }

    private static Border Bar() => new() { Width = 1, Height = 14, Background = Res("DividerBrush"), Margin = new Thickness(6, 0, 6, 0) };

    public QuickSearchWindow()
    {
        Title = "File Mind quick search";
        Hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        SystemBackdrop = _glass;

        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsResizable = p.IsMaximizable = p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
            p.SetBorderAndTitleBar(true, false);
        }
        AppWindow.IsShownInSwitchers = false;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "filemind.ico"));

        // ---- top: query, microphone, type filter
        _box = new TextBox
        {
            PlaceholderText = "Search files, or describe one…",
            FontSize = 18, BorderThickness = new Thickness(0), Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 6, 2, 6),
        };
        _box.Resources["TextControlBackgroundFocused"] = new SolidColorBrush(Colors.Transparent);
        _box.Resources["TextControlBackgroundPointerOver"] = new SolidColorBrush(Colors.Transparent);
        _box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        _box.TextChanged += (_, _) => { if (!_listening) { _debounce.Stop(); _debounce.Start(); } };
        _box.PreviewKeyDown += Box_KeyDown;

        _kind = new ComboBox { MinWidth = 140, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(6) };
        foreach (var (label, tag) in new[] { ("All files", "all"), ("Images", "image"), ("Videos", "video"), ("Sounds", "audio"), ("Documents", "doc") })
            _kind.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
        _kind.SelectedIndex = 0;
        _kind.SelectionChanged += async (_, _) => { _lastQuery = ""; await SearchAsync(_box.Text); _box.Focus(FocusState.Programmatic); };

        _micIcon = new LineIcon { Kind = "mic", Size = 17 };
        _mic = new Button
        {
            Content = _micIcon, Padding = new Thickness(8), CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0),
        };
        Ui.Tip(_mic, "Talk to search (Alt+V)");
        _mic.Click += async (_, _) => await ToggleListenAsync();
        _mic.PointerEntered += (_, _) => SpeechInput.GetReady();
        _micGlow = new Border { Background = Res("AccentFillBrush"), CornerRadius = new CornerRadius(6), IsHitTestVisible = false };
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(_micGlow).Opacity = 0;
        var mic = new Grid { VerticalAlignment = VerticalAlignment.Center };
        mic.Children.Add(_micGlow); mic.Children.Add(_mic);

        var top = new Grid { Padding = new Thickness(18, 10, 12, 10), ColumnSpacing = 10 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(new LineIcon { Kind = "search", Size = 18, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(_box, 1); top.Children.Add(_box);
        Grid.SetColumn(mic, 2); top.Children.Add(mic);
        Grid.SetColumn(_kind, 3); top.Children.Add(_kind);

        _divider = new Border { Height = 1, Background = Res("DividerBrush"), Visibility = Visibility.Collapsed };

        // ---- body: results on the left, preview and details on the right
        // The rows are recycled and filled in when they come on screen, so a new list costs only what is visible.
        _list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = false, Padding = new Thickness(8, 6, 8, 8), ItemContainerStyle = Ui.Style("QuickRow"),
            ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(RowXaml), ItemContainerTransitions = [], ItemsSource = _rows,
        };
        _list.ContainerContentChanging += (_, e) =>
        {
            if (e.InRecycleQueue || e.Item is not FileItem f || e.ItemContainer.ContentTemplateRoot is not Grid row) return;
            FillRow(row, f);
            e.Handled = true;
        };
        ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Hidden);
        _list.DoubleTapped += (_, e) => { e.Handled = true; Open(Selected, reveal: false); };
        _list.SelectionChanged += (_, _) => ShowPreview(Selected);
        _list.RightTapped += (_, e) =>
        {
            e.Handled = true;
            if ((e.OriginalSource as FrameworkElement)?.DataContext is FileItem hit) _list.SelectedItem = hit;
            ShowActions(e.GetPosition(_list));
        };

        _preview = new Border { Height = 220, CornerRadius = new CornerRadius(10), Background = Res("GlassFillBrush"), Margin = new Thickness(0, 0, 0, 16) };
        _info = new StackPanel();
        var details = new StackPanel();
        details.Children.Add(_preview);
        var heading = Label("Information", strong: true);
        heading.Margin = new Thickness(0, 0, 0, 4);
        details.Children.Add(heading);
        details.Children.Add(_info);
        var right = new ScrollViewer { Padding = new Thickness(16, 12, 18, 12), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = details };

        _body = new Grid { Visibility = Visibility.Collapsed };
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _body.ColumnDefinitions.Add(new ColumnDefinition());
        _body.Children.Add(_list);
        var split = new Border { Width = 1, Background = Res("DividerBrush") };
        Grid.SetColumn(split, 1); _body.Children.Add(split);
        Grid.SetColumn(right, 2); _body.Children.Add(right);

        // ---- footer: app and status on the left, the actions and their keys on the right
        _status = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Res("GlassTextSecondaryBrush") };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new Image { Width = 16, Height = 16, Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "icon.png"))) });
        brand.Children.Add(_status);
        brand.Children.Add(_clues);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(Key("Enter")); actions.Children.Add(Label("Open"));
        actions.Children.Add(Bar());
        actions.Children.Add(Key("Ctrl+K")); actions.Children.Add(Label("Actions"));
        actions.Children.Add(Bar());
        actions.Children.Add(Key("Esc")); actions.Children.Add(Label("Close"));
        _footer = new Grid { Padding = new Thickness(16, 10, 14, 10), Visibility = Visibility.Collapsed, BorderBrush = Res("DividerBrush"), BorderThickness = new Thickness(0, 1, 0, 0) };
        _footer.ColumnDefinitions.Add(new ColumnDefinition());
        _footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _footer.Children.Add(brand);
        Grid.SetColumn(actions, 1); _footer.Children.Add(actions);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(top);
        Grid.SetRow(_divider, 1); root.Children.Add(_divider);
        Grid.SetRow(_body, 2); root.Children.Add(_body);
        Grid.SetRow(_footer, 3); root.Children.Add(_footer);
        // The window wears the app's surface: opaque for frosted, translucent over acrylic for liquid, with a hairline.
        _frame = new Border { Child = root, BorderThickness = new Thickness(1), BorderBrush = Res("GlassStrokeBrush") };
        ApplyTheme();
        Content = _frame;
        SmoothClock.Follow(_frame);

        _debounce.Tick += async (_, _) => { _debounce.Stop(); await SearchAsync(_box.Text); };
        _speech.Partial += (stable, tentative) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_listening) return;
            if ((stable + " " + tentative).Trim() is { Length: > 0 } words) _box.Text = words;
            _box.SelectionStart = _box.Text.Length;
            SearchWhileSpeaking(stable);
        });
        _speech.Thought += thought => DispatcherQueue.TryEnqueue(async () => { if (_listening && !_voiceCancelled) await TakeThoughtAsync(thought); });
        _speech.Level += level => DispatcherQueue.TryEnqueue(() => { if (_listening) Anim.Voice(_micGlow, level); });
        _status.Tapped += (_, _) => _statusAction?.Invoke();
        // It closes on Esc, on opening a result, on the hotkey again, or when you really click away. A deactivation right after it
        // appears, or one that Windows reverses a moment later, is not a click away: it is ignored.
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) { _activated = true; return; }
            if (!_shown || _listening || !_activated) return;
            if (Environment.TickCount64 - _shownAt < 900) { Activate(); return; }
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                if (_shown && !_listening && !IsOurs(GetForegroundWindow())) HideLauncher();
            };
            t.Start();
        };
        AppWindow.Closing += (_, e) => { e.Cancel = true; HideLauncher(); };
    }

    public void DevQuery(string text) { _box.Text = text; }

    /// <summary>Development aid: drawn outside the screen, never in front of anyone's work, with thoughts as if they had been spoken.</summary>
    public async Task DevSayAsync(string[] thoughts)
    {
        ApplyTheme();
        var scale = GetDpiForWindow(Hwnd) / 96.0;
        if (AppWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = false;
        AppWindow.MoveAndResize(new RectInt32(-6000, -6000, (int)(Width_ * scale), (int)(ExpandedHeight * scale)));
        AppWindow.Show(activateWindow: false);
        if (AppRuntime.Current.Api is not { } api) return;
        _listening = true;                                   // what comes next is spoken, not typed
        foreach (var said in thoughts) { await TakeThoughtAsync(new SpeechResult(said, await api.UnderstandAsync(said))); await Task.Delay(1500); }
        _listening = false;
    }

    /// <summary>What <see cref="ClickBench"/> does here, outside the screen.</summary>
    internal IEnumerable<(string, Func<Task>)> DevSteps()
    {
        _rows.CollectionChanged += (_, _) => ClickBench.Changed();
        async Task Type(string words) { foreach (var c in words) { _box.Text += c; await Task.Delay(110); } }
        async Task Arrow(int by, int times)
        {
            for (var i = 0; i < times && _rows.Count > 0; i++)
            {
                _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + by, 0, _rows.Count - 1);
                _list.ScrollIntoView(_list.SelectedItem);
                await Task.Delay(33);                                 // as fast as a held key repeats
            }
        }
        yield return ("quick open", () =>
        {
            ApplyTheme();
            var scale = GetDpiForWindow(Hwnd) / 96.0;
            if (AppWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = false;
            AppWindow.MoveAndResize(new RectInt32(-6000, -6000, (int)(Width_ * scale), (int)(CollapsedHeight * scale)));
            AppWindow.Show(activateWindow: false);
            return Task.CompletedTask;
        });
        yield return ("first letter", () => Type("r"));
        yield return ("type on", () => Type("ed car"));
        yield return ("arrow down", () => Arrow(1, 30));
        yield return ("arrow up", () => Arrow(-1, 30));
        yield return ("other words", () => { _box.Text = ""; return Type("night street"); });
        yield return ("one step", () => Arrow(1, 1));
        yield return ("one step", () => Arrow(1, 1));
        yield return ("cleared", () => { _box.Text = ""; return Task.CompletedTask; });
    }

    private bool IsOurs(IntPtr h) => h == Hwnd || (h != IntPtr.Zero && GetAncestor(h, 2) == Hwnd);

    /// <summary>Takes the colours and surface of the app's theme: dark or light, the accent through the shared brushes, and
    /// the frosted or liquid surface setting.</summary>
    public void ApplyTheme()
    {
        var p = ThemeEngine.Find(AppRuntime.Current.Settings.Theme);
        _frame.RequestedTheme = p.Dark ? ElementTheme.Dark : ElementTheme.Light;
        _frame.Background = Res(ThemeEngine.Liquid ? "OverlayBrush" : "SurfaceBrush");
        var liquid = ThemeEngine.Liquid;
        if (liquid != _liquidBackdrop || SystemBackdrop is null && liquid)
        {
            _liquidBackdrop = liquid;
            _glass.Update(p.Dark);
            SystemBackdrop = liquid ? _glass : null;
        }
    }

    private string KindFilter => (_kind.SelectedItem as ComboBoxItem)?.Tag as string ?? "all";

    /// <summary>Shows the launcher on the monitor under the mouse, focused and ready to type; toggles it if open.</summary>
    /// <summary>The voice shortcut: shows the launcher if needed and starts listening; pressed again while listening, it finishes.</summary>
    public async Task ListenFromHotkeyAsync()
    {
        if (_listening) { _speech.Stop(); return; }
        if (!_shown) Toggle();
        await ToggleListenAsync();
    }

    public void Toggle()
    {
        if (_shown) { HideLauncher(); return; }
        ApplyTheme();
        var area = DisplayArea.GetFromPoint(CursorPos(), DisplayAreaFallback.Primary).WorkArea;
        var scale = GetDpiForWindow(Hwnd) / 96.0;
        int w = (int)(Width_ * scale), h = (int)((_rows.Count > 0 ? ExpandedHeight : CollapsedHeight) * scale);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - w) / 2, area.Y + area.Height / 5, w, h));
        _shown = true; _activated = false; _shownAt = Environment.TickCount64;
        AppWindow.Show();
        SmoothClock.Stir();
        Activate();
        SetForegroundWindow(Hwnd);
        _box.Focus(FocusState.Programmatic);
        _box.SelectAll();
        SpeechInput.GetReady(certain: false);
    }

    private void HideLauncher()
    {
        if (_listening) { _voiceCancelled = true; _speech.Cancel(); }
        _shown = false;
        AppWindow.Hide();
    }

    private void Resize(bool expanded)
    {
        var scale = GetDpiForWindow(Hwnd) / 96.0;
        var size = AppWindow.Size;
        var h = (int)((expanded ? ExpandedHeight : CollapsedHeight) * scale);
        if (size.Height != h) AppWindow.Resize(new SizeInt32(size.Width, h));
        _footer.Visibility = _body.Visibility = _divider.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task SearchAsync(string text)
    {
        text = text.Trim();
        if (text == _lastQuery && _rows.Count > 0) return;
        _lastQuery = text;
        _searchCts?.Cancel();
        ShowClues([], []);
        if (text.Length == 0) { _rows.Clear(); ShowPreview(null); Resize(false); return; }
        var api = AppRuntime.Current.Api;
        if (api is null) { Resize(true); _status.Text = "File Mind is still starting…"; return; }

        var cts = _searchCts = new CancellationTokenSource();
        var first = true;                                // a new question starts at its best match; its second pass keeps your place
        try
        {
            // Two passes at once. Matching the name is a database scan — about 11 ms, no model — so it can
            // be on screen while the meaning search is still thinking, or still loading the model the first
            // time. Whatever the names found stays at the top when the meaning results arrive underneath.
            var byName = api.GetFilesAsync(new FileQuery { Kind = KindFilter, NameContains = text, Sort = "mtime" }, NameLimit, 0, cts.Token);
            string[] parts = [text];
            _takenBack.KeepTakenBack(parts);
            _takenBack.Kind = KindFilter;
            List<FileItem> names = [];
            var byMeaning = api.SearchWithChipsAsync(parts, _takenBack.Clone(), Limit, early =>
            {
                if (cts.IsCancellationRequested) return;
                Show(names, early.Files, first);
                first = false;
                ShowClues(early.Understood, parts);
                _status.Text = "Looking deeper…";
            }, cts.Token);

            try { names = (await byName).Files; }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { App.Log("quick search names", ex, text); }
            if (cts.IsCancellationRequested) return;
            if (names.Count > 0)
            {
                Show(names, [], first);
                first = false;
                _status.Text = "Looking deeper…";
            }

            var result = await byMeaning;
            if (cts.IsCancellationRequested) return;
            Show(names, result.Files, first);
            _status.Text = _rows.Count == 0 ? "Nothing matches. Try describing it differently." : "";
            ShowClues(result.Understood, parts);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Resize(true);
            if (_rows.Count == 0)
                _status.Text = ex is EngineException ee ? ee.Message : "The search didn't work. Is File Mind still loading its model?";
            else _status.Text = "Showing name matches; the meaning search isn't ready yet.";
            App.Log("quick search", ex, text);
        }
    }

    /// <summary>Puts the two passes on screen as one list: the names first, then anything the meaning search
    /// found that is not already up there. Rows that are in both the old and the new list stay as they are.</summary>
    private void Show(List<FileItem> names, List<FileItem> meaning, bool fromTheTop)
    {
        var seen = new HashSet<int>();
        var all = new List<FileItem>(names.Count + meaning.Count);
        foreach (var f in names.Concat(meaning))
            if (seen.Add(f.Id)) all.Add(f);

        var keep = fromTheTop ? null : Selected?.Id;
        ListSync.Apply(_rows, all, f => (f.Id, f.Path, f.Mtime, f.WhyText));
        Resize(true);
        if (all.Count == 0) { ShowPreview(null); return; }
        var at = keep is { } id ? all.FindIndex(f => f.Id == id) : 0;
        _list.SelectedIndex = Math.Max(0, at);
        if (at <= 0) _list.ScrollIntoView(_rows[0]);
        ShowPreview(Selected);
    }

    /// <summary>What was read out of the words ("10 minutes ago", "Red"), each with a way to take it back.</summary>
    private void ShowClues(List<UnderstoodChip> clues, string[] parts)
    {
        _clues.Children.Clear();
        foreach (var clue in clues.Where(c => c.Key != "text" && c.Question < parts.Length).Take(5))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new TextBlock { Text = clue.Key == "without" ? "Without " + clue.Value : clue.Value, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new LineIcon { Kind = "close", Size = 9, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button
            {
                Content = row, Style = Ui.Style("GlassButton"), Padding = new Thickness(8, 0, 8, 0), Height = 22, CornerRadius = new CornerRadius(5),
                Background = Res("AccentTintBrush"), IsTabStop = false,
            };
            ToolTipService.SetToolTip(b, "Leave this out");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, clue.Value + ". Leave this out");
            var question = parts[clue.Question];
            b.Click += async (_, _) => { _takenBack.TakeBack(clue, question); _lastQuery = ""; await SearchAsync(_box.Text); _box.Focus(FocusState.Programmatic); };
            _clues.Children.Add(b);
        }
    }

    // What was asked while listening, the newest last: each one is a search of its own, and "go back" returns to the one before.
    private readonly List<string> _said = [];

    /// <summary>One finished sentence: a new search, or something said to File Mind ("start over").</summary>
    private async Task TakeThoughtAsync(SpeechResult thought)
    {
        var said = thought.Text.Trim().TrimEnd('.', ' ');
        if (said.Length == 0) return;
        switch (thought.Understood?.Command)
        {
            case "clear": _said.Clear(); _beforeVoice = ""; break;
            case "back": if (_said.Count > 0) _said.RemoveAt(_said.Count - 1); break;
            case "done" or "space": break;                 // nothing can be selected here, so there is nothing to put in a space
            default: _said.Add(said); break;
        }
        _sayingNow = null;
        _box.Text = _said.LastOrDefault() ?? "";
        _box.SelectionStart = _box.Text.Length;
        await SearchAsync(_box.Text);
        if (_listening && _rows.Count > 0 && _clues.Children.Count == 0) _status.Text = "Still listening. Say something else for a new search.";
    }

    private string? _sayingNow;
    private bool _searchingLive;

    /// <summary>Results follow the voice: the words that are settled are searched while the rest is still being said. One
    /// search at a time, always for the newest words, so a slower PC simply updates less often.</summary>
    private async void SearchWhileSpeaking(string settled)
    {
        settled = settled.Trim();
        if (settled.Length < 3) return;
        if (settled == _lastQuery) return;
        _sayingNow = settled;
        if (_searchingLive) return;
        _searchingLive = true;
        try
        {
            while (_listening && _sayingNow is { } words) { _sayingNow = null; await SearchAsync(words); }
        }
        finally { _searchingLive = false; }
    }

    private FileItem? _previewed;

    // The right-hand pane: a large preview and the facts about the file, label left and value right.
    private void ShowPreview(FileItem? f)
    {
        if (ReferenceEquals(f, _previewed)) return;
        _previewed = f;
        _info.Children.Clear();
        if (f is null) { _preview.Child = null; return; }
        var api = AppRuntime.Current.Api;
        _preview.Child = f.HasThumb && api is not null
            ? new Image { Stretch = Stretch.Uniform, Source = new BitmapImage(TileVm.PreviewUri(f, api)) }
            : new LineIcon { Kind = KindIcon(f), Size = 56, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        void Row(string label, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            var g = new Grid { Padding = new Thickness(0, 7, 0, 7), BorderBrush = Res("DividerBrush"), BorderThickness = new Thickness(0, 0, 0, 1), ColumnSpacing = 16 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(Label(label));
            var v = new TextBlock { Text = value, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTipService.SetToolTip(v, value);
            Grid.SetColumn(v, 1); g.Children.Add(v);
            _info.Children.Add(g);
        }
        Row("Name", f.Name);
        Row("Where", Path.GetDirectoryName(f.Path) ?? "");
        Row("Kind", f.Kind switch { "image" => "Image", "video" => "Video", "audio" => "Sound", "doc" => "Document", "text" => "Text", _ => "File" }
                    + (f.Ext.Length > 0 ? $" · {f.Ext.TrimStart('.').ToUpperInvariant()}" : ""));
        Row("Dimensions", f.DimensionsText);
        Row("Length", f.Kind is "video" or "audio" ? f.DurationText : "");
        Row("Frame rate", f.Fps is > 0 ? $"{f.Fps:0.##} fps" : "");
        Row("Size", f.SizeText);
        Row("Modified", Dates.DayAndTime(f.Modified));
    }

    private static string KindIcon(FileItem f) => f.Kind switch { "image" => "photo", "video" => "video", "audio" => "audio", "text" => "text", _ => "file" };

    private bool _voiceCancelled;
    private string _beforeVoice = "";
    private Action? _statusAction;

    /// <summary>Starts (or finishes) listening. The words appear in the box as they are spoken; every pause searches, and what comes
    /// after it is a new search. It ends after a few quiet seconds, on the shortcut or on "that's it".</summary>
    public async Task ToggleListenAsync()
    {
        if (_listening) { _speech.Stop(); return; }
        _listening = true; _voiceCancelled = false; _statusAction = null;
        _beforeVoice = _box.Text;
        _mic.Background = Res("AccentFillBrush");
        Anim.Voice(_micGlow, 0);
        _sayingNow = null; _said.Clear();
        ShowClues([], []);
        _box.Text = ""; _box.PlaceholderText = "Listening… what are you looking for?";
        _status.Text = "Say it as it comes to you. Pauses are fine, Esc stops.";
        Resize(true);
        SpeechResult? result = null;
        try { result = await _speech.ListenAsync(keep: true); }
        catch (SpeechException ex) { VoiceProblem(ex); }
        catch (Exception ex)
        {
            Resize(true);
            _status.Text = "Voice search didn't work this time.";
            App.Log("quick search voice", ex, ex.Message);
        }
        finally
        {
            _listening = false;
            Anim.Voice(_micGlow, null);
            _mic.Background = new SolidColorBrush(Colors.Transparent);
            _box.PlaceholderText = "Search files, or describe one…";
            _box.Focus(FocusState.Programmatic);
        }
        if (result is not null && !_voiceCancelled && result.Text.Trim(' ', '.').Length > 0) { await TakeThoughtAsync(result); return; }
        // Nothing (more) was said: what was understood so far stays, or the question from before comes back.
        _box.Text = _said.LastOrDefault() ?? _beforeVoice;
        _box.SelectionStart = _box.Text.Length;
        if (_voiceCancelled || _said.Count > 0) { if (_clues.Children.Count > 0 || _voiceCancelled) _status.Text = ""; return; }
        if (result is not null) { Resize(true); _status.Text = "Didn't catch that. Try again (Alt+V)."; }
    }

    private void VoiceProblem(SpeechException ex)
    {
        Resize(true);
        switch (ex.Code)
        {
            case "mic_denied":
                _status.Text = "Microphone is off for desktop apps. Click here to open Windows settings.";
                _statusAction = () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-microphone"));
                break;
            case "no_mic": _status.Text = "No microphone found."; break;
            case "speech_privacy":
                _status.Text = "Windows speech needs 'Online speech recognition' on. Click here to open Windows settings.";
                _statusAction = () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:privacy-speech"));
                break;
            case "starting": _status.Text = "File Mind is still starting. Try again in a moment."; break;
            case "model_missing":
                _status.Text = "Voice needs a one-time download (about 485 MB). Click here to start it, or pick Windows speech in Settings.";
                _statusAction = () => _ = DownloadVoiceAsync();
                break;
            default: _status.Text = "Voice search didn't work this time."; break;
        }
    }

    private async Task DownloadVoiceAsync()
    {
        var api = AppRuntime.Current.Api;
        if (api is null) return;
        _statusAction = null;
        try
        {
            var s = await api.PrepareVoiceModelAsync();
            while (s.Running)
            {
                _status.Text = $"Downloading the voice model… {Math.Min(100, s.Done * 100 / Math.Max(1, s.Total))} %";
                await Task.Delay(1000);
                s = await api.GetVoiceModelAsync();
            }
            _status.Text = s.Ready ? "Voice is ready. Press Alt+V and ask." : "The download didn't finish: " + s.Error;
        }
        catch (Exception ex) { App.Log("voice-model", ex, ex.Message); _status.Text = "The voice download didn't work."; }
    }

    private async void Box_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = IsDown(VirtualKey.Control);
        var shift = IsDown(VirtualKey.Shift);
        var alt = IsDown(VirtualKey.Menu);
        switch (e.Key)
        {
            case VirtualKey.Escape:
                e.Handled = true;
                if (_listening) { _voiceCancelled = true; _speech.Cancel(); } else HideLauncher();
                break;
            case VirtualKey.Down or VirtualKey.Up when _rows.Count > 0:
                e.Handled = true;
                var i = Math.Clamp(_list.SelectedIndex + (e.Key == VirtualKey.Down ? 1 : -1), 0, _rows.Count - 1);
                _list.SelectedIndex = i;
                _list.ScrollIntoView(_list.SelectedItem);
                break;
            case VirtualKey.Enter:
                e.Handled = true;
                _debounce.Stop();
                if (_lastQuery != _box.Text.Trim()) await SearchAsync(_box.Text);
                Open(Selected, reveal: ctrl);
                break;
            case VirtualKey.C when ctrl && shift && Selected is { } p:
                e.Handled = true;
                CopyPath(p);
                break;
            case VirtualKey.C when ctrl && !shift && Selected is { } cf && _box.SelectionLength == 0:
                e.Handled = true;
                CopyFile(cf);
                break;
            case VirtualKey.K when ctrl:
                e.Handled = true;
                ShowActions();
                break;
            case VirtualKey.V when alt:
                e.Handled = true;
                await ToggleListenAsync();
                break;
        }
    }

    /// <summary>What you can do with the chosen file. Right-click a row, or Ctrl+K.</summary>
    private void ShowActions(Windows.Foundation.Point? at = null)
    {
        if (Selected is not { } f) return;
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Right };
        void Item(string text, string glyph, Action run, string? keys = null)
        {
            var m = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            if (keys is not null) m.KeyboardAcceleratorTextOverride = keys;
            m.Click += (_, _) => run();
            menu.Items.Add(m);
        }
        Item("Open", "\uE8E5", () => Open(f, reveal: false), "Enter");
        Item("Show in folder", "\uE838", () => Open(f, reveal: true), "Ctrl+Enter");
        Item("Open in File Mind", "\uE71E", () => OpenInApp(f));
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Copy file", "\uE8C8", () => CopyFile(f), "Ctrl+C");
        Item("Copy path", "\uE71B", () => CopyPath(f), "Ctrl+Shift+C");
        if (at is { } p) menu.ShowAt(_list, p);
        else menu.ShowAt(_list);
    }

    private void CopyPath(FileItem f)
    {
        var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage();
        pkg.SetText(f.Path);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
        _status.Text = "Path copied";
    }

    private void CopyFile(FileItem f)
    {
        try
        {
            var pkg = new Windows.ApplicationModel.DataTransfer.DataPackage { RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy };
            pkg.SetStorageItems([Windows.Storage.StorageFile.GetFileFromPathAsync(f.Path).GetAwaiter().GetResult()]);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(pkg);
            _status.Text = "File copied";
        }
        catch (Exception ex) { _status.Text = "Couldn't copy that file."; App.Log("quick search copy", ex, f.Path); }
    }

    /// <summary>Hands the file to the main window, which opens it in the viewer with its neighbours.</summary>
    private void OpenInApp(FileItem f)
    {
        HideLauncher();
        App.Window?.OpenFromQuickSearch(f);
    }

    private void Open(FileItem? item, bool reveal)
    {
        if (item is null) return;
        try
        {
            if (reveal) Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{item.Path}\"", UseShellExecute = false });
            else Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true });
            HideLauncher();
            if (!reveal && AppRuntime.Current.Api is { } api) _ = api.NoteOpenedAsync(item.Id);
        }
        catch (Exception ex)
        {
            _status.Text = $"Couldn't open {item.Name}: {ex.Message}";
            App.Log("quick search open", ex, item.Path);
        }
    }

    private FileItem? Selected => _list.SelectedItem as FileItem;

    /// <summary>The last two parts of the folder, which is what tells two files of the same name apart.</summary>
    private static string Where(FileItem f)
    {
        var dir = Path.GetDirectoryName(f.Path);
        if (string.IsNullOrEmpty(dir)) return "";
        var parts = dir.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 2 ? dir : "…" + Path.DirectorySeparatorChar + string.Join(Path.DirectorySeparatorChar, parts[^2..]);
    }

    // One row: a preview big enough to recognise a picture by, the name, and the folder it is in — without
    // the folder two files called registry.txt are the same row twice.
    private const string RowXaml = """
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
          <Grid ColumnSpacing="10" Padding="2,4,2,4">
            <Grid.ColumnDefinitions><ColumnDefinition Width="40"/><ColumnDefinition/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <Border Width="40" Height="40" CornerRadius="5" VerticalAlignment="Center" Background="{ThemeResource GlassFillBrush}"/>
            <StackPanel Grid.Column="1" VerticalAlignment="Center">
              <TextBlock FontSize="13.5" TextTrimming="CharacterEllipsis"/>
              <TextBlock FontSize="11" TextTrimming="CharacterEllipsis" Foreground="{ThemeResource GlassTextTertiaryBrush}"/>
            </StackPanel>
            <TextBlock Grid.Column="2" FontSize="12" VerticalAlignment="Center" Foreground="{ThemeResource GlassTextTertiaryBrush}"/>
          </Grid>
        </DataTemplate>
        """;

    private static void FillRow(Grid row, FileItem f)
    {
        var box = (Border)row.Children[0];
        if (f.HasThumb && TileVm.PreviewUri(f, AppRuntime.Current.Api) is { } uri)
        {
            if (box.Child is not Image image) box.Child = image = new Image { Stretch = Stretch.UniformToFill };
            image.Source = new BitmapImage { DecodePixelWidth = 96, UriSource = uri };
        }
        else box.Child = new LineIcon { Kind = KindIcon(f), Size = 17, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var lines = (StackPanel)row.Children[1];
        ((TextBlock)lines.Children[0]).Text = f.Name;
        var where = (TextBlock)lines.Children[1];
        where.Text = f.WhyText.Length > 0 ? $"{f.WhyText}  ·  {Where(f)}".TrimEnd(' ', '·') : Where(f);
        where.Visibility = where.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(where, f.Path);
        ((TextBlock)row.Children[2]).Text = f.Kind is "video" or "audio" ? f.DurationText : f.DimensionsText;
    }

    private static bool IsDown(VirtualKey k) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static PointInt32 CursorPos() { GetCursorPos(out var p); return new PointInt32(p.X, p.Y); }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
}
