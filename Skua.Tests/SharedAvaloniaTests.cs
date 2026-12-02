using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Shared.Avalonia.Services.Theming;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Skua.Tests;

public sealed class SharedAvaloniaTests
{
    [Fact]
    public void ThemeStateCoordinator_PreservesExplicitActiveThemeNameOnReload()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"skua-theme-test-{Guid.NewGuid():N}.json");
        try
        {
            InMemorySettingsService settings = new();
            ThemeStateStore store = new(AppRole.Client, tempFile);

            ThemeStateCoordinator writer = new(settings, store, AppRole.Client)
            {
                IsDarkTheme = true,
                PreferredDarkTheme = "Dark Modern",
                PreferredLightTheme = "Light Modern",
                ActiveThemeName = "Custom QuickPick Theme"
            };
            writer.Save();

            ThemeStateCoordinator reader = new(settings, store, AppRole.Client);
            reader.Load();

            Assert.Equal("Custom QuickPick Theme", reader.ActiveThemeName);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    [Fact]
    public void ThemeStateCoordinator_DerivesActiveThemeWhenEmptyOnReload()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"skua-theme-test-{Guid.NewGuid():N}.json");
        try
        {
            InMemorySettingsService settings = new();
            ThemeStateStore store = new(AppRole.Client, tempFile);

            store.Save(new ProcessThemeFileState
            {
                IsDarkTheme = false,
                PreferredDarkTheme = "Dark Modern",
                PreferredLightTheme = "Light Modern",
                ActiveThemeName = ""
            });

            ThemeStateCoordinator reader = new(settings, store, AppRole.Client);
            reader.Load();

            Assert.Equal("Light Modern", reader.ActiveThemeName);
        }
        finally
        {
            if (File.Exists(tempFile))
                File.Delete(tempFile);
        }
    }

    private sealed class InMemorySettingsService : ISettingsService
    {
        private readonly Dictionary<string, object?> _values = new();

        public void Set<T>(string key, T value) => _values[key] = value;

        public T? Get<T>(string key) => _values.TryGetValue(key, out object? v) && v is T typed ? typed : default;

        public T Get<T>(string key, T defaultValue) => _values.TryGetValue(key, out object? v) && v is T typed ? typed : defaultValue;

        public void Initialize(AppRole role) { }
        public SharedSettings GetShared() => new();
        public ClientSettings GetClient() => new();
        public ManagerSettings GetManager() => new();
        public void SetApplicationVersion() { }
        public void ReloadSettings() { }
    }
}
