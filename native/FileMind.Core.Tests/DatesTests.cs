using System.Globalization;
using FileMind.Core;
using Xunit;

namespace FileMind.Core.Tests;

public class DatesTests
{
    private static string In(string culture, Func<DateTime, string> write)
    {
        var was = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo(culture, false);
        try { return write(new DateTime(2026, 12, 5, 15, 4, 0)); }
        finally { CultureInfo.CurrentCulture = was; }
    }

    [Theory]
    [InlineData("en-US", "Dec 5, 2026")]
    [InlineData("en-GB", "5 Dec 2026")]
    [InlineData("de-DE", "5. Dez. 2026")]
    [InlineData("ja-JP", "2026年12月5日")]
    public void ADayFollowsWindows(string culture, string expected) =>
        Assert.Equal(expected, In(culture, Dates.Day).Replace("05", "5").Replace("Dez ", "Dez. "));

    [Theory]
    [InlineData("en-US")] [InlineData("en-GB")] [InlineData("bn-BD")] [InlineData("ar-SA")] [InlineData("fa-IR")] [InlineData("hu-HU")] [InlineData("zh-CN")] [InlineData("sv-SE")] [InlineData("pt-BR")]
    public void NoWeekdayIsLeftAnywhere(string culture)
    {
        var c = new CultureInfo(culture, false);
        var pattern = Dates.DayPattern(c.DateTimeFormat.LongDatePattern);
        Assert.DoesNotContain("ddd", pattern);
        Assert.Contains("d", pattern); Assert.Contains("y", pattern); Assert.Contains("M", pattern);
        Assert.NotEqual("", In(culture, Dates.Month)); Assert.NotEqual("", In(culture, Dates.DayOfYear));
    }

    [Fact] public void TheClockFollowsWindowsToo()
    {
        Assert.Contains("15:04", In("en-GB", Dates.DayAndTime));
        Assert.Contains("3:04", In("en-US", Dates.DayAndTime));
    }
}
