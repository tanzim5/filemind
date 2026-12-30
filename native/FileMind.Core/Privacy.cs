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
    public const string Updated = "30 December 2026";
    public const string Title = "File Mind privacy policy";

    public static readonly IReadOnlyList<PrivacyPart> Parts =
    [
        new("File Mind collects nothing.", "No accounts, no sign-in, no analytics, no telemetry, no ads, no crash reports. Nothing about you or your files is sent anywhere, and nothing ever will be. There is no server to send it to: your index, your thumbnails and your settings are files on this PC, and searching happens here."),
        new("", "Finding and showing your files only reads them. They change when you do something to them, such as renaming or deleting, or if you turn on “Write tags into the files” in Settings (off by default): your tags are then stored inside your JPEG and PNG files, and anyone you give a file to can read them. File Mind never uploads your files, never copies them anywhere but this PC, and never sends their names, their contents or what you search for."),
        new("The few times anything leaves this PC", ""),
        new("Downloading the models, once.", "On first run File Mind downloads the model it searches with from Hugging Face (huggingface.co). The Windows build also downloads the PyTorch runtime from PyTorch's download server (download.pytorch.org); choosing the NVIDIA engine downloads the GPU version. These are plain file downloads, the same as saving a file from a website: nothing about you or your files goes with them."),
        new("Checking for a new version.", "Installed and portable copies ask GitHub at startup and every six hours whether there is a newer release. Turn it off in Settings > Updates. Microsoft Store copies are updated by the Store instead."),
        new("Windows speech, only if you turn it on.", "TinyASR processes voice on this PC. TinyASR is bundled. If you approve a repair, File Mind downloads only missing or damaged model data from GitHub and verifies its checksum. No recordings are uploaded for repair. If you switch to Windows speech in Settings, Windows' own speech service handles your voice and may send the audio to Microsoft, under Microsoft's privacy statement. That is the one feature that sends anything about you off this PC, and it is off unless you choose it."),
        new("", "Like any download, each of these tells that service your IP address, because that is how the internet works. None of them is told who you are or what is on your PC."),
        new("What stays on this PC", ""),
        new("", "Clear recent searches from the history menu in the search bar. Drive catalogues keep their database, thumbnails, vectors, settings and logs on the selected drive. Existing local entries remain. Windows, clipboard data, exports and other apps can leave traces. Daily and manual database snapshots keep the latest three copies, including older metadata about removed files. Diagnostics export contains app and Windows build numbers, display scale and memory totals only."),
        new("Contact", "Open an issue on GitHub: https://github.com/tanzim5/filemind/issues"),
        new("", "Last updated: 30 December 2026"),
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
