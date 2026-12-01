using Skua.Shared.Avalonia.Controls;
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;

namespace Skua.Shared.Avalonia.Services;

/// <summary>
/// Pure UI-free reflection inspector for <see cref="PropertyGridControl"/>.
/// </summary>
public static class ObjectPropertyInspector
{
    public static IReadOnlyList<PropertyItemRow> Inspect(object? target)
    {
        if (target is null)
            return Array.Empty<PropertyItemRow>();

        List<PropertyItemRow> rows = new();
        PropertyInfo[] properties = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance);

        foreach (PropertyInfo pi in properties)
        {
            if (!pi.CanRead || pi.GetIndexParameters().Length > 0)
                continue;

            try
            {
                object? val = pi.GetValue(target);
                bool isCollection = val is IEnumerable && val is not string;
                IReadOnlyList<object> collectionItems = Array.Empty<object>();

                if (isCollection && val is IEnumerable enumerable)
                {
                    collectionItems = enumerable.Cast<object?>()
                        .Where(item => item is not null)
                        .Cast<object>()
                        .ToArray();
                }

                string strVal = val switch
                {
                    null => "null",
                    bool b => b ? "True" : "False",
                    _ when isCollection => $"{collectionItems.Count} items",
                    _ => val.ToString() ?? string.Empty
                };

                string desc = pi.GetCustomAttribute<DescriptionAttribute>()?.Description ?? pi.Name;
                string category = pi.GetCustomAttribute<CategoryAttribute>()?.Category ?? "General";

                rows.Add(new PropertyItemRow
                {
                    Name = pi.Name,
                    Value = strVal,
                    Description = desc,
                    Category = category,
                    IsCollection = isCollection,
                    CollectionItems = collectionItems
                });
            }
            catch
            {
            }
        }

        return rows;
    }

    public static string FormatCollectionEntry(object? item)
    {
        if (item is null)
            return "(null)";

        try
        {
            Type itemType = item.GetType();
            PropertyInfo? nameProperty = itemType.GetProperty("Name", BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo? idProperty = itemType.GetProperty("ID", BindingFlags.Public | BindingFlags.Instance);
            PropertyInfo? quantityProperty = itemType.GetProperty("Quantity", BindingFlags.Public | BindingFlags.Instance);

            string name = nameProperty?.GetValue(item)?.ToString()
                ?? item.ToString()
                ?? itemType.Name;
            string? id = idProperty?.GetValue(item)?.ToString();
            string? quantity = quantityProperty?.GetValue(item)?.ToString();

            string displayName = !string.IsNullOrWhiteSpace(quantity) ? $"{name} x{quantity}" : name;
            return !string.IsNullOrWhiteSpace(id) ? $"[{id}] {displayName}" : displayName;
        }
        catch
        {
            return item.ToString() ?? item.GetType().Name;
        }
    }
}
