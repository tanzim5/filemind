using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileMind.Core;

public sealed class ColorSwatch
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("swatch")] public string Swatch { get; set; } = "#888888";
    [JsonPropertyName("count")] public int Count { get; set; }
}

public sealed class SourceEntry
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("color")] public string Color { get; set; } = "#888888";
    [JsonPropertyName("count")] public int Count { get; set; }
}

public sealed class SourcesResponse
{
    [JsonPropertyName("sources")] public List<SourceEntry> Sources { get; set; } = [];
}

public sealed class MoodEntry
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    [JsonPropertyName("query")] public string Query { get; set; } = "";
}

public sealed class CoverRef
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    /// <summary>The preview's file, so it can be read from the disk instead of asked for.</summary>
    [JsonPropertyName("thumb")] public string? ThumbFile { get; set; }
}

/// <summary>Tags written into the pictures themselves (from /api/tags/in-files): switched on or not, and how far that is.</summary>
public sealed class TagsInFiles
{
    [JsonPropertyName("on")] public bool On { get; set; }
    [JsonPropertyName("written")] public int Written { get; set; }
    [JsonPropertyName("skipped")] public int Skipped { get; set; }
    [JsonPropertyName("waiting")] public int Waiting { get; set; }
}

public sealed class ProjectEntry
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("smart")] public bool Smart { get; set; }
    /// <summary>The pictures of someone (the People row in Discover).</summary>
    [JsonPropertyName("person")] public bool Person { get; set; }
    [JsonPropertyName("cover")] public List<CoverRef> Cover { get; set; } = [];
}

/// <summary>One group the engine proposes for a new space (from /api/cluster): a name, how many files and a few to show.</summary>
public sealed class ClusterProposal
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("file_ids")] public List<int> FileIds { get; set; } = [];
    [JsonPropertyName("sample")] public List<FileItem> Sample { get; set; } = [];
}

public sealed class ClusterResponse
{
    [JsonPropertyName("clusters")] public List<ClusterProposal> Clusters { get; set; } = [];
    [JsonPropertyName("leftover")] public int Leftover { get; set; }
}

public sealed class DiscoverGroup
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("detail")] public string Detail { get; set; } = "";
    [JsonPropertyName("icon")] public string Icon { get; set; } = "";
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("sample")] public List<CoverRef> Sample { get; set; } = [];
    /// <summary>For a found project: when it was last worked on (Unix seconds), its tags, and whether the user hid it.</summary>
    [JsonPropertyName("last")] public double Last { get; set; }
    /// <summary>On how many days it was worked on, and whether it still is.</summary>
    [JsonPropertyName("days")] public int Days { get; set; }
    [JsonPropertyName("now")] public bool Now { get; set; }
    [JsonPropertyName("tags")] public List<GroupTag> Tags { get; set; } = [];
    [JsonPropertyName("hidden")] public bool Hidden { get; set; }

    public bool IsProject => Key.StartsWith("project:", StringComparison.Ordinal);
}

/// <summary>A word that marks part of a found project. Its key opens those files in the Library.</summary>
public sealed class GroupTag
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("count")] public int Count { get; set; }
}

/// <summary>The found project a file is in, and the tags it has there.</summary>
public sealed class FoundProject
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("tags")] public List<GroupTag> Tags { get; set; } = [];
}

/// <summary>What the gallery keeps out of sight, and how much that is.</summary>
public sealed class HideRules
{
    [JsonPropertyName("min_side")] public int MinSide { get; set; }
    [JsonPropertyName("min_side_mode")] public string MinSideMode { get; set; } = "short";
    [JsonPropertyName("windows_recent")] public bool WindowsRecent { get; set; } = true;
    [JsonPropertyName("textures")] public bool Textures { get; set; }
    [JsonPropertyName("types")] public List<string> Types { get; set; } = [];
    [JsonPropertyName("texture_count")] public int TextureCount { get; set; }
    [JsonPropertyName("hidden")] public int Hidden { get; set; }
    [JsonPropertyName("all_types")] public List<FileTypeCount> AllTypes { get; set; } = [];
}

public sealed class FileTypeCount
{
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("count")] public int Count { get; set; }
}

public sealed class DiscoverResponse
{
    [JsonPropertyName("groups")] public List<DiscoverGroup> Groups { get; set; } = [];
    [JsonPropertyName("building")] public bool Building { get; set; }
}

public sealed class DupPick
{
    [JsonPropertyName("best")] public int Best { get; set; }
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
}

public sealed class DuplicatesResponse
{
    [JsonPropertyName("exact")] public List<List<FileItem>> Exact { get; set; } = [];
    [JsonPropertyName("visual")] public List<List<FileItem>> Visual { get; set; } = [];
    /// <summary>For each group above (same order): which file to keep and why.</summary>
    [JsonPropertyName("exact_info")] public List<DupPick> ExactInfo { get; set; } = [];
    [JsonPropertyName("visual_info")] public List<DupPick> VisualInfo { get; set; } = [];
    [JsonPropertyName("total_exact")] public int TotalExact { get; set; }
    [JsonPropertyName("total_visual")] public int TotalVisual { get; set; }
    /// <summary>True when the library changed since this scan was made.</summary>
    [JsonPropertyName("stale")] public bool Stale { get; set; }
    /// <summary>When the scan was made (Unix seconds).</summary>
    [JsonPropertyName("scanned")] public double Scanned { get; set; }
    /// <summary>What all the extra exact copies take up together.</summary>
    [JsonPropertyName("waste")] public long Waste { get; set; }
}

