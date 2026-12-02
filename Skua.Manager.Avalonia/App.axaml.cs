using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Skua.Core.AppStartup;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Interfaces.Services;
using Skua.Core.Options;
using Skua.Core.Scripts;
using Skua.Core.Services;
using Skua.Manager.Avalonia.AppStartup;
using Skua.Manager.Avalonia.Services;
using Skua.Manager.Avalonia.ViewModels;
using Skua.Shared.Avalonia.Services;
using Skua.Shared.Avalonia.Controls.Theming;
using System;
using System.Threading;

namespace Skua.Manager.Avalonia;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public static IServiceCollection ConfigureServices(IServiceCollection services, Func<bool>? isManagerVisible = null)
    {
        services.AddCommonServices();
        services.AddTransient(Skua.Core.AppStartup.Services.CreateCompiler);
        services.AddSingleton<ILogService, LogService>();
        services.AddSingleton(new Lazy<IScriptInterface>(() => null!));
        services.AddSingleton(new Lazy<IScriptHandlers>(() => null!));
        services.AddSingleton(new Lazy<IScriptSkill>(() => null!));
        services.AddSingleton(new Lazy<IScriptDrop>(() => null!));
        services.AddSingleton(new Lazy<IScriptWait>(() => null!));
        services.AddSingleton(new Lazy<IAuraMonitorService>(() => null!));
        services.AddSingleton<IScriptManager, ScriptManager>();
        services.AddTransient<IScriptOptionContainer, ScriptOptionContainer>();
        services.AddTransient<IOptionContainer, OptionContainer>();
        services.AddSharedAvaloniaServices(Skua.Core.Models.AppRole.Manager);
        services.AddSingleton<IDialogService>(s => new DialogService(
            s.GetRequiredService<IDispatcherService>(),
            isManagerVisible));
        services.AddSingleton<IWindowService, Skua.Shared.Avalonia.Services.WindowServiceBase>();
        services.AddSingleton<IClientFilesService, ClientFilesService>();
        services.AddSkuaManagerViewModels();
        return services;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Skua.Shared.Avalonia.Controls.Shell.WindowTitleBar.SetDefaultIcon(Skua.Shared.Avalonia.Controls.Shell.WindowTitleBar.ManagerIconUri);
        var services = ConfigureServices(
            new ServiceCollection(),
            () => (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is { IsVisible: true, WindowState: not global::Avalonia.Controls.WindowState.Minimized });

        _serviceProvider = services.BuildServiceProvider();
        Ioc.Default.ConfigureServices(_serviceProvider);
        _serviceProvider.GetRequiredService<IDiagnosticsService>().Start();
        _serviceProvider.GetRequiredService<ISettingsService>().SetApplicationVersion();
        ColorSpectrumFix.Initialize();
        IThemeService themeService = _serviceProvider.GetRequiredService<IThemeService>();
        ThemeResourceApplicator.AttachThemeService(this, themeService);

        IClientFilesService clientFiles = _serviceProvider.GetRequiredService<IClientFilesService>();
        clientFiles.CreateDirectories();
        clientFiles.CreateFiles();

        System.Threading.Tasks.Task.Run(() =>
        {
            Skua.Shared.Avalonia.Services.AppImageDesktopIntegration.EnsureIntegrated(
                Skua.Shared.Avalonia.Services.AppIdentity.Manager);
        });

        ServiceProvider? startupProvider = _serviceProvider;
        CancellationToken shutdownToken = _shutdownCts.Token;
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                if (startupProvider is null || shutdownToken.IsCancellationRequested)
                    return;

                IGetScriptsService? getScripts = startupProvider.GetService<IGetScriptsService>();
                if (getScripts is null)
                    return;

                await getScripts.RefreshScriptsAsync(null, shutdownToken);

                if (shutdownToken.IsCancellationRequested)
                    return;

                ISettingsService settings = startupProvider.GetRequiredService<ISettingsService>();
                if (settings.Get<bool>("CheckBotScriptsUpdates") && settings.Get<bool>("AutoUpdateBotScripts")
                    && (getScripts.Missing > 0 || getScripts.Outdated > 0))
                {
                    await ScriptStartupUpdater.DownloadMissingAndOutdatedAsync(getScripts, startupProvider.GetRequiredService<IDialogService>());
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Startup script update failed: {ex.Message}");
            }
        });

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Startup += OnStartup;
            desktop.Exit += OnDesktopExit;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void OnStartup(object? sender, ControlledApplicationLifetimeStartupEventArgs e)
    {
        if (_serviceProvider is null)
            return;

        var mainWindow = _serviceProvider.GetRequiredService<Views.MainWindow>();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = mainWindow;
        mainWindow.Show();

        AppUpdaterViewModel appUpdater = _serviceProvider.GetRequiredService<AppUpdaterViewModel>();
        ISettingsService settings = _serviceProvider.GetRequiredService<ISettingsService>();
        if (settings.Get("CheckClientUpdates", true))
            _ = appUpdater.CheckForUpdateAsync();

        if (settings.Get("SchedulerAutoStart", true))
            _serviceProvider.GetService<Services.Scheduler.ISchedulerService>()?.Start();
    }

    private readonly System.Threading.CancellationTokenSource _shutdownCts = new();

    private void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        try { _shutdownCts.Cancel(); } catch { }

        ServiceProvider? provider = System.Threading.Interlocked.Exchange(ref _serviceProvider, null);
        if (provider is null)
            return;

        try
        {
            if (provider.GetService<IThemeService>() is AvaloniaThemeService ats)
                ats.FlushPendingSave();
        }
        catch { }

        try
        {
            System.Threading.Tasks.Task.Run(async () =>
            {
                try { await provider.GetRequiredService<IDiagnosticsService>().DisposeAsync(); } catch { }
                try { await provider.DisposeAsync(); } catch { }
            }).Wait(TimeSpan.FromMilliseconds(1500));
        }
        catch { }
        finally
        {
            try { _shutdownCts.Dispose(); } catch { }
        }
    }

    private void TrayShowManager_Click(object? sender, EventArgs e)
    {
        StrongReferenceMessenger.Default.Send<ShowMainWindowMessage>();
    }

    private void TrayIcon_Clicked(object? sender, EventArgs e)
    {
        StrongReferenceMessenger.Default.Send<ShowMainWindowMessage>();
    }

    private void TrayLaunchClient_Click(object? sender, EventArgs e)
    {
        LauncherViewModel? launcher = _serviceProvider?.GetService<LauncherViewModel>();
        if (launcher != null)
            _ = launcher.LaunchSkua();
    }

    private void TrayUpdateScripts_Click(object? sender, EventArgs e)
    {
        StrongReferenceMessenger.Default.Send<UpdateScriptsMessage>(new(false));
    }

    private void TrayResetScripts_Click(object? sender, EventArgs e)
    {
        StrongReferenceMessenger.Default.Send<UpdateScriptsMessage>(new(true));
    }

    private void TrayCheckUpdate_Click(object? sender, EventArgs e)
    {
        StrongReferenceMessenger.Default.Send<CheckClientUpdateMessage>();
    }

    private void TrayExit_Click(object? sender, EventArgs e)
    {
        StrongReferenceMessenger.Default.Send<ExitManagerMessage>();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }
}
