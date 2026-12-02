using Avalonia.Media;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using System;
using System.Collections.Generic;

namespace Skua.Shared.Avalonia.Services.Theming;

/// <summary>
/// Pure theme state coordinator owning palette selection, accent/contrast calculation,
/// scheme mapping, and single-source persistence via <see cref="ThemeStateStore"/>.
/// </summary>
public sealed class ThemeStateCoordinator
{
    public static readonly Color DefaultAccentColor = Color.Parse("#0078D4");

    private static readonly Dictionary<string, Color> NamedColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Teal"] = Color.Parse("#10B981"),
        ["Blue"] = Color.Parse("#2563EB"),
        ["BlueGray"] = Color.Parse("#607D8B"),
        ["Amber"] = Color.Parse("#D97706"),
        ["Purple"] = Color.Parse("#7C3AED"),
        ["Pink"] = Color.Parse("#DB2777"),
        ["Green"] = Color.Parse("#16A34A"),
        ["Orange"] = Color.Parse("#D8842E"),
        ["Red"] = Color.Parse("#C94747"),
        ["Gray"] = Color.Parse("#6E7685")
    };

    private readonly ISettingsService _settingsService;
    private readonly ThemeStateStore _stateStore;
    private readonly bool _isManagerRole;

    private string? _darkAccentColorHex;
    private string? _darkTextOnAccentColorHex;
    private string? _lightAccentColorHex;
    private string? _lightTextOnAccentColorHex;

    public ThemeStateCoordinator(ISettingsService settingsService, ThemeStateStore stateStore, AppRole appRole)
    {
        _settingsService = settingsService;
        _stateStore = stateStore;
        _isManagerRole = appRole == AppRole.Manager;

        SyncThemeWithSystem = _settingsService.Get("SyncThemeWithSystem", true);
        UseSystemAccentColor = _settingsService.Get("UseSystemAccentColor", false);
        RefreshAvailableThemes();
    }

    public bool HasSavedThemeFile => _stateStore.Exists;
    public bool IsDarkTheme { get; set; } = true;
    public bool SyncThemeWithSystem { get; set; } = true;
    public bool UseSystemAccentColor { get; set; }
    public bool UseThemeAccentColor { get; set; } = true;
    public bool IsComfortableDensity { get; set; }
    public string ActiveThemeName { get; set; } = VsCodeThemeLoader.DarkModernName;
    public string PreferredDarkTheme { get; set; } = VsCodeThemeLoader.DarkModernName;
    public string PreferredLightTheme { get; set; } = VsCodeThemeLoader.LightModernName;
    public VsCodeThemePalette ActivePalette { get; set; } = VsCodeThemeLoader.DarkModern;
    public IReadOnlyList<string> AvailableThemes { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> AvailableDarkThemes { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> AvailableLightThemes { get; private set; } = Array.Empty<string>();
    public Color PrimaryColor { get; set; } = DefaultAccentColor;
    public Color PrimaryForegroundColor { get; set; } = Colors.White;
    public Color SelectedColor { get; set; } = DefaultAccentColor;
    public ColorScheme ActiveScheme { get; set; } = ColorScheme.Primary;

    public void RefreshAvailableThemes()
    {
        (AvailableThemes, AvailableDarkThemes, AvailableLightThemes) = VsCodeThemeLoader.DiscoverAllThemes();
    }

    public void Load()
    {
        ProcessThemeFileState? state = _stateStore.Load();
        if (state is not null)
        {
            SyncThemeWithSystem = state.SyncThemeWithSystem;
            UseSystemAccentColor = state.UseSystemAccentColor;
            UseThemeAccentColor = state.UseThemeAccentColor ?? !UseSystemAccentColor;
            if (!string.IsNullOrWhiteSpace(state.ActiveThemeName))
                ActiveThemeName = state.ActiveThemeName;
            if (!string.IsNullOrWhiteSpace(state.PreferredDarkTheme))
                PreferredDarkTheme = state.PreferredDarkTheme;
            if (!string.IsNullOrWhiteSpace(state.PreferredLightTheme))
                PreferredLightTheme = state.PreferredLightTheme;
            IsComfortableDensity = state.IsComfortableDensity;
            IsDarkTheme = state.IsDarkTheme;
            _darkAccentColorHex = state.DarkAccentColor;
            _darkTextOnAccentColorHex = state.DarkTextOnAccentColor;
            _lightAccentColorHex = state.LightAccentColor;
            _lightTextOnAccentColorHex = state.LightTextOnAccentColor;

            if (!string.IsNullOrWhiteSpace(state.PrimaryColor))
                PrimaryColor = ResolveAccentColor(state.PrimaryColor);
            if (!string.IsNullOrWhiteSpace(state.TextOnAccentColor))
                PrimaryForegroundColor = ResolveAccentColor(state.TextOnAccentColor);
        }

        bool hasExplicitActiveTheme = !string.IsNullOrWhiteSpace(state?.ActiveThemeName);
        if (!hasExplicitActiveTheme)
            ActiveThemeName = IsDarkTheme ? PreferredDarkTheme : PreferredLightTheme;

        ActivePalette = VsCodeThemeLoader.LoadByName(ActiveThemeName);
    }

    public void Save()
    {
        _stateStore.Save(new ProcessThemeFileState
        {
            IsDarkTheme = IsDarkTheme,
            SyncThemeWithSystem = SyncThemeWithSystem,
            UseSystemAccentColor = UseSystemAccentColor,
            UseThemeAccentColor = UseThemeAccentColor,
            ActiveThemeName = ActiveThemeName,
            PreferredDarkTheme = PreferredDarkTheme,
            PreferredLightTheme = PreferredLightTheme,
            IsComfortableDensity = IsComfortableDensity,
            PrimaryColor = ToHex(PrimaryColor),
            TextOnAccentColor = ToHex(PrimaryForegroundColor),
            DarkAccentColor = _darkAccentColorHex,
            DarkTextOnAccentColor = _darkTextOnAccentColorHex,
            LightAccentColor = _lightAccentColorHex,
            LightTextOnAccentColor = _lightTextOnAccentColorHex
        });
    }

    public void SaveModeColors(bool isDark, Color accent, Color textOnAccent)
    {
        string accentHex = ToHex(accent);
        string textHex = ToHex(textOnAccent);
        if (isDark)
        {
            _darkAccentColorHex = accentHex;
            _darkTextOnAccentColorHex = textHex;
        }
        else
        {
            _lightAccentColorHex = accentHex;
            _lightTextOnAccentColorHex = textHex;
        }

        if (!_isManagerRole)
        {
            string prefix = isDark ? "Dark" : "Light";
            _settingsService.Set($"{prefix}AccentColor", accentHex);
            _settingsService.Set($"{prefix}TextOnAccentColor", textHex);
        }
    }

    public (Color Accent, Color TextOnAccent) LoadModeColors(bool isDark)
    {
        string? accentHex = isDark ? _darkAccentColorHex : _lightAccentColorHex;
        string? textHex = isDark ? _darkTextOnAccentColorHex : _lightTextOnAccentColorHex;

        if (!_isManagerRole)
        {
            string prefix = isDark ? "Dark" : "Light";
            accentHex ??= _settingsService.Get<string?>($"{prefix}AccentColor", null);
            textHex ??= _settingsService.Get<string?>($"{prefix}TextOnAccentColor", null);
        }

        Color accent = !string.IsNullOrWhiteSpace(accentHex) ? ResolveAccentColor(accentHex) : PrimaryColor;
        Color textOnAccent = !string.IsNullOrWhiteSpace(textHex) ? ResolveAccentColor(textHex) : PrimaryForegroundColor;
        return (accent, textOnAccent);
    }

    public Color GetColorForScheme(ColorScheme scheme) => scheme switch
    {
        ColorScheme.PrimaryForeground or ColorScheme.SecondaryForeground => PrimaryForegroundColor,
        _ => PrimaryColor
    };

    public void ApplyPaletteAccent(VsCodeThemePalette palette)
    {
        PrimaryColor = palette.Accent;
        PrimaryForegroundColor = palette.AccentForeground;
        SaveModeColors(IsDarkTheme, PrimaryColor, PrimaryForegroundColor);
    }

    public static string ToHex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color ResolveAccentColor(object? value)
    {
        if (value is Color c)
            return c;

        if (value is string s && !string.IsNullOrWhiteSpace(s))
        {
            string trimmed = s.Trim();
            if (Color.TryParse(trimmed, out Color parsed))
                return parsed;
            if (NamedColors.TryGetValue(trimmed, out Color named))
                return named;
        }

        return DefaultAccentColor;
    }
}
