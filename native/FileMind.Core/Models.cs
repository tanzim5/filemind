using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileMind.Core;

public sealed class FileItem
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("ext")] public string Ext { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("mtime")] public double Mtime { get; set; }
    [JsonPropertyName("has_thumb")] public bool HasThumb { get; set; }
    [JsonPropertyName("thumb")] public string? ThumbFile { get; set; }
    [JsonPropertyName("width")] public int? Width { get; set; }
    [JsonPropertyName("height")] public int? Height { get; set; }
    [JsonPropertyName("duration")] public double? Duration { get; set; }
    [JsonPropertyName("score")] public double? Score { get; set; }
    [JsonPropertyName("tw")] public int? ThumbWidth { get; set; }
    [JsonPropertyName("th")] public int? ThumbHeight { get; set; }
    [JsonPropertyName("dom")] public string? Dominant { get; set; }
    [JsonPropertyName("src")] public string? Source { get; set; }
    [JsonPropertyName("fps")] public double? Fps { get; set; }
    [JsonPropertyName("codec")] public string? Codec { get; set; }
    [JsonPropertyName("proposed")] public string? Proposed { get; set; }
    [JsonPropertyName("snippet")] public string? Snippet { get; set; }
    /// <summary>In a search: why this file is here ("9 minutes ago", "Red", "In the name").</summary>
    [JsonPropertyName("why")] public List<string>? Why { get; set; }
    [JsonIgnore] public string WhyText => Why is { Count: > 0 } w ? string.Join("  ·  ", w) : "";
    /// <summary>It stands for a stack of takes: all of them, this one first. Null when it is alone.</summary>
    [JsonPropertyName("takes")] public List<int>? Takes { get; set; }
    /// <summary>A sound's waveform, one character (0-9, a-z) for each bar.</summary>
    [JsonPropertyName("wave")] public string? Wave { get; set; }
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = [];
    /// <summary>The Finder-style colour label (red, orange, ...), or null.</summary>
    [JsonPropertyName("label")] public string? Label { get; set; }
    /// <summary>Set when this item is a numbered image sequence (render_0001.png ...) shown as one clip.</summary>
    [JsonPropertyName("seq")] public SequenceInfo? Seq { get; set; }
    public bool Has(string tag) => Tags.Contains(tag, StringComparer.OrdinalIgnoreCase);
    public bool IsFavourite => Tags.Contains(TagInfo.Favourite, StringComparer.OrdinalIgnoreCase);

    public string SizeText => Size switch
    {
        >= 1L << 30 => $"{Size / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{Size / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{Size / 1024.0:0} KB",
        _ => $"{Size} B",
    };

    public string DurationText => Seq is not null ? $"{Seq.Count:N0} frames" : Duration is > 0 and var d
        ? (d >= 3600 ? TimeSpan.FromSeconds(d).ToString(@"h\:mm\:ss") : TimeSpan.FromSeconds(d).ToString(@"m\:ss"))
        : "";

    public string DimensionsText => Width is > 0 && Height is > 0 ? $"{Width} × {Height}" : "";
    public DateTime Modified => DateTimeOffset.FromUnixTimeSeconds((long)Mtime).LocalDateTime;
}

public sealed class FilesPage
{
    /// <summary>How many there are to page through: a stack of takes counts once.</summary>
    [JsonPropertyName("total")] public int Total { get; set; }
    /// <summary>How many files those stand for; null when nothing is stacked.</summary>
    [JsonPropertyName("every")] public int? Every { get; set; }
    [JsonPropertyName("files")] public List<FileItem> Files { get; set; } = [];
}

public sealed class SearchResult
{
    [JsonPropertyName("files")] public List<FileItem> Files { get; set; } = [];
    /// <summary>What the engine understood in the question ("Date: 5 Aug 2026", "Colour: Red", ...).</summary>
    [JsonPropertyName("understood")] public List<UnderstoodChip> Understood { get; set; } = [];
    /// <summary>A first answer from names, dates and colours while the search model is still loading: ask again for the full one.</summary>
    [JsonPropertyName("waiting")] public bool Waiting { get; set; }
}

public sealed class UnderstoodChip
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("value")] public string Value { get; set; } = "";
    /// <summary>A hint that ranks matches higher but never leaves anything out ("Around March"). Older engines do not send it.</summary>
    [JsonPropertyName("soft")] public bool Soft { get; set; }
    /// <summary>Which of the questions it was said in.</summary>
    [JsonPropertyName("q")] public int Question { get; set; }
    public override string ToString() => Key == "text" ? $"“{Value}”" : $"{Label}: {Value}";
}

