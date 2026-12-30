using Skua.Shared.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Skua.Shared.Avalonia.Services.Scripts;

public sealed class ScriptPlaylistEntry
{
    public string Path { get; set; } = string.Empty;
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? OptionsProfile { get; set; }
}

/// <summary>
/// Persistence helper for script scheduler JSON playlists.
/// </summary>
public static class ScriptPlaylistStore
{
    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };

    public static void Save(string path, IEnumerable<ScriptItemViewModel> items)
    {
        List<ScriptPlaylistEntry> data = items
            .Select(x => new ScriptPlaylistEntry
            {
                Path = x.Path,
                Id = x.Id,
                Name = x.Name,
                OptionsProfile = x.OptionsProfile
            })
            .ToList();

        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = Path.Combine(
            string.IsNullOrEmpty(dir) ? Path.GetTempPath() : dir,
            $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(data, s_jsonOptions));
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public static List<ScriptItemViewModel> Load(string path)
    {
        List<ScriptItemViewModel> loaded = new();
        if (!File.Exists(path))
            return loaded;

        List<ScriptPlaylistEntry>? data =
            JsonSerializer.Deserialize<List<ScriptPlaylistEntry>>(File.ReadAllText(path));
        if (data is null)
            return loaded;

        foreach (ScriptPlaylistEntry item in data)
        {
            if (!File.Exists(item.Path))
                continue;

            ScriptItemViewModel vm = new(item.Path) { Id = item.Id, OptionsProfile = item.OptionsProfile };
            if (!string.IsNullOrEmpty(item.Name))
                vm.Name = item.Name;
            loaded.Add(vm);
        }

        return loaded;
    }
}
