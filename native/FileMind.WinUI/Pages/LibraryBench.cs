using FileMind.Core;

namespace FileMind.Pages;

public sealed partial class LibraryPage
{
    /// <summary>Every tile that is on screen has its picture.</summary>
    internal bool DevPicturesIn => !IsLoaded || !_loading && Layout.Built.All(i => i >= _tiles.Count || _tiles[i].Item is { HasThumb: false } || _tiles[i].IsWord || _tiles[i].PictureReady);

    /// <summary>What <see cref="ClickBench"/> does in the Library.</summary>
    internal IEnumerable<(string, Func<Task>)> DevSteps(MainWindow window, Action<string> select)
    {
        async Task Glide(int pages)
        {
            for (var i = 0; i < Math.Abs(pages); i++) { TileScroll.ChangeView(null, TileScroll.VerticalOffset + Math.Sign(pages) * TileScroll.ViewportHeight * .8, null, false); await Task.Delay(140); }
        }
        yield return ("nothing", () => Task.CompletedTask);
        if (Environment.GetEnvironmentVariable("FILEMIND_DEV_STEPS") == "panels")
        {
            var rounds = int.TryParse(Environment.GetEnvironmentVariable("FILEMIND_DEV_ROUNDS"), out var requested) ? Math.Clamp(requested, 1, 200) : 12;
            for (var i = 1; i <= rounds; i++)
            {
                yield return ("filters", () => { FiltersBtn.Flyout.ShowAt(FiltersBtn); return Task.CompletedTask; });
                yield return ("filters shut", () => { FiltersBtn.Flyout.Hide(); return Task.CompletedTask; });
                yield return ("settings", () => { select("settings"); return Task.CompletedTask; });
                yield return ("back", window.GoBackAnyAsync);
                using var proc = System.Diagnostics.Process.GetCurrentProcess();
                App.Log("panels", null, $"round {i} private {proc.PrivateMemorySize64 >> 20} MiB managed {GC.GetTotalMemory(false) >> 20} MiB handles {proc.HandleCount}");
            }
            yield break;
        }
        if (Environment.GetEnvironmentVariable("FILEMIND_DEV_STEPS") == "viewer")
        {
            foreach (var kind in new[] { "image", "video", "image", "video", "video" })
            {
                var tile = _tiles.FirstOrDefault(t => t.Item?.Kind == kind);
                if (tile == null) { App.Log("bench", null, $"Skipped missing {kind}"); continue; }
                if (kind == "video") ViewerPage.WarmVideo();
                yield return ("open " + kind, () => { OpenTile(tile); return Task.CompletedTask; });
                yield return ("next", () => { window.DevViewer?.DevNext(); return Task.CompletedTask; });
                yield return ("next", () => { window.DevViewer?.DevNext(); return Task.CompletedTask; });
                yield return ("back", window.GoBackAnyAsync);
            }
            yield break;
        }
        if (Environment.GetEnvironmentVariable("FILEMIND_DEV_STEPS") == "sounds")
        {
            yield return ("sounds", () => SetKind("audio"));
            yield return ("scroll down", () => Glide(8));
            yield return ("scroll up", () => Glide(-8));
            yield return ("all", () => SetKind("all"));
            yield return ("sounds", () => SetKind("audio"));
            yield return ("play", () => AudioCard.DevPlayAsync(TileRepeater));
            yield return ("pause", () => AudioCard.DevPlayAsync(TileRepeater));
            yield return ("play on", () => AudioCard.DevPlayAsync(TileRepeater));
            yield return ("scroll down", () => Glide(8));
            yield break;
        }
        if (Environment.GetEnvironmentVariable("FILEMIND_DEV_STEPS") == "quick" && App.Launcher is { } quick)
        {
            foreach (var step in quick.DevSteps()) yield return step;
            yield break;
        }
        yield return ("videos", () => SetKind("video"));
        yield return ("photos", () => SetKind("image"));
        yield return ("all", () => SetKind("all"));
        yield return ("red", () => GoAsync(() => _q.Color = "red"));
        yield return ("red off", () => GoAsync(() => _q.Color = null));
        if (_sources.Count > 0)
            yield return ("source", () => GoAsync(() => _q.Source = _sources.OrderByDescending(s => s.Count).First().Key));
        else App.Log("bench", null, "Skipped missing source");
        yield return ("home", () => { window.GoHome(); return Task.CompletedTask; });
        yield return ("file types", () =>
        {
            var chips = _hidePanel.TypeChips;
            if (_hidePanel.MoreTypes.Children.Count > 0)
            {
                _hidePanel.ToggleMoreTypes();
                App.Log("sidebar", null, $"overflow={_hidePanel.MoreTypes.Children.Count} expanded={_hidePanel.MoreTypes.Visibility}");
                _hidePanel.ToggleMoreTypes();
                App.Log("sidebar", null, $"compact={_hidePanel.MoreTypes.Visibility}");
            }
            App.Log("sidebar", null, $"formats={chips.Children.Count} width={chips.ActualWidth} height={chips.ActualHeight}");
            return Task.CompletedTask;
        });
        yield return ("suggestions", HistoryAsync);
        yield return ("close list", () => { CloseHistory(); return Task.CompletedTask; });
        yield return ("filters", () => { FiltersBtn.Flyout.ShowAt(FiltersBtn); return Task.CompletedTask; });
        yield return ("filters shut", () => { FiltersBtn.Flyout.Hide(); return Task.CompletedTask; });
        yield return ("filters again", () => { FiltersBtn.Flyout.ShowAt(FiltersBtn); return Task.CompletedTask; });
        yield return ("filters shut", () => { FiltersBtn.Flyout.Hide(); return Task.CompletedTask; });
        yield return ("by size", () => GoAsync(() => _q.Sort = "size"));
        yield return ("by date", () => GoAsync(() => _q.Sort = "mtime"));
        yield return ("bigger", () => { SetSize(Settings.TileSize + 40); return Task.CompletedTask; });
        yield return ("smaller", () => { SetSize(Settings.TileSize - 40); return Task.CompletedTask; });
        yield return ("search", () => ApplySmartAsync("red car at night"));
        yield return ("search again", () => ApplySmartAsync("a person walking"));
        yield return ("home", () => { window.GoHome(); return Task.CompletedTask; });
        yield return ("scroll down", () => Glide(8));
        yield return ("scroll up", () => Glide(-8));
        foreach (var kind in new[] { "image", "video" })
        {
            var tile = _tiles.FirstOrDefault(t => t.Item?.Kind == kind);
            if (tile == null) { App.Log("bench", null, $"Skipped missing {kind}"); continue; }
            yield return (kind == "image" ? "open a picture" : "open a video", () => { OpenTile(tile); return Task.CompletedTask; });
            yield return ("back", window.GoBackAnyAsync);
        }
        foreach (var page in new[] { "folders", "library", "discover", "library", "spaces", "library", "duplicates", "library", "folders", "discover", "duplicates", "library" })
            yield return (page, () => { select(page); return Task.CompletedTask; });
        yield return ("settings", () => { select("settings"); return Task.CompletedTask; });
        yield return ("back", window.GoBackAnyAsync);
    }
}