/// <summary>A question read by the engine: exact filters plus the words left for the meaning search.</summary>
public sealed class Understood
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("without")] public string? Without { get; set; }
    /// <summary>Said to File Mind instead of about a file: "clear" (start over), "back" (scratch that), "done" (that's it) or "space" (put them in a space).</summary>
    [JsonPropertyName("command")] public string? Command { get; set; }
    /// <summary>With the command "space" (put them in a space called Farm): its name.</summary>
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("filters")] public Dictionary<string, JsonElement> Filters { get; set; } = [];
    [JsonPropertyName("kinds")] public List<string> Kinds { get; set; } = [];
    [JsonPropertyName("color")] public string? Color { get; set; }
    [JsonPropertyName("source")] public string? Source { get; set; }
    [JsonPropertyName("favourite")] public bool Favourite { get; set; }
    [JsonPropertyName("chips")] public List<UnderstoodChip> Chips { get; set; } = [];
    /// <summary>Soft hints (after, before, color, place): they rank higher and never exclude. Older engines do not send them.</summary>
    [JsonPropertyName("soft")] public Dictionary<string, JsonElement>? Soft { get; set; }
    public string Summary => string.Join("  ·  ", Chips);
}

public sealed class FolderGroup
{
    [JsonPropertyName("latest")] public double Latest { get; set; }
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("files")] public int Files { get; set; }
    [JsonPropertyName("covers")] public int[] Covers { get; set; } = [];
    /// <summary>The preview files of the covers, so they can be read from the disk.</summary>
    [JsonPropertyName("thumbs")] public string?[] Thumbs { get; set; } = [];
    /// <summary>On how many days it was worked in, how much of that was lately, and whether that makes it one of the folders in use now.</summary>
    [JsonPropertyName("days")] public int Days { get; set; }
    [JsonPropertyName("lately")] public double Lately { get; set; }
    [JsonPropertyName("now")] public bool Now { get; set; }
    /// <summary>When a file in it was last opened (Unix seconds), or 0.</summary>
    [JsonPropertyName("opened")] public double Opened { get; set; }
    /// <summary>It only holds what came with a program: plug-ins, a downloaded code project, a cache.</summary>
    [JsonPropertyName("program")] public bool Program { get; set; }
}

/// <summary>Folders kept out of the library, folders inside those that stay in, and folders that look like a program's own.</summary>
public sealed class LeftOut
{
    [JsonPropertyName("out")] public List<LeftOutFolder> Out { get; set; } = [];
    [JsonPropertyName("kept")] public List<string> Kept { get; set; } = [];
    [JsonPropertyName("suggested")] public List<LeftOutFolder> Suggested { get; set; } = [];
}

public sealed class LeftOutFolder
{
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("files")] public int Files { get; set; }
    [JsonPropertyName("why")] public string Why { get; set; } = "";
}

public sealed class RootFolder
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("files")] public int Files { get; set; }
    [JsonPropertyName("indexed")] public int Indexed { get; set; }
    [JsonPropertyName("errors")] public int Errors { get; set; }
}

/// <summary>What is known about an image sequence: its frame range, how many are missing and how fast it plays.</summary>
public sealed class SequenceInfo
{
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("first")] public int First { get; set; }
    [JsonPropertyName("last")] public int Last { get; set; }
    [JsonPropertyName("missing")] public int Missing { get; set; }
    [JsonPropertyName("pattern")] public string Pattern { get; set; } = "";
    [JsonPropertyName("fps")] public double Fps { get; set; } = 24;
    [JsonPropertyName("dir")] public string Dir { get; set; } = "";
    [JsonPropertyName("missing_frames")] public int[] MissingFrames { get; set; } = [];
    public int Span => Last - First + 1;
    public string Summary => $"{Pattern} · frames {First}–{Last}" + (Missing > 0 ? $" ({Missing:N0} missing)" : "")
        + (MissingFrames.Length == 0 ? "" : $" · Missing frames {string.Join(", ", MissingFrames)}" + (Missing > MissingFrames.Length ? "…" : ""));

    public static string DeleteWarning(IEnumerable<FileItem> items)
    {
        var sequences = items.Where(x => x.Seq != null).ToList();
        if (sequences.Count == 0) return "The selected files will go to the Recycle Bin.";
        var frames = sequences.Sum(x => (long)x.Seq!.Count);
        return $"This sends every original frame of the selected sequences to the Recycle Bin ({frames:N0} frames across {sequences.Count:N0} sequences), along with any other selected files.";
    }
}

/// <summary>The seven colour labels, as macOS has them.</summary>
public sealed class LabelInfo
{
    public static readonly (string Name, string Title, string Hex)[] All =
    [
        ("red", "Red", "#EF4444"), ("orange", "Orange", "#F97316"), ("yellow", "Yellow", "#EAB308"), ("green", "Green", "#22C55E"),
        ("blue", "Blue", "#3B82F6"), ("purple", "Purple", "#A855F7"), ("grey", "Grey", "#9CA3AF"),
    ];
    public static string Hex(string? name) => All.FirstOrDefault(l => l.Name == name).Hex ?? "#9CA3AF";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("count")] public int Count { get; set; }
}

public sealed class LabelList
{
    [JsonPropertyName("labels")] public List<LabelInfo> Labels { get; set; } = [];
}

/// <summary>A tag (Finder-style, with a colour) and how many files carry it. "Favourites" is the built-in one.</summary>
public sealed class TagInfo
{
    public const string Favourite = "Favourites";
    /// <summary>The two marks of going through takes one by one in the viewer.</summary>
    public const string Kept = "Kept", Rejected = "Rejected";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("color")] public string Color { get; set; } = "#8B5CF6";
    [JsonPropertyName("count")] public int Count { get; set; }
}

