using Skua.Shared.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Skua.Shared.Avalonia.Services.Scripts;

/// <summary>
/// Persistence helper for script scheduler JSON playlists.
/// </summary>
public static class ScriptPlaylistStore
{
    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };

    public static void Save(string path, IEnumerable<ScriptItemViewModel> items)
    {
        List<ScriptSchedulerViewModel.SavedScriptItem> data = items
            .Select(x => new ScriptSchedulerViewModel.SavedScriptItem
            {
                Path = x.Path,
                Id = x.Id,
                Name = x.Name
            })
            .ToList();

        File.WriteAllText(path, JsonSerializer.Serialize(data, s_jsonOptions));
    }

    public static List<ScriptItemViewModel> Load(string path)
    {
        List<ScriptItemViewModel> loaded = new();
        if (!File.Exists(path))
            return loaded;

        List<ScriptSchedulerViewModel.SavedScriptItem>? data =
            JsonSerializer.Deserialize<List<ScriptSchedulerViewModel.SavedScriptItem>>(File.ReadAllText(path));
        if (data is null)
            return loaded;

        foreach (ScriptSchedulerViewModel.SavedScriptItem item in data)
        {
            if (!File.Exists(item.Path))
                continue;

            ScriptItemViewModel vm = new(item.Path) { Id = item.Id };
            if (!string.IsNullOrEmpty(item.Name))
                vm.Name = item.Name;
            loaded.Add(vm);
        }

        return loaded;
    }
}
