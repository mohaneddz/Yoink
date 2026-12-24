using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Yoink.Presentation.Extensions;

/// <summary>An observable list that swaps its whole content with a single change notification.</summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    /// <summary>Replaces the content, or does nothing when the new items are already shown in that order.</summary>
    public void ReplaceAll(IEnumerable<T> items)
    {
        var next = items as IReadOnlyCollection<T> ?? items.ToList();
        if (Items.SequenceEqual(next)) return;

        CheckReentrancy();
        Items.Clear();
        foreach (var item in next) Items.Add(item);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
