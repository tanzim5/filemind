using FileMind.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace FileMind.Pages;

/// <summary>Takes of one picture show as one tile. Its badge opens the others beside it, in place.</summary>
public sealed partial class LibraryPage
{
    /// <summary>How many tiles stand for themselves: the ones beside an open stack are not part of the list the engine pages through.</summary>
    private int Counted => _tiles.Count(t => !t.Loose);

    private void Stack_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;                                                                           // not a tap on the tile
        if (Vm(sender) is { } tile) _ = ToggleStackAsync(tile);
    }

    private async Task ToggleStackAsync(TileVm tile)
    {
        if (tile.Loose) tile = _tiles.FirstOrDefault(t => t.Open && t.Item.Takes!.Contains(tile.Item.Id)) ?? tile;
        if (!tile.IsStack || AppRuntime.Current.Api is null) return;
        if (tile.Open)
        {
            tile.Open = false;
            for (var i = _tiles.IndexOf(tile) + 1; i < _tiles.Count && _tiles[i].Loose; ) _tiles.RemoveAt(i);
            return;
        }
        var ct = _cts.Token;
        try
        {
            var files = (await Api.ResolveAsync(tile.Item.Takes!.Where(i => i != tile.Item.Id))).Files;
            var at = _tiles.IndexOf(tile);
            if (ct.IsCancellationRequested || at < 0 || tile.Open) return;
            tile.Open = true;
            foreach (var f in files.OrderByDescending(f => f.Mtime)) _tiles.Insert(++at, NewLoose(f));
        }
        catch (Exception ex) { App.Log("stack", ex, ex.Message); }
    }

    private TileVm NewLoose(FileItem f) { var t = NewTile(f); t.Loose = true; return t; }

    /// <summary>What the page should show for these files: a stack that is open stays open.</summary>
    private List<TileVm> TilesFor(List<FileItem> files)
    {
        var open = _tiles.Where(t => t.Open).Select(t => t.Item.Id).ToHashSet();
        if (open.Count == 0) return files.Select(NewTile).ToList();
        var loose = _tiles.Where(t => t.Loose).ToDictionary(t => t.Item.Id);
        var list = new List<TileVm>(files.Count + loose.Count);
        foreach (var f in files)
        {
            var tile = NewTile(f);
            list.Add(tile);
            if (!open.Contains(f.Id) || !tile.IsStack) continue;
            tile.Open = true;
            list.AddRange(f.Takes!.Where(i => i != f.Id && loose.ContainsKey(i)).Select(i => loose[i]));
        }
        return list;
    }

    /// <summary>Files are going: stacks they were in get smaller, and where the one on top goes the next one takes its place.</summary>
    private int LetTakesGo(HashSet<int> ids)
    {
        var heirs = 0;
        for (var i = 0; i < _tiles.Count; i++)
        {
            var tile = _tiles[i];
            if (tile.Item.Takes is not { } takes || !takes.Any(ids.Contains)) continue;
            var left = takes.Where(t => !ids.Contains(t)).ToList();
            if (!ids.Contains(tile.Item.Id)) { tile.SetTakes(left); continue; }
            if (left.Count == 0) continue;
            heirs++;
            if (tile.Open && _tiles.Skip(i + 1).TakeWhile(t => t.Loose).FirstOrDefault(t => left.Contains(t.Item.Id)) is { } next)
            {
                next.Loose = false;
                next.SetTakes(left);
                next.Open = next.IsStack;
            }
            else _ = ShowHeirAsync(i, left);
        }
        return heirs;
    }

    private async Task ShowHeirAsync(int at, List<int> left)
    {
        var ct = _cts.Token;
        try
        {
            if ((await Api.ResolveAsync([left[0]])).Files.FirstOrDefault() is not { } f || ct.IsCancellationRequested || _tiles.Any(t => t.Item.Id == f.Id)) return;
            f.Takes = left.Count > 1 ? left : null;
            _tiles.Insert(Math.Min(at, _tiles.Count), NewTile(f));
        }
        catch (Exception ex) { App.Log("stack-heir", ex, ex.Message); }
    }

    /// <summary>The other takes of this one, whether its stack is open or closed.</summary>
    private List<int> OtherTakes(TileVm tile)
    {
        var takes = tile.Loose ? _tiles.FirstOrDefault(t => t.Open && t.Item.Takes!.Contains(tile.Item.Id))?.Item.Takes : tile.Item.Takes;
        return takes?.Where(i => i != tile.Item.Id).ToList() ?? [];
    }

    private async Task KeepOnlyAsync(TileVm tile)
    {
        var rest = OtherTakes(tile);
        if (rest.Count == 0) return;
        await DeleteIdsAsync(rest, $"Keep “{tile.Name}” only?", $"The other {(rest.Count == 1 ? "take goes" : $"{rest.Count:N0} takes go")} to the Recycle Bin.", rest.Count == 1 ? "Bin the other" : "Bin the rest");
    }

    /// <summary>Kept or rejected in the viewer.</summary>
    internal void MarksChanged(int id) => _tiles.FirstOrDefault(t => t.Item.Id == id)?.MarksChanged();

    /// <summary>The rejected files are on their way onto the page: they arrive selected, so one press bins them all.</summary>
    internal async Task SelectOnArrivalAsync(string tag)
    {
        for (var i = 0; i < 60 && !(IsLoaded && _q.Tag == tag && !_loading && !_kept && _tiles.Count > 0); i++) await Task.Delay(50);
        if (_q.Tag == tag && _tiles.Count > 0) await SelectAllAsync();
    }

    /// <summary>A setting changed what the list holds: show it anew, now or on the way back.</summary>
    internal void ListAgain() { _shownKey = ""; if (_ready && IsLoaded) _ = ReloadAsync(); }

    /// <summary>Screenshot helper, for a library made for it: bins takes without asking. The whole list is written down after each step.</summary>
    public async Task DevBinAsync(Func<Task> undo)
    {
        var tile = _tiles.First(t => t.Item.Takes?.Count >= 4);
        var takes = tile.Item.Takes!.ToList();
        string Row() => string.Join(" ", _tiles.Select(t => $"{t.Item.Id}{(t.IsStack ? $"[{t.Item.Takes!.Count}]" : "")}{(t.Open ? "+" : "")}{(t.Loose ? "~" : "")}"));
        void Say(string what) => App.Log("dev-bin", null, $"{what}: {Counted} of {_total} tiles, {_every} files, same as the engine's list: {_offset == Counted}\n   {Row()}");
        Say($"stack {tile.Item.Id} = {string.Join(",", takes)}");
        async Task Step(string what, Func<Task> run) { FrameWatch.Mark(what); await run(); await Task.Delay(700); Say(what); }
        await Step("bin the top of a closed stack", () => DeleteIdsAsync([takes[0]], ask: false));
        await Step("undo", undo);
        tile = _tiles.First(t => t.Item.Takes?.Contains(takes[0]) == true);
        await Step("open", () => ToggleStackAsync(tile));
        await Step("bin the top of an open stack", () => DeleteIdsAsync([tile.Item.Id], ask: false));
        await Step("undo", undo);
        tile = _tiles.First(t => t.Item.Takes?.Contains(takes[0]) == true);
        await Step("keep one, bin the rest", () => DeleteIdsAsync(OtherTakes(tile), ask: false));
        await Step("undo", undo);
        FrameWatch.Mark("done");
    }

    public void DevOpenFirst() => App.Window?.OpenViewer(new ViewerRequest(_tiles[0].Item, _tiles.Select(t => t.Item).ToList()));

    /// <summary>Screenshot helper: puts a label on the first three files.</summary>
    public Task DevMarkAsync() => ApplyLabelAsync(_tiles.Take(3).Select(t => t.Item.Id).ToList(), "purple");

    /// <summary>Screenshot helper: opens the first stack of at least this many takes.</summary>
    public async Task DevStackAsync(int least)
    {
        if (_tiles.FirstOrDefault(t => t.Item.Takes?.Count >= least) is not { } tile) { App.Log("dev-stack", null, "no stack here"); return; }
        if (Layout.RectOf(_tiles.IndexOf(tile)) is { } place) ScrollTo(Math.Max(0, place.Y - 60));
        await Task.Delay(1500);
        if (Environment.GetEnvironmentVariable("FILEMIND_DEV_ASK") is { Length: > 0 }) { await KeepOnlyAsync(tile); return; }
        FrameWatch.Mark("open a stack");
        await ToggleStackAsync(tile);
        await Task.Delay(800);
        FrameWatch.Mark("open");
        App.Log("dev-stack", null, $"{tile.Item.Takes!.Count} takes at {_tiles.IndexOf(tile)}, {_tiles.Count(t => t.Loose)} shown beside it, {_tiles.Count} tiles, {_total} in the list, {_every} files");
    }
}
