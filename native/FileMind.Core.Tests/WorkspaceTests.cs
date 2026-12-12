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
    public void PinsAndBudgetSurviveRestart()
    {
        var profile = new AppSettings { ThumbnailMB = 64, PinnedFolders = [@"C:\Project A"], PinnedQueries = ["rain at night"] };
        var saved = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(profile))!;
        Assert.Equal(profile.PinnedFolders, saved.PinnedFolders);
        Assert.Equal(profile.PinnedQueries, saved.PinnedQueries);
        Assert.Equal(64, saved.ThumbnailMB);
    }
}
