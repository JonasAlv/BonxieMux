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
using System.Runtime.CompilerServices;

namespace Skua.Shared.Avalonia.Services;

public class AvaloniaThemeService : IThemeService, IThemePaletteManagement, INotifyPropertyChanged, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly ThemeStateCoordinator _state;
    private readonly DispatcherTimer _applyThrottleTimer;
    private readonly DispatcherTimer _saveDebounceTimer;
    private IPlatformSettings? _platformSettings;
    private bool _suppressSelectedColorApply;
    private bool _disposed;

    public AvaloniaThemeService(
        ISettingsService settingsService,
        AppRole appRole = AppRole.Client,
        ThemeStateStore? stateStore = null)
    {
        _settingsService = settingsService;
        ThemeStateStore store = stateStore ?? new ThemeStateStore(appRole);
        _state = new ThemeStateCoordinator(settingsService, store, appRole);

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
            _state.Save();
        };

        bool hasSavedThemeFile = _state.HasSavedThemeFile;
        _state.Load();
        SetSelectedColorSilently(_state.GetColorForScheme(_state.ActiveScheme));
        HookSystemThemeChanges();

        if (_state.SyncThemeWithSystem && (!OperatingSystem.IsLinux() || !hasSavedThemeFile))
            SyncWithSystemTheme();

        if (_state.UseSystemAccentColor)
        {
            _state.UseThemeAccentColor = false;
            SyncWithSystemAccentColor();
        }
        else if (_state.UseThemeAccentColor)
        {
            ApplyPaletteAccent(_state.ActivePalette, raiseEvents: false);
        }

        _state.Save();
    }

    public event ThemeChangedEventHandler? ThemeChanged;
    public event SchemeChangedEventHandler? SchemeChanged;
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsDarkTheme
    {
        get => _state.IsDarkTheme;
        set
        {
            if (_state.IsDarkTheme == value)
                return;

            _state.SaveModeColors(_state.IsDarkTheme, _state.PrimaryColor, _state.PrimaryForegroundColor);
            _state.IsDarkTheme = value;
            OnPropertyChanged();

            _state.ActiveThemeName = value ? _state.PreferredDarkTheme : _state.PreferredLightTheme;
            _state.ActivePalette = VsCodeThemeLoader.LoadByName(_state.ActiveThemeName);
            OnPropertyChanged(nameof(ActiveThemeName));

            if (_state.UseThemeAccentColor && !_state.UseSystemAccentColor)
            {
                ApplyPaletteAccent(_state.ActivePalette, raiseEvents: false);
            }
            else
            {
                (Color nextAccent, Color nextTextOnAccent) = _state.LoadModeColors(value);
                if (!_state.UseSystemAccentColor)
                    _state.PrimaryColor = nextAccent;
                _state.PrimaryForegroundColor = nextTextOnAccent;
            }

            _state.SaveModeColors(_state.IsDarkTheme, _state.PrimaryColor, _state.PrimaryForegroundColor);
            SetSelectedColorSilently(_state.GetColorForScheme(_state.ActiveScheme));

            ThemeChanged?.Invoke(_state.PrimaryColor);
            SchemeChanged?.Invoke(_state.ActiveScheme, _state.GetColorForScheme(_state.ActiveScheme));
            _state.Save();
        }
    }

    public bool SyncThemeWithSystem
    {
        get => _state.SyncThemeWithSystem;
        set
        {
            if (_state.SyncThemeWithSystem == value)
                return;

            _state.SyncThemeWithSystem = value;
            _settingsService.Set("SyncThemeWithSystem", value);
            OnPropertyChanged();

            if (value)
                SyncWithSystemTheme();

            _state.Save();
        }
    }

    public bool UseSystemAccentColor
    {
        get => _state.UseSystemAccentColor;
        set
        {
            if (_state.UseSystemAccentColor == value)
                return;

            _state.UseSystemAccentColor = value;
            _settingsService.Set("UseSystemAccentColor", value);
            OnPropertyChanged();

            if (value && _state.UseThemeAccentColor)
            {
                _state.UseThemeAccentColor = false;
                OnPropertyChanged(nameof(UseThemeAccentColor));
            }

            if (value)
                SyncWithSystemAccentColor();

            _state.Save();
        }
    }

    public bool UseThemeAccentColor
    {
        get => _state.UseThemeAccentColor;
        set
        {
            if (_state.UseThemeAccentColor == value)
                return;

            _state.UseThemeAccentColor = value;
            OnPropertyChanged();

            if (value)
            {
                if (_state.UseSystemAccentColor)
                {
                    _state.UseSystemAccentColor = false;
                    _settingsService.Set("UseSystemAccentColor", false);
                    OnPropertyChanged(nameof(UseSystemAccentColor));
                }

                ApplyPaletteAccent(_state.ActivePalette, raiseEvents: true);
            }

            _state.Save();
        }
    }

    public IReadOnlyList<string> AvailableThemes => _state.AvailableThemes;
    public IReadOnlyList<string> AvailableDarkThemes => _state.AvailableDarkThemes;
    public IReadOnlyList<string> AvailableLightThemes => _state.AvailableLightThemes;
    public VsCodeThemePalette ActivePalette => _state.ActivePalette;

    public void RefreshAvailableThemes()
    {
        _state.RefreshAvailableThemes();
        OnPropertyChanged(nameof(AvailableThemes));
        OnPropertyChanged(nameof(AvailableDarkThemes));
        OnPropertyChanged(nameof(AvailableLightThemes));
    }

    public string PreferredDarkTheme
    {
        get => _state.PreferredDarkTheme;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? VsCodeThemeLoader.DarkModernName : value.Trim();
            if (string.Equals(_state.PreferredDarkTheme, normalized, StringComparison.OrdinalIgnoreCase))
                return;

            _state.PreferredDarkTheme = normalized;
            OnPropertyChanged();
            if (_state.IsDarkTheme)
                ApplyActiveThemeByName(normalized);
            _state.Save();
        }
    }

    public string PreferredLightTheme
    {
        get => _state.PreferredLightTheme;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? VsCodeThemeLoader.LightModernName : value.Trim();
            if (string.Equals(_state.PreferredLightTheme, normalized, StringComparison.OrdinalIgnoreCase))
                return;

            _state.PreferredLightTheme = normalized;
            OnPropertyChanged();
            if (!_state.IsDarkTheme)
                ApplyActiveThemeByName(normalized);
            _state.Save();
        }
    }

    public string ActiveThemeName
    {
        get => _state.ActiveThemeName;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? VsCodeThemeLoader.DarkModernName : value.Trim();
            if (string.Equals(_state.ActiveThemeName, normalized, StringComparison.OrdinalIgnoreCase))
                return;

            ApplyActiveThemeByName(normalized);
            _state.Save();
        }
    }

    private void ApplyActiveThemeByName(string normalized)
    {
        _state.ActiveThemeName = normalized;
        _state.ActivePalette = VsCodeThemeLoader.LoadByName(normalized);
        OnPropertyChanged(nameof(ActiveThemeName));

        if (_state.ActivePalette.IsDark)
        {
            if (!string.Equals(_state.PreferredDarkTheme, normalized, StringComparison.OrdinalIgnoreCase))
            {
                _state.PreferredDarkTheme = normalized;
                OnPropertyChanged(nameof(PreferredDarkTheme));
            }
        }
        else
        {
            if (!string.Equals(_state.PreferredLightTheme, normalized, StringComparison.OrdinalIgnoreCase))
            {
                _state.PreferredLightTheme = normalized;
                OnPropertyChanged(nameof(PreferredLightTheme));
            }
        }

        if (_state.IsDarkTheme != _state.ActivePalette.IsDark)
        {
            _state.IsDarkTheme = _state.ActivePalette.IsDark;
            OnPropertyChanged(nameof(IsDarkTheme));
        }

        if (_state.UseThemeAccentColor && !_state.UseSystemAccentColor)
            ApplyPaletteAccent(_state.ActivePalette, raiseEvents: true);
        else
            ThemeChanged?.Invoke(_state.PrimaryColor);
    }

    public bool IsComfortableDensity
    {
        get => _state.IsComfortableDensity;
        set
        {
            if (_state.IsComfortableDensity == value)
                return;

            _state.IsComfortableDensity = value;
            OnPropertyChanged();
            ThemeChanged?.Invoke(_state.PrimaryColor);
            _state.Save();
        }
    }

    public ColorScheme ActiveScheme
    {
        get => _state.ActiveScheme;
        set
        {
            if (_state.ActiveScheme == value)
                return;

            _state.ActiveScheme = value;
            OnPropertyChanged();
            SetSelectedColorSilently(_state.GetColorForScheme(value));
        }
    }

    public object? SelectedColor
    {
        get => _state.SelectedColor;
        set
        {
            Color color = ThemeStateCoordinator.ResolveAccentColor(value);
            if (_state.SelectedColor == color)
                return;

            _state.SelectedColor = color;
            OnPropertyChanged();
            if (!_suppressSelectedColorApply)
                ApplyColorToActiveScheme(color, immediate: false);
        }
    }

    public Color PrimaryColor => _state.PrimaryColor;
    public Color PrimaryForegroundColor => _state.PrimaryForegroundColor;
    public Color SecondaryColor => _state.PrimaryColor;
    public Color SecondaryForegroundColor => _state.PrimaryForegroundColor;

    public string PrimaryHex => ThemeStateCoordinator.ToHex(_state.PrimaryColor);
    public string ForegroundHex => ThemeStateCoordinator.ToHex(_state.PrimaryForegroundColor);
    public string SecondaryHex => PrimaryHex;
    public string SecondaryForegroundHex => ForegroundHex;

    public void ApplyBaseTheme(bool isDark) => IsDarkTheme = isDark;

    public void ChangeCustomColor(object? obj)
    {
        Color color = ThemeStateCoordinator.ResolveAccentColor(obj);
        SetSelectedColorSilently(color);
        ApplyColorToActiveScheme(color, immediate: true);
    }

    public void ChangeScheme(ColorScheme scheme)
    {
        ActiveScheme = scheme;
        SetSelectedColorSilently(_state.GetColorForScheme(scheme));
    }

    public void SetCurrentTheme(object? theme)
    {
        if (theme is null)
            return;

        _state.PrimaryColor = ThemeStateCoordinator.ResolveAccentColor(theme);
        _state.SaveModeColors(_state.IsDarkTheme, _state.PrimaryColor, _state.PrimaryForegroundColor);
        SetSelectedColorSilently(_state.GetColorForScheme(_state.ActiveScheme));
        ThemeChanged?.Invoke(_state.PrimaryColor);
        SchemeChanged?.Invoke(_state.ActiveScheme, _state.GetColorForScheme(_state.ActiveScheme));
        _state.Save();
    }

    public void ApplyExternalThemeSnapshot(
        bool isDark,
        Color primary,
        Color foreground,
        string? activeThemeName = null,
        bool? isComfortableDensity = null)
    {
        _state.IsDarkTheme = isDark;
        _state.ActiveThemeName = !string.IsNullOrWhiteSpace(activeThemeName)
            ? activeThemeName
            : (isDark ? _state.PreferredDarkTheme : _state.PreferredLightTheme);

        if (isComfortableDensity is bool comfortable && _state.IsComfortableDensity != comfortable)
        {
            _state.IsComfortableDensity = comfortable;
            OnPropertyChanged(nameof(IsComfortableDensity));
        }

        _state.ActivePalette = VsCodeThemeLoader.LoadByName(_state.ActiveThemeName);

        _state.PrimaryColor = primary;
        _state.PrimaryForegroundColor = foreground;
        SetSelectedColorSilently(_state.GetColorForScheme(_state.ActiveScheme));
        OnPropertyChanged(nameof(IsDarkTheme));
        OnPropertyChanged(nameof(ActiveThemeName));
        OnPropertyChanged(nameof(SelectedColor));
        ThemeChanged?.Invoke(_state.PrimaryColor);
        SchemeChanged?.Invoke(ColorScheme.Primary, _state.PrimaryColor);
    }

    public void SyncWithSystemTheme()
    {
        if (!_state.SyncThemeWithSystem || Application.Current?.PlatformSettings is not { } platformSettings)
            return;

        ApplySystemThemeVariant(platformSettings.GetColorValues().ThemeVariant);
    }

    public void SyncWithSystemAccentColor(Color? knownAccent = null)
    {
        if (!_state.UseSystemAccentColor)
            return;

        Color? systemAccent = knownAccent is { A: > 0 } ? knownAccent : SystemAppearanceProvider.TryGetSystemAccentColor();
        if (systemAccent is not { A: > 0 } accent)
            return;

        Color opaque = Color.FromArgb(255, accent.R, accent.G, accent.B);
        Color fg = VsCodeThemeLoader.GetContrastForeground(opaque);
        if (_state.PrimaryColor == opaque && _state.PrimaryForegroundColor == fg)
            return;

        _state.PrimaryColor = opaque;
        _state.PrimaryForegroundColor = fg;
        if (_state.ActiveScheme is ColorScheme.Primary or ColorScheme.Secondary)
            SetSelectedColorSilently(opaque);

        _state.SaveModeColors(_state.IsDarkTheme, _state.PrimaryColor, _state.PrimaryForegroundColor);
        ThemeChanged?.Invoke(_state.PrimaryColor);
        SchemeChanged?.Invoke(_state.ActiveScheme, _state.GetColorForScheme(_state.ActiveScheme));
        _state.Save();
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
            _state.Save();
        }
    }

    private void ApplyPaletteAccent(VsCodeThemePalette palette, bool raiseEvents)
    {
        _state.ApplyPaletteAccent(palette);
        SetSelectedColorSilently(_state.ActiveScheme is ColorScheme.Primary or ColorScheme.Secondary
            ? palette.Accent
            : palette.AccentForeground);

        if (raiseEvents)
        {
            ThemeChanged?.Invoke(_state.PrimaryColor);
            SchemeChanged?.Invoke(_state.ActiveScheme, _state.GetColorForScheme(_state.ActiveScheme));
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

        _platformSettings = settings;
        settings.ColorValuesChanged += OnPlatformColorValuesChanged;
    }

    private void OnPlatformColorValuesChanged(object? sender, PlatformColorValues values)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
                return;
            if (SyncThemeWithSystem)
                ApplySystemThemeVariant(values.ThemeVariant);
            if (UseSystemAccentColor)
                SyncWithSystemAccentColor(values.AccentColor1);
        });
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _applyThrottleTimer.Stop();
        _saveDebounceTimer.Stop();
        if (_platformSettings is not null)
        {
            _platformSettings.ColorValuesChanged -= OnPlatformColorValuesChanged;
            _platformSettings = null;
        }
    }

    private void ApplyColorToActiveScheme(Color color, bool immediate)
    {
        if (_state.ActiveScheme is ColorScheme.PrimaryForeground or ColorScheme.SecondaryForeground)
        {
            _state.PrimaryForegroundColor = color;
        }
        else
        {
            if (_state.UseSystemAccentColor)
            {
                _state.UseSystemAccentColor = false;
                _settingsService.Set("UseSystemAccentColor", false);
                OnPropertyChanged(nameof(UseSystemAccentColor));
            }
            if (_state.UseThemeAccentColor)
            {
                _state.UseThemeAccentColor = false;
                OnPropertyChanged(nameof(UseThemeAccentColor));
            }

            _state.PrimaryColor = color;
            _state.PrimaryForegroundColor = VsCodeThemeLoader.GetContrastForeground(color);
        }

        _state.SaveModeColors(_state.IsDarkTheme, _state.PrimaryColor, _state.PrimaryForegroundColor);

        if (immediate)
        {
            _applyThrottleTimer.Stop();
            _saveDebounceTimer.Stop();
            FlushColorChange();
            _state.Save();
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
        ThemeChanged?.Invoke(_state.PrimaryColor);
        SchemeChanged?.Invoke(_state.ActiveScheme, _state.GetColorForScheme(_state.ActiveScheme));
    }

    private void SetSelectedColorSilently(Color color)
    {
        if (_state.SelectedColor == color)
            return;

        _suppressSelectedColorApply = true;
        try
        {
            _state.SelectedColor = color;
            OnPropertyChanged(nameof(SelectedColor));
        }
        finally
        {
            _suppressSelectedColorApply = false;
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
