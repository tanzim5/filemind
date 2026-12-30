using System.Text.Json;
using FileMind.Core;
using Xunit;

namespace FileMind.Core.Tests;

public class TakesTests
{
    [Fact]
    public void Lists_and_searches_ask_for_stacks_but_what_is_about_to_go_is_shown_one_by_one()
    {
        Assert.Contains("stacks=true", new FileQuery().ToQueryString(10, 0));
        Assert.True((bool)new FileQuery().ToSearchBody(["a boat"], 10, 0)["stacks"]!);
        var rejected = new FileQuery { Tag = TagInfo.Rejected };
        Assert.DoesNotContain("stacks", rejected.ToQueryString(10, 0));
        Assert.False(rejected.ToSearchBody(["a boat"], 10, 0).ContainsKey("stacks"));
    }

    [Fact]
    public void A_page_says_how_many_files_its_tiles_stand_for()
    {
        var page = JsonSerializer.Deserialize<FilesPage>("""{"total": 2, "every": 6, "files": [{"id": 7, "takes": [7, 3, 9]}, {"id": 8}]}""")!;
        Assert.Equal((2, 6), (page.Total, page.Every));
        Assert.Equal([7, 3, 9], page.Files[0].Takes!);
        Assert.Null(page.Files[1].Takes);
    }

    [Theory]
    [InlineData(3, 3, "Undone: Moved 3 files")]
    [InlineData(1, 3, "Undone for 1 of 3: Moved 3 files")]
    [InlineData(0, 3, "Couldn't undo: Moved 3 files")]
    public void An_undo_says_what_really_came_back(int done, int of, string said) =>
        Assert.Equal(said, new UndoStep { Text = "Moved 3 files", Done = done, Of = of }.Outcome);
}
