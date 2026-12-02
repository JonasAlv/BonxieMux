using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;
using Skua.App.Avalonia.AppStartup;
using Skua.App.Avalonia.Services;
using Skua.Backend.Audio;
using Skua.Backend.Flash;
using Skua.Backend.Ipc;
using Skua.Core.AppStartup;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Shared.Avalonia.Controls.Shell;
using Skua.Shared.Avalonia.Controls.Theming;
using Skua.Shared.Avalonia.Services;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Skua.App.Avalonia;

public partial class App : Application
{
    private static readonly SingleInstanceGate s_singleInstanceGate = new();
    private static TrayIconController? s_trayIconController;

    private int _parentHostProcessId;
    private DispatcherTimer? _hostThemeSyncTimer;
    private AvaloniaThemeService? _pendingHostThemeSync;

    public static string? HostInstanceId => s_singleInstanceGate.HostInstanceId;
    public static string HostPipeName => s_singleInstanceGate.HostPipeName;

    public static void DisposeTrayIcon() => s_trayIconController?.Dispose();
    public static void ReleaseHostInstance() => s_singleInstanceGate.Release();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        WindowTitleBar.SetDefaultIcon(WindowTitleBar.AppIconUri);
        AppShutdownCoordinator.RegisterGlobalExceptionHandlers();
        ConfigureJsonDefaults();

        // Child processes keep env credentials until SkuaStartupHandler reads & scrubs them.
        bool isEmbed = Array.Exists(
            Environment.GetCommandLineArgs(),
            a => string.Equals(a, "--embed", StringComparison.OrdinalIgnoreCase));
        AppLaunchOptions launch = AppLaunchOptions.ParseFromEnvironment(scrubCredentialEnv: !isEmbed);

        ConfigureServices(launch);

        Task.Run(() =>
        {
            try
            {
                Ioc.Default.GetRequiredService<IDiagnosticsService>().Start();
                Ioc.Default.GetRequiredService<ISettingsService>().SetApplicationVersion();
            }
            catch { }
        });

        ColorSpectrumFix.Initialize();

