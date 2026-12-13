using FileMind.Core;
using Xunit;

public class FolderOrderTests
{
    private static FolderGroup Group(string path, int files, int latest = 0) =>
        new() { Path = path, Files = files, Latest = latest };

    [Fact]
    public void ProminentKeepsPinsAndDemotesSmallAndSupportFolders()
    {
        var groups = new[] { Group("a", 1), Group("app/THUMBS", 500), Group("Projects", 55),
            Group("Downloads", 120), Group("Pinned", 1), Group("app/cache/data", 400) };
        var settings = new AppSettings { PinnedFolders = ["Pinned"], FolderVisits = { ["Projects"] = 5, ["a"] = 1 } };
        Assert.Equal(new[] { "Pinned", "Projects", "Downloads", "a", "app/THUMBS", "app/cache/data" },
            FolderOrder.Sort(groups, settings).Select(g => g.Path));
    }

    [Fact]
    public void MostOpenedBreaksTiesByUsefulnessAndKeepsExplicitSorts()
    {
        var groups = new[] { Group("a", 1), Group("licenses", 42), Group("z", 15, 2), Group("b", 15, 1) };
        var settings = new AppSettings { FolderSort = "used", FolderVisits = { ["a"] = 3 } };
        Assert.Equal(new[] { "a", "z", "b", "licenses" }, FolderOrder.Sort(groups, settings).Select(g => g.Path));
        settings.FolderSort = "files";
        Assert.Equal("licenses", FolderOrder.Sort(groups, settings).First().Path);
        settings.FolderSort = "date";
        Assert.Equal("z", FolderOrder.Sort(groups, settings).First().Path);
    }
}
