namespace FileMind.Core;

/// <summary>One part of the privacy policy. A part with no body is a heading.</summary>
public sealed record PrivacyPart(string Head, string Body)
{
    public bool IsHeading => Body.Length == 0;
}

/// <summary>The privacy policy, written once here. Settings shows it, and PRIVACY.md is rendered from
/// it by a test, so the page in the app and the one a Store listing links to can never drift apart.</summary>
public static class Privacy
{
    public const string Updated = "31 December 2026";
    public const string Title = "File Mind privacy policy";

    public static readonly IReadOnlyList<PrivacyPart> Parts =
    [
        new("Search runs on this PC.", "File Mind has no account, advertising, usage analytics or automatic crash reporting. The Windows app talks to its search engine over the local loopback interface. File Mind does not send library files, filenames or search queries to its developer."),
        new("What gets saved locally", ""),
        new("Library and cache.", "Local search requires a catalogue. It can include paths, metadata, thumbnails, vectors, text extracted from documents and images, tags, transcripts and previews. Settings, pins and a startup snapshot are stored locally. Treat these as private files. A drive catalogue stores its data on the chosen drive. Earlier entries on this PC are not erased."),
        new("Activity.", "In Windows 0.99.3, remembering new searches, file openings and folder visits is off by default. Enable it in Settings > Search & voice. Reading Windows recent files is a separate choice. Existing settings and history can remain. Clear history in the search menu to remove the recent lists and folder counts. Pinned items, catalogue timestamps, backups and Windows history can remain."),
        new("Recovery and logs.", "Daily and manual catalogue snapshots retain the latest three copies and can include older records. Local error logs may contain paths or technical details. Diagnostics export contains app and Windows build numbers, display scale and memory totals. Review anything you share in a public issue."),
        new("Your originals.", "File operations such as rename, move and delete change files on disk. Writing tags to JPEG and PNG files is optional and makes the tags visible to recipients. Clipboard, cloud-synced folders, network drives and apps you open have their own privacy settings."),
        new("When a network connection is used", ""),
        new("Setup and repair.", "Initial setup downloads model files from huggingface.co and a runtime from download.pytorch.org. Switching engines may download more files. TinyASR is bundled. With your approval, repair downloads missing or damaged voice data from GitHub and checks the files. Providers can see your IP address, request time and requested packages."),
        new("Updates.", "Check now contacts GitHub. Automatic checks at startup and every six hours are optional in Settings > Updates. New Windows installs leave these checks off. Upgrades keep saved preferences. Microsoft Store builds use Store updates."),
        new("Voice.", "TinyASR processes speech locally. Optional Windows speech may send audio to Microsoft. A transcript used as a search can appear in local history if enabled."),
        new("Contact", "Open an issue at https://github.com/tanzim5/filemind/issues without attaching personal files or unredacted logs."),
    ];

    /// <summary>The same words as Markdown, for PRIVACY.md and for publishing at a public URL.</summary>
    public static string ToMarkdown()
    {
        var lines = new List<string> { "# " + Title, "", "Last updated: " + Updated, "" };
        foreach (var part in Parts)
        {
            if (part.IsHeading) { lines.Add("## " + part.Head); lines.Add(""); continue; }
            lines.Add(part.Head.Length > 0 ? "**" + part.Head + "** " + part.Body : part.Body);
            lines.Add("");
        }
        return string.Join("\n", lines).TrimEnd() + "\n";
    }
}
