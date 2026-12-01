using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.AppStartup;
using Skua.Core.Interfaces;
using Skua.Core.Services;
using Skua.Shared.Avalonia.Services;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.AppStartup;

/// <summary>
/// Coordinates process-level resilience and teardown: global unhandled exception logging,
/// embedded child parent-PID watchdog, deferred startup service initialization, and
/// bounded-timeout desktop exit cleanup.
/// </summary>
internal static class AppShutdownCoordinator
{
    private static int _exceptionDialogShown;

    public static void RegisterGlobalExceptionHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Exception ex = e.ExceptionObject as Exception ?? new Exception("Unknown unhandled exception.");
            WriteUnhandledException("AppDomain.CurrentDomain.UnhandledException", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Trace.WriteLine($"TaskScheduler.UnobservedTaskException: {e.Exception}");
            e.SetObserved();
        };
    }

    public static void StartParentHostWatchdog(int hostPid)
    {
        if (hostPid <= 0)
            return;

        Task.Run(async () =>
        {
            try
            {
                Process parentProcess = Process.GetProcessById(hostPid);
                parentProcess.EnableRaisingEvents = true;
                parentProcess.Exited += (_, _) =>
                {
                    try { Process.GetCurrentProcess().Kill(); } catch { }
                };
                while (!parentProcess.HasExited)
                {
                    await Task.Delay(1000);
                }
            }
            catch { }

            try { Process.GetCurrentProcess().Kill(); } catch { }
        });
    }

    public static async Task InitializeStartupServicesAsync()
    {
        try
        {
            MainMenu.RegisterManagedWindows(Ioc.Default.GetRequiredService<IWindowService>());
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Startup window service init failed: {ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            Ioc.Default.GetRequiredService<IPluginManager>().Initialize();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Startup plugin init failed: {ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            Ioc.Default.GetRequiredService<IHotKeyService>().Reload();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Startup hotkey init failed: {ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            IGetScriptsService? getScripts = Ioc.Default.GetService<IGetScriptsService>();
            if (getScripts is null)
                return;

            await getScripts.GetScriptsAsync(null, default);

            if (!HotKeys.IsHostProcess)
                return;

            ISettingsService settings = Ioc.Default.GetRequiredService<ISettingsService>();
            IDialogService dialogService = Ioc.Default.GetRequiredService<IDialogService>();
            if (settings.Get<bool>("CheckBotScriptsUpdates") && (getScripts.Missing > 0 || getScripts.Outdated > 0)
                && (settings.Get<bool>("AutoUpdateBotScripts")
                    || dialogService.ShowMessageBox("Would you like to update your scripts?", "Script Update", true) == true))
            {
                await ScriptStartupUpdater.DownloadMissingAndOutdatedAsync(getScripts, dialogService);
            }
        }
        catch { }
    }

    public static void HandleDesktopExit(Action disposeTrayIcon)
    {
        disposeTrayIcon();
        try
        {
            if (Ioc.Default.GetService<IThemeService>() is AvaloniaThemeService ats)
                ats.FlushPendingSave();
        }
        catch { }

        Task.Run(async () =>
        {
            try
            {
                Task cleanupTask = Task.Run(async () =>
                {
                    try { await Ioc.Default.GetRequiredService<IDiagnosticsService>().DisposeAsync(); } catch { }
                    try { Ioc.Default.GetRequiredService<ICaptureProxy>().Stop(); } catch { }
                    try
                    {
                        await ((IAsyncDisposable)Ioc.Default.GetRequiredService<IScriptBoost>()).DisposeAsync();
                        await ((IAsyncDisposable)Ioc.Default.GetRequiredService<IScriptBotStats>()).DisposeAsync();
                        await ((IAsyncDisposable)Ioc.Default.GetRequiredService<IScriptDrop>()).DisposeAsync();
                        await Ioc.Default.GetRequiredService<IScriptManager>().StopScript();
                        await ((IScriptInterfaceManager)Ioc.Default.GetRequiredService<IScriptInterface>()).StopTimerAsync();
                    }
                    catch { }
                    try { Ioc.Default.GetRequiredService<IFlashUtil>().Dispose(); } catch { }
                    try
                    {
                        if (Ioc.Default.GetRequiredService<IHotKeyService>() is IDisposable disposableHotKeys)
                            disposableHotKeys.Dispose();
                    }
                    catch { }

                    try
                    {
                        WeakReferenceMessenger.Default.Cleanup();
                        WeakReferenceMessenger.Default.Reset();
                        StrongReferenceMessenger.Default.Reset();
                    }
                    catch { }
                });

                await cleanupTask.WaitAsync(TimeSpan.FromMilliseconds(1500));
            }
            catch { }
            finally
            {
                Environment.Exit(0);
            }
        });
    }

    private static void WriteUnhandledException(string source, Exception ex)
    {
        if (Interlocked.Exchange(ref _exceptionDialogShown, 1) == 1)
            return;

        try
        {
            string details = $"Unhandled exception source: {source}\r\n\r\n{ex.GetType().FullName}: {ex.Message}\r\n\r\n{ex.StackTrace}";
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "crash.txt"), details); } catch { }
            Console.Error.WriteLine(details);
        }
        catch { }
        finally
        {
            Interlocked.Exchange(ref _exceptionDialogShown, 0);
        }
    }
}
