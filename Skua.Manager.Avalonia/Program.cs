using Avalonia;
using Avalonia.Skia;
using Skua.Core.Models;
using Skua.Shared.Avalonia.Services;
using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace Skua.Manager.Avalonia;

internal static class Program
{
    public static void ReleaseSingleInstanceLock() => SingleInstanceSocketGuard.Release();

    static Program()
    {
        AvaloniaAppBootstrap.InitializeAssemblyResolvers();
    }

    [STAThread]
    public static void Main(string[] args)
    {
        AvaloniaAppBootstrap.IgnoreSighup();
        ClientFileSources.EnsureInitialized();

        if (!SingleInstanceSocketGuard.TryAcquireOrNotifyExisting())
            return;

        RunApp(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunApp(string[] args)
    {
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            try
            {
                Directory.CreateDirectory(ClientFileSources.SkuaDIR);
                File.WriteAllText(Path.Combine(ClientFileSources.SkuaDIR, "crash_manager.txt"), ex.ToString());
            }
            catch
            {
            }
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        AppBuilder builder = AppBuilder.Configure<App>()
            .UseWayland()
#pragma warning disable AVALONIA_WAYLAND_FORCE_CSD
            .With(new WaylandPlatformOptions { ForceDrawnDecorations = true })
#pragma warning restore AVALONIA_WAYLAND_FORCE_CSD
            .UseSkia()
            .UseHarfBuzz();

#if DEBUG
        builder = builder.WithDeveloperTools().LogToTrace();
#endif
        return builder;
    }
}
