using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Skua.Manager.Avalonia.ViewModels;

public sealed record SelectionOption(object Item, string Display);

public abstract partial class ListSelectionDialogViewModel : ObservableObject
{
    private readonly List<SelectionOption> _allOptions;

    protected ListSelectionDialogViewModel(
        IEnumerable items,
        Func<object, string> displaySelector,
        string prompt,
        bool allowSearch,
        string searchPlaceholder = "Search...")
    {
        Prompt = prompt;
        AllowSearch = allowSearch;
        SearchPlaceholder = searchPlaceholder;
        _allOptions = items.Cast<object>().Select(i => new SelectionOption(i, displaySelector(i))).ToList();
        FilteredOptions = new ObservableCollection<SelectionOption>(_allOptions);
    }

    public string Prompt { get; }
    public bool AllowSearch { get; }
    public string SearchPlaceholder { get; }

    public ObservableCollection<SelectionOption> FilteredOptions { get; }

    [ObservableProperty]
    private SelectionOption? _selectedOption;

    [ObservableProperty]
    private string _searchText = string.Empty;

    partial void OnSearchTextChanged(string value)
    {
        IEnumerable<SelectionOption> filtered = string.IsNullOrWhiteSpace(value)
            ? _allOptions
            : _allOptions.Where(o => o.Display.Contains(value, StringComparison.OrdinalIgnoreCase));

        FilteredOptions.Clear();
        foreach (SelectionOption option in filtered)
            FilteredOptions.Add(option);

        if (SelectedOption is null || !FilteredOptions.Contains(SelectedOption))
            SelectedOption = FilteredOptions.FirstOrDefault();
    }
}

public sealed class ListSelectionDialogViewModel<T> : ListSelectionDialogViewModel where T : class
{
    public ListSelectionDialogViewModel(
        IEnumerable<T> items,
        Func<T, string> displaySelector,
        string prompt,
        bool allowSearch = false,
        string searchPlaceholder = "Search...",
        T? initialSelection = null)
        : base(items, obj => obj is T typed ? displaySelector(typed) : string.Empty, prompt, allowSearch, searchPlaceholder)
    {
        if (initialSelection is not null)
            SelectedOption = FilteredOptions.FirstOrDefault(o => ReferenceEquals(o.Item, initialSelection));
    }

    public T? Selected => SelectedOption?.Item as T;
}
