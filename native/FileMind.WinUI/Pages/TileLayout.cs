using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace FileMind.Pages;

public enum TileMode { Masonry, Rows, Contact, Story }

/// <summary>Lays tiles out as a masonry, justified rows, a contact sheet or a storyboard, and only builds the ones
/// near the screen so thousands of files scroll smoothly.</summary>
public sealed class TileLayout : VirtualizingLayout
{
    private TileMode _mode = TileMode.Masonry;
    private double _target = 260, _gap = 12;
    private Rect[] _rects = [];      // room for more than _count, so adding a page of tiles doesn't throw the whole table away
    private double _width, _height;
    private int _count = -1;
    private bool _dirty = true;
    private HashSet<int> _realized = [], _wanted = [];
    private readonly List<(UIElement Tile, Rect At)> _parts = [];      // what the last measuring built; nothing changes until the next one
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private bool _following;
    private double _maxHeight, _previousY;

    /// <summary>Milliseconds of one frame that may go into tiles nobody sees yet.</summary>
    private const double Spare = 4;
    private long _measuredAt;
    private bool _quick;

    /// <summary>More than this many screens a second is flying by.</summary>
    private const double Fast = 8;

    /// <summary>The tiles themselves. Asking the layout context for one crosses into Windows and back, which adds up over thousands.</summary>
    public IReadOnlyList<TileVm>? Items { get; set; }

    public TileMode Mode { get => _mode; set { if (_mode != value) { _mode = value; _dirty = true; InvalidateMeasure(); } } }
    public double Target { get => _target; set { if (Math.Abs(_target - value) > 0.5) { _target = value; _dirty = true; InvalidateMeasure(); } } }
    public double Gap { get => _gap; set { if (Math.Abs(_gap - value) > 0.5) { _gap = value; _dirty = true; InvalidateMeasure(); } } }

    /// <summary>Look at the size of every tile again.</summary>
    public void Refit() => InvalidateMeasure();

    /// <summary>The tiles that exist right now: on screen or close to it.</summary>
    public IEnumerable<int> Built => _realized;

    protected override void OnItemsChangedCore(VirtualizingLayoutContext context, object source, System.Collections.Specialized.NotifyCollectionChangedEventArgs args)
    {
        // One tile in the place of another: Windows keeps the old control there and leaves it to the layout to let go of it.
        if (args.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Replace)
            for (var i = args.NewStartingIndex; i < args.NewStartingIndex + (args.NewItems?.Count ?? 0); i++)
                if (_realized.Remove(i)) context.RecycleElement(context.GetOrCreateElementAt(i));
        _dirty = true;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(VirtualizingLayoutContext context, Size available)
    {
        var width = double.IsInfinity(available.Width) || available.Width < 50 ? 900 : available.Width;
        var count = context.ItemCount;
        if (_dirty || Math.Abs(width - _width) > 0.5 || count != _count)
        {
            Compute(context, width);
            _dirty = false;
        }

        var view = context.RealizationRect;
        var pad = Math.Clamp(view.Height * 0.18, 120, 320);
        var now = Environment.TickCount64;
        var moved = Math.Abs(view.Y - _previousY);
        var quick = view.Height > 0 && moved > view.Height * .1 && moved / view.Height > Fast * Math.Clamp(now - _measuredAt, 16, 250) / 1000.0;
        if (quick && _quick && now - _measuredAt < 250)      // one jump (back to where you were) is not flying by
        {
            pad = Math.Min(pad, 120); // keep a small lead without building distant rows
        }
        (_quick, _measuredAt) = (quick, now);
        // Bias the existing realization budget towards the direction of travel.
        var bias = Math.Clamp(view.Y - _previousY, -pad * .5, pad * .5);
        _previousY = view.Y;
        // What is on screen is built at once. What lies just outside follows a few tiles at a time, in the moments between two frames.
        var (top, bottom) = (view.Y - pad + bias, view.Y + view.Height + pad + bias);
        var (onTop, onBottom) = (view.Y, view.Y + view.Height);

        // Every layout emits nondecreasing top edges, including shortest-column
        // masonry. Start early enough to include tall tiles crossing the viewport.
        var first = 0;
        var end = _count;
        while (first < end)
        {
            var mid = first + (end - first) / 2;
            if (_rects[mid].Y + _maxHeight < top) first = mid + 1;
            else end = mid;
        }
        _wanted.Clear();
        for (var i = first; i < _count && _rects[i].Y <= bottom; i++)
            if (_rects[i].Bottom >= top) _wanted.Add(i);

        foreach (var i in _realized)
            if (!_wanted.Contains(i) && i < count)
                context.RecycleElement(context.GetOrCreateElementAt(i));
        _parts.Clear();
        var started = Stopwatch.GetTimestamp();
        var later = false;
        foreach (var i in _wanted)
        {
            if (!_realized.Contains(i) && (_rects[i].Bottom < onTop || _rects[i].Y > onBottom) && Stopwatch.GetElapsedTime(started).TotalMilliseconds > Spare)
            {
                later = true;
                _wanted.Remove(i);                        // (removing while going through a HashSet is allowed)
                continue;
            }
            if (Items is { } items && i < items.Count) items[i].Fit(_rects[i].Width, _rects[i].Height);
            var tile = context.GetOrCreateElementAt(i);
            tile.Measure(new Size(_rects[i].Width, _rects[i].Height));
            _parts.Add((tile, _rects[i]));
        }
        (_realized, _wanted) = (_wanted, _realized);
        if (later && !_following) { _following = true; _queue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { _following = false; InvalidateMeasure(); }); }
        return new Size(width, _height);
    }

