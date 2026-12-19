using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace DbSharper.Core.Models;

/// <summary>
/// ObservableCollection with NativeAOT-safe bulk mutation operations that emit
/// a single collection change notification instead of one per item.
/// </summary>
public class BulkObservableCollection<T> : ObservableCollection<T>
{
    private static readonly PropertyChangedEventArgs CountChangedArgs = new(nameof(Count));
    private static readonly PropertyChangedEventArgs IndexerChangedArgs = new("Item[]");

    public BulkObservableCollection()
    {
    }

    public BulkObservableCollection(IEnumerable<T> collection) : base(collection)
    {
    }

    public void ReplaceAll(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        CheckReentrancy();

        Items.Clear();
        if (Items is List<T> list)
        {
            list.AddRange(items);
        }
        else
        {
            for (int i = 0; i < items.Count; i++)
                Items.Add(items[i]);
        }

        OnPropertyChanged(CountChangedArgs);
        OnPropertyChanged(IndexerChangedArgs);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    public void InsertRange(int index, IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            return;

        if ((uint)index > (uint)Items.Count)
            throw new ArgumentOutOfRangeException(nameof(index));

        CheckReentrancy();

        if (Items is List<T> list)
        {
            list.InsertRange(index, items);
        }
        else
        {
            for (int i = 0; i < items.Count; i++)
                Items.Insert(index + i, items[i]);
        }

        IList added = items as List<T> ?? new List<T>(items);
        OnPropertyChanged(CountChangedArgs);
        OnPropertyChanged(IndexerChangedArgs);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Add, added, index));
    }

    public void RemoveRange(int index, int count)
    {
        if (count <= 0)
            return;

        if (index < 0 || index + count > Items.Count)
            throw new ArgumentOutOfRangeException(nameof(count));

        CheckReentrancy();

        var removed = new List<T>(count);
        for (int i = 0; i < count; i++)
            removed.Add(Items[index + i]);

        if (Items is List<T> list)
        {
            list.RemoveRange(index, count);
        }
        else
        {
            for (int i = 0; i < count; i++)
                Items.RemoveAt(index);
        }

        OnPropertyChanged(CountChangedArgs);
        OnPropertyChanged(IndexerChangedArgs);
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Remove, (IList)removed, index));
    }
}
