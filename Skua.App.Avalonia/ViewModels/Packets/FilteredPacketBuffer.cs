using Skua.Core.Utils;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Skua.App.Avalonia.ViewModels.Packets;

internal sealed class FilteredPacketBuffer<T>
{
    private readonly int _capacity;

    public FilteredPacketBuffer(int capacity = 1000)
    {
        _capacity = capacity;
    }

    public RangedObservableCollection<T> All { get; } = new();
    public ObservableCollection<T> Filtered { get; } = new();

    public void Add(T item, Func<T, bool> predicate)
    {
        All.Add(item);
        if (All.Count > _capacity)
        {
            T evicted = All[0];
            All.RemoveAt(0);
            if (Filtered.Count > 0 && EqualityComparer<T>.Default.Equals(Filtered[0], evicted))
                Filtered.RemoveAt(0);
        }

        if (predicate(item))
        {
            Filtered.Add(item);
            if (Filtered.Count > _capacity)
                Filtered.RemoveAt(0);
        }
    }

    public void Rebuild(Func<T, bool> predicate)
    {
        Filtered.Clear();
        foreach (T item in All.Where(predicate))
            Filtered.Add(item);
    }

    public void Clear()
    {
        All.Clear();
        Filtered.Clear();
    }
}