    protected override Size ArrangeOverride(VirtualizingLayoutContext context, Size final)
    {
        foreach (var (tile, at) in _parts) tile.Arrange(at);
        return final;
    }

    /// <summary>How tall all the tiles are together, and how wide the gallery is.</summary>
    public double Height => _height;
    public double Width => _width;

    /// <summary>Where a tile is, counted from the top of the gallery.</summary>
    public Rect? RectOf(int index) => index >= 0 && index < _count ? _rects[index] : null;

    /// <summary>The tile at this height. (Every layout hands out tiles from the top down.)</summary>
    public int IndexAt(double y)
    {
        int low = 0, high = _count - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (_rects[mid].Y <= y) low = mid; else high = mid - 1;
        }
        return Math.Max(0, low);
    }

    /// <summary>The tiles that touch an area.</summary>
    public IEnumerable<(int Index, Rect Rect)> Near(Rect area)
    {
        for (var i = IndexAt(area.Y - _maxHeight); i < _count && _rects[i].Y <= area.Bottom; i++)
        {
            var r = _rects[i];
            if (r.Bottom >= area.Y && r.X <= area.Right && r.Right >= area.X) yield return (i, r);
        }
    }

    private double AspectOf(VirtualizingLayoutContext context, int i) =>
        Items is { } items && i < items.Count ? items[i].Aspect : context.GetItemAt(i) is TileVm t ? t.Aspect : 1.35;

    private string _dates = "none";
    public string Dates { get => _dates; set { if (_dates != value) { _dates = value; _dirty = true; InvalidateMeasure(); } } }
    public List<(double Top, string Label)> Headers { get; } = [];
    public event Action? HeadersChanged;

    private void Compute(VirtualizingLayoutContext context, double width)
    {
        _maxHeight = 0;
        _width = width;
        _count = context.ItemCount;
        if (_rects.Length < _count) _rects = new Rect[Math.Max(_count, _rects.Length * 2)];
        var gap = _gap;

        var hadHeaders = Headers.Count > 0;
        Headers.Clear();
        DateTime previous = default;
        string? Divider(int i)
        {
            if (_dates == "none" || Items == null || i >= Items.Count) return null;
            var d = Items[i].Item.Modified.Date;
            var day = _dates == "month" ? d.AddDays(1 - d.Day) : d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
            if (day == previous) return null;
            previous = day;
            return _dates == "month" ? day.ToString("MMMM yyyy") : $"Week of {day:d MMM yyyy}";
        }
        switch (_mode)
        {
            case TileMode.Masonry:
            {
                var cn = Math.Max(2, (int)Math.Round((width + gap) / (_target + gap)));
                var w = (width - gap * (cn - 1)) / cn;
                var heights = new double[cn];
                for (var i = 0; i < _count; i++)
                {
                    if (Divider(i) is { } title)
                    {
                        var top = heights.Max();
                        Headers.Add((top, title));
                        Array.Fill(heights, top + 42);
                    }
                    var h = Math.Round(Math.Clamp(w / AspectOf(context, i), w * 0.42, w * 1.9));
                    var c = 0;
                    for (var k = 1; k < cn; k++) if (heights[k] < heights[c]) c = k;
                    _rects[i] = new Rect(c * (w + gap), heights[c], w, h);
                    _maxHeight = Math.Max(_maxHeight, h);
                    heights[c] += h + gap;
                }
                _height = heights.Max();
                break;
            }
            case TileMode.Rows:
            {
                var target = Math.Round(_target * 0.78);
                double y = 0;
                var start = 0;
                double sum = 0;
                for (var i = 0; i < _count; i++)
                {
                    if (Divider(i) is { } title)
                    {
                        if (i > start) y += PlaceRow(context, start, i - 1, y, Math.Min(target, width / sum), gap, false) + gap;
                        Headers.Add((y, title));
                        y += 42;
                        start = i;
                        sum = 0;
                    }
                    sum += Math.Clamp(AspectOf(context, i), 0.55, 2.4);
                    var n = i - start + 1;
                    if (sum * target + gap * (n - 1) >= width)
                    {
                        var h = (width - gap * (n - 1)) / sum;
                        y += PlaceRow(context, start, i, y, h, gap, justify: true) + gap;
                        start = i + 1;
                        sum = 0;
                    }
                }
                if (start < _count)
                {
                    var h = Math.Min(target, sum > 0 ? width / sum : target);
                    y += PlaceRow(context, start, _count - 1, y, h, gap, justify: false) + gap;
                }
                _height = Math.Max(0, y - gap);
                break;
            }
            default:
            {
                var contact = _mode == TileMode.Contact;
                var target = contact ? Math.Min(_target * 0.68, 245) : Math.Min(_target * 1.32, 430);
                var cn = Math.Max(2, (int)Math.Round((width + gap) / (target + gap)));
                var w = (width - gap * (cn - 1)) / cn;
                var h = Math.Round(contact ? w : w * 9 / 16);
                _maxHeight = h;
                double y = 0;
                var col = 0;
                for (var i = 0; i < _count; i++)
                {
                    if (Divider(i) is { } title)
                    {
                        if (col > 0) y += h + gap;
                        col = 0;
                        Headers.Add((y, title));
                        y += 42;
                    }
                    _rects[i] = new Rect(col * (w + gap), y, w, h);
                    if (++col == cn) { col = 0; y += h + gap; }
                }
                _height = Math.Max(0, y + (col > 0 ? h : -gap));
                break;
            }
        }
        if (hadHeaders || Headers.Count > 0) _queue.TryEnqueue(() => HeadersChanged?.Invoke());
    }

    private double PlaceRow(VirtualizingLayoutContext context, int first, int last, double y, double h, double gap, bool justify)
    {
        h = Math.Floor(h);
        _maxHeight = Math.Max(_maxHeight, h);
        double x = 0;
        for (var i = first; i <= last; i++)
        {
            var a = Math.Clamp(AspectOf(context, i), 0.55, 2.4);
            var w = Math.Floor(a * h);
            _rects[i] = new Rect(x, y, w, h);
            x += w + gap;
        }
        return h;
    }
}
