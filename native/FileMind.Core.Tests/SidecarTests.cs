using FileMind.Core;
using Xunit;

public class SidecarTests
{
    [Fact]
    public void RatingAndKeywordsRoundTrip()
    {
        var item = Sidecar.Parse(new Sidecar(4, ["A&B", "\u09ac\u09be\u0982\u09b2\u09be", "a&b"]).Xml());
        Assert.Equal(4, item.Rating);
        Assert.Equal(new[] { "A&B", "\u09ac\u09be\u0982\u09b2\u09be" }, item.Keywords);
    }

    [Fact]
    public void RejectUnsupportedInput()
    {
        Assert.Throws<InvalidDataException>(() => new Sidecar(6, []).Xml());
        Assert.Throws<System.Xml.XmlException>(() => Sidecar.Parse("<!DOCTYPE x><x/>"));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    [InlineData(2.5)]
    public void SettingsFitsAtScale(double scale)
    {
        foreach (var px in new[] { 768, 1024, 1366, 1920, 3840 })
            Assert.Equal(Math.Min(px, 520 * scale), PanelLayout.Width(px / scale) * scale, 6);
    }
}
