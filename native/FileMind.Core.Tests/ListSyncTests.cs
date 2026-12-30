using System.Collections.ObjectModel;
using FileMind.Core;
using Xunit;

namespace FileMind.Core.Tests;

public class ListSyncTests
{
    private static int Changes(string before, string after, out string result)
    {
        var shown = new ObservableCollection<char>(before);
        var changes = 0;
        shown.CollectionChanged += (_, _) => changes++;
        ListSync.Apply(shown, after.ToList(), c => c);
        result = new string([.. shown]);
        return changes;
    }

    [Theory]
    [InlineData("", "abc", 3)]
    [InlineData("abc", "abc", 0)]
    [InlineData("abc", "", 3)]
    [InlineData("abcdef", "acdef", 1)]          // one row left: only that one changes
    [InlineData("abc", "abcde", 2)]
    [InlineData("abcd", "axcd", 1)]
    [InlineData("abcd", "dcba", 4)]
    [InlineData("aabbcc", "abc", 3)]
    public void Ends_up_right_with_few_changes(string before, string after, int most)
    {
        var changes = Changes(before, after, out var result);
        Assert.Equal(after, result);
        Assert.True(changes <= most, $"{changes} changes");
    }

    private static string Merged(string before, string start, out List<string> changes)
    {
        var list = new ObservableCollection<string>(before.Select(c => c.ToString()));
        var seen = new List<string>();
        list.CollectionChanged += (_, e) => seen.Add($"{e.Action} {(e.NewItems ?? e.OldItems)![0]}");
        ListSync.Merge(list, start.Select(c => c.ToString()).ToList(), s => s.ToLowerInvariant(), (a, b) => a != b);
        changes = seen;
        return string.Concat(list);
    }

    [Theory]
    [InlineData("abcdef", "xabc", "xabcdef", "Add x")]             // new at the top: nothing else is redrawn
    [InlineData("abcdef", "acde", "acdef", "Remove b")]            // gone from the middle
    [InlineData("abcdef", "aBcd", "aBcdef", "Replace B")]          // the same file with new facts
    [InlineData("abcdef", "abcd", "abcdef", "")]
    [InlineData("abcdef", "cabd", "cabdef", "Remove c,Add c")]     // one file moved up
    [InlineData("", "ab", "ab", "Add a,Add b")]
    public void A_refresh_touches_only_what_changed(string before, string start, string after, string expected)
    {
        Assert.Equal(after, Merged(before, start, out var changes));
        Assert.Equal(expected, string.Join(",", changes));
    }

    [Fact]
    public void A_refresh_always_begins_as_asked_and_never_doubles()
    {
        var random = new Random(11);
        for (var n = 0; n < 1000; n++)
        {
            string Some(int most) => new([.. "abcdefghijkl".OrderBy(_ => random.Next()).Take(random.Next(most))]);
            var start = Some(9);
            var result = Merged(Some(12), start, out _);
            Assert.StartsWith(start, result);
            Assert.Equal(result.Length, result.Distinct().Count());
        }
    }

    [Fact]
    public void Removing_takes_exactly_the_named_rows()
    {
        var list = new ObservableCollection<int>(Enumerable.Range(0, 10));
        Assert.Equal(2, ListSync.Remove(list, new HashSet<int> { 3, 7, 42 }, i => i));
        Assert.Equal([0, 1, 2, 4, 5, 6, 8, 9], list);
    }

    [Fact]
    public void Always_ends_up_equal()
    {
        var random = new Random(7);
        for (var n = 0; n < 500; n++)
        {
            string Any() => new([.. Enumerable.Range(0, random.Next(12)).Select(_ => (char)('a' + random.Next(8)))]);
            var after = Any();
            Changes(Any(), after, out var result);
            Assert.Equal(after, result);
        }
    }
}
