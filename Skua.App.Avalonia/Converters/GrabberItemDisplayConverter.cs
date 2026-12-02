using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Skua.Core.Models.Items;

namespace Skua.App.Avalonia.Converters;

public sealed class GrabberItemDisplayConverter : IValueConverter
{
    public static readonly GrabberItemDisplayConverter Instance = new();
    public static Func<int, bool>? IsJunkPredicate { get; set; }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (parameter is "junk")
            return value is ItemBase junkItem && (IsJunkPredicate?.Invoke(junkItem.ID) ?? false);

        if (parameter is "row" && value is not null)
        {
            string summary = Skua.App.Avalonia.ViewModels.Grabber.GrabberListViewModel.FormatGrabbedItem(value);
            int idEnd = summary.StartsWith('[') ? summary.IndexOf("] ", StringComparison.Ordinal) : -1;
            return idEnd > 0 ? summary[(idEnd + 2)..] : summary;
        }

        if (value is ItemBase item)
        {
            string baseText = item.ToString();
            if (IsJunkPredicate?.Invoke(item.ID) == true)
                return baseText + " [Junk]";

            return baseText;
        }

        return value?.ToString() ?? string.Empty;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return null;
    }
}
