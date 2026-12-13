using System.Text.Json;
using FileMind.Core;
using Xunit;

namespace FileMind.Core.Tests;

public class WorkspaceTests
{
    [Fact]
    public void ExistingProfilesStartWithEmptyPins()
    {
        var profile = JsonSerializer.Deserialize<AppSettings>("{}")!;
        Assert.Empty(profile.PinnedFolders);
        Assert.Empty(profile.PinnedQueries);
        Assert.Equal(128, profile.ThumbnailMB);
    }

    [Fact]
    public void HistoryAndFolderSortRoundTrip()
    {
        var settings = new AppSettings { FolderSort = "used", RecentQueries = ["night"], RecentPaths = [@"C:\studio\shot.mov"] };
        settings.FolderVisits[@"C:\studio"] = 2;
        var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        Assert.Equal(settings.RecentQueries, restored.RecentQueries);
        Assert.Equal(settings.RecentPaths, restored.RecentPaths);
        Assert.Equal("used", restored.FolderSort);
        Assert.Equal(2, restored.FolderVisits[@"C:\studio"]);
    }

    [Fact]
    public void PinsAndBudgetSurviveRestart()
    {
        var profile = new AppSettings { ThumbnailMB = 64, PinnedFolders = [@"C:\Project A"], PinnedQueries = ["rain at night"] };
        var saved = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(profile))!;
        Assert.Equal(profile.PinnedFolders, saved.PinnedFolders);
        Assert.Equal(profile.PinnedQueries, saved.PinnedQueries);
        Assert.Equal(64, saved.ThumbnailMB);
    }
}
