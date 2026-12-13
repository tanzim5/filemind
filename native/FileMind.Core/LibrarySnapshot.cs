using System.Text.Json;

namespace FileMind.Core;

/// <summary>The first page of the Library as it was when the app last showed it, so tiles can appear before the engine has finished starting.</summary>
public sealed class LibrarySnapshot
{
    public const int CurrentVersion = 1;
    public const int MaxItems = 150;

    public int Version { get; set; } = CurrentVersion;
    public string? ThumbsDir { get; set; }
    public int Total { get; set; }
    public Dictionary<string, int> Kinds { get; set; } = new();
    public List<SourceEntry> Sources { get; set; } = [];
    public int Spaces { get; set; }
    public List<FileItem> Items { get; set; } = [];

    private static string FileOf(AppPaths paths) => Path.Combine(paths.Root, "library-snapshot.json");

    public static void Invalidate(AppPaths paths)
    {
        try { File.Delete(FileOf(paths)); }
        catch (Exception e) { Diag.Log("LibrarySnapshot.Invalidate", e); }
    }

    public static LibrarySnapshot? Load(AppPaths paths)
    {
        try
        {
            var file = FileOf(paths);
            if (!File.Exists(file)) return null;
            var snap = JsonSerializer.Deserialize<LibrarySnapshot>(File.ReadAllText(file));
            return snap is { Version: CurrentVersion, Items.Count: > 0 } ? snap : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Written to a temporary file and moved into place, so a crash never leaves half a file.</summary>
    public static void Save(AppPaths paths, LibrarySnapshot snap)
    {
        try
        {
            Directory.CreateDirectory(paths.Root);
            var file = FileOf(paths);
            var tmp = file + ".tmp";
            if (snap.Items.Count > MaxItems) snap.Items = snap.Items.Take(MaxItems).ToList();
            File.WriteAllText(tmp, JsonSerializer.Serialize(snap));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception e) { Diag.Log("LibrarySnapshot.Save", e); }
    }
}