public sealed class ProjectRef
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
}

/// <summary>Everything the engine knows about one file: palette, the spaces it belongs to, where it lives.</summary>
public sealed class FileDetails
{
    [JsonPropertyName("colors")] public List<string> Colors { get; set; } = [];
    [JsonPropertyName("projects")] public List<ProjectRef> Projects { get; set; } = [];
    [JsonPropertyName("found_projects")] public List<FoundProject> FoundProjects { get; set; } = [];
    [JsonPropertyName("folder")] public string Folder { get; set; } = "";
    [JsonPropertyName("tags")] public List<JsonElement> Tags { get; set; } = [];
    [JsonPropertyName("dimensions")] public List<int>? Dimensions { get; set; }
    [JsonPropertyName("proposed")] public string? Proposed { get; set; }
    [JsonPropertyName("meta")] public FileMeta? Meta { get; set; }
    [JsonPropertyName("swatches")] public List<SwatchShare> Swatches { get; set; } = [];
    /// <summary>Text found inside the picture by OCR (empty when none or not read yet).</summary>
    [JsonPropertyName("ocr")] public string Ocr { get; set; } = "";
    /// <summary>The words the picture was generated from, when its file says so.</summary>
    [JsonPropertyName("prompt")] public PromptInfo? Prompt { get; set; }
}

public sealed class PromptInfo
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("negative")] public string Negative { get; set; } = "";
    [JsonPropertyName("model")] public string Model { get; set; } = "";
    [JsonPropertyName("seed")] public string Seed { get; set; } = "";
    [JsonPropertyName("tool")] public string Tool { get; set; } = "";
    /// <summary>How many files were made from this prompt or a small change of it, this one included.</summary>
    [JsonPropertyName("files")] public int Files { get; set; }
    [JsonIgnore] public string Facts => string.Join("  ·  ", new[] { Model, Seed.Length > 0 ? "Seed " + Seed : "" }.Where(x => x.Length > 0));
}

public sealed class OcrPending
{
    [JsonPropertyName("files")] public List<OcrFile> Files { get; set; } = [];
}

public sealed class OcrFile
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("path")] public string Path { get; set; } = "";
}

public sealed class FileMeta
{
    [JsonPropertyName("source")] public string? Source { get; set; }
    [JsonPropertyName("prompt")] public string? Prompt { get; set; }
    [JsonPropertyName("date")] public string? Date { get; set; }
    [JsonPropertyName("author")] public string? Author { get; set; }
}

public sealed class SwatchShare
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("share")] public double Share { get; set; }
    [JsonPropertyName("swatch")] public string Swatch { get; set; } = "#888888";
}

public sealed class WaveData
{
    [JsonPropertyName("peaks")] public List<double> Peaks { get; set; } = [];
    [JsonPropertyName("duration")] public double Duration { get; set; }
}

/// <summary>A moment inside a video or sound that matches a search: which file, from when to when, and how well.</summary>
public sealed record WorkGroup(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("folder")] string Folder,
    [property: JsonPropertyName("ids")] int[] Ids);

public sealed record IndexOptions(
    [property: JsonPropertyName("exclude")] string Exclude,
    [property: JsonPropertyName("yield")] bool Yield);

public sealed class MomentHit
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("file_id")] public int FileId { get; set; }
    [JsonPropertyName("start")] public double Start { get; set; }
    [JsonPropertyName("end")] public double End { get; set; }
    [JsonPropertyName("score")] public double Score { get; set; }
    [JsonPropertyName("file")] public FileItem File { get; set; } = new();
    public string TimeText => $"{TimeSpan.FromSeconds(Start):m\\:ss}–{TimeSpan.FromSeconds(End):m\\:ss}";
}

public sealed class MomentHits
{
    [JsonPropertyName("moments")] public List<MomentHit> Moments { get; set; } = [];
}

/// <summary>Progress of the background analysis of videos for moment search.</summary>
public sealed class MomentQueue
{
    [JsonPropertyName("pending")] public int Pending { get; set; }
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("done")] public int Done { get; set; }
    [JsonPropertyName("current")] public string? Current { get; set; }
    [JsonPropertyName("running")] public bool Running { get; set; }
}

public sealed class MomentSegment
{
    [JsonPropertyName("start")] public double Start { get; set; }
    [JsonPropertyName("end")] public double End { get; set; }
}

public sealed class MomentState
{
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("done")] public int Done { get; set; }
    [JsonPropertyName("total")] public int Total { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("segments")] public List<MomentSegment> Segments { get; set; } = [];
}

public sealed class NameGroup
{
    [JsonPropertyName("pattern")] public string Pattern { get; set; } = "";
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("names")] public List<string> Names { get; set; } = [];
    [JsonPropertyName("file_ids")] public List<int> FileIds { get; set; } = [];
}

public sealed class NameGroupsResponse
{
    [JsonPropertyName("groups")] public List<NameGroup> Groups { get; set; } = [];
}

public sealed class IdsResponse
{
    [JsonPropertyName("ids")] public List<int> Ids { get; set; } = [];
}

public sealed class TranscriptState
{
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("error")] public string? Error { get; set; }
    [JsonPropertyName("language")] public string? Language { get; set; }
}

public sealed class IdeaEntry
{
    [JsonPropertyName("q")] public string Q { get; set; } = "";
    [JsonPropertyName("top")] public List<CoverRef> Top { get; set; } = [];
}

public sealed class IdeasResponse
{
    [JsonPropertyName("ideas")] public List<IdeaEntry> Ideas { get; set; } = [];
}
