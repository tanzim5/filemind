using System.Text.Json;

namespace FileMind.Core;

/// <summary>Engine: "auto" lets the app choose from the hardware; "cpu" and "nvidia" are an explicit choice.</summary>
public sealed class AppSettings
{
    public string Engine { get; set; } = "auto";
    /// <summary>"masonry", "rows", "contact" or "story".</summary>
    public string Layout { get; set; } = "masonry";
    public int ThumbnailMB { get; set; } = 128;
    public string FolderSort { get; set; } = "priority";
    public Dictionary<string, int> FolderVisits { get; set; } = [];
    /// <summary>When a folder was last opened in File Mind (Unix seconds).</summary>
    public Dictionary<string, double> FolderSeen { get; set; } = [];
    public List<string> RecentQueries { get; set; } = [];
    public List<string> RecentPaths { get; set; } = [];
    public List<string> SidebarFilters { get; set; } = [];
    public Dictionary<string,string> SidebarProjects { get; set; } = [];
    public Dictionary<string,string> PinIcons { get; set; } = [];
    public Dictionary<string,string> PinColors { get; set; } = [];
    public string GroupDates { get; set; } = "none";
    public List<string> PinnedFolders { get; set; } = [];
    public List<string> PinnedQueries { get; set; } = [];
    public double TileSize { get; set; } = 260;
    public bool ShowNames { get; set; }
    /// <summary>Where the window was left (pixels), so it opens in the same place next time.</summary>
    public int WinX { get; set; } = int.MinValue;
    public int WinY { get; set; }
    public int WinW { get; set; }
    public int WinH { get; set; }
    public bool WinMax { get; set; }
    public double Transparency { get; set; } = 0.6;   // 0 solid … 1 most glass
    /// <summary>Colour theme key (see ThemeEngine) and the accent colour as #RRGGBB.</summary>
    public string Theme { get; set; } = "amoled";
    public string Accent { get; set; } = "#D97757";
    /// <summary>Surface style: "frosted" (frosted glass, the default) or "liquid" (clearer, brighter glass with bright edges).</summary>
    public string Surface { get; set; } = "frosted";
    public double TileGap { get; set; } = 10;
    /// <summary>Volume the viewer starts at (0 to 1).</summary>
    public double Volume { get; set; } = 0.8;
    /// <summary>System-wide shortcut that opens the quick-search launcher.</summary>
    public string QuickSearchHotkey { get; set; } = "Ctrl+Shift+Space";
    /// <summary>Opens Quick Search already listening: say "find me files from last week" and it searches.</summary>
    public string VoiceHotkey { get; set; } = "Ctrl+Alt+Space";
    /// <summary>"tinyasr" (local) or "windows" (Windows speech: no download, but Windows may send the audio to Microsoft).</summary>
    private int _voicePauseMs = 1500;
    public int VoicePauseMs
    {
        get => _voicePauseMs;
        set => _voicePauseMs = value is 800 or 1500 or 2000 or 3000 or 5000 ? value : 1500;
    }
    public string VoiceEngine { get; set; } = "tinyasr";
    public string TinyLanguage { get; set; } = "en";
    public bool BatterySaver { get; set; } = true;
    /// <summary>The window is glass (the desktop shows through); off makes it solid.</summary>
    public bool RememberActivity { get; set; }
    public bool SearchSuggestions { get; set; } = true;
    public bool GlassHover { get; set; } = true;
    /// <summary>Guide lines: edges, corners and picture sizes light up around the pointer.</summary>
    public bool PointerGuides { get; set; }

