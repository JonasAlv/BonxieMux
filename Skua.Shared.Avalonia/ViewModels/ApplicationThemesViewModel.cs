using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Shared.Avalonia.Services.Theming;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;

namespace Skua.Shared.Avalonia.ViewModels;

public sealed record InstalledThemeItemViewModel(
    string Name,
    string Subtitle,
    string DirectoryPath,
    bool IsBuiltIn);

public class ApplicationThemesViewModel : BotControlViewModelBase, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IThemePackageStore _packageStore;
    private readonly IThemePaletteManagement? _paletteManagement;
    private string _managerTitleBarArtworkPath;
    private string _selectedThemeSection = "Themes";
    private bool _disposed;

    public ApplicationThemesViewModel(
        IThemeService themeService,
        ISettingsService settingsService,
        IThemePackageStore packageStore)
        : base("Application Themes", 700, 620)
    {
        ThemeService = themeService;
        _settingsService = settingsService;
        _packageStore = packageStore;
        _paletteManagement = themeService as IThemePaletteManagement;
        _managerTitleBarArtworkPath = _settingsService.Get<string>("ManagerTitleBarArtworkPath") ?? string.Empty;

        if (_paletteManagement is not null)
        {
            _paletteManagement.PropertyChanged += OnPaletteManagementPropertyChanged;
        }

        UninstallInstalledThemeCommand = new RelayCommand<InstalledThemeItemViewModel?>(UninstallInstalledTheme);
        RefreshInstalledThemes();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_paletteManagement is not null)
            _paletteManagement.PropertyChanged -= OnPaletteManagementPropertyChanged;
    }

    private void OnPaletteManagementPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IThemePaletteManagement.IsComfortableDensity))
        {
            OnPropertyChanged(nameof(IsCompactDensity));
            OnPropertyChanged(nameof(IsComfortableDensity));
        }
    }

    public string[] ThemeSections { get; } = ["Themes", "Installed Themes"];

    public string SelectedThemeSection
    {
        get => _selectedThemeSection;
        set
        {
            if (!SetProperty(ref _selectedThemeSection, value))
                return;

            OnPropertyChanged(nameof(IsThemesSection));
            OnPropertyChanged(nameof(IsInstalledSection));

            if (IsInstalledSection)
            {
                _paletteManagement?.RefreshAvailableThemes();
                RefreshInstalledThemes();
            }
        }
    }

    public bool IsThemesSection => string.Equals(_selectedThemeSection, "Themes", StringComparison.Ordinal);
    public bool IsInstalledSection => string.Equals(_selectedThemeSection, "Installed Themes", StringComparison.Ordinal);

    public IThemeService ThemeService { get; }
    public ObservableCollection<InstalledThemeItemViewModel> InstalledThemes { get; } = [];
    public IRelayCommand<InstalledThemeItemViewModel?> UninstallInstalledThemeCommand { get; }

    private void UninstallInstalledTheme(InstalledThemeItemViewModel? item)
    {
        if (item is null || item.IsBuiltIn || string.IsNullOrWhiteSpace(item.DirectoryPath))
            return;

        _packageStore.UninstallPackage(item.DirectoryPath);
        _paletteManagement?.RefreshAvailableThemes();
        RefreshInstalledThemes();
    }

    private void RefreshInstalledThemes()
    {
        InstalledThemes.Clear();
        foreach (InstalledThemePackage pkg in _packageStore.GetInstalledPackages())
            InstalledThemes.Add(new InstalledThemeItemViewModel(pkg.Name, pkg.Subtitle, pkg.DirectoryPath, pkg.IsBuiltIn));
    }

    public string ManagerTitleBarArtworkPath
    {
        get => _managerTitleBarArtworkPath;
        set
        {
            string normalizedPath = value ?? string.Empty;
            if (!SetProperty(ref _managerTitleBarArtworkPath, normalizedPath))
                return;

            _settingsService.Set("ManagerTitleBarArtworkPath", normalizedPath);
        }
    }

    public bool IsCompactDensity
    {
        get => _paletteManagement is null || !_paletteManagement.IsComfortableDensity;
        set
        {
            if (value)
                IsComfortableDensity = false;
        }
    }

    public bool IsComfortableDensity
    {
        get => _paletteManagement is not null && _paletteManagement.IsComfortableDensity;
        set
        {
            if (_paletteManagement is null || _paletteManagement.IsComfortableDensity == value)
                return;

            _paletteManagement.IsComfortableDensity = value;
            OnPropertyChanged(nameof(IsCompactDensity));
            OnPropertyChanged(nameof(IsComfortableDensity));
        }
    }
}
