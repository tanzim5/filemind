using System.Globalization;
using System.Text.RegularExpressions;

namespace FileMind.Core;

/// <summary>Every way the library can be narrowed, mirroring what the engine's /api/files and /api/search accept.</summary>
public sealed class FileQuery
{
    public string Kind { get; set; } = "all";

    /// <summary>Set by the app from its settings: the plain All page leaves out text, PDFs and sounds.</summary>
    public static bool DefaultMediaOnly { get; set; } = true;
    /// <summary>Lists and searches show takes of one picture as one (a setting).</summary>
    public static bool Stacks { get; set; } = true;
    private bool Stacked => Stacks && Tag != TagInfo.Rejected;       // what is about to go is looked at one by one

    /// <summary>True on the plain All page (no type, folder, tag, space or other scope), where only pictures and videos are shown.</summary>
    public bool MediaOnlyActive => DefaultMediaOnly && Kind == "all" && Root is null && DirectoryPath is null && Project is null && !Unassigned && Color is null
        && Near is null && Source is null && Discover is null && Extension is null && Pattern is null && Tag is null && Label is null;
    public string? DirectoryPath { get; set; }
    public int? Root { get; set; }
    public int? Project { get; set; }
    public bool Unassigned { get; set; }
    public string? Color { get; set; }
    public string? Near { get; set; }
    public string? Source { get; set; }
    public string? Discover { get; set; }
    public string? Extension { get; set; }
    public string? Pattern { get; set; }
    public string? Tag { get; set; }
    /// <summary>Colour labels to show, comma separated ("red,blue").</summary>
    public string? Label { get; set; }
    public string Sort { get; set; } = "mtime";

    public double? After { get; set; }
    public double? Before { get; set; }
    public long? MinSize { get; set; }
    public long? MaxSize { get; set; }
    public int? MinWidth { get; set; }
    public int? MinHeight { get; set; }
    public long? MinPixels { get; set; }
    public double? MinDuration { get; set; }
    public double? MaxDuration { get; set; }
    public double? MinFps { get; set; }
    public string? Aspect { get; set; }
    public string? Codec { get; set; }

    /// <summary>Soft hints from the question (after, before, color, place) sent along with a text search: they rank files higher, never exclude.
    /// Always replaced, never edited in place, because <see cref="Clone"/> shares it.</summary>
    public Dictionary<string, object>? Soft { get; set; }
    /// <summary>What the soft hints are called on screen ("Around March").</summary>
    public List<string> SoftChips { get; set; } = [];

    /// <summary>Things the engine read in a question that the person took back ("color|the red car from last week"). Always replaced, never edited in place.</summary>
    public IReadOnlyList<string> TakenBack { get; private set; } = [];

    /// <summary>Forgets one clue of a question and keeps the rest of it.</summary>
    public void TakeBack(UnderstoodChip clue, string question) => TakenBack = [.. TakenBack, $"{clue.Key}|{question}"];

    /// <summary>Drops what was taken back from questions that are no longer asked.</summary>
    public void KeepTakenBack(IEnumerable<string> questions)
    {
        if (TakenBack.Count == 0) return;
        var asked = questions.ToHashSet();
        TakenBack = TakenBack.Where(t => asked.Contains(t[(t.IndexOf('|') + 1)..])).ToList();
    }

    public FileQuery Clone() => (FileQuery)MemberwiseClone();

