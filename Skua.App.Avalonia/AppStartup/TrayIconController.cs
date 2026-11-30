using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Skua.Shared.Avalonia.Controls.Shell;
using System;

namespace Skua.App.Avalonia.AppStartup;

/// <summary>
/// Isolates Avalonia <see cref="TrayIcon"/> lifecycle (host setup, child icon stripping,
/// show/hide/exit commands, and UI-thread-safe disposal) from <see cref="App"/>.
/// </summary>
internal sealed class TrayIconController
{
    private readonly Application _app;
    private TrayIcon? _trayIcon;

    public TrayIconController(Application app)
    {
        _app = app;
    }

    public void ClearIconsForChildProcess()
    {
        try
        {
            TrayIcons? icons = TrayIcon.GetIcons(_app);
            if (icons != null)
            {
                foreach (TrayIcon ic in icons)
                    ic.IsVisible = false;
                icons.Clear();
            }
            TrayIcon.SetIcons(_app, null);
        }
        catch { }
    }

    public void SetupHostTrayIcon()
    {
        try
        {
            WindowIcon? icon = WindowTitleBar.DefaultWindowIcon;

            _trayIcon = new TrayIcon
            {
                Icon = icon,
                ToolTipText = "BonxieMux",
                IsVisible = true
            };
            _trayIcon.Clicked += (_, _) => ShowMainWindow();

            NativeMenu menu = new();

            NativeMenuItem showItem = new("Show Client");
            showItem.Click += (_, _) => ShowMainWindow();
            menu.Add(showItem);

            NativeMenuItem hideItem = new("Hide Client");
            hideItem.Click += (_, _) => HideMainWindow();
            menu.Add(hideItem);

            menu.Add(new NativeMenuItemSeparator());

            NativeMenuItem exitItem = new("Exit");
            exitItem.Click += (_, _) =>
            {
                Dispose();
                if (_app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    desktop.Shutdown();
            };
            menu.Add(exitItem);

            _trayIcon.Menu = menu;
            TrayIcon.SetIcons(_app, new TrayIcons { _trayIcon });
        }
        catch { }
    }

    public void Dispose()
    {
        try
        {
            void Cleanup()
            {
                try
                {
                    if (_trayIcon != null)
                    {
                        _trayIcon.IsVisible = false;
                        if (_trayIcon is IDisposable d)
                            d.Dispose();
                        _trayIcon = null;
                    }

                    TrayIcons? icons = TrayIcon.GetIcons(_app);
                    if (icons != null)
                    {
                        foreach (TrayIcon ic in icons)
                        {
                            try
                            {
                                ic.IsVisible = false;
                                if (ic is IDisposable d)
                                    d.Dispose();
                            }
                            catch { }
                        }
                        icons.Clear();
                    }
                    TrayIcon.SetIcons(_app, null);
                }
                catch { }
            }

            if (Dispatcher.UIThread.CheckAccess())
                Cleanup();
            else
                Dispatcher.UIThread.InvokeAsync(Cleanup).Wait(TimeSpan.FromMilliseconds(500));
        }
        catch { }
    }

    private void ShowMainWindow()
    {
        if (_app.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop || desktop.MainWindow is null)
            return;

        if (!desktop.MainWindow.IsVisible)
            desktop.MainWindow.Show();
        if (desktop.MainWindow.WindowState == WindowState.Minimized)
            desktop.MainWindow.WindowState = WindowState.Normal;
        desktop.MainWindow.Activate();
    }

    private void HideMainWindow()
    {
        if (_app.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop || desktop.MainWindow is null)
            return;

        desktop.MainWindow.WindowState = WindowState.Minimized;
    }
}
