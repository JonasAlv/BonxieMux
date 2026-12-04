using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using Skua.App.Avalonia.Services;
using Skua.Backend.Ipc;
using Skua.Core.Interfaces;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.Views;

public partial class TabbedHostWindow
{
    private HostIpcServer? _ipcServer;

    private void StartPipeServer()
    {
        _ipcServer ??= new HostIpcServer(App.HostPipeName, HandlePipeMessage);
        _ipcServer.Start();
    }

    private void HandlePipeMessage(string line)
    {
        if (HostChildBus.TryDecodeChildToHost(line, out ChildToHostMessage? busMessage) && busMessage is not null)
        {
            HandleBusMessage(busMessage);
            return;
        }

        string[]? parsedArgs = null;
        try
        {
            if (line.TrimStart().StartsWith("["))
                parsedArgs = JsonSerializer.Deserialize<string[]>(line);
        }
        catch { }

        parsedArgs ??= ParseRawCommandLine(line);
        Dispatcher.UIThread.Post(() => AddNewInstance(parsedArgs));
    }

    private void HandleBusMessage(ChildToHostMessage message)
    {
        switch (message)
        {
            case FullscreenToggleMessage:
                Dispatcher.UIThread.Post(() =>
                {
                    if (Skua.Core.AppStartup.HotKeys.ActiveChildHwnd != IntPtr.Zero &&
                        _viewportShell.TryGetDetached(Skua.Core.AppStartup.HotKeys.ActiveChildHwnd, out DetachedTabWindow? detTab) &&
                        detTab != null)
                    {
                        detTab.ToggleFullScreen();
                        return;
                    }
                    ToggleFullScreen();
                });
                break;

            case GameOnlyToggleMessage:
                Dispatcher.UIThread.Post(() =>
                {
                    if (Skua.Core.AppStartup.HotKeys.ActiveChildHwnd != IntPtr.Zero &&
                        _viewportShell.TryGetDetached(Skua.Core.AppStartup.HotKeys.ActiveChildHwnd, out DetachedTabWindow? detTab) &&
                        detTab != null)
                    {
                        detTab.ToggleGameOnly();
                        return;
                    }
                    ToggleGameOnly();
                });
                break;

            case QuickLaunchRequestMessage:
                OpenQuickLaunchFromHotkey();
                break;

            case QueueScriptBusMessage queueScript:
                Dispatcher.UIThread.Post(() =>
                {
                    if (ArmyCoordinator.IsArmySchedulerVisible)
                        CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger.Default.Send<Skua.Core.Messaging.QueueScriptMessage, int>(
                            new(queueScript.ScriptPath),
                            (int)Skua.Core.Messaging.MessageChannels.ScriptStatus);
                });
                break;

            case ArtworkSyncMessage artwork:
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        Skua.Shared.Avalonia.Controls.Shell.WindowTitleBar.SetArtworkPath(
                            string.IsNullOrWhiteSpace(artwork.ArtworkPath) ? null : artwork.ArtworkPath);
                    }
                    catch (Exception ex)
                    {
                        Trace.WriteLine($"BonxieMux artwork sync failed: {ex.GetType().Name}: {ex.Message}");
                    }
                });
                break;

            case ThemeSyncMessage theme:
                if (Color.TryParse(theme.PrimaryHex, out Color primary) &&
                    Color.TryParse(theme.ForegroundHex, out Color foreground))
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            if (Ioc.Default.GetService<IThemeService>() is Skua.Shared.Avalonia.Services.AvaloniaThemeService themeService)
                            {
                                themeService.ApplyExternalThemeSnapshot(
                                    theme.IsDark,
                                    primary,
                                    foreground,
                                    theme.ActiveThemeName,
                                    theme.IsComfortableDensity);
                            }
                        }
                        catch (Exception ex)
                        {
                            Trace.WriteLine($"BonxieMux theme sync failed: {ex.GetType().Name}: {ex.Message}");
                        }
                    });
                }
                break;

            case DockRequestMessage dock:
                Dispatcher.UIThread.Post(() => DockChildInstance(dock.ChildPid));
                break;

            case AutoStateMessage autoState:
                Dispatcher.UIThread.Post(() => ApplyChildAutoState(autoState.ChildPid, autoState.PayloadJson));
                break;

            case JumpStateMessage jumpState:
                Dispatcher.UIThread.Post(() => ApplyChildJumpState(jumpState.ChildPid, jumpState.PayloadJson));
                break;

            case MugetsuSettingMessage mugetsu:
                Dispatcher.UIThread.Post(() =>
                {
                    if (_isClosing)
                        return;

                    if (mugetsu.Name == "uncapped")
                        Controls.WaylandSessionAdapter.SetAllUncapped(mugetsu.Value == "true");
                    else if (mugetsu.Name == "interpolation")
                        Controls.WaylandSessionAdapter.SetAllInterpolation(mugetsu.Value == "true");

                    var payload = new { input = "mugetsu_setting", name = mugetsu.Name, value = mugetsu.Value };
                    foreach (TabInfo tab in _tabs.Values)
                    {
                        if (tab.Process is { HasExited: false } proc)
                            TabIpc.SendInput(proc.Id, payload);
                    }
                });
                break;

            case HeadlessStateMessage headless:
                Dispatcher.UIThread.Post(() => ApplyChildHeadlessState(headless.ChildPid, headless.Manual, headless.Auto, headless.Seq));
                break;

            case ScriptStateMessage script:
                Dispatcher.UIThread.Post(() => ApplyChildScriptState(script.ChildPid, script.IsRunning, script.IsPaused, script.ScriptName));
                break;

            case GlobalOptionMessage globalOpt:
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        var hostOpts = Ioc.Default.GetRequiredService<IScriptOption>();
                        Skua.Core.Services.OptionSharing.Apply(hostOpts, new Skua.Core.Services.SharedOptionCommand("set", globalOpt.Name, globalOpt.Value));
                        if (globalOpt.Name.StartsWith("AutoHeadless", StringComparison.Ordinal))
                            RefreshHeadlessOverlays();
                        else if (globalOpt.Name == nameof(IScriptOption.StreamerMode))
                            RefreshAllTabTitles();
                    }
                    catch { }
                });
                break;
        }
    }
}