public sealed class TagList
{
    [JsonPropertyName("tags")] public List<TagInfo> Tags { get; set; } = [];
}

/// <summary>One Refine option and how many files on screen it keeps.</summary>
public sealed class Facet
{
    [JsonPropertyName("group")] public string Group { get; set; } = "";
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("hint")] public string Hint { get; set; } = "";
    [JsonPropertyName("count")] public int Count { get; set; }
}

public sealed class FacetResult
{
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("facets")] public List<Facet> Facets { get; set; } = [];
}

/// <summary>The on-device voice model (Whisper): whether it is downloaded, and download progress.</summary>
public sealed class VoiceModelState
{
    [JsonPropertyName("ready")] public bool Ready { get; set; }
    [JsonPropertyName("final_ready")] public bool FinalReady { get; set; }
    [JsonPropertyName("running")] public bool Running { get; set; }
    [JsonPropertyName("done")] public long Done { get; set; }
    [JsonPropertyName("total")] public long Total { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = "";
}

public sealed class IndexState
{
    [JsonPropertyName("removed")] public long Removed { get; set; }
    [JsonPropertyName("running")] public bool Running { get; set; }
    [JsonPropertyName("phase")] public string Phase { get; set; } = "idle";
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("done")] public int Done { get; set; }
    [JsonPropertyName("errors")] public int Errors { get; set; }
    [JsonPropertyName("current")] public string Current { get; set; } = "";
    [JsonPropertyName("message")] public string Message { get; set; } = "";
    [JsonPropertyName("device")] public string Device { get; set; } = "";
    /// <summary>Seconds per file and seconds left, estimated by the engine while it reads files.</summary>
    [JsonPropertyName("rate")] public double Rate { get; set; }
    [JsonPropertyName("eta")] public int Eta { get; set; }
}

/// <summary>What the engine forgot because it is gone from the disk. Busy means it is reading files and didn't look: ask again.</summary>
/// <summary>What was done to files and can be taken back, or what has just been taken back.</summary>
public sealed class UndoStep
{
    [JsonPropertyName("id")] public int Id { get; set; }
    /// <summary>"Moved 3 files to the Recycle Bin".</summary>
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    /// <summary>How many files came back, of how many.</summary>
    [JsonPropertyName("done")] public int Done { get; set; }
    [JsonPropertyName("of")] public int Of { get; set; }
    /// <summary>Only labels or tags changed: no file came or went.</summary>
    [JsonPropertyName("marks")] public bool Marks { get; set; }
    [JsonPropertyName("ids")] public List<int> Ids { get; set; } = [];

    /// <summary>What to say once it has been taken back.</summary>
    [JsonIgnore] public string Outcome => Done >= Of ? $"Undone: {Text}" : Done > 0 ? $"Undone for {Done:N0} of {Of:N0}: {Text}" : $"Couldn't undo: {Text}";
}

public sealed class Reconciled
{
    [JsonPropertyName("busy")] public bool Busy { get; set; }
    [JsonPropertyName("removed")] public int Removed { get; set; }
    [JsonPropertyName("ids")] public List<int> Ids { get; set; } = [];
    /// <summary>The engine's count of removals before and after this one: the number <see cref="IndexState.Removed"/> carries.</summary>
    [JsonPropertyName("since")] public long Since { get; set; }
    [JsonPropertyName("epoch")] public long Epoch { get; set; }
}

public sealed class PreparedMedia
{
    [JsonPropertyName("path")] public string? Path { get; set; }
}

public sealed class ModelStatus
{
    [JsonPropertyName("ready")] public bool Ready { get; set; }
    [JsonPropertyName("gpu")] public bool Gpu { get; set; }
    [JsonPropertyName("device")] public string? Device { get; set; }
    /// <summary>"cuda" or "cpu": which PyTorch this engine downloads/uses, and why it chose it.</summary>
    [JsonPropertyName("accel")] public string? Accel { get; set; }
    [JsonPropertyName("accel_reason")] public string? AccelReason { get; set; }
    [JsonPropertyName("runtime_bytes")] public long RuntimeBytes { get; set; }
    [JsonPropertyName("running")] public bool Running { get; set; }
    [JsonPropertyName("done")] public long Done { get; set; }
    [JsonPropertyName("total")] public long Total { get; set; }
    [JsonPropertyName("file")] public string File { get; set; } = "";
    [JsonPropertyName("stage")] public string Stage { get; set; } = "";
    [JsonPropertyName("error")] public string? Error { get; set; }
}

public sealed class LibraryStats
{
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("kinds")] public Dictionary<string, int> Kinds { get; set; } = new();
    /// <summary>Files the hide rules keep away, and whether they are being shown for now.</summary>
    [JsonPropertyName("hidden")] public int Hidden { get; set; }
    [JsonPropertyName("show_hidden")] public bool ShowHidden { get; set; }
}
