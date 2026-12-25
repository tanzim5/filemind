using System.ComponentModel;
using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FileMind.Pages;

/// <summary>One tile in the grid. The thumbnail is only requested when the tile is actually shown on screen.</summary>
public sealed class TileVm(FileItem item, ApiClient? api) : INotifyPropertyChanged
{
    // UI thread only. Recycling a tile no longer retains its bitmap for the lifetime of the query.
    private static readonly Dictionary<string, (BitmapImage Image, long Cost, LinkedListNode<string> Node)> Cache = [];
    private static readonly LinkedList<string> Recency = new();
    private static long _bytes;

    public static void DropCache()
    {
        Cache.Clear();
        Recency.Clear();
        Brushes.Clear();
        _onDisk = null;
        _bytes = 0;
    }

    // The names of the previews the engine has written. Read once, in the background, instead of asking the disk about
    // every tile while the grid is scrolling. The first tiles don't wait for it.
    private static volatile HashSet<string>? _onDisk;
    private static string? _onDiskFor;

    private static bool PreviewOnDisk(string dir, string file)
    {
        if (_onDiskFor != dir)
        {
            (_onDiskFor, _onDisk) = (dir, null);
            _ = Task.Run(() =>
            {
                try
                {
                    var names = System.IO.Directory.EnumerateFiles(dir).Select(p => System.IO.Path.GetFileName(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (_onDiskFor == dir) _onDisk = names;
                }
                catch (Exception ex) { App.Log("previews", ex, ex.Message); }
            });
        }
        if (_onDisk?.Contains(file) == true) return true;
        // Made since the names were read (a new file), or not there at all.
        if (!System.IO.File.Exists(System.IO.Path.Combine(dir, file))) return false;
        _onDisk?.Add(file);
        return true;
    }
    private bool _checked, _hover, _focused, _anyChecked, _always;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(params string[] names) { foreach (var n in names) PropertyChanged?.Invoke(this, new(n)); }

    public FileItem Item { get; } = item;
    public string Name => Item.Name;
    /// <summary>What a screen reader says for the tile.</summary>
    public string SpokenName => string.Join(", ", new[]
    {
        Name, Item.Kind switch { "image" => "picture", "video" => "video", "audio" => "sound", _ => "document" }, Dates.Day(Item.Mtime),
        IsStack ? $"stack of {Item.Takes!.Count} {TakesWord}" : "", HasMark ? MarkName : "", Item.IsFavourite ? "favourite" : "", Item.Label is { Length: > 0 } label ? label + " label" : "", HasWhy ? WhyText : "",
    }.Where(t => t.Length > 0));
    /// <summary>Why a search found it ("9 minutes ago · Red"), in small print on the tile.</summary>
    public string WhyText => Item.WhyText;
    public bool HasWhy => Item.Why is { Count: > 0 } && Item.Kind != "audio";
    public Thickness NameMargin => HasWhy ? new(12, 0, 12, 26) : new(12, 0, 12, 10);
    public Visibility ScrimVisible => HasWhy ? Visibility.Visible : NameVisible;
    public bool HasThumb => Item.HasThumb;
    public bool IsWord => Item.Ext.Equals(".docx", StringComparison.OrdinalIgnoreCase);

    private string? _excerpt;
    public string DocumentText
    {
        get
        {
            if (!IsWord) return "";
            if (_excerpt == null) { _excerpt = Name; _ = LoadExcerptAsync(); }
            return _excerpt;
        }
    }
    private async Task LoadExcerptAsync()
    {
        try
        {
            var text = await WordPreview.ReadAsync(Item.Path, 900);
            if (text.Length > 0) { _excerpt = text; Raise(nameof(DocumentText)); }
        }
        catch (Exception) { /* Keep the filename for unavailable or protected documents. */ }
    }
    public Visibility ThumbVisible => Item.HasThumb && !IsWord ? Visibility.Visible : Visibility.Collapsed;
    public Visibility GlyphVisible => IsWord || Item.HasThumb || Item.Kind == "audio" ? Visibility.Collapsed : Visibility.Visible;
    public bool IsAudio => Item.Kind == "audio";
    public string IconKind => Item.Kind switch { "audio" => "music", "video" => "video", _ => "file" };
    public Visibility LabelVisible => Item.Label is null ? Visibility.Collapsed : Visibility.Visible;
    private static readonly Dictionary<string, Microsoft.UI.Xaml.Media.SolidColorBrush> Brushes = [];
    private static Microsoft.UI.Xaml.Media.SolidColorBrush HexBrush(string hex)
    {
        if (Brushes.TryGetValue(hex, out var b)) return b;
        try { b = new(Windows.UI.Color.FromArgb(255, Convert.ToByte(hex[1..3], 16), Convert.ToByte(hex[3..5], 16), Convert.ToByte(hex[5..7], 16))); }
        catch (Exception) { b = new(Windows.UI.Color.FromArgb(255, 48, 48, 46)); }
        if (Brushes.Count >= 1024) Brushes.Clear();
        return Brushes[hex] = b;
    }
    public Microsoft.UI.Xaml.Media.Brush LabelBrush => HexBrush(LabelInfo.Hex(Item.Label));
    /// <summary>What fills the tile until its picture arrives: a tiny blurred version of it, or its main colour when there is none yet.</summary>
    public Microsoft.UI.Xaml.Media.Brush Placeholder => Item.Has(TagInfo.Rejected) ? HexBrush("#101012")
        : Item.HasThumb && !_pictureIn && !IsWord ? TinyPictures.Under(Item.Id, Item.ThumbFile, MainColour)! : MainColour;
    private Microsoft.UI.Xaml.Media.Brush MainColour => Item.Dominant is { Length: 7 } d && d[0] == '#' ? HexBrush(d) : (Microsoft.UI.Xaml.Media.Brush)Microsoft.UI.Xaml.Application.Current.Resources["GlassFillBrush"];
    public void SetLabel(string? label) { Item.Label = label; Raise(nameof(LabelVisible), nameof(LabelBrush)); }
    // ---- Kept or rejected in the viewer
    internal static readonly Microsoft.UI.Xaml.Media.SolidColorBrush KeptBrush = new(Windows.UI.Color.FromArgb(255, 0x22, 0xC5, 0x5E)), RejectedBrush = new(Windows.UI.Color.FromArgb(255, 0xEF, 0x44, 0x44));
    public bool HasMark => Item.Has(TagInfo.Kept) || Item.Has(TagInfo.Rejected);
    public string MarkKind => Item.Has(TagInfo.Kept) ? "check" : "close";
    public string MarkName => Item.Has(TagInfo.Kept) ? TagInfo.Kept : TagInfo.Rejected;
    public Microsoft.UI.Xaml.Media.Brush MarkBrush => Item.Has(TagInfo.Kept) ? KeptBrush : RejectedBrush;
    public void MarksChanged() => Raise(nameof(HasMark), nameof(MarkKind), nameof(MarkName), nameof(MarkBrush), nameof(ThumbOpacity), nameof(Placeholder));

    // ---- A stack of takes: this one stands for all of them until it is opened.
    private bool _open, _loose;
    public bool IsStack => Item.Takes is { Count: > 1 };
    /// <summary>The badge comes with the picture: while tiles fly by as plain colours nobody can read it.</summary>
    public bool StackShown => IsStack && (_pictureIn || !ColoursOnly);
    public string StackText => $"{Item.Takes?.Count ?? 0:N0}";
    /// <summary>Frame sequences that belong to one shot are its layers (diffuse, shadow, depth), not takes of a picture.</summary>
    public string TakesWord => Item.Seq is null ? "takes" : "layers";
    public string StackName => Open ? $"Close this stack of {StackText} {TakesWord}" : $"Show all {StackText} {TakesWord}";
    public Thickness StackMargin => new(0, BadgeVisible == Visibility.Visible ? 38 : 10, 10, 0);
    public Microsoft.UI.Xaml.Media.Brush StackBrush => _open ? Accent : Dark;
    /// <summary>Its other takes are shown beside it.</summary>
    public bool Open { get => _open; set { if (_open != value) { _open = value; Raise(nameof(Open), nameof(StackBrush), nameof(StackName), nameof(Together)); } } }
    /// <summary>Shown beside the one on top because that stack is open.</summary>
    public bool Loose { get => _loose; set { if (_loose != value) { _loose = value; Raise(nameof(Loose), nameof(Together)); } } }
    /// <summary>Part of an open stack: a thin line marks what belongs together.</summary>
    public bool Together => _open || _loose;
    public void SetTakes(List<int> takes)
    {
        Item.Takes = takes.Count > 1 ? takes : null;
        if (!IsStack) Open = false;
        Raise(nameof(StackShown), nameof(StackText), nameof(StackName));
    }

    public Visibility BadgeVisible => Item.DurationText.Length > 0 && Item.Kind != "audio" ? Visibility.Visible : Visibility.Collapsed;
    public string Badge => Item.DurationText;

    /// <summary>Width over height, used by the masonry and row layouts.</summary>
    public double Aspect
    {
        get
        {
            if (Item.ThumbWidth is > 0 && Item.ThumbHeight is > 0) return (double)Item.ThumbWidth.Value / Item.ThumbHeight.Value;
            if (Item.Width is > 0 && Item.Height is > 0) return (double)Item.Width.Value / Item.Height.Value;
            return Item.Kind == "audio" ? 1.6 : 1.35;
        }
    }

    public bool Checked { get => _checked; set { if (_checked != value) { _checked = value; Raise(nameof(Checked), nameof(CheckVisible), nameof(CheckBrush), nameof(RingVisibleCheck), nameof(RingVisible)); } } }
    public bool Hover { get => _hover; set { if (_hover != value) { _hover = value; Raise(nameof(CheckVisible), nameof(NameVisible), nameof(ScrimVisible)); } } }
    public bool Focused { get => _focused; set { if (_focused != value) { _focused = value; Raise(nameof(RingVisible)); } } }
    public bool AlwaysName { get => _always; set { if (_always != value) { _always = value; Raise(nameof(NameVisible), nameof(ScrimVisible)); } } }
    public bool AnyChecked { get => _anyChecked; set { if (_anyChecked != value) { _anyChecked = value; Raise(nameof(CheckVisible)); } } }

    public Visibility CheckVisible => _checked || _anyChecked || (_hover && Item.Kind != "audio") ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NameVisible => Item.Kind != "audio" && (_hover || _focused || _always) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RingVisible => _focused || _checked ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RingVisibleCheck => _checked ? Visibility.Visible : Visibility.Collapsed;
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush Accent = new(Windows.UI.Color.FromArgb(255, 217, 119, 87));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush Dark = new(Windows.UI.Color.FromArgb(0x99, 0, 0, 0));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush Clear = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    public Microsoft.UI.Xaml.Media.Brush CheckBrush => _checked ? Accent : Clear;

    /// <summary>Where the engine keeps previews, when that folder is known (set at start-up).</summary>
    public static string? DiskThumbs { get; set; }
    /// <summary>Pixels to decode per tile: roughly the tile's width on this screen.</summary>
    public static int DecodeWidth { get; set; } = 420;

    /// <summary>Where a file's preview is. They sit on this PC already, so it is read directly instead of through the engine.</summary>
    internal static Uri? PreviewUri(FileItem item, ApiClient? api) => PreviewUri(item.Id, item.ThumbFile, api);

    internal static Uri? PreviewUri(int id, string? file, ApiClient? api) =>
        file is { Length: > 0 } f && DiskThumbs is { } dir && PreviewOnDisk(dir, f)
            ? new Uri(System.IO.Path.Combine(dir, f)) : api?.ThumbUri(id);

    /// <summary>While the month ruler is dragged across thousands of files, a tile is the tiny version of its picture and nothing is
    /// read or decoded for it. The sharp ones follow where the drag comes to rest (<see cref="ShowPicture"/>).</summary>
    public static bool ColoursOnly { get; set; }

    private bool _pictureIn;
    /// <summary>0 until the picture is decoded, so it fades in over its own colour instead of popping.</summary>
    public double ThumbOpacity => !_pictureIn ? 0 : Item.Has(TagInfo.Rejected) ? 0.35 : 1;
    public void ShowPicture() { if (!_pictureIn) Raise(nameof(Thumb), nameof(ThumbOpacity), nameof(StackShown)); }

    private BitmapImage FadeIn(BitmapImage image)
    {
        if (image.PixelWidth > 0) { if (!_pictureIn) { _pictureIn = true; Raise(nameof(ThumbOpacity)); } return image; }
        image.ImageOpened += (_, _) => { if (!_pictureIn) { _pictureIn = true; Raise(nameof(ThumbOpacity)); } };
        return image;
    }

    public BitmapImage? Thumb
    {
        get
        {
            if (IsWord || !Item.HasThumb) return null;
            var width = Math.Clamp(DecodeWidth, 100, 480);
            var key = $"{Item.Path}|{Item.Mtime}|{Item.Size}|{width}";
            if (Cache.TryGetValue(key, out var hit))
            {
                Recency.Remove(hit.Node);
                Recency.AddFirst(hit.Node);
                return FadeIn(hit.Image);
            }
            if (ColoursOnly) return null;
            var uri = PreviewUri(Item, api ?? AppRuntime.Current.Api);
            if (uri is null) return null;   // launch snapshot and no preview file on disk: the dominant colour stands in
            var image = new BitmapImage { DecodePixelWidth = width, UriSource = uri };
            var cost = (long)(4 * width * width / Math.Max(0.1, Aspect));
            var budget = Math.Clamp(AppRuntime.Current.Settings.ThumbnailMB, 32, 512) * 1024L * 1024;
            Cache[key] = (image, cost, Recency.AddFirst(key));
            _bytes += cost;
            while (_bytes > budget && Recency.Last is { } last)
            {
                _bytes -= Cache[last.Value].Cost;
                Cache.Remove(last.Value);
                Recency.RemoveLast();
            }
            return FadeIn(image);
        }
    }
}