    /// <summary>The person's clock and date order, so "yesterday" and "5/8" mean what they mean to them.</summary>
    public static Dictionary<string, object> Clock() => new()
    {
        ["now"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
        ["utc_offset_min"] = (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes,
        ["day_first"] = !CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern.TrimStart('\'', ' ').StartsWith("M", StringComparison.OrdinalIgnoreCase),
    };

    public static Dictionary<string, object> AskContext(string text)
    {
        var d = Clock(); d["text"] = text; return d;
    }

    /// <summary>Copies what the engine understood into this query (filters, type, colour, source, favourites) and returns the words that are left to search for.</summary>
    public string Apply(Understood u)
    {
        double? D(string k) => u.Filters.TryGetValue(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble() : null;
        if (D("after") is { } a) After = a;
        if (D("before") is { } b) Before = b;
        if (D("min_size") is { } s1) MinSize = (long)s1;
        if (D("max_size") is { } s2) MaxSize = (long)s2;
        if (D("min_pixels") is { } px) MinPixels = (long)px;
        if (D("min_duration") is { } d1) MinDuration = d1;
        if (D("max_duration") is { } d2) MaxDuration = d2;
        if (D("min_fps") is { } fps) MinFps = fps;
        if (u.Filters.TryGetValue("aspect", out var asp) && asp.ValueKind == System.Text.Json.JsonValueKind.String) Aspect = asp.GetString();
        if (u.Filters.TryGetValue("codec", out var cod) && cod.ValueKind == System.Text.Json.JsonValueKind.String) Codec = cod.GetString();
        if (u.Kinds.Count == 1) Kind = u.Kinds[0];
        if (u.Color is not null) Color = u.Color;
        if (u.Source is not null) Source = u.Source;
        if (u.Favourite) Tag = "Favourites";
        ApplySoft(u);
        return u.Text;
    }

    /// <summary>With words to search, the soft hints ride along and show as quiet chips. With no words nothing ranks, so a vague date or colour becomes a plain filter, as the engine does.</summary>
    private void ApplySoft(Understood u)
    {
        if (u.Soft is not { Count: > 0 } soft) return;
        double? D(string k) => soft.TryGetValue(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble() : null;
        string? S(string k) => soft.TryGetValue(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        if (u.Text.Length == 0)
        {
            if (After is null && Before is null && D("after") is { } a && D("before") is { } b) { After = a; Before = b; }
            if (Color is null && S("color") is { Length: > 0 } c) Color = c;
            return;
        }
        var hint = new Dictionary<string, object>(Soft ?? []);
        if (After is null && Before is null && D("after") is { } a2 && D("before") is { } b2) { hint["after"] = a2; hint["before"] = b2; }
        if (Color is null && S("color") is { Length: > 0 } c2) hint["color"] = c2;
        if (S("place") is { Length: > 0 } pl) hint["place"] = pl;
        if (hint.Count == 0) return;
        Soft = hint;
        var chips = new List<string>(SoftChips);
        foreach (var ch in u.Chips.Where(x => x.Soft && hint.ContainsKey(x.Key == "date" ? "after" : x.Key)))
            chips.Add(ch.Key == "date" ? ch.Value : $"{ch.Value} preferred");
        SoftChips = chips;
    }

    public void ClearSoft() { Soft = null; SoftChips = []; }

    public string? InvalidRange => After >= Before ? "Choose an end date on or after the start date."
        : MinSize > MaxSize ? "Maximum size must be at least the minimum size."
        : MinDuration > MaxDuration ? "Maximum duration must be at least the minimum duration."
        : null;

    public bool HasDetailFilters => DetailFilters().Count > 0;

    /// <summary>The detail filters under the engine's own names; shared by browsing and searching.</summary>
    public Dictionary<string, object> DetailFilters()
    {
        var d = new Dictionary<string, object>();
        void Add(string k, object? v) { if (v is not null && (v is not string s || s.Length > 0)) d[k] = v; }
        Add("after", After); Add("before", Before); Add("min_size", MinSize); Add("max_size", MaxSize);
        Add("min_width", MinWidth); Add("min_height", MinHeight); Add("min_pixels", MinPixels);
        Add("min_duration", MinDuration); Add("max_duration", MaxDuration); Add("min_fps", MinFps);
        Add("aspect", Aspect); Add("codec", Codec);
        return d;
    }

    public void ClearDetailFilters()
    {
        After = Before = null; MinSize = MaxSize = null; MinWidth = MinHeight = null; MinPixels = null;
        MinDuration = MaxDuration = null; MinFps = null; Aspect = Codec = null;
    }

    /// <summary>True when something other than the plain sort narrows the library.</summary>
    public bool IsNarrowed => Kind != "all" || Root is not null || DirectoryPath is not null || Project is not null || Unassigned
        || Color is not null || Near is not null || Source is not null || Discover is not null || Extension is not null || Pattern is not null || Tag is not null || Label is not null || HasDetailFilters;

    /// <summary>Every word has to appear somewhere in the file's path. Used by quick search for an answer
    /// that needs no model, so results are on screen while the meaning search is still running.</summary>
    public string? NameContains { get; set; }

    public string ToQueryString(int limit, int offset)
    {
        var parts = new List<string> { $"sort={Uri.EscapeDataString(Sort)}", $"limit={limit}", $"offset={offset}" };
        void Add(string k, object? v)
        {
            if (v is null) return;
            var text = v is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : v.ToString();
            if (!string.IsNullOrEmpty(text)) parts.Add($"{k}={Uri.EscapeDataString(text)}");
        }
        if (Kind != "all") Add("kind", Kind);
        if (MediaOnlyActive) Add("media", "true");
        if (Stacked) Add("stacks", "true");
        Add("directory", DirectoryPath); Add("root", Root); Add("project", Project);
        if (Unassigned) Add("unassigned", "true");
        Add("extension", Extension);
        Add("color", Color); Add("near", Near); Add("source", Source); Add("discover", Discover); Add("pattern", Pattern); Add("tag", Tag); Add("label", Label);
        Add("name", NameContains);
        foreach (var (k, v) in DetailFilters()) Add(k, v);
        return string.Join('&', parts);
    }

    /// <summary>The same filters as a search body, so semantic results stay inside them.</summary>
    public Dictionary<string, object?> ToSearchBody(IEnumerable<string> queries, int limit, int offset)
    {
        var body = new Dictionary<string, object?> { ["qs"] = queries.ToArray(), ["limit"] = limit, ["offset"] = offset };
        foreach (var (k, v) in Clock()) body[k] = v;
        if (Kind != "all") body["kinds"] = new[] { Kind };
        body["contextual"] = true;
        if (Stacked) body["stacks"] = true;
        if (Extension is not null) body["extension"] = Extension;
        if (Pattern is not null) body["pattern"] = Pattern;
        if (DirectoryPath is not null) body["directory"] = DirectoryPath;
        if (Root is not null) body["root"] = Root;
        if (Project is not null) body["project"] = Project;
        if (Color is not null) body["color"] = Color;
        if (Source is not null) body["source"] = Source;
        if (Discover is not null) body["discover"] = Discover;
        if (Tag is not null) body["tag"] = Tag;
        if (Label is not null) body["label"] = Label;
        var f = DetailFilters();
        if (f.Count > 0) body["filters"] = f;
        if (Soft is { Count: > 0 }) body["soft"] = Soft;
        if (TakenBack.Count > 0) body["ignore"] = TakenBack;
        return body;
    }
}
