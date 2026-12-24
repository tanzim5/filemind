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
