using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace FileMind.Pages;

/// <summary>The gallery's tiles. A page of them is added as one change, not two hundred.</summary>
public sealed class TileList : ObservableCollection<TileVm>
{
    public void AddRange(List<TileVm> more)
    {
        if (more.Count == 0) return;
        var at = Count;
        foreach (var t in more) Items.Add(t);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, more, at));
    }
}
