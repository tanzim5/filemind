namespace FileMind.Core;

/// <summary>Back and forward over the places actually visited, like a browser: going somewhere new drops the forward
/// list, going back and forward walks the list, and the current place can be updated in place (for example its scroll
/// position) without adding a step. Visiting the place you are already on adds nothing.</summary>
public sealed class NavHistory<T> where T : class
{
    private readonly List<T> _items = [];
    private readonly Func<T, T, bool> _same;
    private int _index = -1;

    /// <summary>The most places kept; the oldest are dropped first.</summary>
    public int Limit { get; }

    /// <param name="same">When two places count as the same one (default: Equals).</param>
    public NavHistory(Func<T, T, bool>? same = null, int limit = 100)
    {
        _same = same ?? ((a, b) => Equals(a, b));
        Limit = Math.Max(2, limit);
    }

    public T? Current => _index >= 0 ? _items[_index] : null;
    public bool CanGoBack => _index > 0;
    public bool CanGoForward => _index >= 0 && _index < _items.Count - 1;
    public int Count => _items.Count;
    public int Index => _index;

    /// <summary>Goes to a new place. Returns false (and changes nothing but the current entry) when it is the place already shown.</summary>
    public bool Visit(T place)
    {
        if (Current is { } cur && _same(cur, place)) { _items[_index] = place; return false; }
        if (_index < _items.Count - 1) _items.RemoveRange(_index + 1, _items.Count - _index - 1);
        _items.Add(place);
        _index = _items.Count - 1;
        if (_items.Count > Limit) { _items.RemoveAt(0); _index--; }
        return true;
    }

    /// <summary>Updates the place on screen (its scroll position, say) without making a new step.</summary>
    public void ReplaceCurrent(T place)
    {
        if (_index < 0) { Visit(place); return; }
        _items[_index] = place;
    }

    /// <summary>The place one step back, made current; null when there is none.</summary>
    public T? Back()
    {
        if (!CanGoBack) return null;
        _index--;
        return _items[_index];
    }

    /// <summary>The place one step forward, made current; null when there is none.</summary>
    public T? Forward()
    {
        if (!CanGoForward) return null;
        _index++;
        return _items[_index];
    }

    public void Clear() { _items.Clear(); _index = -1; }
}
