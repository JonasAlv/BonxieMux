using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skua.Shared.Avalonia.Services.Theming;

/// <summary>
/// Injectable store for enumerating and uninstalling user-installed VS Code theme packages.
/// </summary>
public sealed class ThemePackageStore : IThemePackageStore
{
    private readonly string _themesRoot;

    public ThemePackageStore(string? themesRoot = null)
    {
        _themesRoot = string.IsNullOrEmpty(themesRoot)
            ? VsCodeThemeLoader.GetUserThemesDirectory()
            : themesRoot;
    }

    public IReadOnlyList<InstalledThemePackage> GetInstalledPackages()
    {
        List<InstalledThemePackage> list =
        [
            new InstalledThemePackage("Dark Modern", "Built-in VS Code Dark Modern theme", string.Empty, IsBuiltIn: true),
            new InstalledThemePackage("Light Modern", "Built-in VS Code Light Modern theme", string.Empty, IsBuiltIn: true)
        ];

        if (!Directory.Exists(_themesRoot))
            return list;

        foreach (string dir in Directory.EnumerateDirectories(_themesRoot).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            string pkgName = Path.GetFileName(dir);
            int themeCount = Directory.EnumerateFiles(dir, "*.json*", SearchOption.AllDirectories)
                .Count(f => (f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                             f.EndsWith(".jsonc", StringComparison.OrdinalIgnoreCase)) &&
                            !string.Equals(Path.GetFileName(f), "package.json", StringComparison.OrdinalIgnoreCase));
            list.Add(new InstalledThemePackage(pkgName, $"{themeCount} color theme{(themeCount == 1 ? "" : "s")}", dir, IsBuiltIn: false));
        }

        return list;
    }

    public void UninstallPackage(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return;

        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_themesRoot)) + Path.DirectorySeparatorChar;
        string targetFull = Path.GetFullPath(directoryPath);
        if (!targetFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Cannot uninstall a theme package outside the themes directory.");

        if (Directory.Exists(targetFull))
            Directory.Delete(targetFull, recursive: true);
    }
}
