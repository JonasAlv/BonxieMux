using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Shared.Avalonia.Services.Theming;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Skua.Shared.Avalonia.Services;

public class AvaloniaThemeService : IThemeService, INotifyPropertyChanged
{
    private static readonly Color DefaultAccentColor = Color.Parse("#0078D4");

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

    private static bool IsManagerProcess =>
        Assembly.GetEntryAssembly()?.GetName().Name?.Contains("Manager", StringComparison.OrdinalIgnoreCase) ?? false;

    private readonly ISettingsService _settingsService;
    private readonly ThemeStateStore _stateStore;
    private readonly DispatcherTimer _applyThrottleTimer;
    private readonly DispatcherTimer _saveDebounceTimer;

    private bool _isDarkTheme = true;
    private bool _syncThemeWithSystem = true;
    private bool _useSystemAccentColor;
    private bool _useThemeAccentColor = true;
    private bool _isComfortableDensity;
    private string _activeThemeName = VsCodeThemeLoader.DarkModernName;
    private string _preferredDarkTheme = VsCodeThemeLoader.DarkModernName;
    private string _preferredLightTheme = VsCodeThemeLoader.LightModernName;
    private VsCodeThemePalette _activePalette = VsCodeThemeLoader.DarkModern;
    private IReadOnlyList<string> _availableThemes;
    private IReadOnlyList<string> _availableDarkThemes;
    private IReadOnlyList<string> _availableLightThemes;
    private Color _primaryColor = DefaultAccentColor;
    private Color _primaryForegroundColor = Colors.White;
    private Color _secondaryColor = DefaultAccentColor;
    private Color _secondaryForegroundColor = Colors.White;
    private Color _selectedColor = DefaultAccentColor;
    private ColorScheme _activeScheme = ColorScheme.Primary;
    private bool _suppressSelectedColorApply;

    private string? _darkAccentColorHex;
    private string? _darkTextOnAccentColorHex;
    private string? _lightAccentColorHex;
    private string? _lightTextOnAccentColorHex;

    public AvaloniaThemeService(ISettingsService settingsService, ThemeStateStore? stateStore = null)
    {
        _settingsService = settingsService;
        _stateStore = stateStore ?? new ThemeStateStore();
        (_availableThemes, _availableDarkThemes, _availableLightThemes) = VsCodeThemeLoader.DiscoverAllThemes();
        _syncThemeWithSystem = _settingsService.Get("SyncThemeWithSystem", true);
        _useSystemAccentColor = _settingsService.Get("UseSystemAccentColor", false);

        _applyThrottleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        _applyThrottleTimer.Tick += (_, _) =>
        {
            _applyThrottleTimer.Stop();
            FlushColorChange();
        };

        _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _saveDebounceTimer.Tick += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            SaveProcessThemeFile();
        };

        bool hasSavedThemeFile = _stateStore.Exists;
        LoadProcessThemeFile();
        _activeThemeName = _isDarkTheme ? _preferredDarkTheme : _preferredLightTheme;
        _activePalette = VsCodeThemeLoader.LoadByName(_activeThemeName);
        SetSelectedColorSilently(GetColorForScheme(_activeScheme));
        HookSystemThemeChanges();

        if (_syncThemeWithSystem && (!OperatingSystem.IsLinux() || !hasSavedThemeFile))
            SyncWithSystemTheme();

        if (_useSystemAccentColor)
        {
            _useThemeAccentColor = false;
            SyncWithSystemAccentColor();
        }
        else if (_useThemeAccentColor)
        {
            ApplyPaletteAccent(_activePalette, raiseEvents: false);
        }

        if (Application.Current is { } app)
        {
            ThemeVariant targetVariant = _isDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light;
            if (app.RequestedThemeVariant != targetVariant)
                app.RequestedThemeVariant = targetVariant;

            ThemeResourceApplicator.ApplyVsCodePalette(app, _activePalette);
            ThemeResourceApplicator.ApplyUiDensity(app, _isComfortableDensity);
        }

