using FileMind.Core;
using Xunit;

namespace FileMind.Core.Tests;

public class LocalFilesTests
{
    [Theory]
    [InlineData(@"C:\Pics\a.jpg", "file:///C:/Pics/a.jpg")]
    [InlineData(@"C:\Pics\50% #1 [x].jpg", "file:///C:/Pics/50%25 %231 [x].jpg")]
    [InlineData(@"C:\Pics\100%20.jpg", "file:///C:/Pics/100%2520.jpg")]
    [InlineData(@"\\nas\media\a b.mp4", "file://nas/media/a b.mp4")]
    [InlineData(@"C:\Pics\日本 é 😀.png", "file:///C:/Pics/日本 é 😀.png")]
    [InlineData(@"C:\Pics\বাংলা 5% #2.png", "file:///C:/Pics/বাংলা 5%25 %232.png")]
    public void EveryNameKeepsItsOwnCharacters(string path, string address)
    {
        var uri = LocalFiles.UriOf(path)!;
        Assert.Equal(address, uri.OriginalString);
        Assert.Equal(path, uri.LocalPath);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData(@"Pics\a.jpg")]
    [InlineData(@"\\?\C:\long.jpg")]
    public void AnythingElseIsLeftToTheEngine(string? path) => Assert.Null(LocalFiles.UriOf(path));

    [Fact]
    public void ABigPhotoIsDecodedForTheScreenItIsOn() => Assert.Equal(1800, LocalFiles.DecodeWidth(6000, 4000, 2000, 1200));

    [Fact]
    public void AnUprightPhotoIsNeverDecodedTooSmall()
    {
        // 4000x6000 shown 800 wide and 1200 tall; stored sideways its "width" is the 6000 side.
        Assert.Equal(1200, LocalFiles.DecodeWidth(4000, 6000, 2000, 1200));
    }

    [Theory]
    [InlineData(1200, 800, 2000, 1200)]      // smaller than the space
    [InlineData(2200, 1300, 2000, 1200)]     // about the same: nothing to gain
    [InlineData(null, null, 2000, 1200)]
    [InlineData(6000, 4000, 0, 0)]           // not laid out yet
    public void OtherwiseTheWholePictureIsUsed(int? w, int? h, double vw, double vh) => Assert.Equal(0, LocalFiles.DecodeWidth(w, h, vw, vh));
}
