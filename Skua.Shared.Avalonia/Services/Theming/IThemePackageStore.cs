using System.Collections.Generic;
using System.ComponentModel;

namespace Skua.Shared.Avalonia.Services.Theming;

public sealed record InstalledThemePackage(
    string Name,
    string Subtitle,
    string DirectoryPath,
    bool IsBuiltIn);

public interface IThemePackageStore
{
    IReadOnlyList<InstalledThemePackage> GetInstalledPackages();
    void UninstallPackage(string directoryPath);
}

public interface IThemePaletteManagement : INotifyPropertyChanged
{
    bool IsComfortableDensity { get; set; }
    void RefreshAvailableThemes();
}
