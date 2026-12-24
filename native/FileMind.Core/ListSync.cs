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
}
