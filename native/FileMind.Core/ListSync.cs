using System.Collections.ObjectModel;

namespace FileMind.Core;

/// <summary>Turns the list on screen into a new one with as few changes as possible, so only rows that differ are redrawn.</summary>
public static class ListSync
{
    public static void Apply<T, TKey>(ObservableCollection<T> shown, IReadOnlyList<T> wanted, Func<T, TKey> key)
    {
        var same = EqualityComparer<TKey>.Default;
        for (var i = 0; i < wanted.Count; i++)
        {
            var want = key(wanted[i]);
            if (i < shown.Count && same.Equals(key(shown[i]), want)) continue;
            if (i + 1 < shown.Count && same.Equals(key(shown[i + 1]), want)) shown.RemoveAt(i);      // one row dropped out: the rest moves up
            else if (i < shown.Count) shown[i] = wanted[i];
            else shown.Add(wanted[i]);
        }
        while (shown.Count > wanted.Count) shown.RemoveAt(shown.Count - 1);
    }

    /// <summary>The same for a long list where things arrive or leave in the middle: whatever stays keeps its own row, so a grid
    /// with new files at the top doesn't redraw the ones below them. <paramref name="start"/> is how the list now begins; rows
    /// that come after it are left alone. A row whose facts <paramref name="changed"/> is replaced.</summary>
    public static void Merge<T, TKey>(ObservableCollection<T> shown, IReadOnlyList<T> start, Func<T, TKey> key, Func<T, T, bool> changed) where TKey : notnull
    {
        var same = EqualityComparer<TKey>.Default;
        var want = new HashSet<TKey>(start.Count);
        foreach (var w in start) want.Add(key(w));
        var have = new HashSet<TKey>(shown.Count);
        foreach (var s in shown) have.Add(key(s));
        for (var i = 0; i < start.Count; i++)
        {
            var k = key(start[i]);
            // The wanted row is further down and the one here has no place in the new start: it has gone.
            while (have.Contains(k) && i < shown.Count && !want.Contains(key(shown[i]))) shown.RemoveAt(i);
            if (i < shown.Count && same.Equals(key(shown[i]), k))
            {
                if (changed(shown[i], start[i])) shown[i] = start[i];
                continue;
            }
            if (have.Contains(k))
                for (var j = i + 1; j < shown.Count; j++)
                    if (same.Equals(key(shown[j]), k)) { shown.RemoveAt(j); break; }
            shown.Insert(Math.Min(i, shown.Count), start[i]);
        }
    }

    /// <summary>Takes these rows out, last first, so the rows that stay are only moved once.</summary>
    public static int Remove<T, TKey>(ObservableCollection<T> shown, IReadOnlySet<TKey> gone, Func<T, TKey> key)
    {
        var count = 0;
        for (var i = shown.Count - 1; i >= 0 && count < gone.Count; i--)
            if (gone.Contains(key(shown[i]))) { shown.RemoveAt(i); count++; }
        return count;
    }
}
