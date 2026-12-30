using System.Globalization;
using System.Text.RegularExpressions;

namespace FileMind.Core;

/// <summary>Dates and times the way this person's Windows writes them: order, separators, month names, 12 or 24 hours.
/// The month is a short word, so 5/8 can never be read the wrong way round.</summary>
public static class Dates
{
    /// <summary>"25 Dec 2026", "Dec 25, 2026", "25. Dez 2026", "2026年12月25日".</summary>
    public static string Day(DateTime d) => d.ToString(DayPattern(Culture.DateTimeFormat.LongDatePattern), Culture);
    /// <summary>The same without the year: "25 Dec".</summary>
    public static string DayOfYear(DateTime d) => d.ToString(Short(Culture.DateTimeFormat.MonthDayPattern), Culture);
    /// <summary>"Dec 2026".</summary>
    public static string Month(DateTime d) => d.ToString(Short(Culture.DateTimeFormat.YearMonthPattern), Culture);
    public static string DayAndTime(DateTime d) => $"{Day(d)}, {d.ToString("t", Culture)}";
    public static string Day(double unixSeconds) => Day(DateTimeOffset.FromUnixTimeSeconds((long)unixSeconds).LocalDateTime);

    private static CultureInfo Culture => CultureInfo.CurrentCulture;

    /// <summary>Windows' long date without the day of the week, with a short month.</summary>
    public static string DayPattern(string longDate)
    {
        var p = Regex.Replace(longDate, @"('[^']*')?[\s,.،]*d{3,4}[\s,.،]*", m => m.Index == 0 || m.Index + m.Length == longDate.Length ? "" : " ");
        return Short(p.Trim(' ', ',', '،'));
    }

    private static string Short(string pattern) => pattern.Contains("MMMM") ? pattern.Replace("MMMM", "MMM") : pattern;
}
