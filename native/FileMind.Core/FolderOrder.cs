namespace FileMind.Core;

public static class FolderOrder
{
    private static readonly HashSet<string> Support = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".venv", "node_modules", "__pycache__", "site-packages", "obj",
        "cache", ".cache", "thumbs", "thumbnails", "licenses", "third_party_licenses",
        "tokenizer", "tokenizers", "checkpoints", "_loaded_queue_cache"
    };

    private static bool IsSupport(FolderGroup folder) =>
        folder.Path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Any(part => Support.Contains(part) || part.EndsWith("_tokenizer", StringComparison.OrdinalIgnoreCase));

    public static List<FolderGroup> Sort(IEnumerable<FolderGroup> groups, AppSettings settings)
    {
        var pins = settings.PinnedFolders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pinned = groups.OrderByDescending(g => pins.Contains(g.Path));
        var ordered = settings.FolderSort switch
        {
            "name" => pinned.ThenBy(g => Path.GetFileName(g.Path), StringComparer.CurrentCultureIgnoreCase),
            "date" => pinned.ThenByDescending(g => g.Latest),
            "files" => pinned.ThenByDescending(g => g.Files),
            // Most opened used to sort every unvisited folder alphabetically by full path.
            "used" => pinned.ThenByDescending(g => settings.FolderVisits.GetValueOrDefault(g.Path))
                            .ThenBy(IsSupport).ThenByDescending(g => g.Files).ThenByDescending(g => g.Latest),
            _ => pinned.ThenBy(IsSupport)
                       .ThenByDescending(g => g.Files >= 5)
                       .ThenByDescending(g => settings.FolderVisits.GetValueOrDefault(g.Path))
                       .ThenByDescending(g => g.Files).ThenByDescending(g => g.Latest)
        };
        return ordered.ThenBy(g => g.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
