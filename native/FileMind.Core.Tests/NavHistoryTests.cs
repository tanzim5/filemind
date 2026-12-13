using FileMind.Core;
using Xunit;

namespace FileMind.Core.Tests;

public class NavHistoryTests
{
    private sealed record Place(string Page, string State = "", double Scroll = 0);
    private static NavHistory<Place> New() => new((a, b) => a.Page == b.Page && a.State == b.State);

    [Fact] public void EmptyHistoryCannotMove()
    {
        var h = New();
        Assert.Null(h.Current);
        Assert.False(h.CanGoBack);
        Assert.False(h.CanGoForward);
        Assert.Null(h.Back());
        Assert.Null(h.Forward());
    }

    [Fact] public void BackAndForwardWalkTheVisitedPlaces()
    {
        var h = New();
        h.Visit(new("library"));
        h.Visit(new("discover"));
        h.Visit(new("spaces"));
        Assert.Equal("discover", h.Back()!.Page);
        Assert.Equal("library", h.Back()!.Page);
        Assert.False(h.CanGoBack);
        Assert.True(h.CanGoForward);
        Assert.Equal("discover", h.Forward()!.Page);
        Assert.Equal("spaces", h.Forward()!.Page);
        Assert.False(h.CanGoForward);
    }

    [Fact] public void VisitingAfterGoingBackDropsTheForwardList()
    {
        var h = New();
        h.Visit(new("library")); h.Visit(new("discover")); h.Visit(new("spaces"));
        h.Back(); h.Back();
        Assert.True(h.Visit(new("duplicates")));
        Assert.False(h.CanGoForward);
        Assert.Equal(2, h.Count);
        Assert.Equal("library", h.Back()!.Page);
    }

    [Fact] public void VisitingTheSamePlaceAddsNoStep()
    {
        var h = New();
        h.Visit(new("library"));
        Assert.False(h.Visit(new("library", "", 120)));
        Assert.Equal(1, h.Count);
        Assert.Equal(120, h.Current!.Scroll);
        Assert.True(h.Visit(new("library", "kind=video")));
        Assert.Equal(2, h.Count);
    }

    [Fact] public void ReplaceCurrentKeepsTheScrollForComingBack()
    {
        var h = New();
        h.Visit(new("library", "q=cat"));
        h.ReplaceCurrent(new("library", "q=cat", 900));
        h.Visit(new("viewer", "42"));
        var back = h.Back()!;
        Assert.Equal("library", back.Page);
        Assert.Equal(900, back.Scroll);
        Assert.True(h.CanGoForward);
    }

    [Fact] public void ReplaceCurrentOnEmptyHistoryVisits()
    {
        var h = New();
        h.ReplaceCurrent(new("library"));
        Assert.Equal(1, h.Count);
        Assert.Equal("library", h.Current!.Page);
    }

    [Fact] public void TheOldestPlacesAreDroppedPastTheLimit()
    {
        var h = new NavHistory<Place>((a, b) => a.Page == b.Page, limit: 3);
        h.Visit(new("a")); h.Visit(new("b")); h.Visit(new("c")); h.Visit(new("d"));
        Assert.Equal(3, h.Count);
        Assert.Equal("c", h.Back()!.Page);
        Assert.Equal("b", h.Back()!.Page);
        Assert.False(h.CanGoBack);
    }

    [Fact] public void ClearForgetsEverything()
    {
        var h = New();
        h.Visit(new("library")); h.Visit(new("discover"));
        h.Clear();
        Assert.Null(h.Current);
        Assert.Equal(0, h.Count);
        Assert.False(h.CanGoBack);
    }
}
