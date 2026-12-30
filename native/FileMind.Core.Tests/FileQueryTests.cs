using System.Text.Json;
using FileMind.Core;
using Xunit;

namespace FileMind.Core.Tests;

public class FileQueryTests
{
    [Fact] public void FormatsFollowSearchAndNavigation()
    {
        var q = new FileQuery { Extension = ".pdf" };
        Assert.True(q.IsNarrowed);
        Assert.False(q.MediaOnlyActive);
        Assert.Contains("extension=.pdf", q.ToQueryString(10, 0));
        Assert.Equal(".pdf", q.Clone().ToSearchBody(["brief"], 10, 0)["extension"]);
    }

    [Fact] public void InvalidRangesDoNotReplaceResults()
    {
        var q = new FileQuery { MinSize = 80, MaxSize = 12 };
        Assert.NotNull(q.InvalidRange);
        q.MaxSize = 80;
        Assert.Null(q.InvalidRange);
        q.MinDuration = 5; q.MaxDuration = 2;
        Assert.NotNull(q.InvalidRange);
        q.ClearDetailFilters();
        Assert.Null(q.InvalidRange);
        q.After = 100; q.Before = 100;
        Assert.NotNull(q.InvalidRange);
    }

    [Fact] public void DirectoryScopesBothBrowseAndSearch()
    {
        var q = new FileQuery { DirectoryPath = "C:/Work & art/100%_A" };
        Assert.True(q.IsNarrowed);
        Assert.False(q.MediaOnlyActive);
        Assert.Contains("directory=C%3A%2FWork%20%26%20art%2F100%25_A", q.ToQueryString(10, 0));
        Assert.Equal(q.DirectoryPath, q.Clone().ToSearchBody(["sunset"], 10, 0)["directory"]);
    }

    [Fact] public void AppliesWhatTheEngineUnderstood()
    {
        var u = JsonSerializer.Deserialize<Understood>("""
            {"text":"a beach","filters":{"after":100.0,"before":200.0,"min_pixels":8294400,"min_duration":10,"aspect":"portrait"},
             "kinds":["video"],"color":"blue","source":null,"favourite":false,"chips":[{"key":"date","label":"Date","value":"1 Jan 1970"}]}
            """)!;
        var q = new FileQuery();
        var left = q.Apply(u);
        Assert.Equal("a beach", left);
        Assert.Equal("video", q.Kind);
        Assert.Equal(100, q.After);
        Assert.Equal(200, q.Before);
        Assert.Equal(8294400, q.MinPixels);
        Assert.Equal(10, q.MinDuration);
        Assert.Equal("portrait", q.Aspect);
        Assert.Equal("blue", q.Color);
        Assert.Equal("Date: 1 Jan 1970", u.Summary);
    }

    [Fact] public void SearchBodyCarriesTheClock()
    {
        var body = new FileQuery().ToSearchBody(["beach"], 10, 0);
        Assert.True(body.ContainsKey("now"));
        Assert.True(body.ContainsKey("utc_offset_min"));
        Assert.True(body.ContainsKey("day_first"));
    }

    [Fact] public void SoftHintsRideAlongWithWordsAndShowAsChips()
    {
        var u = JsonSerializer.Deserialize<Understood>("""
            {"text":"beach","filters":{},"kinds":[],"color":null,"soft":{"after":100.0,"before":200.0,"color":"red"},
             "chips":[{"key":"date","label":"Date","value":"Around March","soft":true},{"key":"color","label":"Colour (preferred)","value":"Red","soft":true},{"key":"text","label":"Text","value":"beach"}]}
            """)!;
        var q = new FileQuery();
        Assert.Equal("beach", q.Apply(u));
        Assert.Null(q.After);
        Assert.Equal(["Around March", "Red preferred"], q.SoftChips);
        var body = q.ToSearchBody(["beach"], 10, 0);
        var soft = Assert.IsType<Dictionary<string, object>>(body["soft"]);
        Assert.Equal(100.0, soft["after"]);
        Assert.Equal("red", soft["color"]);
    }

    [Fact] public void SoftHintsBecomeFiltersWhenThereAreNoWords()
    {
        var u = JsonSerializer.Deserialize<Understood>("""{"text":"","filters":{},"soft":{"after":100.0,"before":200.0}}""")!;
        var q = new FileQuery();
        Assert.Equal("", q.Apply(u));
        Assert.Equal(100.0, q.After); Assert.Equal(200.0, q.Before);
        Assert.Null(q.Soft);
    }

    [Fact] public void AClueCanBeTakenBackWithoutTouchingTheRest()
    {
        var q = new FileQuery();
        Assert.False(q.ToSearchBody(["a red car"], 10, 0).ContainsKey("ignore"));
        var earlier = q.Clone();
        q.TakeBack(new UnderstoodChip { Key = "color", Value = "Red" }, "a red car");
        q.TakeBack(new UnderstoodChip { Key = "date", Value = "Last week" }, "from last week | maybe");
        Assert.Empty(earlier.TakenBack);                                  // going back in history brings the clue back
        Assert.Equal(["color|a red car", "date|from last week | maybe"], Assert.IsAssignableFrom<IReadOnlyList<string>>(q.ToSearchBody(["a red car"], 10, 0)["ignore"]));
        q.KeepTakenBack(["from last week | maybe"]);                      // the first question is gone, and what was said about it
        Assert.Equal(["date|from last week | maybe"], q.TakenBack);
    }

    [Fact] public void ResultsSayWhyTheyAreHere()
    {
        var r = JsonSerializer.Deserialize<SearchResult>("""
            {"files":[{"id":1,"why":["9 minutes ago","Red"]},{"id":2}],"understood":[{"key":"color","label":"Colour","value":"Red","q":1}]}
            """)!;
        Assert.Equal("9 minutes ago  ·  Red", r.Files[0].WhyText);
        Assert.Equal("", r.Files[1].WhyText);
        Assert.Equal(1, r.Understood[0].Question);
        Assert.Equal("clear", JsonSerializer.Deserialize<Understood>("""{"text":"","command":"clear"}""")!.Command);
    }

    [Fact] public void EnginesWithoutSoftStillWork()
    {
        var u = JsonSerializer.Deserialize<Understood>("""{"text":"a cat","filters":{}}""")!;
        var q = new FileQuery();
        Assert.Equal("a cat", q.Apply(u));
        Assert.False(q.ToSearchBody(["a cat"], 10, 0).ContainsKey("soft"));
    }
}
