using Microsoft.Extensions.DependencyInjection;
using Skua.Core.Interfaces;
using Skua.Core.Models;

namespace Skua.Shared.Avalonia.Services;

/// <summary>
/// Shared UI service registrations used by both <c>Skua.App.Avalonia</c> and <c>Skua.Manager.Avalonia</c>
/// so neither host can drift or miss a core UI service.
/// </summary>
public static class SharedAvaloniaServices
{
    public static IServiceCollection AddSharedAvaloniaServices(this IServiceCollection services, AppRole role)
    {
        services.AddSingleton<ISettingsService>(_ => new SettingsService(role));
        services.AddSingleton<IDispatcherService, DispatcherService>();
        services.AddSingleton<IFileDialogService, FileDialogService>();
        services.AddSingleton<IClipboardService, ClipboardService>();
        services.AddSingleton<IThemeService>(s => new AvaloniaThemeService(s.GetRequiredService<ISettingsService>(), role));
        return services;
    }
}
