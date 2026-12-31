using System.Diagnostics;
using System.Text.Json;
using FileMind.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI;

namespace FileMind.Pages;

/// <summary>One file at full size: a stage for the picture, clip or sound with a floating control pill, and an Info | Similar panel beside it.</summary>
public sealed partial class ViewerPage : Page
{
    private static double _volume = 0.5;   // remembered between files, starts at the Settings default
    public static void SetDefaultVolume(double v) => _volume = v;
    private static readonly Color Orange = Color.FromArgb(255, 255, 90, 31);

    private CancellationTokenSource _cts = new();
    private IReadOnlyList<FileItem> _siblings = [];
    private int _index;
    private FileItem _item = new();
    private FileDetails? _info;
    private MediaPlayer? _player;
    private ScrollViewer? _imageScroller;
    private double _zoom = 1;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _settingPosition;
    private List<Rectangle> _bars = [];
    private double _duration;

    private List<FileItem> _similar = [];
    private int _shown;
    private const int Batch = 24;

    private ApiClient Api => AppRuntime.Current.Api!;

    private readonly Button RevealButton, ExportBar, MoreBar;
    private readonly StackPanel _actions;
    private readonly MenuFlyoutItem _copyFrameItem;
    private readonly MenuFlyoutItem _copyTextItem;
    // The volume slider lives in a flyout built here, because XAML names inside a flyout are not reachable from code.
    private readonly Slider VolumeSlider = new() { Minimum = 0, Maximum = 100, Value = 50, Width = 150, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock VolumeText = new() { Text = "50%", FontSize = 12, Width = 36, VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Frosted or liquid look for the pills drawn over the stage.</summary>
    public void ApplySurface()
    {
        Ui.Surface(ZoomPill, 20); Ui.Surface(TransportPill, 20); Ui.Surface(ToolsPill, 20); Ui.Surface(ToastBox, 18);
    }

    public ViewerPage()
    {
        InitializeComponent();
        ApplySurface();
        AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(Page_Wheel), true);
        DragHelper.Attach(StageHost, () => _item.Path, null);          // drag the picture, clip or track itself out of the viewer
        var esc = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        esc.Invoked += (_, e) => { if (_full) SetFull(false); else GoBack(); e.Handled = true; };
        IsTabStop = true;
        KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;

        // The shell's top bar carries the file name and, on the right, Show in Explorer, Export and a menu.
        static Button Bar(string icon, string tip)
        {
            var b = new Button { Style = Ui.Style("BarButton"), Content = new LineIcon { Kind = icon, Size = 16 } };
            ToolTipService.SetToolTip(b, tip); AutomationProperties.SetName(b, tip);
            return b;
        }
        RevealButton = Bar("folder", "Show in Explorer"); RevealButton.Click += Reveal_Click;
        ExportBar = Bar("export", "Export"); ExportBar.Click += Export_Click;
        MoreBar = Bar("more", "More");
        var menu = new MenuFlyout().Inside();
        var copyFile = new MenuFlyoutItem { Text = "Copy file" }; copyFile.Click += async (_, _) => await CopyFileAsync();
        var copyPath = new MenuFlyoutItem { Text = "Copy path" }; copyPath.Click += (_, _) => CopyPath();
        _copyFrameItem = new MenuFlyoutItem { Text = "Copy frame" }; _copyFrameItem.Click += CopyFrame_Click;
        _copyTextItem = new MenuFlyoutItem { Text = "Copy text" }; _copyTextItem.Click += CopyText_Click;
        menu.Items.Add(copyFile); menu.Items.Add(copyPath); menu.Items.Add(_copyFrameItem); menu.Items.Add(_copyTextItem);
        menu.Closed += (_, _) => Focus(FocusState.Programmatic);
        MoreBar.Flyout = menu;
        StageCard.RightTapped += (_, e) =>
        {
            e.Handled = true;
            var ctx = new MenuFlyout().Inside();
            MenuFlyoutItem Entry(string text, string glyph, Action run, string? keys = null)
            {
                var m = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
                if (keys is not null) m.KeyboardAcceleratorTextOverride = keys;
                m.Click += (_, _) => run();
                ctx.Items.Add(m);
                return m;
            }
            Entry("XMP keywords and rating", "\uE8EC", () => _ = SidecarAsync(), "Ctrl+Shift+M");
            Entry("Copy file", "", () => _ = CopyFileAsync(), "Ctrl+C");
            Entry("Copy path", "", CopyPath, "Ctrl+Shift+C");
            if (_copyFrameItem.Visibility == Visibility.Visible) Entry("Copy frame", "", () => CopyFrame_Click(this, new RoutedEventArgs()));
            ctx.Items.Add(new MenuFlyoutSeparator());
            Entry("Show in Explorer", "", () => Reveal_Click(this, new RoutedEventArgs()));
            Entry("Export", "", () => Export_Click(this, new RoutedEventArgs()));
            ctx.Items.Add(new MenuFlyoutSeparator());
            if (_item.Seq is not null)
            {
                var speed = new MenuFlyoutSubItem { Text = "Playback speed", Icon = new FontIcon { Glyph = "\uE916" } };
                foreach (var f in new[] { 12.0, 23.976, 24.0, 25.0, 30.0, 60.0 })
                {
                    var fps = f; var id = _item.Id;
                    var m = new ToggleMenuFlyoutItem { Text = $"{fps:0.###} fps", IsChecked = Math.Abs((_item.Fps ?? 24) - fps) < 0.01 };
                    m.Click += async (_, _) =>
                    {
                        try { await Api.SetSequenceFpsAsync(id, fps); if (_item.Id != id || !IsLoaded) return; _item.Fps = fps; _item.Duration = _item.Seq.Span / fps; Teardown(); MediaHost.Children.Clear(); _ = BuildSequenceAsync(); }
                        catch (Exception ex) { App.Log("viewer-sequence", ex, ex.Message); }
                    };
                    speed.Items.Add(m);
                }
                ctx.Items.Add(speed);
            }
            var label = new MenuFlyoutSubItem { Text = "Colour label", Icon = new FontIcon { Glyph = "" } };
            foreach (var (name, title, hex) in LabelInfo.All)
            {
                var on = _item.Label == name; var n = name;
                var li = new ToggleMenuFlyoutItem { Text = title, IsChecked = on, Icon = new FontIcon { Glyph = "●", Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16))) } };
                li.Click += async (_, _) => { try { await Api.SetLabelAsync([_item.Id], on ? null : n); _item.Label = on ? null : n; } catch (Exception ex) { App.Log("viewer-label", ex, ex.Message); } };
                label.Items.Add(li);
            }
            var noLabel = new MenuFlyoutItem { Text = "No label" };
            noLabel.Click += async (_, _) => { try { await Api.SetLabelAsync([_item.Id], null); _item.Label = null; } catch (Exception ex) { App.Log("viewer-label", ex, ex.Message); } };
            label.Items.Add(noLabel); ctx.Items.Add(label);
            ctx.Items.Add(new MenuFlyoutSeparator());
            Entry(_item.Has(TagInfo.Kept) ? "Take off “Kept”" : "Keep", "\uE73E", () => Mark(TagInfo.Kept), "P");
            Entry(_item.Has(TagInfo.Rejected) ? "Take off “Rejected”" : "Reject", "\uE711", () => Mark(TagInfo.Rejected), "X");
            ctx.Items.Add(new MenuFlyoutSeparator());
            Entry("Previous file", "", () => Prev_Click(this, new RoutedEventArgs()), "Ctrl+←");
            Entry("Next file", "", () => Next_Click(this, new RoutedEventArgs()), "Ctrl+→");
            ctx.Closed += (_, _) => Focus(FocusState.Programmatic);
            ctx.ShowAt(StageCard, e.GetPosition(StageCard));
        };
        _actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        _actions.Children.Add(RevealButton); _actions.Children.Add(ExportBar); _actions.Children.Add(MoreBar);

        VolumeSlider.ValueChanged += Volume_Changed;
        var vol = new Flyout { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { VolumeSlider, VolumeText } } }.Inside();
        vol.Closed += (_, _) => Focus(FocusState.Programmatic);
        VolumeBtn.Flyout = vol;
        PrevButton.OpacityTransition = new ScalarTransition(); NextButton.OpacityTransition = new ScalarTransition();
        SetTab(false);
        Scroll.SizeChanged += (_, _) => FitStage();
        StageArea.SizeChanged += (_, _) => FitPillRow();
        // Keep the playback clock from pulling the thumb back during a drag.
        SeekSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => _scrubbing = true), true);
        void EndScrub(object sender, PointerRoutedEventArgs args) => _scrubbing = false;
        SeekSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(EndScrub), true);
        SeekSlider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(EndScrub), true);
        SeekSlider.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(EndScrub), true);

        PreviewKeyDown += Keys_Down;
        Loaded += (_, _) => { PushTitle(); App.Window?.SetActions(_actions); App.Window?.SyncNav(); Focus(FocusState.Programmatic); };
        KeyboardAccelerators.Add(esc);
        var metadata = new KeyboardAccelerator { Key = Windows.System.VirtualKey.M,
            Modifiers = Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift };
        metadata.Invoked += async (_, args) => { args.Handled = true; await SidecarAsync(); };
        KeyboardAccelerators.Add(metadata);
        _tick.Tick += (_, _) => UpdateProgress();
    }

    private bool _quickLook;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        SetSimilarPlacement(AppRuntime.Current.Settings.SimilarFiles == "side");
        if (e.Parameter is ViewerRequest r)
        {
            _quickLook = r.Quick;
            _siblings = r.Siblings.Count > 0 ? r.Siblings : [r.Item];
            var i = -1;
            for (var k = 0; k < _siblings.Count; k++) if (_siblings[k].Id == r.Item.Id) { i = k; break; }
            if (i < 0) { _siblings = [r.Item]; i = 0; }
            _openAt = r.StartAt is { } a && r.EndAt is { } b ? (a, b) : null;      // from a "moment" search result
            Show(i);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_full) SetFull(false);
        Teardown();
        DropAhead();
        _cts.Cancel();
        if (Interlocked.Exchange(ref _spare, null) is { } spare) _ = Task.Run(spare.Dispose);
        if (RejectedNow.Count is > 0 and var n) App.Window?.Offer($"{n:N0} rejected file{(n == 1 ? "" : "s")}", "Review", () => App.Window?.ReviewRejected());
    }

    private void PushTitle() => App.Window?.SetTitle(_item.Name, $"{KindName(_item)} · {_item.SizeText}");

    private void GoBack() { _ = App.Window?.GoBackAnyAsync(); }
    private void Prev_Click(object sender, RoutedEventArgs e) { if (_index > 0) Show(_index - 1); }
    private void Next_Click(object sender, RoutedEventArgs e) { if (_index < _siblings.Count - 1) Show(_index + 1); }

    // ------------------------------------------------------------------ keyboard, speed, full screen
    private static readonly double[] Speeds = [0.5, 0.75, 1, 1.25, 1.5, 2];
    private double _speed = 1;
    private bool _full;

    private static bool Down(Windows.System.VirtualKey k) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>Space plays or pauses, the arrows skip or step between files, M mutes, F fills the screen, P keeps and X rejects.</summary>
    private void Keys_Down(object sender, KeyRoutedEventArgs e)
    {
        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox or AutoSuggestBox or NumberBox or RichEditBox) return;
        var ctrl = Down(Windows.System.VirtualKey.Control);
        if (TextLayerOpen)
        {
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Escape: CloseTextLayer(); e.Handled = true; return;
                case Windows.System.VirtualKey.A when ctrl: SelectAllText(); e.Handled = true; return;
                case Windows.System.VirtualKey.C when ctrl: CopyScan(all: false); e.Handled = true; return;
            }
        }
        if (Down(Windows.System.VirtualKey.Menu)) return;                 // Alt+Left/Right stay Back and Forward
        var media = _player is not null;
        var handled = true;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Space when _quickLook:
                if (!e.KeyStatus.WasKeyDown) GoBack();
                break;
            case Windows.System.VirtualKey.Space when media: TogglePlay(); break;
            case Windows.System.VirtualKey.K when media && !ctrl: TogglePlay(); break;
            case Windows.System.VirtualKey.Left when ctrl || !media: Prev_Click(this, new RoutedEventArgs()); break;
            case Windows.System.VirtualKey.Right when ctrl || !media: Next_Click(this, new RoutedEventArgs()); break;
            case Windows.System.VirtualKey.Left: Skip(-5); break;
            case Windows.System.VirtualKey.Right: Skip(5); break;
            case Windows.System.VirtualKey.J when media && !ctrl: Skip(-10); break;
            case Windows.System.VirtualKey.L when media && !ctrl: Skip(10); break;
            case Windows.System.VirtualKey.PageUp: Prev_Click(this, new RoutedEventArgs()); break;
            case Windows.System.VirtualKey.PageDown: Next_Click(this, new RoutedEventArgs()); break;
            case Windows.System.VirtualKey.Up when media: VolumeSlider.Value = Math.Min(100, VolumeSlider.Value + 5); break;
            case Windows.System.VirtualKey.Down when media: VolumeSlider.Value = Math.Max(0, VolumeSlider.Value - 5); break;
            case Windows.System.VirtualKey.M when media && !ctrl: Mute_Tapped(this, new TappedRoutedEventArgs()); break;
            case Windows.System.VirtualKey.F when !ctrl: SetFull(!_full); break;
            case Windows.System.VirtualKey.P when !ctrl && !e.KeyStatus.WasKeyDown: Mark(TagInfo.Kept); break;
            case Windows.System.VirtualKey.X when !ctrl && !e.KeyStatus.WasKeyDown: Mark(TagInfo.Rejected); break;
            case Windows.System.VirtualKey.I when media && !ctrl: MarkIn(); break;
            case Windows.System.VirtualKey.O when media && !ctrl: MarkOut(); break;
            case Windows.System.VirtualKey.E when !ctrl && ExportSpec.CanExport(_item.Kind): _ = ExportAsync(); break;
            case (Windows.System.VirtualKey)188 when !ctrl && _item.Kind == "video": StepFrame(-1); break;   // ,
            case (Windows.System.VirtualKey)190 when !ctrl && _item.Kind == "video": StepFrame(1); break;    // .
            case (Windows.System.VirtualKey)219 when media: StepSpeed(-1); break;   // [
            case (Windows.System.VirtualKey)221 when media: StepSpeed(1); break;    // ]
            case Windows.System.VirtualKey.C when ctrl && _moreSel.Count > 0: _ = CopyFilesAsync(_similar.Where(x => _moreSel.Contains(x.Id)).ToList(), Down(Windows.System.VirtualKey.Shift)); break;
            case Windows.System.VirtualKey.C when ctrl && Down(Windows.System.VirtualKey.Shift): CopyPath(); break;
            case Windows.System.VirtualKey.C when ctrl: _ = CopyFileAsync(); break;
            case (Windows.System.VirtualKey)187 when _item.Kind is "image" or "video": SetZoom(_zoom * 1.25); break;   // +
            case (Windows.System.VirtualKey)189 when _item.Kind is "image" or "video": SetZoom(_zoom / 1.25); break;   // -
            case Windows.System.VirtualKey.Number0 when !ctrl && _item.Kind is "image" or "video": SetZoom(1); break;
            default: handled = false; break;
        }
        e.Handled = handled;
    }

    private void TogglePlay()
    {
        try
        {
            if (_player is null) return;
            if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing) _player.Pause(); else _player.Play();
        }
        catch (Exception ex) { App.Log("viewer-keys", ex, ex.Message); }
    }

    private void Skip(double seconds)
    {
        try
        {
            if (_player is null) return;
            var s = _player.PlaybackSession;
            var d = s.NaturalDuration.TotalSeconds;
            var to = s.Position.TotalSeconds + seconds;
            s.Position = TimeSpan.FromSeconds(d > 0 ? Math.Clamp(to, 0, Math.Max(0, d - 0.2)) : Math.Max(0, to));
        }
        catch (Exception ex) { App.Log("viewer-keys", ex, ex.Message); }
    }

    // ---- Trim marks and export ----
    private double? _in, _out;
    private (double From, double To)? _openAt;

    /// <summary>Screenshot helper: marks a short range on the playing clip.</summary>
    public void DevExport() { DevTrim(); _ = ExportAsync(); }
    public void DevTrim() { _in = 1; _out = 2.5; PaintTrim(); }

    private double Position() { try { return _player?.PlaybackSession.Position.TotalSeconds ?? 0; } catch (Exception) { return 0; } }

    private void MarkIn()
    {
        if (_player is null) return;
        _in = Position();
        if (_out is { } o && o <= _in) _out = null;
        PaintTrim();
    }

    private void MarkOut()
    {
        if (_player is null) return;
        var t = Position();
        if (t < 0.05) return;                      // an end at the very start would be an empty clip
        _out = t;
        if (_in is { } i && i >= t) _in = null;
        PaintTrim();
    }

    private void MarkRange(double from, double to) { _in = from; _out = to; PaintTrim(); }

    private double Dur()
    {
        var d = 0.0;
        try { d = _player?.PlaybackSession.NaturalDuration.TotalSeconds ?? 0; } catch (Exception) { }
        return d > 0 ? d : _duration;
    }

    private void PaintTrim()
    {
        var any = _in is not null || _out is not null;
        TrimRow.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (any)
        {
            var a = _in ?? 0; var b = _out ?? Dur();
            var len = Math.Max(0, b - a);
            var lenText = len < 60 ? $"{len:0.#}s" : Clock(len);
            TrimInfo.Text = $"{Clock(a)} – {(_out is null ? "end" : Clock(b))} · {lenText}";
        }
        PaintRange();
    }

    /// <summary>The marked part, drawn on the scrubber as an accent band with a handle at each end (the slider's thumb is inset about 10 px each side).</summary>
    private void PaintRange()
    {
        var d = Dur();
        var w = SeekHost.ActualWidth - 20;
        if (d <= 0 || w <= 0 || (_in is null && _out is null))
        {
            TrimRange.Visibility = StartHandle.Visibility = EndHandle.Visibility = Visibility.Collapsed;
            return;
        }
        var a = Math.Clamp((_in ?? 0) / d, 0, 1); var b = Math.Clamp((_out ?? d) / d, 0, 1);
        TrimRange.Margin = new Thickness(10 + a * w, 0, 0, 0);
        TrimRange.Width = Math.Max(4, (b - a) * w);
        TrimRange.Visibility = StartHandle.Visibility = EndHandle.Visibility = Visibility.Visible;
        StartHandle.Margin = new Thickness(10 + a * w - 5, 0, 0, 0);
        EndHandle.Margin = new Thickness(10 + b * w - 5, 0, 0, 0);
    }

    private bool _dragging;

    private void Handle_Pressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _dragging = true;
        ((UIElement)sender).CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void Handle_Moved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var d = Dur(); var w = SeekHost.ActualWidth - 20;
        if (d <= 0 || w <= 0) return;
        var t = Math.Clamp((e.GetCurrentPoint(SeekHost).Position.X - 10) / w, 0, 1) * d;
        if (ReferenceEquals(sender, StartHandle)) _in = Math.Clamp(t, 0, Math.Max(0, (_out ?? d) - 0.1));
        else _out = Math.Clamp(t, (_in ?? 0) + 0.1, d);
        PaintTrim();
        e.Handled = true;
    }

    private void Handle_Released(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        _dragging = false;
        ((UIElement)sender).ReleasePointerCaptures();
        e.Handled = true;
    }

    private void SeekHost_SizeChanged(object sender, SizeChangedEventArgs e) => PaintRange();

    private void MarkIn_Click(object sender, RoutedEventArgs e) { MarkIn(); Focus(FocusState.Programmatic); }
    private void MarkOut_Click(object sender, RoutedEventArgs e) { MarkOut(); Focus(FocusState.Programmatic); }
    private void TrimClear_Click(object sender, RoutedEventArgs e) { _in = _out = null; PaintTrim(); Focus(FocusState.Programmatic); }
    private async void Export_Click(object sender, RoutedEventArgs e) => await ExportAsync();

    private async Task ExportAsync()
    {
        try
        {
            try { _player?.Pause(); } catch (Exception) { }
            await ExportDialog.ShowAsync(XamlRoot, [_item], _in, _out);
        }
        catch (Exception ex) { App.Log("viewer-export", ex, ex.Message); }
        Focus(FocusState.Programmatic);
    }

    /// <summary>One frame back or forward, paused, for finding the exact picture.</summary>
    private void StepFrame(int by)
    {
        try
        {
            if (_player is null) return;
            _player.Pause();
            var fps = _item.Fps is > 1 and < 240 ? _item.Fps.Value : 30;
            var s = _player.PlaybackSession;
            s.Position = TimeSpan.FromSeconds(Math.Max(0, s.Position.TotalSeconds + by / fps));
        }
        catch (Exception ex) { App.Log("viewer-step", ex, ex.Message); }
    }

    private void StepSpeed(int by)
    {
        var i = Array.IndexOf(Speeds, _speed);
        if (i < 0) i = 2;
        SetSpeed(Speeds[Math.Clamp(i + by, 0, Speeds.Length - 1)]);
    }

    private void SetSpeed(double v)
    {
        _speed = v;
        SpeedText.Text = v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "×";
        try { if (_player is not null) _player.PlaybackSession.PlaybackRate = v; } catch (Exception ex) { App.Log("viewer-speed", ex, ex.Message); }
    }

    private void Speed_Click(object sender, RoutedEventArgs e)
    {
        var i = Array.IndexOf(Speeds, _speed);
        SetSpeed(Speeds[(Math.Max(i, 0) + 1) % Speeds.Length]);
        Focus(FocusState.Programmatic);
    }

    internal async Task DevStepAsync()
    {
        if (_siblings.Count < 2) return;
        for (int round = 0; round < 10; round++)
        {
            Show(1);
            Show(0);
            await Task.Delay(20);
            if (!IsLoaded) return;
        }
        await Task.Delay(550);
        if (IsLoaded) App.Log("viewer-step", null, $"stage children {MediaHost.Children.Count}, pending {_pendingImage != null}");
    }

    private void Full_Click(object sender, RoutedEventArgs e) { SetFull(!_full); Focus(FocusState.Programmatic); }

    /// <summary>Fills the screen with the stage: the window goes full screen and the sidebar, bar and panel step aside.</summary>
    private void SetFull(bool on)
    {
        if (_full == on) return;
        _full = on;
        try
        {
            StageRow.ColumnSpacing = on ? 0 : 14;
            PageStack.Padding = on ? new Thickness(0) : new Thickness(20, 66, 20, 40);
            StageCard.CornerRadius = new CornerRadius(on ? 0 : 8); StageCard.BorderThickness = new Thickness(on ? 0 : 1);
            DetailsCard.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            MoreSection.Visibility = on || _side || IsPdf ? Visibility.Collapsed : Visibility.Visible;
            Scroll.ChangeView(null, 0, null, true);
            App.Window?.SetImmersive(on);
            FitStage();
        }
        catch (Exception ex) { App.Log("viewer-full", ex, ex.Message); }
    }

    /// <summary>The stage and the panel beside it fill the window under the bar, leaving the heading of More like this in view below.</summary>
    /// <summary>A PDF gets the whole middle of the page: no "More like this" under it.</summary>
    private bool IsPdf => _item is { Kind: "doc" } && _item.Ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    private void FitStage()
    {
        var h = Scroll.ActualHeight;
        if (h < 100) h = App.Window?.Content.XamlRoot?.Size.Height ?? 0;
        if (h < 100) return;
        var v = _full ? h : IsPdf ? Math.Max(h - 110, 420) : Math.Clamp(h - 150, 520, 760);     // a PDF reader takes the whole middle
        StageCard.Height = DetailsCard.Height = v;
    }

    private long _wheelAt;

    /// <summary>In full screen the mouse wheel goes to the previous or next picture (zoomed in, it still pans; Ctrl+wheel zooms).</summary>
    private void Page_Wheel(object sender, PointerRoutedEventArgs e)
    {
        if (!_full || Down(Windows.System.VirtualKey.Control) || _item.Kind is not ("image" or "video")) return;
        if (_imageScroller is not null && _zoom > 1.01) return;
        var delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        if (delta == 0) return;
        e.Handled = true;
        var now = Environment.TickCount64;
        if (now - _wheelAt < 280) return;                              // one wheel notch, one picture
        _wheelAt = now;
        if (delta > 0) Prev_Click(this, new RoutedEventArgs()); else Next_Click(this, new RoutedEventArgs());
    }

    private void CopyPath()
    {
        var d = new DataPackage(); d.SetText(_item.Path); Clipboard.SetContent(d);
    }

    private async Task SidecarAsync()
    {
        var item = _item;
        try
        {
            var side = System.IO.Path.ChangeExtension(item.Path, ".xmp");
            if (string.Equals(side, item.Path, StringComparison.OrdinalIgnoreCase)) return;
            var existing = new FileInfo(side);
            if (existing.Exists && existing.Length > 4194304) throw new InvalidDataException("Sidecar exceeds 4 MB.");
            var source = existing.Exists ? Sidecar.Parse(await File.ReadAllTextAsync(side)) : new Sidecar(0, []);
            if (!IsLoaded || item != _item) return;
            var stars = new ComboBox { Header = "Rating", ItemsSource = new[] { "Rejected", "Unrated", "1 star", "2 stars", "3 stars", "4 stars", "5 stars" }, SelectedIndex = source.Rating + 1 };
            var tags = new TextBox { Header = "Keywords, one per line", AcceptsReturn = true, MaxHeight = 180,
                Text = string.Join(Environment.NewLine, source.Keywords.Concat(item.Tags.Where(x => x is not ("Favourites" or "Kept" or "Rejected"))).Distinct(StringComparer.OrdinalIgnoreCase)) };
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "XMP keywords and rating", CloseButtonText = "Cancel",
                PrimaryButtonText = "Export XMP", SecondaryButtonText = "Add keywords to library",
                Content = new StackPanel { Spacing = 10, Children = { stars, tags, new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = "Rating is exported to XMP. Import adds keywords only. Export creates a new sidecar and leaves existing metadata untouched." } } } };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None || item != _item) return;
            var words = tags.Text.Split(['\r','\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (result == ContentDialogResult.Secondary)
            {
                if (words.Any(t => t.Length > 40)) throw new InvalidDataException("Library keywords must be 40 characters or shorter.");
                if (words.Length == 0) return;
                await Api.TagFilesAsync([item.Id], words, []);
                foreach (var t in words) if (!item.Has(t)) item.Tags.Add(t);
                await Dialogs.ShowMessageAsync(XamlRoot, "Keywords saved", new TextBlock { Text = "The keywords were added to your library.", TextWrapping = TextWrapping.Wrap });
                return;
            }
            var target = existing.Exists ? item.Path + ".filemind.xmp" : side;
            var xml = new Sidecar(stars.SelectedIndex - 1, words).Xml();
            var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, xml);
                File.Move(temp, target, false);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            await Dialogs.ShowMessageAsync(XamlRoot, "Sidecar saved", new TextBlock { Text = target, TextWrapping = TextWrapping.Wrap });
        }
        catch (Exception ex) { await Dialogs.ShowMessageAsync(XamlRoot, "XMP could not be processed", new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap }); }
    }

    private async Task CopyFileAsync()
    {
        try { var d = new DataPackage { RequestedOperation = DataPackageOperation.Copy }; d.SetStorageItems([await StorageFile.GetFileFromPathAsync(_item.Path)]); Clipboard.SetContent(d); }
        catch (Exception ex) { App.Log("viewer-copyfile", ex, ex.Message); }
    }

    // ------------------------------------------------------------------ one file
    /// <summary>Development aid: called with how long a file took from the step to being on screen.</summary>
    internal static Action<string, double>? Timed;
    private long _steppedAt;
    private void Clocked(string what) { if (_steppedAt == 0) return; Timed?.Invoke(what, Stopwatch.GetElapsedTime(_steppedAt).TotalMilliseconds); _steppedAt = 0; }
    internal bool DevNext() { if (_index >= _siblings.Count - 1) return false; Show(_index + 1); return true; }

    private void Show(int index)
    {
        _videoStart = Stopwatch.GetTimestamp();
        _steppedAt = Stopwatch.GetTimestamp();
        CloseTextLayer();
        _stageImage = null;
        // Keep only the last decoded image during rapid next/previous navigation.
        if (_pendingImage != null) MediaHost.Children.Remove(_pendingImage);
        _pendingImage = null;
        var next = _siblings[index];
        if (_player != null && next.Kind is "video" or "image")
        {
            // Keep a still over the player handoff, never a second playing surface. Without a still the
            // stage goes black for as long as the next file takes to open, which reads as a flash.
            var cover = _videoCover?.Source ?? new TileVm(_item, Api).Thumb
                        ?? (_item.HasThumb ? new BitmapImage(Api.ThumbUri(_item.Id)) : null);
            try
            {
                foreach (var video in MediaHost.Children.OfType<MediaPlayerElement>()) video.SetMediaPlayer(null);
            }
            catch (Exception ex) { App.Log("viewer-detach", ex, ex.Message); }
            MediaHost.Children.Clear();
            if (cover != null) MediaHost.Children.Add(new Image { Source = cover, Stretch = Stretch.Uniform, IsHitTestVisible = false });
        }
        _stale = (_imageScroller != null || _player != null) && next.Kind is ("image" or "video") && MediaHost.Children.Count > 0
            ? [.. MediaHost.Children] : null;
        if (_stale != null) foreach (var old in _stale) old.IsHitTestVisible = false;
        Teardown(keepStage: _stale is not null);
        _cts.Cancel();
        _cts = new CancellationTokenSource();
        _index = index;
        _item = _siblings[index];
        App.Window?.ViewerMoved(new ViewerRequest(_item, _siblings));
        _info = null;
        ShowMark();
        _zoom = 1; ZoomText.Text = "100%"; ZoomTransform.ScaleX = ZoomTransform.ScaleY = 1;
        if (SimilarScroll.VerticalOffset > 0) SimilarScroll.ChangeView(null, 0, null, true);
        if (Scroll.VerticalOffset > 0) Scroll.ChangeView(null, 0, null, true);

        if (IsLoaded) PushTitle();
        PrevZone.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
        NextZone.Visibility = index < _siblings.Count - 1 ? Visibility.Visible : Visibility.Collapsed;

        var visual = _item.Kind is "image" or "video";
        var timed = _item.Kind is "video" or "audio";
        ZoomPill.Visibility = _item.Kind == "image" ? Visibility.Visible : Visibility.Collapsed;
        TransportPill.Visibility = timed ? Visibility.Visible : Visibility.Collapsed;
        StageHost.Margin = new Thickness(24, 24, 24, 88);            // the same for every kind, so stepping through files never shifts the stage
        _copyFrameItem.Visibility = visual ? Visibility.Visible : Visibility.Collapsed;
        // Reading text needs a picture to read and a language pack Windows may not have.
        _copyTextItem.Visibility = visual && TextInImage.Available ? Visibility.Visible : Visibility.Collapsed;
        TextBtn.Visibility = _item.Kind == "image" && TextInImage.Available ? Visibility.Visible : Visibility.Collapsed;
        ToolsPill.Visibility = visual || timed ? Visibility.Visible : Visibility.Collapsed;
        var isVideo = _item.Kind == "video";
        CopyFrameBtn.Visibility = visual ? Visibility.Visible : Visibility.Collapsed;
        SaveFrameBtn.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        Ui.Tip(CopyFrameBtn, isVideo ? "Copy frame" : "Copy image");
        FitPillRow();
        _copyFrameItem.Text = _item.Kind == "video" ? "Copy frame" : "Copy image";
        ExportBar.Visibility = ExportSpec.CanExport(_item.Kind) ? Visibility.Visible : Visibility.Collapsed;
        _in = _out = null; PaintTrim();
        _speed = 1; SpeedText.Text = "1×";

        MoreSection.Visibility = _full || _side || IsPdf ? Visibility.Collapsed : Visibility.Visible;
        FitStage();
        try { BuildStage(); } catch (Exception ex) { App.Log("viewer-stage", ex, ex.Message); ShowStageMessage("This file can't be previewed here."); }
        BuildDetails();
        _ = RefreshInspectorAsync(_cts.Token);
        _ = NoteLookedAtAsync(_item.Id, _cts.Token);
    }

    /// <summary>Looked at, not just passed on the way to another file.</summary>
    private async Task NoteLookedAtAsync(int id, CancellationToken ct)
    {
        try { await Task.Delay(1500, ct); if (AppRuntime.Current.Settings.RememberActivity) await Api.NoteOpenedAsync(id); } catch (OperationCanceledException) { }
    }

    /// <summary>Something was taken back: the file on screen and those beside it show it.</summary>
    public async Task AfterUndoAsync(UndoStep step)
    {
        // A mark that was taken back: the file it was on is the one to look at again.
        var shownNow = false;
        if (step.Marks && step.Ids is [var one] && one != _item.Id)
            for (var i = 0; i < _siblings.Count; i++) if (_siblings[i].Id == one) { Show(i); shownNow = true; break; }
        if (step.Marks && step.Ids.Contains(_item.Id) && (await Api.ResolveAsync([_item.Id])).Files.FirstOrDefault() is { } now)
        {
            _item.Label = now.Label;
            _item.Tags.Clear(); _item.Tags.AddRange(now.Tags);
            SetMark(_item, now.Has(TagInfo.Kept) ? TagInfo.Kept : now.Has(TagInfo.Rejected) ? TagInfo.Rejected : null);
            ShowMark();
        }
        if (!shownNow) _ = RefreshInspectorAsync(_cts.Token);
    }

    private async Task RefreshInspectorAsync(CancellationToken ct)
    {
        // Prioritise the preview. Skip metadata work for files passed over while stepping.
        More.IsHitTestVisible = false;
        try
        {
            await Task.Delay(80, ct);
            await Task.WhenAll(LoadInfoAsync(ct), LoadSimilarAsync(ct));
        }
        catch (OperationCanceledException) { }
        finally { if (!ct.IsCancellationRequested) More.IsHitTestVisible = true; }
    }

    // The hover arrows: each shows only while the pointer is in the strip it sits in.
    private void Zone_Enter(object sender, PointerRoutedEventArgs e) { if (sender is Grid { Children.Count: > 0 } g) g.Children[0].Opacity = 1; }
    private void Zone_Exit(object sender, PointerRoutedEventArgs e) { if (sender is Grid { Children.Count: > 0 } g) g.Children[0].Opacity = 0; }

    // ---- the Info | Similar tabs ----
    private bool _similarTab;
    private void InfoTab_Click(object sender, RoutedEventArgs e) => SetTab(false);
    private void SimilarTab_Click(object sender, RoutedEventArgs e) => SetTab(true);

    private void SetTab(bool similar)
    {
        _similarTab = similar;
        InfoScroll.Visibility = similar ? Visibility.Collapsed : Visibility.Visible;
        SimilarView.Visibility = SimilarActions.Visibility = similar ? Visibility.Visible : Visibility.Collapsed;
        InfoTabLine.Visibility = similar ? Visibility.Collapsed : Visibility.Visible;
        SimilarTabLine.Visibility = similar ? Visibility.Visible : Visibility.Collapsed;
        if (similar) { InfoTabText.Foreground = Ui.Brush("GlassTextSecondaryBrush"); SimilarTabText.ClearValue(TextBlock.ForegroundProperty); }
        else { SimilarTabText.Foreground = Ui.Brush("GlassTextSecondaryBrush"); InfoTabText.ClearValue(TextBlock.ForegroundProperty); }
    }

    private ScrollViewer? _pendingImage;
    private List<UIElement>? _stale;

    /// <summary>Takes the previous file's picture off the stage over a few frames. Removing it the instant
    /// the next one decodes is a visible cut; this lets the two overlap.</summary>
    private void FadeAway(IEnumerable<UIElement> old)
    {
        foreach (var e in old)
        {
            if (e is not FrameworkElement f) { MediaHost.Children.Remove(e); continue; }
            f.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) };
            f.Opacity = 0;
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(170);
            timer.IsRepeating = false;
            timer.Tick += (t, _) => { t.Stop(); MediaHost.Children.Remove(f); };
            timer.Start();
        }
    }
    private void Teardown(bool keepStage = false)
    {
        _videoCover = null;
        _revealVideo = null;
        if (!keepStage) _stale = null;
        _scrubbing = false;
        _tick.Stop();
        var old = _player;
        _player = null; _imageScroller = null; _bars = []; ResetTransport();
        try
        {
            // Detach the picture from the player first, then let go of the player a moment later,
            // so no frame is being rendered from a player that is already gone.
            foreach (var child in MediaHost.Children.OfType<MediaPlayerElement>()) child.SetMediaPlayer(null);
            if (!keepStage) MediaHost.Children.Clear();
            StageHost.Margin = new Thickness(24, 24, 24, 88);
            if (old is not null)
            {
                // Letting go of a player takes a fifth of a second (it waits for the graphics card), so that happens away from the window.
                var pause = Task.Run(() => { try { old.Pause(); } catch (Exception ex) { App.Log("viewer-pause", ex, ex.Message); } });
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _ = Task.Run(async () =>
                {
                    await pause;
                    try { old.Source = null; old.Dispose(); } catch (Exception ex) { App.Log("viewer-teardown", ex, ex.Message); }
                }));
            }
        }
        catch (Exception ex) { App.Log("viewer-teardown", ex, ex.Message); }
    }

    private static string KindName(FileItem f) => $"{char.ToUpperInvariant(f.Kind.FirstOrDefault())}{(f.Kind.Length > 1 ? f.Kind[1..] : "")}";

    // ------------------------------------------------------------------ stage
    private void ShowStageMessage(string text)
    {
        MediaHost.Children.Clear();
        MediaHost.Children.Add(new TextBlock { Text = text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
    }

    private void BuildStage()
    {
        switch (_item.Kind)
        {
            case "image": BuildImage(); break;
            case "video" when _item.Seq is not null: _ = BuildSequenceAsync(); break;
            case "video" when string.Equals(_item.Ext, ".mov", StringComparison.OrdinalIgnoreCase):
                _ = BuildMovieAsync();
                break;
            case "video": _ = StartVideoAsync(LocalFiles.UriOf(_item.Path), Api.FileUri(_item.Id), _cts.Token); break;
            case "audio": BuildAudio(); break;
            case "doc" when _item.Ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase): BuildPdf(); break;
            case "doc" when _item.Ext.Equals(".docx", StringComparison.OrdinalIgnoreCase):
            case "text" or "code": BuildText(); break;
            case "doc" when _item.HasThumb:
                MediaHost.Children.Add(new Image { Source = new BitmapImage(Api.ThumbUri(_item.Id)), Stretch = Stretch.Uniform, MaxHeight = 560, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                break;
            default: ShowStageMessage("No preview for this kind of file yet. Use Open to view it in its own app."); break;
        }
    }

    /// <summary>PDF pages drawn by Windows itself, as whole pages in one continuous scroll. Every page has a placeholder of its
    /// true shape (A4 stays A4), and only the pages near the window are rendered, so a 500-page file opens at once.</summary>
    private async void BuildPdf()
    {
        var pages = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(0, 16, 0, 24) };
        var sv = new ScrollViewer { Content = pages, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalAlignment = HorizontalAlignment.Stretch };
        var counter = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        var mode = new Button { Style = Ui.Style("GlassButton"), Padding = new Thickness(10, 5, 10, 5), Content = new TextBlock { Text = "Fit width", FontSize = 12.5 } };
        var pill = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Padding = new Thickness(14, 4, 6, 4), CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 0, 0), Background = Ui.Brush("ToolbarGlassBrush"), BorderBrush = Ui.Brush("GlassStrokeBrush"), BorderThickness = new Thickness(1), Translation = new System.Numerics.Vector3(0, 0, 24), Shadow = new ThemeShadow() };
        pill.Children.Add(counter); pill.Children.Add(mode);
        var host = new Grid(); host.Children.Add(sv); host.Children.Add(pill);
        MediaHost.Children.Add(host);
        StageHost.Margin = new Thickness(24, 24, 24, 16);      // no control bar under a PDF: the pages use the whole stage
        var ct = _cts.Token;
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(_item.Path);
            var doc = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
            var n = (int)doc.PageCount;
            // The true shape of every page, so the scroll bar and the page counter are right from the start.
            var aspect = await Task.Run(() =>
            {
                var a = new double[n]; var last = 1.414;
                for (var i = 0; i < n; i++)
                {
                    try { using var p = doc.GetPage((uint)i); last = p.Size.Height / Math.Max(p.Size.Width, 1); } catch { }
                    a[i] = last;
                }
                return a;
            }, ct);
            if (ct.IsCancellationRequested) return;

            var cells = new Border[n]; var drawn = new bool[n]; var wide = false;       // opens showing each whole page
            var gate = new SemaphoreSlim(1, 1); var epoch = 0;
            for (var i = 0; i < n; i++)
            {
                cells[i] = new Border { Background = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Center, BorderBrush = Ui.Brush("GlassStrokeBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3) };
                pages.Children.Add(cells[i]);
            }

            double CellWidth(int i)
            {
                var vw = Math.Max(sv.ViewportWidth - 40, 200); var vh = Math.Max(sv.ViewportHeight - 40, 200);
                var w = wide ? Math.Min(vw, 1100) : Math.Min(vw, vh / aspect[i]);       // fit the width, or fit the whole page in the window
                return Math.Max(w * _pdfZoom, 120);
            }

            void Clear(int i) { if (cells[i].Child is Image im) im.Source = null; cells[i].Child = null; drawn[i] = false; }

            void Layout()
            {
                epoch++;
                for (var i = 0; i < n; i++)
                {
                    var w = CellWidth(i);
                    cells[i].Width = w; cells[i].Height = w * aspect[i];
                    if (drawn[i]) Clear(i);
                }
                _ = Refresh();
            }

            async Task Draw(int i)
            {
                var my = epoch;
                await gate.WaitAsync();
                try
                {
                    if (ct.IsCancellationRequested || my != epoch || drawn[i]) return;
                    using var page = doc.GetPage((uint)i);
                    using var ms = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                    var scale = XamlRoot?.RasterizationScale ?? 1.0;
                    var px = (uint)Math.Min(2400, Math.Max(200, cells[i].Width * scale));
                    await page.RenderToStreamAsync(ms, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = px, DestinationHeight = (uint)(px * aspect[i]), BackgroundColor = Colors.White });
                    var bmp = new BitmapImage(); await bmp.SetSourceAsync(ms);
                    if (ct.IsCancellationRequested || my != epoch) return;
                    cells[i].Child = new Image { Source = bmp, Stretch = Stretch.Uniform }; drawn[i] = true;
                }
                finally { gate.Release(); }
            }

            async Task Refresh()
            {
                if (ct.IsCancellationRequested) return;
                var vh = sv.ViewportHeight; var first = -1;
                for (var i = 0; i < n; i++)
                {
                    var top = cells[i].TransformToVisual(sv).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                    var bottom = top + cells[i].Height;
                    if (first < 0 && bottom > vh * 0.3) first = i;
                    var near = bottom > -vh && top < vh * 2;                   // a screen above and below
                    var far = bottom < -vh * 3 || top > vh * 4;
                    if (far && drawn[i]) Clear(i);
                    else if (near && !drawn[i]) await Draw(i);
                }
                counter.Text = $"Page {Math.Max(first, 0) + 1} of {n}";
            }

            var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            debounce.Tick += (_, _) => { debounce.Stop(); Layout(); };
            sv.SizeChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
            sv.ViewChanged += (_, e) => { if (!e.IsIntermediate) _ = Refresh(); };
            sv.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
            {
                if (!e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Control)) return;      // Ctrl + wheel zooms the pages
                var d = e.GetCurrentPoint(sv).Properties.MouseWheelDelta;
                _pdfZoom = Math.Clamp(_pdfZoom * (d > 0 ? 1.15 : 1 / 1.15), 0.5, 3); ZoomText.Text = $"{Math.Round(_pdfZoom * 100)}%";
                debounce.Stop(); debounce.Start(); e.Handled = true;
            }), true);
            mode.Click += (_, _) =>
            {
                wide = !wide; _pdfZoom = 1; ZoomText.Text = "100%";
                ((TextBlock)mode.Content).Text = wide ? "Whole page" : "Fit width";
                Layout(); sv.ChangeView(0, 0, null, true);
            };
            sv.Loaded += (_, _) => Layout();
            if (sv.IsLoaded) Layout();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Log("viewer-pdf", ex, ex.Message);
            if (!ct.IsCancellationRequested) ShowStageMessage("This PDF can't be shown here. Use Open to view it in its own app.");
        }
    }
    private double _pdfZoom = 1;

    /// <summary>The start of a text or code file, selectable, in a quiet page-like panel.</summary>
    private async void BuildText()
    {
        var word = _item.Ext.Equals(".docx", StringComparison.OrdinalIgnoreCase);
        var box = new TextBlock { FontFamily = new FontFamily(word ? "Segoe UI, Nirmala UI" : "Cascadia Mono, Consolas"), FontSize = word ? 16 : 13, LineHeight = 21, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var page = new Border { MaxWidth = 860, Margin = new Thickness(24, 6, 24, 18), Padding = new Thickness(28, 24, 28, 24), CornerRadius = new CornerRadius(6), Background = Ui.Brush("GlassFillBrush"), BorderBrush = Ui.Brush("GlassStrokeBrush"), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, Child = box };
        MediaHost.Children.Add(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalAlignment = HorizontalAlignment.Stretch });
        var ct = _cts.Token;
        try
        {
            var path = _item.Path;
            var text = word ? await WordPreview.ReadAsync(path, 60000, ct) : await Task.Run(() =>
            {
                using var r = new StreamReader(path, System.Text.Encoding.UTF8, true);
                var buf = new char[60000];
                var n = r.Read(buf, 0, buf.Length);
                var t = new string(buf, 0, n).Replace("\t", "    ");
                return r.Peek() >= 0 ? t + "\n\n…" : t;
            }, ct);
            if (!ct.IsCancellationRequested) box.Text = text.Length == 0 ? "This file is empty." : text;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("viewer-text", ex, ex.Message); box.Text = "This file can't be read here."; }
    }

    private void BuildImage()
    {
        var img = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _stageImage = img;
        var frame = new Grid
        {
            Width = MediaHost.ActualWidth, Height = MediaHost.ActualHeight,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        frame.Children.Add(img);
        var sv = new ScrollViewer
        {
            ZoomMode = ZoomMode.Enabled, MinZoomFactor = 0.5f, MaxZoomFactor = 8f,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Enabled,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            Content = frame,
        };
        // The picture is decoded for the stage. Zooming in, or a much bigger stage, asks for every pixel of it, put in place once it is ready.
        var full = true; var shownFor = 0.0;
        void Sharpen()
        {
            if (full || _imageScroller != sv) return;
            full = true;
            var whole = new BitmapImage(LocalFiles.UriOf(_item.Path) ?? Api.FileUri(_item.Id));
            var holder = new Image { Source = whole, Opacity = 0, IsHitTestVisible = false, Width = 1, Height = 1 };
            holder.ImageOpened += (_, _) =>
            {
                if (_imageScroller == sv) { img.Source = whole; if (_up is { } was) { _up = (was.Id, whole, true); Release(was.Picture); } }
                frame.Children.Remove(holder);
            };
            holder.ImageFailed += (_, _) => frame.Children.Remove(holder);
            frame.Children.Add(holder);
        }
        sv.SizeChanged += (_, a) =>
        {
            frame.Width = a.NewSize.Width; frame.Height = a.NewSize.Height;
            if (shownFor < 1) shownFor = a.NewSize.Width;
            else if (a.NewSize.Width > shownFor * 1.25) Sharpen();
        };
        // Zoomed out the picture can be dragged out to other apps; zoomed in, dragging moves the picture instead.
        sv.ViewChanged += (_, _) =>
        {
            if (_imageScroller != sv) return;
            _zoom = sv.ZoomFactor;
            var text = $"{Math.Round(_zoom * 100)}%";
            if (ZoomText.Text != text) ZoomText.Text = text;
            StageHost.CanDrag = _zoom <= 1.01;
            if (_zoom > 1.01) Sharpen();
        };
        long clickAt = 0; Windows.Foundation.Point clickPoint = default, panFrom = default; var panning = false;
        sv.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var pt = e.GetCurrentPoint(sv);
            if (!pt.Properties.IsLeftButtonPressed) return;
            var now = Environment.TickCount64; var p = pt.Position;
            if (now - clickAt < 350 && Math.Abs(p.X - clickPoint.X) < 8 && Math.Abs(p.Y - clickPoint.Y) < 8)
            {
                clickAt = 0;                                           // double click: zoom in on that spot, or back out
                if (sv.ZoomFactor > 1.01f) sv.ChangeView(0, 0, 1f);
                else sv.ChangeView(p.X * 1.5, p.Y * 1.5, 2.5f);
                return;
            }
            clickAt = now; clickPoint = p;
            if (sv.ZoomFactor > 1.01f) { panning = true; panFrom = p; sv.CapturePointer(e.Pointer); }
        }), true);
        sv.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
        {
            if (!panning) return;
            var p = e.GetCurrentPoint(sv).Position;
            sv.ChangeView(sv.HorizontalOffset - (p.X - panFrom.X), sv.VerticalOffset - (p.Y - panFrom.Y), null, true);
            panFrom = p;
        }), true);
        void StopPan(PointerRoutedEventArgs e) { if (!panning) return; panning = false; sv.ReleasePointerCapture(e.Pointer); }
        sv.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) => StopPan(e)), true);
        sv.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, e) => StopPan(e)), true);
        StageHost.CanDrag = true;
        _imageScroller = sv;
        var stale = _stale; _stale = null;
        if (stale is null && new TileVm(_item, Api).Thumb is { } thumb)
        {
            var preview = new Image { Source = thumb, Stretch = Stretch.Uniform, IsHitTestVisible = false };
            MediaHost.Children.Add(preview);
            stale = [preview];
        }
        var token = _cts.Token;
        // A cached image may finish decoding before the zoom host has a viewport.
        // Reveal only after both the bitmap and its final fit rectangle are ready.
        bool decoded = false;
        void Reveal()
        {
            if (!decoded || token.IsCancellationRequested || _pendingImage != sv ||
                frame.ActualWidth < 1 || frame.ActualHeight < 1) return;
            _pendingImage = null;
            sv.Opacity = 1;
            Clocked("picture");
            LookAhead();
            if (stale is null) return;
            FadeAway(stale);
            stale = null;
        }
        frame.SizeChanged += (_, _) => Reveal();
        var item = _item;
        img.ImageOpened += (_, _) => { decoded = true; Reveal(); };
        var viaEngine = false;
        img.ImageFailed += (_, _) =>
        {
            if (token.IsCancellationRequested) return;
            // Read from the disk first; the engine is asked only for a file Windows won't open by its path.
            _up = null;
            if (!viaEngine) { viaEngine = true; full = true; App.Log("viewer-disk", null, $"{item.Ext} would not open from the disk; asking the engine"); img.Source = new BitmapImage(Api.FileUri(item.Id)); return; }
            ShowStageMessage("This picture could not be opened.");
        };
        _pendingImage = sv;
        sv.Opacity = 0;
        sv.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(140) };
        MediaHost.Children.Add(sv);
        var (picture, whole) = Picture(item);
        full = whole;
        img.Source = picture;
        var before = _last;
        _last = _up; _up = (item.Id, picture, whole);
        if (before is { } b) Release(b.Picture);
        if (picture.PixelWidth > 0) { decoded = true; Reveal(); }      // stepped onto a picture that was already waiting
    }

    // ---- pictures: decoded for the screen, with the next and the previous one ready before they are asked for ----
    private readonly Dictionary<int, (BitmapImage Picture, bool Whole, Image Holder)> _ahead = [];
    // Windows only decodes a picture that is part of the page, so the waiting ones sit here, unseen.
    private Grid? _waiting;
    // On the stage now, and the one before it: stepping back to that one needs no second decode.
    private (int Id, BitmapImage Picture, bool Whole)? _up, _last;

    /// <summary>Gives a picture's pixels back at once instead of whenever .NET next tidies up. It may still be fading out, so it waits for that.</summary>
    private async void Release(BitmapImage picture)
    {
        await Task.Delay(400);
        if (_up?.Picture == picture || _last?.Picture == picture || _ahead.Values.Any(a => a.Picture == picture)) return;
        picture.UriSource = null;
    }

    private (BitmapImage Picture, bool Whole) Picture(FileItem f)
    {
        if (_last is { } last && last.Id == f.Id) return (last.Picture, last.Whole);
        if (_ahead.Remove(f.Id, out var ready))
        {
            // Let go of it only after the stage has it, so the decoded picture is never dropped in between.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _waiting?.Children.Remove(ready.Holder));
            return (ready.Picture, ready.Whole);
        }
        var uri = LocalFiles.UriOf(f.Path) ?? Api.FileUri(f.Id);
        // The first picture is asked for before the page has a size: the window's own is close enough.
        var root = XamlRoot ?? App.Window?.Content?.XamlRoot;
        var scale = root?.RasterizationScale ?? 1;
        double w = MediaHost.ActualWidth, h = MediaHost.ActualHeight;
        if ((w < 1 || h < 1) && root is not null) { w = root.Size.Width; h = root.Size.Height; }
        // An animated picture is played as it is.
        var width = f.Ext.Equals(".gif", StringComparison.OrdinalIgnoreCase) ? 0 : LocalFiles.DecodeWidth(f.Width, f.Height, w * scale, h * scale);
        return width > 0 ? (new BitmapImage { DecodePixelWidth = width, UriSource = uri }, false) : (new BitmapImage(uri), true);
    }

    /// <summary>Once the picture is up, gets its neighbours ready, so stepping to them is instant.</summary>
    private void LookAhead()
    {
        var at = _index; var token = _cts.Token;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (token.IsCancellationRequested || at != _index || !IsLoaded) return;
            var wanted = new[] { at + 1, at - 1 }.Where(i => i >= 0 && i < _siblings.Count && _siblings[i].Kind == "image").Select(i => _siblings[i]).ToList();
            foreach (var id in _ahead.Keys.Where(id => wanted.All(f => f.Id != id)).ToList())
            {
                _waiting?.Children.Remove(_ahead[id].Holder);
                var old = _ahead[id].Picture;
                _ahead.Remove(id);
                Release(old);
            }
            foreach (var f in wanted)
            {
                if (_ahead.ContainsKey(f.Id)) continue;
                if (_waiting is null)
                {
                    _waiting = new Grid { Opacity = 0, IsHitTestVisible = false, Width = 1, Height = 1 };
                    StageHost.Children.Insert(0, _waiting);
                }
                var (picture, whole) = Picture(f);
                var holder = new Image { Source = picture, Stretch = Stretch.Uniform };
                var id = f.Id;
                holder.ImageFailed += (_, _) => { if (_ahead.TryGetValue(id, out var was) && was.Holder == holder) { _waiting.Children.Remove(holder); _ahead.Remove(id); } };
                _ahead[id] = (picture, whole, holder);
                _waiting.Children.Add(holder);
            }
        });
    }

    private void DropAhead()
    {
        var old = _ahead.Values.Select(a => a.Picture).ToList();
        if (_last is { } last) old.Add(last.Picture);
        if (_up is { } up) old.Add(up.Picture);
        _ahead.Clear(); _waiting?.Children.Clear(); _up = _last = null;
        foreach (var p in old) Release(p);
    }

    /// <summary>A numbered image sequence plays as a small preview video, made the first time it is opened.</summary>
    private async Task BuildSequenceAsync()
    {
        var ct = _cts.Token; var id = _item.Id;
        ShowStageMessage($"Preparing the preview of {_item.Seq!.Count:N0} frames…");
        try
        {
            var made = await Api.PrepareSequenceAsync(id, ct);
            if (ct.IsCancellationRequested || _item.Id != id) return;
            MediaHost.Children.Clear();
            await StartVideoAsync(LocalFiles.UriOf(made), Api.FileUri(id), ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.Log("viewer-sequence", ex, ex.Message);
            if (!ct.IsCancellationRequested) ShowStageMessage("This sequence can't be previewed here. " + ex.Message);
        }
    }

    private async Task BuildMovieAsync()
    {
        var ct = _cts.Token;
        var id = _item.Id;
        _stale = null;
        MediaHost.Children.Clear();
        var still = new Image { Source = new TileVm(_item, Api).Thumb, Stretch = Stretch.Uniform, IsHitTestVisible = false };
        var ring = new ProgressRing { IsActive = false, Width = 32, Height = 32 };
        MediaHost.Children.Add(still);
        MediaHost.Children.Add(ring);
        try
        {
            var making = Api.PrepareMovAsync(id, ct);
            // Most are ready in a moment. A spinner only for the ones that aren't.
            if (await Task.WhenAny(making, Task.Delay(250, ct)) != making && !ct.IsCancellationRequested) ring.IsActive = true;
            var made = await making;
            if (ct.IsCancellationRequested || _item.Id != id) return;
            MediaHost.Children.Remove(ring);
            _stale = [still];      // stays until the film itself is on screen
            await StartVideoAsync(LocalFiles.UriOf(made), Api.MovUri(id), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            App.Log("viewer-movie", ex, ex.Message);
            Teardown();
            ShowStageMessage("Preview unavailable. Use Open to play the original in another app.");
        }
    }

    // Making a player takes half a frame. While someone steps through videos the next one is made ahead, away from the window.
    // Only one idle, sourceless player. Hover never opens a file or starts audio.
    private static Task<MediaPlayer>? _warming;
    internal static async void WarmVideo()
    {
        if (_warming != null) return;
        var pending = _warming = Task.Run(() => new MediaPlayer());
        try
        {
            var player = await pending;
            await Task.Delay(8000);
            if (_warming != pending) return;
            _warming = null;
            await Task.Run(player.Dispose);
        }
        catch (Exception ex)
        {
            if (_warming == pending) _warming = null;
            App.Log("video-warm", ex, ex.Message);
        }
    }

    private MediaPlayer? _spare;

    private async Task PrepareSpareAsync(CancellationToken life)
    {
        try
        {
            await Task.Delay(400, life);
            var next = await Task.Run(() => new MediaPlayer(), life);
            // Publish on the UI thread so leaving the viewer cannot strand a player.
            if (life.IsCancellationRequested || Interlocked.CompareExchange(ref _spare, next, null) != null)
                await Task.Run(next.Dispose);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("viewer-preload", ex, ex.Message); }
    }

    private async Task StartVideoAsync(Uri? local, Uri viaEngine, CancellationToken life)
    {
        try
        {
            if (life.IsCancellationRequested) return;
            var ready = Interlocked.Exchange(ref _spare, null);
            if (ready == null && MediaHost.Children.Count == 0)
            {
                var still = new Image { Source = new TileVm(_item, Api).Thumb, Stretch = Stretch.Uniform, IsHitTestVisible = false };
                MediaHost.Children.Add(still);
                _stale = [still];
            }
            var pending = ready == null ? _warming : null;
            if (pending != null) _warming = null;
            var player = ready ?? await (pending ?? Task.Run(() => new MediaPlayer(), life));
            if (life.IsCancellationRequested)
            {
                await Task.Run(player.Dispose);
                return;
            }
            BuildVideo(local, viaEngine, player);
            _ = PrepareSpareAsync(life);
        }
        catch (OperationCanceledException) when (life.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (life.IsCancellationRequested) return;
            App.Log("viewer-video", ex, ex.Message);
            Teardown();
            ShowStageMessage("This video could not be played. Try Open to use another app.");
        }
    }

    /// <summary>Plays from the disk. The engine's address is only for a file Windows won't open by its path.</summary>
    private void BuildVideo(Uri? local, Uri viaEngine, MediaPlayer player)
    {
        _player = player;
        _volume = 0.5;      // a video always opens at half volume
        (player.Volume, player.AutoPlay, player.IsLoopingEnabled) = (_volume, true, true);
        player.IsMuted = Environment.GetEnvironmentVariable("FILEMIND_DEV_PAGE") is "viewer-mov" or "clicks";
        if (_openAt is { } at)
        {
            _openAt = null;                                            // seek to the moment and mark it, so Export saves just that clip
            player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_player != player) return;
                try { player.PlaybackSession.Position = TimeSpan.FromSeconds(at.From); MarkRange(at.From, at.To); } catch (Exception) { }
            });
        }
        var element = new MediaPlayerElement { AreTransportControlsEnabled = false, Stretch = Stretch.Uniform, AutoPlay = true, PosterSource = new TileVm(_item, Api).Thumb, Background = new SolidColorBrush(Colors.Transparent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        element.SetMediaPlayer(player);
        // The player paints black wherever the picture does not reach, so the element is sized to the picture itself: no bars.
        double vw = _item.Width ?? 0, vh = _item.Height ?? 0;
        void Fit()
        {
            if (vw <= 0 || vh <= 0 || MediaHost.ActualWidth < 10 || MediaHost.ActualHeight < 10) return;
            var k = Math.Min(MediaHost.ActualWidth / vw, MediaHost.ActualHeight / vh);
            element.Width = Math.Floor(vw * k); element.Height = Math.Floor(vh * k);
        }
        player.PlaybackSession.NaturalVideoSizeChanged += (s, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_player != player) return;
            try
            {
                if (s.NaturalVideoWidth > 0 && s.NaturalVideoHeight > 0) { vw = s.NaturalVideoWidth; vh = s.NaturalVideoHeight; Fit(); }
            }
            catch (Exception ex) { App.Log("viewer-size", ex, ex.Message); }
        });
        void Resize(object sender, SizeChangedEventArgs args) => Fit();
        MediaHost.SizeChanged += Resize;
        element.Unloaded += (_, _) => MediaHost.SizeChanged -= Resize;
        Fit();
        player.MediaFailed += (_, args) =>
        {
            var reason = args.Error.ToString();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_player != player) return;
                if (local is not null) { local = null; App.Log("viewer-disk", null, $"{_item.Ext} would not open from the disk ({reason}); asking the engine"); player.Source = MediaSource.CreateFromUri(viaEngine); return; }
                App.Log("viewer-video", null, reason);
                Teardown();
                ShowStageMessage("This video could not be played. Try Open to use another app.");
            });
        };
        var previousImage = _stale;
        _stale = null;
        void RevealVideo()
        {
            if (previousImage is null || _player != player) return;
            FadeAway(previousImage);
            previousImage = null;
        }
        if (previousImage != null) MediaHost.Children.Insert(0, element);
        else MediaHost.Children.Add(element);
        if (previousImage != null) _revealVideo = RevealVideo;
        if (element.PosterSource is { } poster)
        {
            _videoCover = new Image { Source = poster, Stretch = Stretch.Uniform, IsHitTestVisible = false };
            _videoCover.ImageOpened += (_, _) => RevealVideo();

            MediaHost.Children.Add(_videoCover);
        }
        VolumeSlider.Value = _volume * 100;
        if (Timed is not null) { player.IsMuted = true; player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() => { if (_player == player) Clocked("video"); }); }
        // Remove the cover on the first advancing playback position. The 200 ms
        // transport timer remains a fallback for paused clips and unusual codecs.
        void Started(MediaPlaybackSession session, object args)
        {
            try
            {
                if (session.Position <= TimeSpan.Zero) return;
                session.PositionChanged -= Started;
                DispatcherQueue.TryEnqueue(() => RevealPlayingVideo(player));
            }
            catch (Exception ex) { if (_player == player) App.Log("video-position", ex, ex.Message); }
        }
        player.PlaybackSession.PositionChanged += Started;
        HookPlayer(player, true);
        element.Tapped += (_, _) => TogglePlay();
        player.Source = MediaSource.CreateFromUri(local ?? viaEngine);
        _tick.Start();
    }

    /// <summary>The pill's play button follows the player's state.</summary>
    private void HookPlayer(MediaPlayer player, bool playing)
    {
        PlayIcon.Kind = playing ? "pause" : "play";
        player.PlaybackSession.PlaybackStateChanged += (s, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(_player, player)) return;
            try { PlayIcon.Kind = s.PlaybackState == MediaPlaybackState.Playing ? "pause" : "play"; } catch { }
        });
    }

    private void ResetTransport()
    {
        _settingPosition = true;
        try { SeekSlider.Value = 0; } finally { _settingPosition = false; }
        NowText.Text = TotalText.Text = "0:00";
        _duration = 0; _playedBars = 0; _pausedFor = 0; _shownSecond = 0; _shownLength = 0; _overBar = -1;
    }

    private void Play_Click(object sender, RoutedEventArgs e) { TogglePlay(); Focus(FocusState.Programmatic); }

    private void Seek_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_settingPosition || _player is null) return;
        try
        {
            var d = _player.PlaybackSession.NaturalDuration.TotalSeconds;
            if (d > 0 && double.IsFinite(d))
            {
                var seconds = d * e.NewValue / 1000;
                _player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds);
                NowText.Text = Clock(seconds); _shownSecond = (int)seconds;
            }
        }
        catch (Exception ex) { App.Log("viewer-seek", ex, ex.Message); }
    }

    private async void BuildAudio()
    {
        _volume = 0.5;      // so does a sound
        var player = new MediaPlayer { Volume = _volume, AutoPlay = false };
        _player = player;
        VolumeSlider.Value = _volume * 100;
        HookPlayer(player, false);
        if (_openAt is { } target)
        {
            _openAt = null;
            player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_player != player) return;
                Seek(target.From);
            });
        }

        var local = LocalFiles.UriOf(_item.Path); var viaEngine = Api.FileUri(_item.Id);
        player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (_player != player || local is null) return;
            local = null;
            player.Source = MediaSource.CreateFromUri(viaEngine);
        });
        player.Source = MediaSource.CreateFromUri(local ?? viaEngine);
        const int n = 64;
        var bars = new Grid { Height = 190, Background = new SolidColorBrush(Colors.Transparent) };
        for (var i = 0; i < n; i++) bars.ColumnDefinitions.Add(new ColumnDefinition());
        _bars = []; _barColors = [];
        var rnd = new Random(_item.Id);
        for (var i = 0; i < n; i++)
        {
            var r = new Rectangle { RadiusX = 2, RadiusY = 2, Height = 24 + 70 * Math.Abs(Math.Sin(i * 0.4 + _item.Id)) * (0.5 + rnd.NextDouble() * 0.5), Margin = new Thickness(1.6, 0, 1.6, 0), VerticalAlignment = VerticalAlignment.Center, Fill = new SolidColorBrush(AudioIdle) };
            Grid.SetColumn(r, i);
            bars.Children.Add(r); _bars.Add(r);
        }
        bars.PointerMoved += (_, e) => PaintBars(_overBar = Math.Clamp((int)(e.GetCurrentPoint(bars).Position.X / Math.Max(bars.ActualWidth, 1) * n), 0, n - 1));
        bars.PointerExited += (_, _) => PaintBars(_overBar = -1);
        bars.Tapped += (_, e) =>
        {
            var d = _player?.PlaybackSession.NaturalDuration.TotalSeconds ?? 0;
            if (d <= 0) d = _duration;
            if (d > 0) Seek(d * Math.Clamp(e.GetPosition(bars).X / Math.Max(bars.ActualWidth, 1), 0, 1));
            else _player?.Play();
        };
        player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() => { try { if (_player is not null) _player.PlaybackSession.Position = TimeSpan.Zero; } catch { } });

        var head = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        head.Children.Add(new TextBlock { Text = "NOW PLAYING", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 100, Foreground = new SolidColorBrush(Orange) });
        head.Children.Add(new TextBlock { Text = $"{_item.Ext.TrimStart('.').ToUpperInvariant()} · {_item.SizeText}", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right, Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)) });

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(head); stack.Children.Add(bars);

        // a warm glow rising from the bottom edge of the card
        var glow = new Rectangle
        {
            VerticalAlignment = VerticalAlignment.Bottom, Height = 220, IsHitTestVisible = false,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1),
                GradientStops = { new GradientStop { Color = Color.FromArgb(0, 255, 90, 31), Offset = 0 }, new GradientStop { Color = Color.FromArgb(70, 255, 90, 31), Offset = 1 } }
            }
        };
        var card = new Grid
        {
            MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8), BorderBrush = Ui.Brush("GlassStrokeBrush"), BorderThickness = new Thickness(1),
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops = { new GradientStop { Color = Color.FromArgb(255, 24, 20, 26), Offset = 0 }, new GradientStop { Color = Color.FromArgb(255, 46, 28, 36), Offset = 1 } }
            },
        };
        card.Children.Add(glow);
        card.Children.Add(new Border { Padding = new Thickness(30, 28, 30, 30), Child = stack });
        MediaHost.Children.Add(card);
        _tick.Start();

        try
        {
            var wave = await Api.GetWaveAsync(_item.Id, _cts.Token);
            if (wave.Peaks.Count > 0)
            {
                _duration = wave.Duration;
                for (var i = 0; i < _bars.Count; i++)
                    _bars[i].Height = 14 + 150 * wave.Peaks[Math.Min(i * wave.Peaks.Count / _bars.Count, wave.Peaks.Count - 1)];
                if (_duration > 0) { TotalText.Text = Clock(_duration); PaintRange(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("viewer-wave", ex, ex.Message); }
    }

    private static readonly Color AudioIdle = Color.FromArgb(170, 214, 150, 150);
    private static readonly Color AudioHover = Color.FromArgb(235, 255, 176, 150);
    private int _playedBars;
    private Color[] _barColors = [];

    /// <summary>Colours the bars. Runs five times a second while a sound plays, so only the bars that changed are touched.</summary>
    private void PaintBars(int hover)
    {
        if (_barColors.Length != _bars.Count) { _barColors = new Color[_bars.Count]; Array.Fill(_barColors, AudioIdle); }
        for (var i = 0; i < _barColors.Length; i++)
        {
            var color = i < _playedBars ? Orange : hover >= 0 && i <= hover ? AudioHover : AudioIdle;
            if (_barColors[i] == color) continue;
            _barColors[i] = color;
            ((SolidColorBrush)_bars[i].Fill).Color = color;
        }
    }

    private int _shownSecond, _overBar = -1, _pausedFor;
    private double _shownLength;
    private bool _scrubbing;
    // The clock of the first film after a start runs ahead of its picture while Windows sets up the decoder.
    private long _videoStart;
    private void RevealPlayingVideo(MediaPlayer player)
    {
        if (_player != player || (_videoCover == null && _revealVideo == null)) return;
        _revealVideo?.Invoke();
        _revealVideo = null;
        if (_videoCover != null) MediaHost.Children.Remove(_videoCover);
        _videoCover = null;
        if (Environment.GetEnvironmentVariable("FILEMIND_DEV_PAGE") is "viewer-mov" or "clicks")
            App.Log("video-start", null, $"Cover removed after {Stopwatch.GetElapsedTime(_videoStart).TotalMilliseconds:F0} ms, position {player.PlaybackSession.Position.TotalSeconds:F3}s");
        LookAhead();
    }
    private Image? _videoCover;
    private Action? _revealVideo;
    private void UpdateProgress()
    {
        try
        {
            if (_player is null) return;
            var d = _player.PlaybackSession.NaturalDuration.TotalSeconds;
            if (d <= 0) d = _duration;
            var p = _player.PlaybackSession.Position.TotalSeconds;
            // A player says "paused" for a moment while it is still opening. Only one that stays that way has no first frame coming.
            _pausedFor = _player.PlaybackSession.PlaybackState == MediaPlaybackState.Paused ? _pausedFor + 1 : 0;
            if (p > 0 || _pausedFor > 3) RevealPlayingVideo(_player);
            if (_scrubbing) return;
            _settingPosition = true;
            SeekSlider.Value = d > 0 ? Math.Clamp(p / d * 1000, 0, 1000) : 0;
            _settingPosition = false;
            if ((int)p != _shownSecond) { _shownSecond = (int)p; NowText.Text = Clock(p); }
            if (d > 0 && d != _shownLength) { _shownLength = d; TotalText.Text = Clock(d); PaintRange(); }
            if (_bars.Count == 0) return;
            _playedBars = d > 0 ? (int)(p / d * _bars.Count) : 0;
            PaintBars(_overBar);
        }
        catch { _settingPosition = false; }
    }

    private static string Clock(double s)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, s));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    private void Seek(double seconds)
    {
        try { if (_player is not null) { _player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds); _player.Play(); } }
        catch (Exception ex) { App.Log("viewer-seek", ex, ex.Message); }
    }

    // ------------------------------------------------------------------ controls: zoom, volume, drag, copy
    private void SetZoom(double z)
    {
        _zoom = Math.Clamp(z, 0.5, 4);
        if (_imageScroller is { } sv)
        {
            // Around the middle of what is in view; left to itself it zooms toward the top left corner.
            var by = _zoom / sv.ZoomFactor; double w = sv.ViewportWidth / 2, h = sv.ViewportHeight / 2;
            sv.ChangeView((sv.HorizontalOffset + w) * by - w, (sv.VerticalOffset + h) * by - h, (float)_zoom);
        }
        else { ZoomTransform.ScaleX = ZoomTransform.ScaleY = _zoom; }
        ZoomText.Text = $"{Math.Round(_zoom * 100)}%";
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.25);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom / 1.25);
    private void ZoomReset_Tapped(object sender, TappedRoutedEventArgs e) => SetZoom(1);

    private double _beforeMute = 60;
    private void Mute_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (VolumeSlider.Value > 0) { _beforeMute = VolumeSlider.Value; VolumeSlider.Value = 0; }
        else VolumeSlider.Value = _beforeMute;
    }

    private void Volume_Changed(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        _volume = e.NewValue / 100;
        if (VolumeText is not null) VolumeText.Text = $"{Math.Round(e.NewValue)}%";
        try { if (_player is not null) _player.Volume = _volume; } catch { }
    }

    /// <summary>Makes the current frame a picture file: a video frame is cut with ffmpeg at the playhead; a picture is the file itself.</summary>
    private async Task<StorageFile?> GetFrameFileAsync()
    {
        if (_item.Kind != "video") return await StorageFile.GetFileFromPathAsync(_item.Path);
        var ffmpeg = FindFfmpeg();
        if (ffmpeg is null) { await Toast("ffmpeg isn't available, so the frame can't be read."); return null; }
        var tempDir = DriveCatalogue.Drive == null ? System.IO.Path.GetTempPath()
            : System.IO.Path.Combine(AppRuntime.Current.Paths.Data, "tmp");
        var png = System.IO.Path.Combine(tempDir, $"{System.IO.Path.GetFileNameWithoutExtension(_item.Name)}-frame-{Guid.NewGuid():N}.png");
        var at = _player?.PlaybackSession.Position.TotalSeconds ?? 0;
        var psi = new ProcessStartInfo(ffmpeg) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true };
        foreach (var a in new[] { "-v", "error", "-ss", at.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "-i", _item.Path, "-frames:v", "1", "-y", png }) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        await proc.WaitForExitAsync(_cts.Token);
        if (!File.Exists(png)) { await Toast("Couldn't read a frame at this moment."); return null; }
        return await StorageFile.GetFileFromPathAsync(png);
    }

    private async void CopyFrame_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = await GetFrameFileAsync();
            if (file is null) return;
            var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            data.SetBitmap(RandomAccessStreamReference.CreateFromFile(file));
            data.SetStorageItems([file]);
            Clipboard.SetContent(data);
            try { Clipboard.Flush(); } catch (Exception fx) { App.Log("viewer-copyframe", fx, "flush: " + fx.Message); }
            await Toast(_item.Kind == "video" ? "Frame copied" : "Image copied");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("viewer-copyframe", ex, ex.Message); await Toast("Couldn't copy that."); }
    }

    /// <summary>Reads the words in the picture (or the video frame on screen) and puts them on the clipboard,
    /// using the text recognition built into Windows.</summary>
    private async void CopyText_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = await GetFrameFileAsync();
            if (file is null) return;
            var text = (await TextInImage.ReadAsync(file)).Text;
            if (text.Length == 0) { await Toast("No text to read here."); return; }
            var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            data.SetText(text);
            Clipboard.SetContent(data);
            try { Clipboard.Flush(); } catch (Exception fx) { App.Log("viewer-copytext", fx, "flush: " + fx.Message); }
            var lines = text.Split('\n').Length;
            await Toast(lines == 1 ? "Text copied" : $"{lines} lines of text copied");
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException ex) { await Toast(ex.Message); }
        catch (Exception ex) { App.Log("viewer-copytext", ex, ex.Message); await Toast("Couldn't read the text."); }
    }

    private async void SaveFrame_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var file = await GetFrameFileAsync();
            if (file is null) return;
            var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary };
            var at = _player?.PlaybackSession.Position ?? TimeSpan.Zero;
            picker.SuggestedFileName = $"{System.IO.Path.GetFileNameWithoutExtension(_item.Name)}-{(int)at.TotalMinutes}m{at.Seconds:00}s";
            picker.FileTypeChoices.Add("PNG picture", [".png"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
            var target = await picker.PickSaveFileAsync();
            if (target is null) return;
            await file.CopyAndReplaceAsync(target);
            await Toast("Frame saved");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("viewer-saveframe", ex, ex.Message); await Toast("Couldn't save that."); }
    }

    /// <summary>Video and sound: the transport pill takes the row's width (up to 900) with the tools pill after it; a picture's pills are their own size.</summary>
    private void FitPillRow()
    {
        if (TransportPill.Visibility == Visibility.Visible)
        {
            PillRow.Width = Math.Max(320, Math.Min(900, StageArea.ActualWidth - 48));
            PillMainCol.Width = new GridLength(1, GridUnitType.Star);
        }
        else { PillRow.Width = double.NaN; PillMainCol.Width = GridLength.Auto; }
    }

    private static string? FindFfmpeg()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator))
        {
            try { var p = System.IO.Path.Combine(dir.Trim('"'), "ffmpeg.exe"); if (File.Exists(p)) return p; } catch { }
        }
        foreach (var p in new[] { @"C:\ffmpeg\bin\ffmpeg.exe", System.IO.Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe") })
            if (File.Exists(p)) return p;
        return null;
    }

    private async Task Toast(string text)
    {
        ToastText.Text = text;
        ToastBox.Visibility = Visibility.Visible;
        try { await Task.Delay(1600, _cts.Token); } catch { }
        ToastBox.Visibility = Visibility.Collapsed;
    }

    private async void Reveal_Click(object sender, RoutedEventArgs e)
    {
        try { await Api.RevealAsync(_item.Id); } catch (Exception ex) { App.Log("viewer-reveal", ex, ex.Message); }
    }

    // ------------------------------------------------------------------ details panel
    private static TextBlock Small(string text) => new() { Text = text, FontSize = 13, Foreground = Ui.Brush("GlassTextSecondaryBrush") };
    private static TextBlock Value(string text) => new() { Text = text, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Ui.Brush("GlassTextPrimaryBrush") };

    private static UIElement Header(string icon, string text, string? hint = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (icon.Length > 0) row.Children.Add(new LineIcon { Kind = icon, Size = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
        row.Children.Add(new TextBlock { Text = text, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("GlassTextPrimaryBrush") });
        if (hint is not null) row.Children.Add(new TextBlock { Text = hint, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
        return row;
    }

    private static Border Divider() => new() { Height = 1, Background = Ui.Brush("DividerBrush") };

    private static string Ago(double mtime)
    {
        if (mtime <= 0) return "";
        var d = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds((long)mtime);
        return d.TotalHours < 24 && DateTime.Now.Date == DateTimeOffset.FromUnixTimeSeconds((long)mtime).LocalDateTime.Date ? "Today"
            : d.TotalDays < 2 ? "Yesterday"
            : d.TotalDays < 14 ? $"{(int)d.TotalDays} days ago"
            : d.TotalDays < 60 ? $"{(int)(d.TotalDays / 7)} weeks ago"
            : d.TotalDays < 700 ? $"{(int)(d.TotalDays / 30)} months ago" : $"{(int)(d.TotalDays / 365)} years ago";
    }

    // Two lines, no more: what it is, then its numbers.
    private StackPanel DetailGrid(FileDetails? info)
    {
        var one = new List<string> { KindName(_item), _item.Ext.TrimStart('.').ToUpperInvariant(), _item.SizeText };
        var ago = Ago(_item.Mtime); if (ago.Length > 0) one.Add(ago);
        var two = new List<string>();
        var w = _item.Width ?? info?.Dimensions?.ElementAtOrDefault(0); var h = _item.Height ?? info?.Dimensions?.ElementAtOrDefault(1);
        if (w > 0 && h > 0) two.Add($"{w:N0}×{h:N0}");
        if (_item.Duration is > 0) two.Add(Clock(_item.Duration.Value));
        if (_item.Fps is > 0) two.Add($"{_item.Fps:0.#} fps");
        if (_item.Seq is not null) two.Add(_item.Seq.Summary);
        else if (!string.IsNullOrEmpty(_item.Codec)) two.Add(_item.Codec!.ToUpperInvariant());
        var p = new StackPanel { Spacing = 2 };
        p.Children.Add(new TextBlock { Text = string.Join(" · ", one.Where(s => s.Length > 0)), FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("GlassTextPrimaryBrush") });
        if (two.Count > 0) p.Children.Add(new TextBlock { Text = string.Join(" · ", two), FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
        return p;
    }

    private Button Pill(string icon, string text, RoutedEventHandler click, bool accent = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        row.Children.Add(new LineIcon { Kind = icon, Size = 14 });
        row.Children.Add(new TextBlock { Text = text, FontSize = 12 });
        var b = new Button { Style = Ui.Style(accent ? "GlassAccentButton" : "GlassButton"), Padding = new Thickness(13, 7, 13, 7), CornerRadius = new CornerRadius(6), Content = row };
        Ui.Name(b);
        b.Click += click;
        return b;
    }

    private Button IconButton(string icon, string tip, RoutedEventHandler click)
    {
        var b = new Button { Style = Ui.Style("GlassButton"), Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(6), Content = new LineIcon { Kind = icon, Size = 14 } };
        Ui.Tip(b, tip);
        b.Click += click;
        return b;
    }

    // Everything that does not need the engine's answer is drawn at once; the rest fills in when it arrives.
    private void BuildDetails()
    {
        Details.Children.Clear();
        Details.Children.Add(DetailGrid(null));

        var show = Pill("folder", "Show in Explorer", Reveal_Click);
        show.HorizontalAlignment = HorizontalAlignment.Stretch; show.HorizontalContentAlignment = HorizontalAlignment.Center;
        Details.Children.Add(show);
        // Labelled actions, two to a row: an icon alone said too little about what each one does.
        var actions = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        actions.ColumnDefinitions.Add(new ColumnDefinition()); actions.ColumnDefinitions.Add(new ColumnDefinition());
        void Act(string icon, string label, string tip, RoutedEventHandler click)
        {
            var b = Pill(icon, label, click);
            b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Padding = new Thickness(11, 7, 8, 7);
            ToolTipService.SetToolTip(b, tip);
            var n = actions.Children.Count;
            if (n % 2 == 0) actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(b, n / 2); Grid.SetColumn(b, n % 2);
            actions.Children.Add(b);
        }
        Act(_item.Kind is "video" or "audio" ? "play" : "eye", "Open", "Open with the default app", async (_, _) =>
        {
            try { await Windows.System.Launcher.LaunchFileAsync(await StorageFile.GetFileFromPathAsync(_item.Path)); } catch (Exception ex) { App.Log("viewer-open", ex, ex.Message); }
        });
        Act("copy", "Copy path", "Copy the file path (Ctrl+Shift+C)", (_, _) => CopyPath());
        Act("file", "Copy file", "Copy the file itself (Ctrl+C)", async (_, _) => await CopyFileAsync());
        Act("search", "Find similar", "Search the library with this file", (_, _) =>
        {
            LibraryPage.Request = new LibraryRequest(new FileQuery(), "", null, _item.Id, _item.Name);
            App.Window?.ShowLibrary();
        });
        if (_item.Kind is "video" or "audio") Act("rows", "Find moments", "Find moments inside this file", async (_, _) => await ToggleMomentsAsync());
        Details.Children.Add(actions);
        _momentsBox = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed };
        Details.Children.Add(_momentsBox);

        _slot = new StackPanel { Spacing = 16 };      // the engine-provided sections land here
        Details.Children.Add(_slot);
    }

    private StackPanel? _slot, _momentsBox;

    private async Task LoadInfoAsync(CancellationToken ct)
    {
        try
        {
            var info = await Api.GetInfoAsync(_item.Id, ct);
            if (ct.IsCancellationRequested) return;
            _info = info;
            DrawInfo(info);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("viewer-info", ex, ex.Message); }
    }

    private void DrawInfo(FileDetails info)
    {
        if (_slot is null) return;
        _slot.Children.Clear();

        // refresh the grid now that the real dimensions are known
        if (Details.Children.Count > 0 && Details.Children[0] is StackPanel) Details.Children[0] = DetailGrid(info);

        var tags = info.Tags.Select(TagText).Where(t => t.Length > 0).Distinct().Take(14).ToList();
        if (tags.Count > 0 && _item.Kind != "audio")
        {
            _slot.Children.Add(Header("photo", "Tags", "What's in it?"));
            var wrap = new WrapPanel { Spacing = 6 };
            foreach (var t in tags)
            {
                var chip = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
                {
                    Style = Ui.Style("GlassChip"), Content = new TextBlock { Text = t, FontSize = 12, Foreground = Ui.Brush("GlassTextPrimaryBrush") },
                    Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
                    Background = new SolidColorBrush(Color.FromArgb(0x38, 0x80, 0x80, 0x88)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x70, 0x80, 0x80, 0x88)),
                };
                chip.Click += (_, _) => { LibraryPage.Request = new LibraryRequest(new FileQuery(), "", [(t, t)]); App.Window?.ShowLibrary(); };
                wrap.Children.Add(chip);
            }
            _slot.Children.Add(wrap);
        }

        foreach (var found in info.FoundProjects)
        {
            _slot.Children.Add(Header("folder", "Project", "found for you"));
            var wrap = new WrapPanel { Spacing = 6 };
            void Chip(string text, string key, string title)
            {
                var chip = new Button { Style = Ui.Style("GlassButton"), Content = new TextBlock { Text = text, FontSize = 12 }, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(6) };
                chip.Click += (_, _) => { LibraryPage.Request = new LibraryRequest(new FileQuery { Discover = key }, title); App.Window?.ShowLibrary(); };
                wrap.Children.Add(chip);
            }
            Chip(found.Title, found.Key, found.Title);
            foreach (var t in found.Tags) Chip("#" + t.Title, t.Key, $"{found.Title}: {t.Title}");
            _slot.Children.Add(wrap);
        }

        if (info.Prompt is { Text.Length: > 0 } prompt) _slot.Children.Add(PromptSection(prompt));

        if (info.Ocr.Length > 0)
        {
            _slot.Children.Add(Header("text", "Text in the picture", "read on this PC"));
            _slot.Children.Add(new TextBlock { Text = info.Ocr.Length > 1200 ? info.Ocr[..1200] + "…" : info.Ocr, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
        }

        // Colours sit right under the tags; a tap searches by that colour, like the Library's colour filter.
        if (info.Colors.Count > 0 || info.Swatches.Count > 0)
        {
            _slot.Children.Add(Header("palette", "Colors", "tap to search"));
            if (info.Colors.Count > 0)
            {
                // At most five clearly different colours: near-identical ones merge into the first of them.
                var picked = new List<string>();
                foreach (var c in info.Colors)
                {
                    var hx = c.StartsWith('#') ? c : "#" + c;
                    var rgb = Ui.Hex(hx).Color;
                    if (picked.All(o => { var q = Ui.Hex(o).Color; return Math.Sqrt(Math.Pow(rgb.R - q.R, 2) + Math.Pow(rgb.G - q.G, 2) + Math.Pow(rgb.B - q.B, 2)) > 70; })) picked.Add(hx);
                    if (picked.Count == 5) break;
                }
                // Equal rounded swatches that never move. Hover is a soft brighten; a tap searches by that colour.
                var strip = new Grid { Height = 40, ColumnSpacing = 6 };
                for (var i = 0; i < picked.Count; i++)
                {
                    strip.ColumnDefinitions.Add(new ColumnDefinition());
                    var hex = picked[i];
                    void Near() { LibraryPage.Request = new LibraryRequest(new FileQuery { Near = hex }, ""); App.Window?.ShowLibrary(); }
                    var cell = new Pressable { Spoken = () => "Find files near the colour " + hex, Press = Near, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Colors.Transparent) };
                    var fill = new Rectangle { Fill = Ui.Hex(hex), RadiusX = 8, RadiusY = 8, Opacity = 0.92, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(150) } };
                    cell.Children.Add(fill);
                    cell.PointerEntered += (_, _) => fill.Opacity = 1;
                    cell.PointerExited += (_, _) => fill.Opacity = 0.92;
                    cell.Tapped += (_, _) => Near();
                    Grid.SetColumn(cell, i); strip.Children.Add(cell);
                }
                _slot.Children.Add(strip);
            }
        }

        if (_item.Kind == "audio") _slot.Children.Add(TranscriptSection());

        _slot.Children.Add(Divider());
        var facts = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        facts.ColumnDefinitions.Add(new ColumnDefinition());
        void Fact(string k, UIElement v) { var r = facts.RowDefinitions.Count; facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); var l = Small(k); l.VerticalAlignment = VerticalAlignment.Center; Grid.SetRow(l, r); Grid.SetRow((FrameworkElement)v, r); Grid.SetColumn((FrameworkElement)v, 1); facts.Children.Add(l); facts.Children.Add(v); }
        var meta = info.Meta;
        if (!string.IsNullOrEmpty(meta?.Source) || !string.IsNullOrEmpty(_item.Source)) Fact("Source", Value(Title(meta?.Source ?? _item.Source!)));
        if (!string.IsNullOrEmpty(meta?.Date)) Fact("Made", Value(meta!.Date!));
        if (!string.IsNullOrEmpty(meta?.Author)) Fact("By", Value(meta!.Author!));
        if (!string.IsNullOrEmpty(meta?.Prompt)) Fact("Prompt", Value(meta!.Prompt!));
        Fact("Folder", Value(info.Folder));
        _slot.Children.Add(facts);

        _slot.Children.Add(Divider());
        _slot.Children.Add(Header("spaces", "Space"));
        _spaceRow = new WrapPanel { Spacing = 6 };
        _slot.Children.Add(_spaceRow);
        DrawSpaces(info);

        _slot.Children.Add(Divider());
        _slot.Children.Add(Header("text", "New name", "applied only when you commit"));
        var name = new TextBox { Text = info.Proposed ?? _item.Name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(name, "New name");
        var go = new Button { Style = Ui.Style("GlassAccentButton"), Width = 32, Height = 32, Padding = new Thickness(0), CornerRadius = new CornerRadius(6), Content = new LineIcon { Kind = "check", Size = 14 } };
        Ui.Tip(go, "Save this as the proposed name");
        async void Save()
        {
            var text = name.Text.Trim();
            if (text.Length == 0 || text == _item.Name) return;
            try { await Api.SetProposedNameAsync(_item.Id, text); Ui.Tip(go, "Saved"); }
            catch (Exception ex) { App.Log("viewer-name", ex, ex.Message); }
        }
        go.Click += (_, _) => Save();
        name.KeyDown += (_, a) => { if (a.Key == Windows.System.VirtualKey.Enter) { Save(); a.Handled = true; } };
        var nameRow = new Grid { ColumnSpacing = 8 };
        nameRow.ColumnDefinitions.Add(new ColumnDefinition()); nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nameRow.Children.Add(name); Grid.SetColumn(go, 1); nameRow.Children.Add(go);
        _slot.Children.Add(nameRow);
    }

    private static (string Name, double Share) NearestSwatch(FileDetails info, string hex)
    {
        var c = Ui.Hex(hex).Color; var best = ("", 0.0); var bd = double.MaxValue;
        foreach (var sw in info.Swatches)
        {
            var o = Ui.Hex(sw.Swatch).Color;
            var d = Math.Pow(c.R - o.R, 2) + Math.Pow(c.G - o.G, 2) + Math.Pow(c.B - o.B, 2);
            if (d < bd) { bd = d; best = (sw.Key, sw.Share); }
        }
        return best;
    }

    private WrapPanel? _spaceRow;

    private void DrawSpaces(FileDetails info)
    {
        if (_spaceRow is null) return;
        _spaceRow.Children.Clear();
        foreach (var p in info.Projects)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new TextBlock { Text = p.Name, FontSize = 12 });
            var x = new LineIcon { Kind = "close", Size = 10, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(x);
            var chip = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Style = Ui.Style("GlassChip"), Content = row, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(5) };
            Ui.Name(chip);
            chip.Click += async (_, _) =>
            {
                try { await Api.RemoveFromProjectAsync(p.Id, [_item.Id]); info.Projects.Remove(p); DrawSpaces(info); }
                catch (Exception ex) { App.Log("viewer-space", ex, ex.Message); }
            };
            _spaceRow.Children.Add(chip);
        }
        var add = Pill("plus", "Add", (_, _) => { });
        var flyout = new MenuFlyout().Inside();
        flyout.Opening += async (_, _) =>
        {
            flyout.Items.Clear();
            try
            {
                foreach (var p in (await Api.GetProjectsAsync(_cts.Token)).Where(p => !p.Smart && info.Projects.All(x => x.Id != p.Id)))
                {
                    var mi = new MenuFlyoutItem { Text = p.Name };
                    mi.Click += async (_, _) =>
                    {
                        try { await Api.AddToProjectAsync(p.Id, [_item.Id]); info.Projects.Add(new ProjectRef { Id = p.Id, Name = p.Name }); DrawSpaces(info); }
                        catch (Exception ex) { App.Log("viewer-space", ex, ex.Message); }
                    };
                    flyout.Items.Add(mi);
                }
                if (flyout.Items.Count == 0) flyout.Items.Add(new MenuFlyoutItem { Text = "No other spaces yet", IsEnabled = false });
            }
            catch (Exception ex) { App.Log("viewer-space", ex, ex.Message); }
        };
        add.Flyout = flyout;
        _spaceRow.Children.Add(add);
    }

    private static string TagText(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString() ?? "",
        JsonValueKind.Array when e.GetArrayLength() > 0 && e[0].ValueKind == JsonValueKind.String => e[0].GetString() ?? "",
        JsonValueKind.Object when e.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String => l.GetString() ?? "",
        JsonValueKind.Object when e.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String => n.GetString() ?? "",
        _ => "",
    };

    private static string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    // ------------------------------------------------------------------ transcript
    /// <summary>The words a generated picture was made from, which its file carries but nothing else shows.</summary>
    private UIElement PromptSection(PromptInfo prompt)
    {
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(Header("sparkle", "Prompt", prompt.Tool));
        var words = new TextBlock { Text = prompt.Text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxLines = 8, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true, Foreground = Ui.Brush("GlassTextSecondaryBrush") };
        box.Children.Add(words);
        if (prompt.Negative.Length > 0)
            box.Children.Add(new TextBlock { Text = "Without: " + prompt.Negative, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true, Foreground = Ui.Brush("GlassTextTertiaryBrush") });
        if (prompt.Facts.Length > 0) box.Children.Add(new TextBlock { Text = prompt.Facts, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush("GlassTextTertiaryBrush") });
        var actions = new WrapPanel { Spacing = 6 };
        Button Act(string text, Action<Button> run)
        {
            var b = new Button { Style = Ui.Style("GlassButton"), Content = new TextBlock { Text = text, FontSize = 12 }, Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(6) };
            b.Click += (_, _) => run(b);
            actions.Children.Add(b);
            return b;
        }
        Act("Copy prompt", b =>
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(prompt.Text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            ((TextBlock)b.Content).Text = "Copied";
        });
        if (prompt.Files > 1)
        {
            var id = _item.Id;
            Act($"{prompt.Files - 1:N0} more with this prompt", _ => { LibraryPage.Request = new LibraryRequest(new FileQuery { Discover = "prompt:" + id }, "Same prompt"); App.Window?.ShowLibrary(); });
        }
        words.IsTextTrimmedChanged += (_, _) => { if (words.IsTextTrimmed && actions.Children.Count < 3) Act("Show all of it", b => { words.MaxLines = 0; actions.Children.Remove(b); }); };
        box.Children.Add(actions);
        return box;
    }

    private UIElement TranscriptSection()
    {
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(Header("text", "Transcript"));
        var body = new StackPanel { Spacing = 8 };
        box.Children.Add(body);
        _ = RefreshTranscriptAsync(body);
        return box;
    }

    private async Task RefreshTranscriptAsync(StackPanel body)
    {
        try
        {
            for (var tries = 0; tries < 400 && !_cts.IsCancellationRequested; tries++)
            {
                var t = await Api.GetTranscriptAsync(_item.Id, _cts.Token);
                body.Children.Clear();
                if (t.Status == "ready" && !string.IsNullOrWhiteSpace(t.Text))
                {
                    body.Children.Add(new TextBlock { Text = t.Text, FontSize = 12, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxHeight = 220 });
                    body.Children.Add(Pill("file", "Copy text", (_, _) => { var d = new DataPackage(); d.SetText(t.Text!); Clipboard.SetContent(d); }));
                    return;
                }
                if (t.Status == "running")
                {
                    body.Children.Add(new TextBlock { Text = "Transcribing on this device…", FontSize = 12, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
                    await Task.Delay(1500, _cts.Token);
                    continue;
                }
                body.Children.Add(new TextBlock { Text = t.Status == "error" ? (t.Error ?? "Transcription failed.") : "Turn speech in this audio into copyable text. The multilingual model downloads once, then runs locally.", FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("GlassTextTertiaryBrush") });
                body.Children.Add(Pill("text", "Transcribe audio", async (_, _) =>
                {
                    try { await Api.StartTranscriptAsync(_item.Id, _cts.Token); await RefreshTranscriptAsync(body); }
                    catch (Exception ex) { App.Log("viewer-transcript", ex, ex.Message); }
                }));
                return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("viewer-transcript", ex, ex.Message); }
    }

    // ------------------------------------------------------------------ moments
    private async Task ToggleMomentsAsync()
    {
        if (_momentsBox is null) return;
        if (_momentsBox.Visibility == Visibility.Visible) { _momentsBox.Visibility = Visibility.Collapsed; return; }
        _momentsBox.Visibility = Visibility.Visible;
        try
        {
            for (var tries = 0; tries < 600 && !_cts.IsCancellationRequested; tries++)
            {
                var s = await Api.GetMomentsAsync(_item.Id, _cts.Token);
                _momentsBox.Children.Clear();
                if (s.Status == "ready")
                {
                    _momentsBox.Children.Add(new TextBlock { Text = $"{s.Segments.Count} searchable moments. Click one to jump there and mark it; Export then saves just that part.", FontSize = 12, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
                    var wrap = new WrapPanel { Spacing = 6 };
                    foreach (var seg in s.Segments)
                    {
                        var b = new Button { Style = Ui.Style("GlassButton"), Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(5), Content = new TextBlock { Text = $"{Clock(seg.Start)}–{Clock(seg.End)}", FontSize = 12 } };
                        double at = seg.Start, until = seg.End; b.Click += (_, _) => { Seek(at); MarkRange(at, until); };
                        wrap.Children.Add(b);
                    }
                    _momentsBox.Children.Add(wrap);
                    return;
                }
                if (s.Status == "running")
                {
                    _momentsBox.Children.Add(new TextBlock { Text = $"Analyzing {s.Done} of {(s.Total > 0 ? s.Total.ToString() : "…")} moments on this device…", FontSize = 12, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
                    await Task.Delay(1500, _cts.Token);
                    continue;
                }
                _momentsBox.Children.Add(new TextBlock { Text = s.Status == "error" ? (s.Error ?? "Analysis failed.") : "This file hasn't been analyzed yet. Analysis runs only when you ask for it.", FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("GlassTextTertiaryBrush") });
                _momentsBox.Children.Add(Pill("rows", "Analyze moments", async (_, _) =>
                {
                    try { await Api.StartMomentsAsync(_item.Id, _cts.Token); _momentsBox.Visibility = Visibility.Collapsed; await ToggleMomentsAsync(); }
                    catch (Exception ex) { App.Log("viewer-moments", ex, ex.Message); }
                }));
                return;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.Log("viewer-moments", ex, ex.Message); }
    }

    // ------------------------------------------------------------------ similar: below the file (default) or in the side panel
    private bool _side;

    /// <summary>Puts the one grid of similar files where Settings says: under the stage, or in the panel's Similar tab.</summary>
    private void SetSimilarPlacement(bool side)
    {
        _side = side;
        if (side)
        {
            MoreBelowHost.Children.Remove(More);
            SimilarScroll.Content = More;
            More.Columns = 2; More.Margin = new Thickness(14, 0, 14, 18);
            MoreSection.Visibility = Visibility.Collapsed;
            TabBar.Visibility = Visibility.Visible;
        }
        else
        {
            SimilarScroll.Content = null;
            if (!MoreBelowHost.Children.Contains(More)) MoreBelowHost.Children.Add(More);
            More.Margin = new Thickness(0);
            MoreSection.Visibility = IsPdf ? Visibility.Collapsed : Visibility.Visible;
            TabBar.Visibility = Visibility.Collapsed;
            FitMoreColumns();
        }
        SetTab(false);
    }

    private void More_SizeChanged(object sender, SizeChangedEventArgs e) { if (!_side) FitMoreColumns(); }

    /// <summary>Equal columns about 230 px wide, so the tiles always fill the row edge to edge.</summary>
    private void FitMoreColumns()
    {
        var w = MoreBelowHost.ActualWidth;
        if (w < 100) return;
        var cols = Math.Max(2, (int)((w + 8) / 238));
        if (More.Columns != cols) { More.Columns = cols; More.InvalidateMeasure(); }
    }

    private async Task LoadSimilarAsync(CancellationToken ct)
    {
        void ResetSimilar()
        {
            // Emptying the row collapses the page and everything under the stage jumps up. Hold the height
            // it had until the replacements are in, then let it find its own again.
            if (More.Children.Count > 0 && MoreBelowHost.ActualHeight > 1) MoreBelowHost.MinHeight = MoreBelowHost.ActualHeight;
            More.Children.Clear();
            _moreSel.Clear(); _moreRing.Clear(); _moreTile.Clear();
            _similar = []; _shown = 0;
        }
        try
        {
            var list = await Api.SimilarAsync(_item.Id, new FileQuery(), 240, stacks: false, ct: ct);
            if (ct.IsCancellationRequested) return;
            ResetSimilar();
            _similar = list.Where(f => f.Id != _item.Id).ToList();
            MoreNote.Text = SideNote.Text = _similar.Count == 0 ? "Nothing similar has been indexed yet." : "Closest first, by what is in them. Click any to follow it.";
            AddMore();
            DispatcherQueue.TryEnqueue(() => MoreBelowHost.MinHeight = 0);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            ResetSimilar();
            MoreBelowHost.MinHeight = 0;
            if (ex is EngineException { Status: 400, Message: "File not indexed yet" })
                MoreNote.Text = SideNote.Text = "Similar files will be available after indexing.";
            else
            {
                App.Log("viewer-similar", ex, ex.Message);
                MoreNote.Text = SideNote.Text = "Couldn't find similar files just now.";
            }
        }
    }

    private void Scroll_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_side && _shown < _similar.Count && Scroll.ScrollableHeight - Scroll.VerticalOffset < 900) AddMore();
    }

    private void Similar_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_side && _shown < _similar.Count && SimilarScroll.ScrollableHeight - SimilarScroll.VerticalOffset < 600) AddMore();
    }

    private void AddMore()
    {
        // whole rows at a time, so the grid never has a ragged end while more is still coming
        var end = Math.Min(_shown + Math.Max(1, More.Columns) * 4, _similar.Count);
        for (var i = _shown; i < end; i++) More.Children.Add(MoreTile(_similar[i]));
        _shown = end;
    }

    private UIElement MoreTile(FileItem f)
    {
        var tile = new Pressable { Spoken = () => f.Name, Press = Follow, Picked = () => _moreSel.Contains(f.Id), Height = _side ? 108 : 150, CornerRadius = new CornerRadius(6), Background = Ui.Brush("GlassFillBrush") };
        DragHelper.Attach(tile, () => f.Path);
        if (f.Kind == "audio")
        {
            tile.Children.Add(new AudioCard { Vm = new TileVm(f, Api) });         // same inline player as the Library
        }
        else if (f.HasThumb)
        {
            tile.Children.Add(new Image { Source = new BitmapImage { DecodePixelWidth = 480, UriSource = TileVm.PreviewUri(f, Api) }, Stretch = Stretch.UniformToFill });
            if (f.Kind == "video")
                tile.Children.Add(new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = new LineIcon { Kind = "play", Size = 13, Foreground = new SolidColorBrush(Colors.White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
        }
        else
        {
            tile.Children.Add(new LineIcon { Kind = "file", Size = 28, Margin = new Thickness(0, 0, 0, 14), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            tile.Children.Add(new TextBlock { Text = f.Name, FontSize = 12, Margin = new Thickness(8, 0, 8, 7), VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush("GlassTextSecondaryBrush") });
        }
        if (f.Kind != "audio")
        {
            tile.PointerEntered += (_, _) => tile.Opacity = 0.85;
            tile.PointerExited += (_, _) => tile.Opacity = 1;
        }
        var ring = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(3), BorderBrush = new SolidColorBrush(Colors.Transparent), IsHitTestVisible = false };
        tile.Children.Add(ring);
        _moreRing[f.Id] = ring; _moreTile[f.Id] = tile; PaintMore(f.Id);
        tile.RightTapped += (_, e) => { e.Handled = true; _ = ShowMoreMenuAsync(f, tile, e.GetPosition(tile)); };
        // Following a similar file replaces what is open: Back always returns to the Library in one step.
        // Once something is picked (or with Ctrl or Shift held) a click picks and unpicks instead.
        tile.Tapped += (_, _) => Follow();
        return tile;

        void Follow()
        {
            if (_moreSel.Count > 0 || Down(Windows.System.VirtualKey.Control) || Down(Windows.System.VirtualKey.Shift)) { ToggleMore(f.Id); return; }
            var list = _similar.ToList();
            var at = list.FindIndex(x => x.Id == f.Id);
            if (at < 0) return;
            _siblings = list; Show(at);
        }
    }

    // ---- picking several of the similar files, and the right-click menu on them ----
    private readonly HashSet<int> _moreSel = [];
    private readonly Dictionary<int, Border> _moreRing = [];
    private readonly Dictionary<int, UIElement> _moreTile = [];
    private List<ProjectEntry>? _projects;

    private void PaintMore(int id)
    {
        if (_moreRing.TryGetValue(id, out var ring))
            ring.BorderBrush = _moreSel.Contains(id) ? Ui.Brush("AccentBrush") : new SolidColorBrush(Colors.Transparent);
    }

    private void ToggleMore(int id) { if (!_moreSel.Remove(id)) _moreSel.Add(id); PaintMore(id); }

    private void SetMoreSelection(IEnumerable<int> ids)
    {
        var old = _moreSel.ToList();
        _moreSel.Clear();
        foreach (var id in ids) _moreSel.Add(id);
        foreach (var id in old.Concat(_moreSel)) PaintMore(id);
    }

    private async Task CopyFilesAsync(List<FileItem> items, bool paths)
    {
        if (items.Count == 0) return;
        try
        {
            var d = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            if (paths) d.SetText(string.Join(Environment.NewLine, items.Select(i => i.Path)));
            else
            {
                var files = new List<IStorageItem>();
                foreach (var i in items.Where(i => File.Exists(i.Path))) files.Add(await StorageFile.GetFileFromPathAsync(i.Path));
                if (files.Count == 0) { await Toast("Those files have moved."); return; }
                d.SetStorageItems(files);
            }
            Clipboard.SetContent(d);
            try { Clipboard.Flush(); } catch (Exception) { }
            await Toast(paths ? (items.Count == 1 ? "Path copied" : $"Copied {items.Count:N0} paths") : (items.Count == 1 ? "Copied. Paste it anywhere." : $"Copied {items.Count:N0} files"));
        }
        catch (Exception ex) { App.Log("viewer-copyfiles", ex, ex.Message); await Toast("Couldn't copy that."); }
    }

    private async Task ShowMoreMenuAsync(FileItem f, FrameworkElement anchor, Windows.Foundation.Point at)
    {
        var many = _moreSel.Contains(f.Id) && _moreSel.Count > 1;
        var picked = many ? _similar.Where(x => _moreSel.Contains(x.Id)).ToList() : [f];
        var ids = picked.Select(x => x.Id).ToList();
        try { _projects ??= await Api.GetProjectsAsync(); } catch (Exception ex) { App.Log("viewer-projects", ex, null); _projects = []; }

        var menu = new MenuFlyout().Inside();
        void Item(string text, string glyph, Action run, string? keys = null)
        {
            var m = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            if (keys is not null) m.KeyboardAcceleratorTextOverride = keys;
            m.Click += (_, _) => run();
            menu.Items.Add(m);
        }
        if (!many)
        {
            Item("Open", "\uE8A7", () => { var list = _similar.ToList(); var i = list.FindIndex(x => x.Id == f.Id); if (i >= 0) { _siblings = list; Show(i); } });
            Item("Show in folder", "\uE838", () =>
            {
                if (!File.Exists(f.Path)) { _ = Toast("That file has moved."); return; }
                Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{f.Path}\"", UseShellExecute = false });
            });
            menu.Items.Add(new MenuFlyoutSeparator());
        }
        Item(_moreSel.Contains(f.Id) ? "Deselect" : "Select", "\uE73A", () => ToggleMore(f.Id));
        Item($"Select all {_similar.Count:N0}", "\uE8B3", () => SetMoreSelection(_similar.Select(x => x.Id)));
        if (_moreSel.Count > 0) Item("Clear selection", "\uE711", () => SetMoreSelection([]));
        menu.Items.Add(new MenuFlyoutSeparator());
        Item(many ? $"Copy {picked.Count:N0} files" : "Copy file", "\uE8C8", () => _ = CopyFilesAsync(picked, false), "Ctrl+C");
        Item(many ? "Copy paths" : "Copy path", "\uE71B", () => _ = CopyFilesAsync(picked, true), "Ctrl+Shift+C");
        menu.Items.Add(new MenuFlyoutSeparator());
        var fav = picked.All(x => x.IsFavourite);
        Item(fav ? "Remove from Favourites" : "Add to Favourites", fav ? "\uE735" : "\uE734", async () =>
        {
            try
            {
                await Api.TagFilesAsync(ids, fav ? null : [TagInfo.Favourite], fav ? [TagInfo.Favourite] : null);
                foreach (var x in picked) { x.Tags.RemoveAll(t => string.Equals(t, TagInfo.Favourite, StringComparison.OrdinalIgnoreCase)); if (!fav) x.Tags.Add(TagInfo.Favourite); }
            }
            catch (Exception ex) { App.Log("viewer-fav", ex, ex.Message); await Toast("Couldn't change that."); }
        });
        if (_projects is { Count: > 0 })
        {
            var sub = new MenuFlyoutSubItem { Text = "Add to space", Icon = new FontIcon { Glyph = "\uE710" } };
            foreach (var p in _projects)
            {
                var pid = p.Id; var name = p.Name;
                var s = new MenuFlyoutItem { Text = name };
                s.Click += async (_, _) =>
                {
                    try { await Api.AddToProjectAsync(pid, ids); }
                    catch (Exception ex) { App.Log("viewer-space", ex, ex.Message); await Toast("Couldn't add that."); }
                };
                sub.Items.Add(s);
            }
            menu.Items.Add(sub);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        Item(many ? $"Delete {picked.Count:N0} items" : "Delete", "\uE74D", async () =>
        {
            if (!await Dialogs.ShowAsync(XamlRoot, $"Delete {picked.Count:N0} item{(picked.Count == 1 ? "" : "s")}?", Dialogs.Text(SequenceInfo.DeleteWarning(picked)), "Delete", "Cancel", enterConfirms: false)) return;
            try
            {
                var went = await Api.DeleteFilesAsync(ids);
                if (LibraryPage.Current is { } library) _ = library.TakeAsync(went);
                foreach (var id in ids)
                {
                    if (_moreTile.Remove(id, out var t)) More.Children.Remove(t);
                    _moreRing.Remove(id); _moreSel.Remove(id);
                }
                _similar.RemoveAll(x => ids.Contains(x.Id));
            }
            catch (Exception ex) { App.Log("viewer-delete", ex, ex.Message); await Toast("Couldn't delete that."); }
        }, "Del");
        menu.Closed += (_, _) => Focus(FocusState.Programmatic);
        menu.ShowAt(anchor, at);
    }

    private void OpenAsResults_Click(object sender, RoutedEventArgs e)
    {
        LibraryPage.Request = new LibraryRequest(new FileQuery(), "", null, _item.Id, _item.Name);
        App.Window?.ShowLibrary();
    }

    private async void MakeCollection_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var ids = new List<int> { _item.Id };
            ids.AddRange(_similar.Take(40).Select(f => f.Id));
            await Api.CreateProjectAsync($"Like {_item.Name}".Length > 60 ? $"Like {_item.Name[..50]}…" : $"Like {_item.Name}", ids);
            MoreNote.Text = "Saved as a new space.";
        }
        catch (Exception ex) { App.Log("viewer-collection", ex, ex.Message); MoreNote.Text = "Couldn't save that space."; }
    }
}

