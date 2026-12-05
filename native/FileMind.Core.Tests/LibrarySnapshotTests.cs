using FileMind.Core;
using Xunit;

namespace FileMind.Core.Tests;

public class LibrarySnapshotTests
{
    private static AppPaths Temp() => new(Path.Combine(Path.GetTempPath(), "fm-snap-" + Guid.NewGuid().ToString("N")));

    [Fact]
    public void SaveThenLoadRoundTrips()
    {
        var paths = Temp();
        var snap = new LibrarySnapshot { Total = 9, ThumbsDir = "t", Items = [new FileItem { Id = 1, Name = "a.jpg", HasThumb = true, ThumbFile = "1.jpg" }] };
        snap.Kinds["image"] = 9;
        LibrarySnapshot.Save(paths, snap);
        var back = LibrarySnapshot.Load(paths);
        Assert.NotNull(back);
        Assert.Equal(9, back!.Total);
        Assert.Equal("a.jpg", back.Items[0].Name);
        Assert.Equal("1.jpg", back.Items[0].ThumbFile);
        Assert.False(File.Exists(Path.Combine(paths.Root, "library-snapshot.json.tmp")));
    }

    [Fact]
    public void CorruptOrMissingFileIsNull()
    {
        var paths = Temp();
        Assert.Null(LibrarySnapshot.Load(paths));
        Directory.CreateDirectory(paths.Root);
        File.WriteAllText(Path.Combine(paths.Root, "library-snapshot.json"), "{ not json");
        Assert.Null(LibrarySnapshot.Load(paths));
    }
}