        SaveProcessThemeFile();
    }

    public event ThemeChangedEventHandler? ThemeChanged;
    public event SchemeChangedEventHandler? SchemeChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsDarkTheme
    {
        get => _isDarkTheme;
        set
        {
            if (_isDarkTheme == value)
                return;

            SaveModeColors(_isDarkTheme, _primaryColor, _primaryForegroundColor);
            _isDarkTheme = value;
            OnPropertyChanged();

            _activeThemeName = value ? _preferredDarkTheme : _preferredLightTheme;
            _activePalette = VsCodeThemeLoader.LoadByName(_activeThemeName);
            OnPropertyChanged(nameof(ActiveThemeName));

            if (_useThemeAccentColor && !_useSystemAccentColor)
            {
                ApplyPaletteAccent(_activePalette, raiseEvents: false);
            }
            else
            {
                (Color nextAccent, Color nextTextOnAccent) = LoadModeColors(value);
                if (!_useSystemAccentColor)
                {
                    _primaryColor = nextAccent;
                    _secondaryColor = nextAccent;
                }
                _primaryForegroundColor = nextTextOnAccent;
                _secondaryForegroundColor = nextTextOnAccent;
            }
            SaveModeColors(_isDarkTheme, _primaryColor, _primaryForegroundColor);
            SetSelectedColorSilently(GetColorForScheme(_activeScheme));

            ThemeChanged?.Invoke(_primaryColor);
            SchemeChanged?.Invoke(_activeScheme, GetColorForScheme(_activeScheme));
            SaveProcessThemeFile();
        }
    }

    public bool SyncThemeWithSystem
    {
        get => _syncThemeWithSystem;
        set
        {
            if (_syncThemeWithSystem == value)
                return;

            _syncThemeWithSystem = value;
            _settingsService.Set("SyncThemeWithSystem", value);
            try { _settingsService.GetShared().SyncThemeWithSystem = value; } catch { }
            OnPropertyChanged();

            if (_syncThemeWithSystem)
                SyncWithSystemTheme();

            SaveProcessThemeFile();
        }
    }

    public bool UseSystemAccentColor
    {
        get => _useSystemAccentColor;
        set
        {
            if (_useSystemAccentColor == value)
                return;

            _useSystemAccentColor = value;
            _settingsService.Set("UseSystemAccentColor", value);
            try { _settingsService.GetShared().UseSystemAccentColor = value; } catch { }
            OnPropertyChanged();

            if (value && _useThemeAccentColor)
            {
                _useThemeAccentColor = false;
                OnPropertyChanged(nameof(UseThemeAccentColor));
            }

            if (_useSystemAccentColor)
                SyncWithSystemAccentColor();

            SaveProcessThemeFile();
        }
    }

    public bool UseThemeAccentColor
    {
        get => _useThemeAccentColor;
        set
        {
            if (_useThemeAccentColor == value)
                return;

            _useThemeAccentColor = value;
            OnPropertyChanged();

            if (value)
            {
                if (_useSystemAccentColor)
                {
                    _useSystemAccentColor = false;
                    _settingsService.Set("UseSystemAccentColor", false);
                    try { _settingsService.GetShared().UseSystemAccentColor = false; } catch { }
                    OnPropertyChanged(nameof(UseSystemAccentColor));
                }

                ApplyPaletteAccent(_activePalette, raiseEvents: true);
            }

            SaveProcessThemeFile();
        }
    }

    public IReadOnlyList<string> AvailableThemes => _availableThemes;
    public IReadOnlyList<string> AvailableDarkThemes => _availableDarkThemes;
    public IReadOnlyList<string> AvailableLightThemes => _availableLightThemes;
    public VsCodeThemePalette ActivePalette => _activePalette;

    public void RefreshAvailableThemes()
    {
        (_availableThemes, _availableDarkThemes, _availableLightThemes) = VsCodeThemeLoader.DiscoverAllThemes();
        OnPropertyChanged(nameof(AvailableThemes));
        OnPropertyChanged(nameof(AvailableDarkThemes));
        OnPropertyChanged(nameof(AvailableLightThemes));
    }

    public string PreferredDarkTheme
    {
        get => _preferredDarkTheme;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? VsCodeThemeLoader.DarkModernName : value.Trim();
            if (string.Equals(_preferredDarkTheme, normalized, StringComparison.OrdinalIgnoreCase))
                return;

            _preferredDarkTheme = normalized;
            OnPropertyChanged();
            if (_isDarkTheme)
                ApplyActiveThemeByName(normalized);
            SaveProcessThemeFile();
        }
    }

    public string PreferredLightTheme
    {
        get => _preferredLightTheme;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? VsCodeThemeLoader.LightModernName : value.Trim();
            if (string.Equals(_preferredLightTheme, normalized, StringComparison.OrdinalIgnoreCase))
                return;

            _preferredLightTheme = normalized;
            OnPropertyChanged();
            if (!_isDarkTheme)
                ApplyActiveThemeByName(normalized);
            SaveProcessThemeFile();
        }
    }

    public string ActiveThemeName
    {
        get => _activeThemeName;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? VsCodeThemeLoader.DarkModernName : value.Trim();
            if (string.Equals(_activeThemeName, normalized, StringComparison.OrdinalIgnoreCase))
                return;

            ApplyActiveThemeByName(normalized);
            SaveProcessThemeFile();
        }
    }

    private void ApplyActiveThemeByName(string normalized)
    {
        _activeThemeName = normalized;
        _activePalette = VsCodeThemeLoader.LoadByName(normalized);
        OnPropertyChanged(nameof(ActiveThemeName));

        if (_isDarkTheme != _activePalette.IsDark)
        {
            _isDarkTheme = _activePalette.IsDark;
            OnPropertyChanged(nameof(IsDarkTheme));
        }

        if (_useThemeAccentColor && !_useSystemAccentColor)
            ApplyPaletteAccent(_activePalette, raiseEvents: true);
        else
            ThemeChanged?.Invoke(_primaryColor);
    }

    public bool IsComfortableDensity
    {
        get => _isComfortableDensity;
        set
        {
            if (_isComfortableDensity == value)
                return;

            _isComfortableDensity = value;
            OnPropertyChanged();
            ThemeChanged?.Invoke(_primaryColor);
            SaveProcessThemeFile();
        }
    }

    public ColorScheme ActiveScheme
    {
        get => _activeScheme;
        set
        {
            if (_activeScheme == value)
                return;

            _activeScheme = value;
            OnPropertyChanged();
            SetSelectedColorSilently(GetColorForScheme(value));
        }
    }

    public object? SelectedColor
    {
        get => _selectedColor;
        set
        {
            Color color = ResolveAccentColor(value);
            if (_selectedColor == color)
                return;

            _selectedColor = color;
            OnPropertyChanged();
            if (!_suppressSelectedColorApply)
                ApplyColorToActiveScheme(color, immediate: false);
        }
    }

    public Color PrimaryColor => _primaryColor;
    public Color PrimaryForegroundColor => _primaryForegroundColor;
    public Color SecondaryColor => _secondaryColor;
    public Color SecondaryForegroundColor => _secondaryForegroundColor;

    public string PrimaryHex => ToHex(_primaryColor);
    public string ForegroundHex => ToHex(_primaryForegroundColor);
    public string SecondaryHex => ToHex(_secondaryColor);
    public string SecondaryForegroundHex => ToHex(_secondaryForegroundColor);

    public void ApplyBaseTheme(bool isDark) => IsDarkTheme = isDark;

    public void ChangeCustomColor(object? obj)
    {
        Color color = ResolveAccentColor(obj);
        SetSelectedColorSilently(color);
        ApplyColorToActiveScheme(color, immediate: true);
    }

    public void ChangeScheme(ColorScheme scheme)
    {
        ActiveScheme = scheme;
        SetSelectedColorSilently(GetColorForScheme(scheme));
    }

    public void SetCurrentTheme(object? theme)
    {
        if (theme is null)
            return;

        Color resolved = ResolveAccentColor(theme);
        _primaryColor = resolved;
        _secondaryColor = resolved;
        SaveModeColors(_isDarkTheme, _primaryColor, _primaryForegroundColor);
        SetSelectedColorSilently(GetColorForScheme(_activeScheme));
        ThemeChanged?.Invoke(_primaryColor);
        SchemeChanged?.Invoke(_activeScheme, GetColorForScheme(_activeScheme));
        SaveProcessThemeFile();
    }

    public void ApplyExternalThemeSnapshot(
        bool isDark,
        Color primary,
        Color foreground,
        string? activeThemeName = null,
        bool? isComfortableDensity = null)
    {
        _isDarkTheme = isDark;
        if (!string.IsNullOrWhiteSpace(activeThemeName))
            _activeThemeName = activeThemeName;
        else
            _activeThemeName = isDark ? _preferredDarkTheme : _preferredLightTheme;

        if (isComfortableDensity is bool comfortable && _isComfortableDensity != comfortable)
        {
            _isComfortableDensity = comfortable;
            OnPropertyChanged(nameof(IsComfortableDensity));
        }

        _activePalette = VsCodeThemeLoader.LoadByName(_activeThemeName);
        if (Application.Current is { } app)
        {
            ThemeResourceApplicator.ApplyVsCodePalette(app, _activePalette);
            ThemeResourceApplicator.ApplyUiDensity(app, _isComfortableDensity);
        }

        _primaryColor = primary;
        _secondaryColor = primary;
        _primaryForegroundColor = foreground;
        _secondaryForegroundColor = foreground;
        SetSelectedColorSilently(GetColorForScheme(_activeScheme));
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(ActiveThemeName));
        OnPropertyChanged(nameof(SelectedColor));
        ThemeChanged?.Invoke(_primaryColor);
        SchemeChanged?.Invoke(ColorScheme.Primary, _primaryColor);
    }

    public void SyncWithSystemTheme()
    {
        if (!_syncThemeWithSystem || Application.Current?.PlatformSettings is not { } platformSettings)
            return;

        ApplySystemThemeVariant(platformSettings.GetColorValues().ThemeVariant);
    }

    public void SyncWithSystemAccentColor(Color? knownAccent = null)
    {
        if (!_useSystemAccentColor)
            return;

        Color? systemAccent = knownAccent is { A: > 0 } ? knownAccent : SystemAppearanceProvider.TryGetSystemAccentColor();
        if (systemAccent is not { A: > 0 } accent)
            return;

        Color opaque = Color.FromArgb(255, accent.R, accent.G, accent.B);
        Color fg = VsCodeThemeLoader.GetContrastForeground(opaque);
        if (_primaryColor == opaque && _secondaryColor == opaque && _primaryForegroundColor == fg)
            return;

        _primaryColor = opaque;
        _secondaryColor = opaque;
        _primaryForegroundColor = fg;
        _secondaryForegroundColor = fg;
        if (_activeScheme is ColorScheme.Primary or ColorScheme.Secondary)
            SetSelectedColorSilently(opaque);

        SaveModeColors(_isDarkTheme, _primaryColor, _primaryForegroundColor);
        ThemeChanged?.Invoke(_primaryColor);
        SchemeChanged?.Invoke(_activeScheme, GetColorForScheme(_activeScheme));
        SaveProcessThemeFile();
    }

    private void ApplyPaletteAccent(VsCodeThemePalette palette, bool raiseEvents)
    {
        _primaryColor = palette.Accent;
        _secondaryColor = palette.Accent;
        _primaryForegroundColor = palette.AccentForeground;
        _secondaryForegroundColor = palette.AccentForeground;
        if (_activeScheme is ColorScheme.Primary or ColorScheme.Secondary)
            SetSelectedColorSilently(palette.Accent);
        else
            SetSelectedColorSilently(palette.AccentForeground);

        SaveModeColors(_isDarkTheme, _primaryColor, _primaryForegroundColor);
        if (raiseEvents)
        {
            ThemeChanged?.Invoke(_primaryColor);
            SchemeChanged?.Invoke(_activeScheme, GetColorForScheme(_activeScheme));
        }
    }

    public void FlushPendingSave()
    {
        if (_applyThrottleTimer.IsEnabled)
        {
            _applyThrottleTimer.Stop();
            FlushColorChange();
        }
        if (_saveDebounceTimer.IsEnabled)
        {
            _saveDebounceTimer.Stop();
            SaveProcessThemeFile();
        }
    }

    private void ApplySystemThemeVariant(PlatformThemeVariant variant)
    {
        bool isDark = variant != PlatformThemeVariant.Light;
        if (IsDarkTheme != isDark)
            ApplyBaseTheme(isDark);
    }

    private void HookSystemThemeChanges()
    {
        if (Application.Current?.PlatformSettings is not { } settings)
            return;

        settings.ColorValuesChanged += (_, values) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (SyncThemeWithSystem)
                    ApplySystemThemeVariant(values.ThemeVariant);
                if (UseSystemAccentColor)
                    SyncWithSystemAccentColor(values.AccentColor1);
            });
        };
    }

    private void ApplyColorToActiveScheme(Color color, bool immediate)
    {
        if (_activeScheme is ColorScheme.PrimaryForeground or ColorScheme.SecondaryForeground)
        {
            _primaryForegroundColor = color;
            _secondaryForegroundColor = color;
        }
        else
        {
            if (_useSystemAccentColor)
            {
                _useSystemAccentColor = false;
                _settingsService.Set("UseSystemAccentColor", false);
                try { _settingsService.GetShared().UseSystemAccentColor = false; } catch { }
                OnPropertyChanged(nameof(UseSystemAccentColor));
            }
            if (_useThemeAccentColor)
            {
                _useThemeAccentColor = false;
                OnPropertyChanged(nameof(UseThemeAccentColor));
            }

            _primaryColor = color;
            _secondaryColor = color;
            Color contrastFg = VsCodeThemeLoader.GetContrastForeground(color);
            _primaryForegroundColor = contrastFg;
            _secondaryForegroundColor = contrastFg;
        }

        SaveModeColors(_isDarkTheme, _primaryColor, _primaryForegroundColor);

        if (immediate)
        {
            _applyThrottleTimer.Stop();
            _saveDebounceTimer.Stop();
            FlushColorChange();
            SaveProcessThemeFile();
        }
        else
        {
            if (!_applyThrottleTimer.IsEnabled)
                _applyThrottleTimer.Start();

            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }
    }

    private void FlushColorChange()
    {
        ThemeChanged?.Invoke(_primaryColor);
        SchemeChanged?.Invoke(_activeScheme, GetColorForScheme(_activeScheme));
    }

    private void SaveModeColors(bool isDark, Color accent, Color textOnAccent)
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

        if (!IsManagerProcess)
        {
            string prefix = isDark ? "Dark" : "Light";
            _settingsService.Set($"{prefix}AccentColor", accentHex);
            _settingsService.Set($"{prefix}TextOnAccentColor", textHex);
        }
    }

    private (Color Accent, Color TextOnAccent) LoadModeColors(bool isDark)
    {
        string? accentHex = isDark ? _darkAccentColorHex : _lightAccentColorHex;
        string? textHex = isDark ? _darkTextOnAccentColorHex : _lightTextOnAccentColorHex;

        if (!IsManagerProcess)
        {
            string prefix = isDark ? "Dark" : "Light";
            accentHex ??= _settingsService.Get<string?>($"{prefix}AccentColor", null);
            textHex ??= _settingsService.Get<string?>($"{prefix}TextOnAccentColor", null);
        }

        Color accent = !string.IsNullOrWhiteSpace(accentHex) ? ResolveAccentColor(accentHex) : _primaryColor;
        Color textOnAccent = !string.IsNullOrWhiteSpace(textHex) ? ResolveAccentColor(textHex) : _primaryForegroundColor;
        return (accent, textOnAccent);
    }

    private Color GetColorForScheme(ColorScheme scheme) => scheme switch
    {
        ColorScheme.Primary => _primaryColor,
        ColorScheme.Secondary => _secondaryColor,
        ColorScheme.PrimaryForeground => _primaryForegroundColor,
        ColorScheme.SecondaryForeground => _secondaryForegroundColor,
        _ => _primaryColor
    };

    private void SetSelectedColorSilently(Color color)
    {
        if (_selectedColor == color)
            return;

        _suppressSelectedColorApply = true;
        try
        {
            _selectedColor = color;
            OnPropertyChanged(nameof(SelectedColor));
        }
        finally
        {
            _suppressSelectedColorApply = false;
        }
    }

    private static string ToHex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Color ResolveAccentColor(object? value)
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

    private void LoadProcessThemeFile()
    {
        ProcessThemeFileState? state = _stateStore.Load();
        if (state is null)
            return;

        _syncThemeWithSystem = state.SyncThemeWithSystem;
        _useSystemAccentColor = state.UseSystemAccentColor;
        _useThemeAccentColor = state.UseThemeAccentColor ?? !_useSystemAccentColor;
        if (!string.IsNullOrWhiteSpace(state.ActiveThemeName))
            _activeThemeName = state.ActiveThemeName;
        if (!string.IsNullOrWhiteSpace(state.PreferredDarkTheme))
            _preferredDarkTheme = state.PreferredDarkTheme;
        if (!string.IsNullOrWhiteSpace(state.PreferredLightTheme))
            _preferredLightTheme = state.PreferredLightTheme;
        _isComfortableDensity = state.IsComfortableDensity;
        _isDarkTheme = state.IsDarkTheme;
        _darkAccentColorHex = state.DarkAccentColor;
        _darkTextOnAccentColorHex = state.DarkTextOnAccentColor;
        _lightAccentColorHex = state.LightAccentColor;
        _lightTextOnAccentColorHex = state.LightTextOnAccentColor;

        if (!string.IsNullOrWhiteSpace(state.PrimaryColor))
        {
            Color accent = ResolveAccentColor(state.PrimaryColor);
            _primaryColor = accent;
            _secondaryColor = accent;
        }
        if (!string.IsNullOrWhiteSpace(state.TextOnAccentColor))
        {
            Color fg = ResolveAccentColor(state.TextOnAccentColor);
            _primaryForegroundColor = fg;
            _secondaryForegroundColor = fg;
        }
    }

    private void SaveProcessThemeFile()
    {
        _stateStore.Save(new ProcessThemeFileState
        {
            IsDarkTheme = _isDarkTheme,
            SyncThemeWithSystem = _syncThemeWithSystem,
            UseSystemAccentColor = _useSystemAccentColor,
            UseThemeAccentColor = _useThemeAccentColor,
            ActiveThemeName = _activeThemeName,
            PreferredDarkTheme = _preferredDarkTheme,
            PreferredLightTheme = _preferredLightTheme,
            IsComfortableDensity = _isComfortableDensity,
            PrimaryColor = PrimaryHex,
            TextOnAccentColor = ForegroundHex,
            DarkAccentColor = _darkAccentColorHex,
            DarkTextOnAccentColor = _darkTextOnAccentColorHex,
            LightAccentColor = _lightAccentColorHex,
            LightTextOnAccentColor = _lightTextOnAccentColorHex
        });
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
