using System.IO;
using FileMind.Core;
using Xunit;

namespace FileMind.Core.Tests;

public class PrivacyTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PRIVACY.md"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void HistoryAndNetworkChecksAreOptIn()
    {
        var settings = new AppSettings();
        Assert.False(settings.RememberActivity);
        Assert.False(settings.CheckUpdates);
        Assert.Equal("tinyasr", settings.VoiceEngine);
    }

    [Fact]
    public void MonthShortcutsRespectUnevenGroupsAndEndpoints()
    {
        var timeline = new Timeline([[2026, 3, 5], [2026, 1, 1], [2025, 5, 7]]);
        Assert.Null(timeline.AdjacentMonth(0, -1));
        Assert.Equal(5, timeline.AdjacentMonth(4, 1)?.Start);
        Assert.Equal(5, timeline.AdjacentMonth(10, -1)?.Start);
        Assert.Null(timeline.AdjacentMonth(12, 1));
    }

    [Fact]
    public void ThePolicyInTheAppIsThePolicyInTheRepository()
    {
        // If this fails, run the app's privacy text through Privacy.ToMarkdown() and write PRIVACY.md
        // again. A Store listing links to the repository copy, so the two saying different things
        // would be a false privacy claim.
        var onDisk = File.ReadAllText(Path.Combine(RepoRoot(), "PRIVACY.md")).Replace("\r\n", "\n");
        Assert.Equal(Privacy.ToMarkdown(), onDisk);
    }

    [Fact]
    public void EveryPartSaysSomething()
    {
        Assert.NotEmpty(Privacy.Parts);
        foreach (var part in Privacy.Parts) Assert.NotEqual("", part.Head + part.Body);
    }

    [Fact]
    public void TheHonestExceptionsAreStillThere()
    {
        // "Collects nothing" has to sit beside the cases where something does leave the PC, or the
        // claim is not true. These are the three, and none of them may quietly disappear.
        var all = string.Join(" ", Privacy.Parts.Select(p => p.Head + " " + p.Body));
        Assert.Contains("huggingface.co", all);
        Assert.Contains("download.pytorch.org", all);
        Assert.Contains("Windows speech", all);
    }
}
