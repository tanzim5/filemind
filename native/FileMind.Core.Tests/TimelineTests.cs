using System.Globalization;
using FileMind.Core;
using Xunit;

namespace FileMind.Core.Tests;

public class TimelineTests
{
    private static Timeline Sample() => new([[2026, 12, 300], [2026, 11, 100], [2026, 9, 1], [2025, 3, 99], [2019, 7, 500]]);

    [Fact]
    public void Months_begin_where_the_one_before_ends()
    {
        var t = Sample();
        Assert.Equal(1000, t.Total);
        Assert.Equal([0, 300, 400, 401, 500], t.Months.Select(m => m.Start));
        Assert.Equal((2026, 12), (t.MonthOf(0)!.Year, t.MonthOf(299)!.Month));
        Assert.Equal(11, t.MonthOf(300)!.Month);
        Assert.Equal(9, t.MonthOf(400)!.Month);
        Assert.Equal(2019, t.MonthOf(5000)!.Year);
        Assert.Null(new Timeline([]).MonthOf(0));
    }

    [Fact]
    public void A_click_lands_on_the_month_not_a_few_files_into_it()
    {
        var t = Sample();                                  // on 500 px: two files a pixel
        Assert.Equal(0, t.IndexAt(-20, 500));
        Assert.Equal(300, t.IndexAt(147, 500));            // just above November's mark
        Assert.Equal(300, t.IndexAt(152, 500));            // just below it
        Assert.Equal(120, t.IndexAt(60, 500));             // the middle of December is the middle of December
        Assert.Equal(500, t.IndexAt(250, 500));
        Assert.Equal(999, t.IndexAt(900, 500));
        Assert.Equal(0, new Timeline([]).IndexAt(10, 500));
    }

    [Fact]
    public void Marks_leave_room_for_each_other()
    {
        var marks = Sample().Marks(500);
        Assert.Equal(["2026", "2025", "2019"], marks.Where(m => m.YearLabel is not null).Select(m => m.YearLabel!));
        var months = Enumerable.Range(0, 240).Select(i => new[] { 2026 - i / 12, 12 - i % 12, 5 });
        var many = new Timeline(months).Marks(600);
        Assert.True(many.Count > 60);
        Assert.All(many.Zip(many.Skip(1)), p => Assert.True(p.Second.At - p.First.At >= 5 || p.Second.YearLabel is not null));
        var names = many.Where(m => m.YearLabel is not null).ToList();
        Assert.All(names.Zip(names.Skip(1)), p => Assert.True(p.Second.At - p.First.At >= 18));
        Assert.Empty(new Timeline([]).Marks(500));
    }

    [Theory]
    [InlineData(100_000, 800)]
    [InlineData(1_500, 800)]       // less than two screens
    [InlineData(810, 800)]
    public void The_reading_line_covers_the_whole_gallery_and_goes_back(double extent, double view)
    {
        var end = extent - view;
        Assert.Equal(0, Timeline.LineAt(0, extent, view), 6);
        Assert.Equal(extent, Timeline.LineAt(end, extent, view), 6);
        double last = -1;
        for (var i = 0; i <= 50; i++)
        {
            var offset = end * i / 50;
            var line = Timeline.LineAt(offset, extent, view);
            Assert.True(line > last);
            last = line;
            Assert.Equal(offset, Timeline.OffsetFor(line, extent, view), 6);
        }
    }

    [Fact]
    public void A_gallery_that_fits_the_screen_stays_where_it_is()
    {
        Assert.Equal(0, Timeline.LineAt(0, 500, 800));
        Assert.Equal(0, Timeline.OffsetFor(300, 500, 800));
    }

    [Fact]
    public void Labels_are_short_and_undated_files_say_so()
    {
        var was = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
            Assert.Equal("Dec 2026", new TimelineMonth(2026, 12, 0, 1).Label);
            Assert.Equal("No date", new TimelineMonth(1970, 1, 0, 1).Label);
        }
        finally { CultureInfo.CurrentCulture = was; }
    }
}
