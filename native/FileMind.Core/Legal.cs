namespace FileMind.Core;

/// <summary>Who made File Mind and what it may be used under. The two files are copied in beside the
/// executable at build time, so a copy of the app always carries its own licence and the notices for
/// everything it bundles — someone can read them without a network connection.</summary>
public static class Legal
{
    public const string Author = "Tanzim";
    public const string Copyright = "© 2026 Tanzim.";
    public const string Licence = "MIT";
    public const string SourceUrl = "https://github.com/tanzim5/filemind";
    public const string LicenceFile = "LICENSE";
    public const string NoticesFile = "THIRD-PARTY-NOTICES.md";

    public const string Summary =
        "File Mind is open source under the MIT licence. It bundles FFmpeg, which is built with libx264 " +
        "and so is covered by the GNU GPL v2 or later; the third-party notices list every component, its " +
        "licence, and where to get the source for the GPL parts.";

    /// <summary>The text of one of the shipped files, or null when this copy was built without it
    /// (a source checkout before the first build).</summary>
    public static string? Read(string name)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, name);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception) { return null; }
    }

    public static void OpenSource()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SourceUrl) { UseShellExecute = true }); }
        catch (Exception) { }
    }
}
