using System.Text.RegularExpressions;

namespace FileMind.Core;

/// <summary>A part of the Folders page.</summary>
public sealed record FolderSection(string Title, string Hint, List<FolderGroup> Folders);

public static partial class FolderOrder
{
    private static readonly HashSet<string> Support = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".venv", "node_modules", "__pycache__", "site-packages", "obj",
        "cache", ".cache", "thumbs", "thumbnails", "licenses", "third_party_licenses",
        "tokenizer", "tokenizers", "checkpoints", "_loaded_queue_cache"
    };

    private static bool IsSupport(FolderGroup folder) => folder.Program ||
        folder.Path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Any(part => Support.Contains(part) || part.EndsWith("_tokenizer", StringComparison.OrdinalIgnoreCase));

    /// <summary>How much someone works in a folder lately: what the engine saw (new and opened files) and visits to it in File Mind.</summary>
    public static double Working(FolderGroup g, AppSettings settings, double now)
    {
        var visits = settings.FolderVisits.GetValueOrDefault(g.Path);
        var days = settings.FolderSeen.TryGetValue(g.Path, out var at) ? Math.Max(0, (now - at) / 86400) : double.MaxValue;
        var been = visits > 1 && days < 14 ? Math.Pow(0.5, days / 7) * Math.Min(visits, 10) / 5 : 0;
        return (g.Now ? g.Lately : 0) + been;
    }

    private static double Unix => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public static List<FolderGroup> Sort(IEnumerable<FolderGroup> groups, AppSettings settings)
    {
        var pins = settings.PinnedFolders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pinned = groups.OrderByDescending(g => pins.Contains(g.Path));
        var now = Unix;
        var ordered = settings.FolderSort switch
        {
            "name" => pinned.ThenBy(g => Path.GetFileName(g.Path), StringComparer.CurrentCultureIgnoreCase),
            "date" => pinned.ThenByDescending(g => g.Latest),
            "files" => pinned.ThenByDescending(g => g.Files),
            // Most opened used to sort every unvisited folder alphabetically by full path.
            "used" => pinned.ThenByDescending(g => settings.FolderVisits.GetValueOrDefault(g.Path))
                            .ThenBy(IsSupport).ThenByDescending(g => g.Files).ThenByDescending(g => g.Latest),
            _ => pinned.ThenBy(IsSupport)
                       .ThenByDescending(g => Working(g, settings, now))
                       .ThenByDescending(g => g.Files >= 5)
                       .ThenByDescending(g => settings.FolderVisits.GetValueOrDefault(g.Path))
                       .ThenByDescending(g => g.Latest).ThenByDescending(g => g.Files)
        };
        return ordered.ThenBy(g => g.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The page from top to bottom: pinned, being worked in, all others, and what came with programs. Another sort order than
    /// "Prominent" is one list below the pinned ones. At most <paramref name="most"/> are "now", and at most three from one project.</summary>
    public static List<FolderSection> Sections(IEnumerable<FolderGroup> groups, AppSettings settings, IReadOnlyList<string> roots, int most = 12)
    {
        var all = Sort(groups, settings);
        var pins = settings.PinnedFolders.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pinned = all.Where(g => pins.Contains(g.Path)).ToList();
        var rest = all.Where(g => !pins.Contains(g.Path)).ToList();
        List<FolderGroup> working = [], program = [];
        if (settings.FolderSort is not ("name" or "date" or "files" or "used"))
        {
            var now = Unix;
            var from = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in rest)
            {
                if (working.Count == most || IsSupport(g) || Working(g, settings, now) <= 0) break;
                var project = ProjectOf(g.Path, roots);
                if (project.Length > 0 && from.GetValueOrDefault(project) >= 3) continue;
                from[project] = from.GetValueOrDefault(project) + 1;
                working.Add(g);
            }
            var taken = working.ToHashSet();
            rest.RemoveAll(taken.Contains);
            program = rest.Where(IsSupport).ToList();
            rest.RemoveAll(IsSupport);
        }
        List<FolderSection> sections =
        [
            new("Pinned", "", pinned), new("Working in now", "Where files were made or opened lately", working),
            new(pinned.Count + working.Count + program.Count > 0 ? "All folders" : "", "", rest),
            new("From programs", "Plug-ins, code and caches. Right-click a folder to leave it out.", program),
        ];
        return sections.Where(s => s.Folders.Count > 0).ToList();
    }

    /// <summary>The folder right below a library folder, or "" for the library folder itself.</summary>
    private static string ProjectOf(string path, IReadOnlyList<string> roots)
    {
        var below = Below(path, roots);
        return below.Length == 0 ? "" : below[0];
    }

    private static string[] Below(string path, IReadOnlyList<string> roots)
    {
        var root = roots.Where(r => path.StartsWith(r.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).OrderByDescending(r => r.Length).FirstOrDefault();
        var rest = root is null ? path : path[root.TrimEnd('\\', '/').Length..];
        return rest.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
    }

    [GeneratedRegex(@"^(?:[\d\s._-]+|\d+[pk]|v\d+|\W*(?:new folder|old|new|final|output|outputs|input|assets|images?|img|imgs|pictures|photos?|videos?|clips?|footage|frames?|renders?|exports?|media|audio|sounds?|music|textures?|src|source|public|dist|build|data|files|docs|misc|temp|previews?|references?|refs?|raw|upscaled?)\b.{0,12})$", RegexOptions.IgnoreCase)]
    private static partial Regex Vague();

    /// <summary>Names that many folders share ("Renders", "4K", "v2") say nothing alone; those get the folder they are in with them.</summary>
    public static HashSet<string> Shared(IEnumerable<FolderGroup> groups) =>
        groups.GroupBy(g => Path.GetFileName(g.Path), StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1).Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static string Caption(string path, IReadOnlySet<string> shared, IReadOnlyList<string> roots)
    {
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        if (name.Length == 0) return path;
        var below = Below(path, roots);
        if (below.Length == path.Split('\\', '/').Length || !shared.Contains(name) && !Vague().IsMatch(name)) return name;
        // The nearest folder around it that is called something else.
        return below.SkipLast(1).LastOrDefault(p => !p.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } around ? $"{around} › {name}" : name;
    }

    /// <summary>Where a folder is, from its library folder down: "Desktop › Client › Shots".</summary>
    public static string Place(string path, IReadOnlyList<string> roots)
    {
        var below = Below(path, roots);
        var root = roots.Where(r => path.StartsWith(r.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).OrderByDescending(r => r.Length).FirstOrDefault();
        if (root is null) return Path.GetDirectoryName(path) ?? path;
        var parts = below.Take(below.Length - 1).Prepend(Path.GetFileName(root.TrimEnd('\\', '/'))).ToList();
        return string.Join(" › ", parts.Count > 4 ? [parts[0], "…", .. parts.TakeLast(2)] : parts);
    }

    /// <summary>The folders around a file that can be left out, the nearest first; never a library folder itself.</summary>
    public static List<string> Around(string folder, IReadOnlyList<string> roots, int most = 5)
    {
        var found = new List<string>();
        var known = roots.Select(r => r.TrimEnd('\\', '/')).ToList();
        for (var at = folder.TrimEnd('\\', '/'); at.Length > 0 && found.Count < most; at = Path.GetDirectoryName(at) ?? "")
        {
            if (known.Contains(at, StringComparer.OrdinalIgnoreCase)) return found;
            found.Add(at);
        }
        return found.Where(f => known.Any(r => f.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToList();
    }
}
