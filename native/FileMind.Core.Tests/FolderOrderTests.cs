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

    private static readonly string[] Roots = [@"C:\Work", @"D:\Shots"];

    [Fact]
    public void SectionsLeadWithWhatIsWorkedInAndAtMostThreeFoldersOfOneProject()
    {
        FolderGroup Now(string path, double lately) => new() { Path = path, Files = 8, Now = true, Lately = lately };
        var groups = new[]
        {
            Now(@"C:\Work\Film\a", 4), Now(@"C:\Work\Film\b", 3), Now(@"C:\Work\Film\c", 2.5), Now(@"C:\Work\Film\d", 2), Now(@"C:\Work\Logo", 1),
            new FolderGroup { Path = @"C:\Work\Old", Files = 90, Latest = 5 },
            new FolderGroup { Path = @"C:\Work\Tool\nodes", Files = 900, Program = true, Now = true, Lately = 9 },
            new FolderGroup { Path = @"C:\Work\Visited", Files = 1 }, new FolderGroup { Path = @"D:\Shots\Pinned", Files = 1 },
        };
        var settings = new AppSettings { PinnedFolders = [@"D:\Shots\Pinned"], FolderVisits = { [@"C:\Work\Visited"] = 9 },
            FolderSeen = { [@"C:\Work\Visited"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 3600 } };
        var sections = FolderOrder.Sections(groups, settings, Roots);
        Assert.Equal(new[] { "Pinned", "Working in now", "All folders", "From programs" }, sections.Select(s => s.Title));
        Assert.Equal(new[] { "a", "b", "c", "Visited", "Logo" }, sections[1].Folders.Select(g => Path.GetFileName(g.Path)));
        Assert.Equal(new[] { "d", "Old" }, sections[2].Folders.Select(g => Path.GetFileName(g.Path)));
        Assert.Equal(groups.Length, sections.Sum(s => s.Folders.Count));
        settings.FolderSort = "files";
        Assert.Equal(new[] { "Pinned", "All folders" }, FolderOrder.Sections(groups, settings, Roots).Select(s => s.Title));
    }

    [Fact]
    public void NamesThatSayNothingGetTheFolderAroundThem()
    {
        var shared = FolderOrder.Shared([Group(@"C:\Work\A\Shop", 1), Group(@"C:\Work\B\Shop", 1), Group(@"C:\Work\Farm", 1)]);
        Assert.Equal("A › Shop", FolderOrder.Caption(@"C:\Work\A\Shop", shared, Roots));
        Assert.Equal("Farm", FolderOrder.Caption(@"C:\Work\Farm", shared, Roots));
        Assert.Equal("Film › 4K", FolderOrder.Caption(@"C:\Work\Film\4K", shared, Roots));
        Assert.Equal("A › Shop", FolderOrder.Caption(@"C:\Work\A\Shop\Shop", shared, Roots));
        Assert.Equal("Work", FolderOrder.Caption(@"C:\Work", shared, Roots));
        Assert.Equal("Work › Film", FolderOrder.Place(@"C:\Work\Film\4K", Roots));
        Assert.Equal("Work › … › c › d", FolderOrder.Place(@"C:\Work\a\b\c\d\e", Roots));
        Assert.Equal(@"C:\", FolderOrder.Place(@"C:\Work", Roots));
    }

    [Fact]
    public void ALibraryFolderItselfIsNeverOfferedToBeLeftOut()
    {
        Assert.Equal(new[] { @"C:\Work\Tool\nodes\one", @"C:\Work\Tool\nodes", @"C:\Work\Tool" }, FolderOrder.Around(@"C:\Work\Tool\nodes\one", Roots));
        Assert.Empty(FolderOrder.Around(@"C:\Work\", Roots));
        Assert.Empty(FolderOrder.Around(@"E:\Else\where", Roots));
    }
}