        IThemeService themeService = Ioc.Default.GetRequiredService<IThemeService>();
        ThemeResourceApplicator.AttachThemeService(this, themeService, ats =>
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
                desktop.MainWindow is Views.TabbedHostWindow hostWindow)
            {
                ThemeResourceApplicator.ApplyTitleBarTheme(hostWindow, ats.IsDarkTheme);
            }
            QueueHostThemeSync(ats);
        });

        if (launch.HasEmbedFlag && launch.EmbedHwnd != 0)
            HotKeys.HostHwnd = new IntPtr(launch.EmbedHwnd);

        s_singleInstanceGate.Configure(launch.HostInstanceId, launch.HostPipeName);
        HotKeys.SendHostCommandAction = s_singleInstanceGate.SendHostCommandFireAndForget;

        _parentHostProcessId = launch.ParentHostProcessId;
        if (_parentHostProcessId > 0)
            WindowTitleBar.ArtworkPathChanged += OnTitleBarArtworkPathChanged;
        if (_parentHostProcessId > 0 && themeService is AvaloniaThemeService initialTheme)
            QueueHostThemeSync(initialTheme);

        s_trayIconController = new TrayIconController(this);

        if (!launch.HasEmbedFlag)
        {
            HotKeys.IsHostProcess = true;
            Task.Run(() =>
            {
                IClientFilesService clientFiles = Ioc.Default.GetRequiredService<IClientFilesService>();
                clientFiles.CreateDirectories();
                clientFiles.CreateFiles();
                AppImageDesktopIntegration.EnsureIntegrated(AppIdentity.BonxieMux);
            });
        }
        else
        {
            s_trayIconController.ClearIconsForChildProcess();
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktopLifetime)
        {
            FlashUtil.UiPost = static action => Dispatcher.UIThread.Post(action);
            desktopLifetime.ShutdownMode = ShutdownMode.OnMainWindowClose;
            Task.Run(() => FlashUtil.PreloadSwf());

            if (launch.HasEmbedFlag)
            {
                LaunchEmbeddedChildWindow(desktopLifetime, launch.HostPid);
            }
            else
            {
                if (s_singleInstanceGate.TryAcquireOrForward(launch.ClientForwardArgs))
                {
                    Environment.Exit(0);
                    return;
                }

                s_trayIconController.SetupHostTrayIcon();
                Views.TabbedHostWindow masterWindow = new(launch.ClientForwardArgs);
                desktopLifetime.MainWindow = masterWindow;
                ThemeResourceApplicator.ApplyTitleBarTheme(masterWindow, themeService.IsDarkTheme);
            }

            desktopLifetime.Exit += (_, _) => AppShutdownCoordinator.HandleDesktopExit(DisposeTrayIcon);
        }

        Task.Run(AppShutdownCoordinator.InitializeStartupServicesAsync);
        base.OnFrameworkInitializationCompleted();
    }

    private static void ConfigureJsonDefaults()
    {
        JsonConvert.DefaultSettings = () => new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            MissingMemberHandling = MissingMemberHandling.Ignore,
            Converters = { new Skua.Core.Models.Converters.WholeNumberConverter() },
            Error = (_, args) =>
            {
                if (args.ErrorContext.Error.Message.Contains("No JSON content found") ||
                    args.ErrorContext.Error.Message.Contains("Error converting value {null}"))
                {
                    args.ErrorContext.Handled = true;
                    return;
                }
                System.Diagnostics.Trace.WriteLine($"[JSON Warning] {args.ErrorContext.Path}: {args.ErrorContext.Error.Message}");
                args.ErrorContext.Handled = true;
            }
        };
    }

    public static IServiceCollection ConfigureServices(IServiceCollection services, AppLaunchOptions? launchOptions = null)
    {
        services.AddSingleton(launchOptions ?? AppLaunchOptions.ParseFromEnvironment(scrubCredentialEnv: false));
        services.AddCommonServices();
        services.AddCompiler();
        services.AddScriptableObjects();
        services.AddSharedAvaloniaServices(AppRole.Client);
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IWindowService, WindowService>();
        services.AddSingleton(HotKeys.CreateHotKeys);
        services.AddSingleton<IHotKeyService, HotKeyService>();
        services.AddSingleton<ISoundService, SoundService>();
        services.AddSingleton<IFlashUtil, FlashUtil>();
        services.AddSingleton<IScreenshotService, ScreenshotService>();
        services.AddSingleton<SkuaStartupHandler>();
        AppStartup.Services.AddSkuaMainAppViewModels(services);
        return services;
    }

    private static void ConfigureServices(AppLaunchOptions launchOptions)
    {
        ServiceCollection services = new();
        ConfigureServices(services, launchOptions);
        Ioc.Default.ConfigureServices(services.BuildServiceProvider());
    }

    private static void LaunchEmbeddedChildWindow(IClassicDesktopStyleApplicationLifetime desktop, int hostPid)
    {
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        Views.MainWindow mainChild = new()
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Title = "Skua-Child",
            MinWidth = 0,
            MinHeight = 0,
            Width = 1,
            Height = 1,
            Opacity = 0,
            Position = new PixelPoint(-32000, -32000),
            WindowDecorations = WindowDecorations.None,
            ShowInTaskbar = false,
            ShowActivated = false
        };
        mainChild.Closed += (_, _) => desktop.Shutdown();
        desktop.MainWindow = mainChild;
        mainChild.HideTitleBar();

        mainChild.Opened += (_, _) =>
        {
            // On Wayland, TryGetPlatformHandle()?.Handle is process-local and can collide across child processes.
            // Use the OS PID as the globally unique per-tab handle.
            IntPtr childHwnd = new(Environment.ProcessId);
            mainChild.Opacity = 1;

            try
            {
                string dir = ClientFileSources.TabsDIR;
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, $"ready_{Environment.ProcessId}.txt"), childHwnd.ToInt64().ToString());
            }
            catch { }

            Dispatcher.UIThread.Post(() =>
            {
                if (!HotKeys.IsDetachedMode)
                    mainChild.Hide();
            }, DispatcherPriority.Background);
        };

        AppShutdownCoordinator.StartParentHostWatchdog(hostPid);
    }

    private void OnTitleBarArtworkPathChanged(string? path)
    {
        if (_parentHostProcessId <= 0)
            return;

        HostChildBus.SendToHost(HostPipeName, new ArtworkSyncMessage(path));
    }

    private void QueueHostThemeSync(AvaloniaThemeService themeService)
    {
        if (_parentHostProcessId <= 0)
            return;

        _pendingHostThemeSync = themeService;
        if (_hostThemeSyncTimer is null)
        {
            DispatcherTimer syncTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
            syncTimer.Tick += (_, _) =>
            {
                syncTimer.Stop();
                AvaloniaThemeService? latestTheme = _pendingHostThemeSync;
                _pendingHostThemeSync = null;
                if (latestTheme is not null)
                    SendHostThemeSnapshot(latestTheme);
            };
            _hostThemeSyncTimer = syncTimer;
        }

        _hostThemeSyncTimer.Stop();
        _hostThemeSyncTimer.Start();
    }

    private void SendHostThemeSnapshot(AvaloniaThemeService themeService)
    {
        try
        {
            HostChildBus.SendToHost(
                HostPipeName,
                new ThemeSyncMessage(
                    themeService.IsDarkTheme,
                    themeService.PrimaryHex,
                    themeService.ForegroundHex,
                    themeService.ActiveThemeName,
                    themeService.IsComfortableDensity));
        }
        catch { }
    }
}