    /// <summary>Icons move a little when the pointer reaches them.</summary>
    public bool IconMotion { get; set; } = true;
    public bool Glass { get; set; } = true;
    /// <summary>Closing the window keeps File Mind in the notification area so the shortcut keeps working.</summary>
    public bool KeepRunning { get; set; } = true;
    /// <summary>How hard indexing works the PC: "quiet" (one helper, gentle on fans), "balanced" or "fast".</summary>
    public string IndexSpeed { get; set; } = "balanced";
    /// <summary>Sidebar sections the person folded away (by key, e.g. "spaces" or "refine:Shape").</summary>
    public List<string> Collapsed { get; set; } = [];
    /// <summary>Hide pictures and clips smaller than this many pixels (0 = show everything).</summary>
    public int MinSide { get; set; }
    /// <summary>Look for a newer version at start-up (at most once a day).</summary>
    public bool CheckUpdates { get; set; }
    /// <summary>"slim" (the detailed filters sit behind a Filters button) or "classic" (every section in the left sidebar).</summary>
    public string SidebarStyle { get; set; } = "slim";
    /// <summary>The plain All page shows only pictures and videos (text, PDFs and sounds stay one tap away in the type tiles).</summary>
    public bool OnlyPicturesVideos { get; set; } = true;
    /// <summary>Takes of one picture (nearly the same, made within minutes) show as one tile that opens.</summary>
    public bool StackTakes { get; set; } = true;
    /// <summary>Read the text in pictures with Windows OCR: "off", "screens" (screenshots) or "all".</summary>
    public string OcrMode { get; set; } = "screens";
    /// <summary>The welcome tour: "" (not decided yet), "due" or "done".</summary>
    public string Welcome { get; set; } = "";
    /// <summary>Whether to show the welcome tour. Decided on the first start: someone who already has a library never gets it unasked,
    /// and closing the window half way through leaves it due for next time.</summary>
    public bool WelcomeDue(bool hasLibrary)
    {
        if (Welcome is not ("due" or "done")) Welcome = hasLibrary || RecentPaths.Count > 0 || RecentQueries.Count > 0 ? "done" : "due";
        return Welcome == "due";
    }
    public string? SkipVersion { get; set; }
    /// <summary>The version the person was last told about (one quiet notice per version).</summary>
    public string? NotifiedVersion { get; set; }
    public long LastUpdateCheck { get; set; }
    /// <summary>"short" or "long": which side of a picture the size is measured on.</summary>
    public string MinSideMode { get; set; } = "short";
    /// <summary>Order of the Library's sidebar sections (keys, top to bottom). Empty means the default order.</summary>
    public List<string> SidebarOrder { get; set; } = [];
    /// <summary>Where the viewer shows similar files: "below" the file (default) or "side" (the Similar tab in the side panel).</summary>
    public string SimilarFiles { get; set; } = "below";

    public static AppSettings Load(AppPaths paths)
    {
        Flush();
        foreach (var file in new[] { paths.SettingsFile, paths.SettingsFile + ".bak" })
        {
            try { if (File.Exists(file) && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file)) is { } s) { if (s.VoiceEngine != "windows") s.VoiceEngine = "tinyasr";
                if (s.TinyLanguage is not ("en" or "bn" or "es" or "it" or "pt")) s.TinyLanguage = "en";
                return s; } }
            catch { /* unreadable: try the previous copy */ }
        }
        return new();
    }

    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true };
    private static readonly object Gate = new();
    private static readonly Dictionary<string, string> Waiting = [];
    private static Task _writing = Task.CompletedTask;

    static AppSettings() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush();

    /// <summary>Remembers the settings. The disk is written to behind the scenes, so a click never waits for it; when several
    /// things change at once only the last state is written. Loading and closing the app wait for it.</summary>
    public void Save(AppPaths paths)
    {
        var json = JsonSerializer.Serialize(this, Readable);
        lock (Gate)
        {
            Waiting[paths.SettingsFile] = json;
            _writing = _writing.ContinueWith(_ => Write(paths.SettingsFile), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Waits until everything that was saved is on the disk.</summary>
    public static void Flush()
    {
        Task writing;
        lock (Gate) writing = _writing;
        writing.Wait(3000);
    }

    /// <summary>Writes to a temporary file and swaps it in, keeping the previous copy as .bak, so a crash never leaves half a file.</summary>
    private static void Write(string file)
    {
        string? json;
        lock (Gate) if (!Waiting.Remove(file, out json)) return;        // a later save took this one along
        try
        {
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, json);
            if (File.Exists(file)) File.Replace(tmp, file, file + ".bak");
            else File.Move(tmp, file);
        }
        catch (Exception ex) { Diag.Log("settings", ex); }
    }
}
