using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Skua.Manager.Avalonia.Services.ArmyQueue;

/// <summary>
/// Deep persistence module for Army Queue presets (<c>ArmyQueues.json</c>),
/// active queue state (<c>ArmyQueueActive.json</c>), and script option storage naming.
/// </summary>
public sealed class ArmyQueueStore : IArmyQueueStore
{
    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };
    private readonly string _managerDir;

    public ArmyQueueStore(string? managerDir = null)
    {
        _managerDir = string.IsNullOrEmpty(managerDir) ? ClientFileSources.ManagerDIR : managerDir;
    }

    private string PresetsPath => Path.Combine(_managerDir, "ArmyQueues.json");
    private string ActivePath => Path.Combine(_managerDir, "ArmyQueueActive.json");

    public static string GetStepStorageName(string? stepName, string? scriptPath)
    {
        string safeSquad = Regex.Replace(stepName ?? "Squad", @"[^\w\.-]", "_");
        string scriptBase = Path.GetFileNameWithoutExtension(scriptPath ?? "Script");
        return $"ArmyQueue_{safeSquad}_{scriptBase}";
    }

    public static string GetMemberStorageName(string? stepName, string? username, string? scriptPath)
    {
        string safeSquad = Regex.Replace(stepName ?? "Squad", @"[^\w\.-]", "_");
        string safeUser = Regex.Replace(username ?? "Player", @"[^\w\.-]", "_");
        string scriptBase = Path.GetFileNameWithoutExtension(scriptPath ?? "Script");
        return $"ArmyQueue_{safeSquad}_{safeUser}_{scriptBase}";
    }

    public Dictionary<string, ArmyQueueConfig> LoadPresets()
    {
        if (!File.Exists(PresetsPath))
            return new Dictionary<string, ArmyQueueConfig>(StringComparer.OrdinalIgnoreCase);

        try
        {
            string json = File.ReadAllText(PresetsPath);
            Dictionary<string, ArmyQueueConfig>? raw = JsonSerializer.Deserialize<Dictionary<string, ArmyQueueConfig>>(json);
            return raw is null
                ? new Dictionary<string, ArmyQueueConfig>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, ArmyQueueConfig>(raw, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return new Dictionary<string, ArmyQueueConfig>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public ArmyQueueConfig? GetPreset(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        Dictionary<string, ArmyQueueConfig> configs = LoadPresets();
        return configs.TryGetValue(name, out ArmyQueueConfig? config) ? config : null;
    }

    public void SavePreset(ArmyQueueConfig config)
    {
        EnsureDir();
        Dictionary<string, ArmyQueueConfig> configs = LoadPresets();
        configs[config.Name] = config;
        WriteRestrictedJson(PresetsPath, configs);
    }

    public void DeletePreset(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;

        EnsureDir();
        Dictionary<string, ArmyQueueConfig> configs = LoadPresets();
        configs.Remove(name);
        WriteRestrictedJson(PresetsPath, configs);
    }

    public ArmyQueueConfig? LoadActiveQueue()
    {
        if (!File.Exists(ActivePath))
            return null;

        try
        {
            string json = File.ReadAllText(ActivePath);
            return JsonSerializer.Deserialize<ArmyQueueConfig>(json);
        }
        catch
        {
            return null;
        }
    }

    public void SaveActiveQueue(ArmyQueueConfig config)
    {
        EnsureDir();
        WriteRestrictedJson(ActivePath, config);
    }

    private void EnsureDir()
    {
        Directory.CreateDirectory(_managerDir);
        ClientFileSources.RestrictDirectoryPermissions(_managerDir);
    }

    private static void WriteRestrictedJson<T>(string path, T value)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(value, s_jsonOptions));
        ClientFileSources.RestrictFilePermissions(path);
    }
}
