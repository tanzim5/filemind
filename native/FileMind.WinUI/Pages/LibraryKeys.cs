using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;

namespace FileMind.Pages;

/// <summary>The gallery from the keyboard: Tab goes in, the arrows go to the tile that lies in that direction, Enter opens, Space looks,
/// Ctrl+Space ticks, Shift with an arrow ticks along the way, and the menu key opens the menu.</summary>
public sealed partial class LibraryPage
{
    /// <summary>The tile the keyboard is on.</summary>
    private TileVm? KeyTile => XamlRoot is { } root && FocusManager.GetFocusedElement(root) is Pressable { Tag: TileVm tile } ? tile : null;

    private const double UnderToolbar = 88;                 // the gallery starts below the toolbar, and tiles pass beneath it
    private TileVm? _lastKeyTile;
    private int _keyAt;

    private void HookKeys()
    {
        TileRepeater.TabFocusNavigation = KeyboardNavigationMode.Once;
        TileRepeater.KeyDown += Tiles_KeyDown;
        // The tile the keyboard is on goes away (deleted, hidden): the one that takes its place is next.
        TileRepeater.ElementClearing += (_, e) =>
        {
            if (e.Element is not Pressable gone || XamlRoot is not { } root || !ReferenceEquals(FocusManager.GetFocusedElement(root), gone)) return;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                // A recycled tile keeps the focus and still says what it showed last.
                if (IsLoaded && _tiles.Count > 0 && (KeyTile is not { } on || !_tiles.Contains(on)) && FocusManager.GetFocusedElement(XamlRoot) is not TextBox) GoTo(Math.Min(_keyAt, _tiles.Count - 1), false);
            });
        };
        // Tab would go into whichever tile was built first; it should be the one it was on, or the first one in view.
        TileRepeater.GettingFocus += (_, e) =>
        {
            if (e.NewFocusedElement is not Pressable { Tag: TileVm incoming } || ReferenceEquals(incoming, _lastKeyTile) || e.OldFocusedElement is Pressable { Tag: TileVm } || e.Direction is FocusNavigationDirection.None) return;
            var at = _lastKeyTile is { } last && Layout.Built.FirstOrDefault(i => i < _tiles.Count && _tiles[i] == last, -1) is >= 0 and var there && InView(there) ? there
                : Layout.Built.Where(i => i < _tiles.Count && InView(i)).DefaultIfEmpty(-1).Min();
            if (at >= 0 && TileRepeater.TryGetElement(at) is { } tile && tile != e.NewFocusedElement) e.TrySetNewFocusedElement(tile);
        };
        // Moving the focus scrolls by itself, but only just into view, which is under the toolbar here. GoTo does it instead.
        TileRepeater.BringIntoViewRequested += (_, e) => { if (e.TargetElement is Pressable { Tag: TileVm }) e.Handled = true; };
    }

    private bool InView(int index) => Layout.RectOf(index) is { } r && r.Y >= TileScroll.VerticalOffset - 1 && r.Y < TileScroll.VerticalOffset + TileScroll.ViewportHeight - UnderToolbar;

    private void Tiles_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (KeyTile is not { } tile || _tiles.IndexOf(tile) is not (>= 0 and var at)) return;
        bool shift = Held(VirtualKey.Shift), ctrl = Held(VirtualKey.Control);
        if (ctrl && !shift && e.Key is VirtualKey.PageUp or VirtualKey.PageDown)
        {
            e.Handled = true;
            _ = JumpMonth(e.Key == VirtualKey.PageDown ? 1 : -1);
            return;
        }
        if (Towards(at, e.Key) is { } next)
        {
            e.Handled = true;
            if (next == at) return;
            if (shift)
            {
                var (from, to) = (Math.Min(at, next), Math.Max(at, next));
                if (e.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down) { SetChecked(_tiles[at], true); SetChecked(_tiles[next], true); }
                else for (var i = from; i <= to; i++) SetChecked(_tiles[i], true);
                _lastChecked = next;
                AfterSelectionChange();
            }
            GoTo(next, smooth: !e.KeyStatus.WasKeyDown);
            return;
        }
        switch (e.Key)
        {
            case VirtualKey.Space when ctrl: ToggleCheck(tile); break;
            case VirtualKey.Application:
            case VirtualKey.F10 when shift:
                if (TileRepeater.TryGetElement(at) is FrameworkElement on) ShowTileMenu(tile, on, new Point(on.ActualWidth / 2, Math.Min(60, on.ActualHeight / 2)));
                break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>The tile that a key leads to, by where the tiles lie; the same one at the edge. Null for other keys.</summary>
    internal int? Towards(int from, VirtualKey key)
    {
        if (Layout.RectOf(from) is not { } r) return null;
        double cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, view = Math.Max(300, TileScroll.ViewportHeight - UnderToolbar), reach = Math.Max(view, r.Height) + 1200;
        // The best of the tiles in an area: the least of (how far that way, how far to the side).
        int? Best(Rect area, Func<Rect, bool> ok, Func<Rect, (double, double)> far)
        {
            var found = Layout.Near(area).Where(t => t.Index != from && t.Index < _tiles.Count && ok(t.Rect)).ToList();
            return found.Count == 0 ? null : found.MinBy(t => far(t.Rect)).Index;
        }
        Rect Area(double x, double top, double w, double bottom) => new(Math.Max(0, x), Math.Max(0, top), Math.Max(1, w), Math.Max(1, bottom - Math.Max(0, top)));
        double Side(Rect t) => Math.Abs(t.X + t.Width / 2 - cx);
        switch (key)
        {
            case VirtualKey.Home: return 0;
            case VirtualKey.End: return _tiles.Count - 1;
            case VirtualKey.Down: return Best(Area(r.X + 1, r.Bottom, r.Width - 2, r.Bottom + reach), t => t.Y >= r.Bottom - 1, t => (t.Y, Side(t))) ?? from;
            case VirtualKey.Up: return Best(Area(r.X + 1, r.Y - reach, r.Width - 2, r.Y), t => t.Bottom <= r.Y + 1, t => (-t.Bottom, Side(t))) ?? from;
            case VirtualKey.Right:
                return Best(Area(r.Right, r.Y, 100000, r.Bottom), t => t.X >= r.Right - 1, t => (t.X, Math.Abs(t.Y + t.Height / 2 - cy)))
                    ?? Best(Area(0, r.Y, 100000, r.Bottom + reach), t => t.X < 1 && t.Y > r.Y + 1, t => (t.Y, 0)) ?? from;
            case VirtualKey.Left:
                return Best(Area(0, r.Y, r.X, r.Bottom), t => t.Right <= r.X + 1, t => (-t.X, Math.Abs(t.Y + t.Height / 2 - cy)))
                    ?? Best(Area(0, r.Y - reach, 100000, r.Bottom), t => t.Y < r.Y - 1 && t.Right > Layout.Width - 2, t => (-t.Y, 0)) ?? from;
            case VirtualKey.PageDown: return Best(Area(r.X + 1, r.Y + view * .5, r.Width - 2, r.Y + view * 1.5), t => t.Y > r.Y, t => (Math.Abs(t.Y - r.Y - view), Side(t))) ?? _tiles.Count - 1;
            case VirtualKey.PageUp: return Best(Area(r.X + 1, r.Y - view * 1.5, r.Width - 2, r.Y - view * .5), t => t.Y < r.Y, t => (Math.Abs(r.Y - t.Y - view), Side(t))) ?? 0;
            default: return null;
        }
    }

    /// <summary>Puts the keyboard on a tile and scrolls no further than it takes to see it whole.</summary>
    internal bool GoTo(int index, bool smooth)
    {
        if (Layout.RectOf(index) is not { } r) return false;
        double offset = TileScroll.VerticalOffset, room = TileScroll.ViewportHeight - UnderToolbar;
        var y = r.Y < offset || r.Height > room ? r.Y - 4 : r.Bottom + 28 > offset + room ? r.Bottom + 28 - room : offset;
        if (Math.Abs(y - offset) > 1) TileScroll.ChangeView(null, Math.Max(0, y), null, !smooth || Math.Abs(y - offset) > room * 1.5);
        // A distant jump recycles the focused element. Finish that layout before
        // requesting focus so GettingFocus cannot redirect it to the first visible tile.
        if (Math.Abs(y - offset) > room * 1.5) TileScroll.UpdateLayout();
        var tile = TileRepeater.GetOrCreateElement(index);
        (_lastKeyTile, _keyAt) = (_tiles[index], index);
        if (tile.Focus(FocusState.Keyboard)) return true;
        tile.UpdateLayout();                                // one that was only just made
        return tile.Focus(FocusState.Keyboard);
    }

    internal void OpenTile(TileVm tile) => App.Window?.OpenViewer(new ViewerRequest(tile.Item, _tiles.Select(t => t.Item).ToList()));

    /// <summary>Screenshot helper: walks through the gallery as the keys would.</summary>
    internal async Task DevKeysAsync()
    {
        await Task.Delay(2500);
        var on = 0;
        GoTo(0, false);
        foreach (var key in new[] { VirtualKey.Right, VirtualKey.Right, VirtualKey.Right, VirtualKey.Down, VirtualKey.Down, VirtualKey.Left, VirtualKey.Left, VirtualKey.Left, VirtualKey.Up, VirtualKey.PageDown, VirtualKey.PageDown, VirtualKey.PageUp, VirtualKey.End, VirtualKey.Home })
        {
            FrameWatch.Mark("key " + key);
            var next = Towards(on, key) ?? on;
            var (a, b) = (Layout.RectOf(on)!.Value, Layout.RectOf(next)!.Value);
            var took = GoTo(next, true);
            await Task.Delay(450);
            App.Log("dev-keys", null, $"{key}: {on} ({a.X:0},{a.Y:0}) -> {next} ({b.X:0},{b.Y:0}), focus {took}/{(KeyTile is { } k ? _tiles.IndexOf(k) : -1)}, whole in view {InView(next)}: {KeyTile?.SpokenName}");
            on = next;
        }
        // Held down: a step for every repeat, as fast as Windows sends them.
        FrameWatch.Mark("hold down");
        for (var i = 0; i < 90; i++) { var next = Towards(on, VirtualKey.Down) ?? on; GoTo(next, false); on = next; await Task.Delay(33); }
        FrameWatch.Mark("held");
        App.Log("dev-keys", null, $"held down 3 s: now on {on} of {_tiles.Count}, focus {KeyTile == _tiles[on]}, whole in view {InView(on)}");
        GoTo(Towards(0, VirtualKey.Down) ?? 0, false);
        if (Environment.GetEnvironmentVariable("FILEMIND_DEV_BIN") is not { Length: > 0 }) return;      // only with a library made for it
        await Task.Delay(500);
        var (at, was, after) = (_keyAt, KeyTile?.Item.Id, _tiles[_keyAt + 1].Item.Id);
        await DeleteIdsAsync([was!.Value], "", "", "", false);
        await Task.Delay(700);
        App.Log("dev-keys", null, $"deleted {was} at {at}: the keyboard is on {KeyTile?.Item.Id}, the next one was {after}");
        await (App.Window?.DevUndoAsync() ?? Task.CompletedTask);
        await Task.Delay(700);
        App.Log("dev-keys", null, $"undone: the keyboard is on {KeyTile?.Item.Id}, {_tiles.Count(t => t.Item.Id == was)} tile for {was}");
    }
}
