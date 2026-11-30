using Skua.Core.Models;
using System;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace Skua.Shared.Avalonia.Services.Theming;

public sealed class ProcessThemeFileState
{
    public bool IsDarkTheme { get; set; }
    public bool SyncThemeWithSystem { get; set; }
    public bool UseSystemAccentColor { get; set; }
    public bool? UseThemeAccentColor { get; set; }
    public string? ActiveThemeName { get; set; }
    public string? PreferredDarkTheme { get; set; }
    public string? PreferredLightTheme { get; set; }
    public bool IsComfortableDensity { get; set; }
    public string? PrimaryColor { get; set; }
    public string? TextOnAccentColor { get; set; }
    public string? DarkAccentColor { get; set; }
    public string? DarkTextOnAccentColor { get; set; }
    public string? LightAccentColor { get; set; }
    public string? LightTextOnAccentColor { get; set; }
}

/// <summary>
/// Atomic JSON persistence for per-process theme state (<c>app-theme.json</c>
/// or <c>manager-theme.json</c>).
/// </summary>
public sealed class ThemeStateStore
{
    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };
    private readonly string _filePath;

    public ThemeStateStore(string? filePath = null)
    {
        _filePath = string.IsNullOrEmpty(filePath) ? ResolveDefaultFilePath() : filePath;
    }

    public bool Exists => File.Exists(_filePath);

    public ProcessThemeFileState? Load()
    {
        try
        {
            if (!File.Exists(_filePath))
                return null;

            return JsonSerializer.Deserialize<ProcessThemeFileState>(File.ReadAllText(_filePath));
        }
        catch
        {
            return null;
        }
    }

    public void Save(ProcessThemeFileState state)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string json = JsonSerializer.Serialize(state, s_jsonOptions);
            string tmpPath = _filePath + $".{Environment.ProcessId}.tmp";
            File.WriteAllText(tmpPath, json);
            File.Move(tmpPath, _filePath, overwrite: true);
        }
        catch { }
    }

    private static string ResolveDefaultFilePath()
    {
        bool isManager = Assembly.GetEntryAssembly()?.GetName().Name?.Contains("Manager", StringComparison.OrdinalIgnoreCase) ?? false;
        return isManager
            ? Path.Combine(ClientFileSources.ManagerDIR, "manager-theme.json")
            : Path.Combine(ClientFileSources.SkuaDIR, "app-theme.json");
    }
}
