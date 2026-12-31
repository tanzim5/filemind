using System.Globalization;

namespace FileMind.Core;

/// <summary>One month of the gallery: the place in the list where it begins and how many files it holds.</summary>
public sealed record TimelineMonth(int Year, int Month, int Start, int Count)
{
    /// <summary>"Dec 2026" in the person's own language; files with no date end up in 1970.</summary>
    public string Label => Year <= 1970 ? "No date" : Dates.Month(new DateTime(Year, Month, 1));
}

/// <summary>A mark on the ruler beside the gallery, <paramref name="At"/> pixels from its top.</summary>
public sealed record TimelineMark(double At, bool NewYear, string? YearLabel);

/// <summary>Where the months sit in a gallery sorted newest first. The ruler runs from the first file to the last, so a month
/// with more files takes more of it, the way a scroll bar would.</summary>
public sealed class Timeline
{
    public IReadOnlyList<TimelineMonth> Months { get; }
    public int Total { get; }

    public Timeline(IEnumerable<int[]> months)
    {
        var list = new List<TimelineMonth>();
        var at = 0;
        foreach (var m in months)
        {
            if (m is not [var year, var month, var count] || count <= 0 || month is < 1 or > 12) continue;
            list.Add(new(year, month, at, count));
            at += count;
        }
        Months = list;
        Total = at;
    }

    /// <summary>The month holding the file at this place in the list.</summary>
    public TimelineMonth? MonthOf(int index)
    {
        if (Months.Count == 0) return null;
        int low = 0, high = Months.Count - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (Months[mid].Start <= index) low = mid; else high = mid - 1;
        }
        return Months[low];
    }

    public TimelineMonth? AdjacentMonth(int index, int direction)
    {
        var current = MonthOf(index);
        if (current == null) return null;
        var next = direction > 0 ? current.Start + current.Count : current.Start - 1;
        return next >= 0 && next < Total ? MonthOf(next) : null;
    }

    /// <summary>The file a point on the ruler stands for. Close to where a month begins (or on a month too thin to aim inside)
    /// it is that month's first file, so a click lands on the month and not a few files into it.</summary>
    public int IndexAt(double y, double height)
    {
        if (Total == 0 || height <= 0) return 0;
        var index = (int)Math.Clamp(y / height * Total, 0, Total - 1);
        var near = MonthOf(Math.Clamp((int)((y + 4) / height * Total), 0, Total - 1))!;       // a mark is easier to hit from just above it
        if (near.Start > index) return near.Start;
        var month = MonthOf(index)!;
        var into = (index - month.Start) * height / Total;
        return into <= 4 || month.Count * height / Total <= 10 ? month.Start : index;
    }

    /// <summary>The marks to draw: one per month and a longer one per year, leaving out months that would run into each other.
    /// A year is only named where its name has room.</summary>
    public List<TimelineMark> Marks(double height, double gap = 5, double labelGap = 18)
    {
        var marks = new List<TimelineMark>();
        if (Total == 0 || height <= 0) return marks;
        double last = double.NegativeInfinity, lastLabel = double.NegativeInfinity;
        int? year = null;
        foreach (var m in Months)
        {
            var at = m.Start * height / Total;
            var first = m.Year != year;
            year = m.Year;
            var label = first && m.Year > 1970 && at - lastLabel >= labelGap && at <= height - 6 ? m.Year.ToString(CultureInfo.InvariantCulture) : null;
            if (at - last < gap && label is null) continue;
            marks.Add(new(at, first, label));
            last = at;
            if (label is not null) lastLabel = at;
        }
        return marks;
    }

    // ---- between the scroll position and a place in the gallery ----
    // The month shown is the one at the top of the screen. The last screenful can't be scrolled to the top, so there the line
    // that is read slides down to the bottom edge; otherwise the oldest files would never be reached.

    private static (double From, double To) LastScreen(double extent, double view)
    {
        var end = Math.Max(0, extent - view);
        return (Math.Max(0, end - view), end);
    }

    /// <summary>How far down the gallery the reading line is when scrolled to <paramref name="offset"/>.</summary>
    public static double LineAt(double offset, double extent, double view)
    {
        var (from, to) = LastScreen(extent, view);
        return offset <= from || to <= from ? offset : offset + (offset - from) / (to - from) * view;
    }

    /// <summary>The opposite: where to scroll so that the reading line is at <paramref name="line"/>.</summary>
    public static double OffsetFor(double line, double extent, double view)
    {
        var (from, to) = LastScreen(extent, view);
        if (line <= from || to <= from) return Math.Clamp(line, 0, to);
        return Math.Clamp(from + (line - from) / (1 + view / (to - from)), 0, to);
    }
}
