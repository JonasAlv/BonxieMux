using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using Skua.App.Avalonia.Controls;
using Skua.App.Avalonia.Services.Host;
using Skua.Backend.Army;
using Skua.Backend.Ipc;
using Skua.Core.AppStartup;
using Skua.Core.Interfaces;
using System;
using System.Linq;

namespace Skua.App.Avalonia.Views;

public partial class TabbedHostWindow
{
    private readonly HostStatusBarCoordinator _statusBarCoordinator = new();

    private void WireHostStatusBar()
    {
        if (HostStatusBar == null)
            return;

        HostStatusBarCoordinator.WireBar(HostStatusBar, new HostStatusActions(
            OpenButler: () => SendActiveChildCommand("MENU|ButlerV5 Avalonia"),
            OpenWatchdog: () => SendActiveChildCommand("MENU|Watch Dog"),
            OpenLocation: () => SendActiveChildCommand("MENU|OMNISCOPE"),
            OpenScriptLoader: () => SendActiveChildCommand("OPEN_SCRIPT_LOADER"),
            ToggleAuto: () =>
            {
                if (_mainQuickBar.AutoToggle != null)
                    _mainQuickBar.AutoToggle.IsChecked = !(_mainQuickBar.AutoToggle.IsChecked == true);
            },
            ToggleAutoHeadless: ToggleAutoHeadless,
            CycleGridLayout: CycleGridLayout,
            ToggleGameSize: CycleGameSize));
    }

    private HostStatusBarControl CreateDetachedStatusBar(DetachedTabWindow ctx)
    {
        HostStatusBarControl bar = new();
        HostStatusBarCoordinator.WireBar(bar, new HostStatusActions(
            OpenButler: () => TabIpc.SendCommand(ctx.ChildPid, "MENU|ButlerV5 Avalonia"),
            OpenWatchdog: () => TabIpc.SendCommand(ctx.ChildPid, "MENU|Watch Dog"),
            OpenLocation: () => TabIpc.SendCommand(ctx.ChildPid, "MENU|OMNISCOPE"),
            OpenScriptLoader: () => TabIpc.SendCommand(ctx.ChildPid, "OPEN_SCRIPT_LOADER"),
            ToggleAuto: () =>
            {
                if (ctx.QuickBar.AutoToggle != null)
                    ctx.QuickBar.AutoToggle.IsChecked = !(ctx.QuickBar.AutoToggle.IsChecked == true);
            },
            ToggleAutoHeadless: ToggleAutoHeadless,
            CycleGridLayout: null,
            ToggleGameSize: () =>
            {
                ctx.StretchGame = !ctx.StretchGame;
                ctx.ApplyViewportSizing();
                UpdateStatusBar();
            }));
        ctx.StatusBar = bar;
        return bar;
    }

    private void ApplyChildScriptState(int childPid, bool isRunning, bool isPaused, string scriptName)
    {
        _statusBarCoordinator.UpdateChildScriptState(childPid, scriptName, isRunning, isPaused);
        UpdateStatusBar();
    }

    private void UpdateTabScriptIndicators()
    {
        foreach (TabInfo info in _tabs.Values)
        {
            int pid = info.Process?.Id ?? 0;
            HostStatusBarCoordinator.ChildScriptState? state = pid > 0 && _statusBarCoordinator.TryGetChildScriptState(pid, out var st)
                ? st
                : null;
            HostStatusBarCoordinator.UpdateTabScriptDot(info.ScriptDot, pid, state);
        }
    }

    private TabInfo? ResolveStatusTabInfo()
    {
        if (InstancesTabControl.SelectedItem is TabItem selected && _tabs.TryGetValue(selected, out TabInfo? selInfo))
            return selInfo;

        if (_lastSelectedTab != null && _tabs.TryGetValue(_lastSelectedTab, out TabInfo? lastInfo))
            return lastInfo;

        if (HotKeys.ActiveChildHwnd != IntPtr.Zero)
            return _tabs.Values.FirstOrDefault(t => t.ChildHwnd == HotKeys.ActiveChildHwnd);

        return _tabs.Values.FirstOrDefault();
    }

    private void UpdateStatusBar()
    {
        if (HostStatusBar == null || _isClosing)
            return;

        UpdateTabScriptIndicators();

        bool autoHeadless = false;
        try { autoHeadless = Ioc.Default.GetService<IScriptOption>()?.AutoHeadless == true; } catch { }

        TabInfo? activeInfo = ResolveStatusTabInfo();
        HostStatusBar.ApplySnapshot(BuildStatusSnapshot(activeInfo, _isGridViewEnabled, _stretchGame, _statusBarCoordinator.ActiveTabAutoRunning, autoHeadless));

        foreach (DetachedTabWindow ctx in _viewportShell.DetachedWindows)
        {
            if (ctx.StatusBar == null)
                continue;

            TabInfo? tabInfo = _tabs.Values.FirstOrDefault(t => t.ChildHwnd == ctx.ChildHwnd);
            if (tabInfo == null)
                continue;

            bool autoRunning = ctx.QuickBar.AutoActiveDot?.IsVisible == true;
            ctx.StatusBar.ApplySnapshot(BuildStatusSnapshot(tabInfo, isGridView: false, ctx.StretchGame, autoRunning, autoHeadless));
        }
    }

    private HostStatusSnapshot BuildStatusSnapshot(TabInfo? info, bool isGridView, bool stretchGame, bool autoRunning, bool autoHeadless)
    {
        string charKey = !string.IsNullOrWhiteSpace(info?.LastCharacterName)
            ? info.LastCharacterName
            : (info?.AccountOrderKey ?? string.Empty);

        string title = info?.TabItem != null ? GetTabTitle(info.TabItem) : string.Empty;
        if (info != null && string.IsNullOrWhiteSpace(title))
            title = $"Client {info.ClientNumber}";

        int pid = info?.Process?.Id ?? 0;
        ArmyClientLocation? location = pid > 0 && _armyJumpStore.LatestClientLocations.TryGetValue(pid, out ArmyClientLocation? loc)
            ? loc
            : null;

        bool isStarting = info != null && !info.IsLoaded && string.IsNullOrWhiteSpace(info.LastCharacterName);
        bool isHeadless = info != null
            && info.ChildHwnd != IntPtr.Zero
            && PredictEffectiveHeadless(info.ChildHwnd, isGridView, isShownTile: true);

        return _statusBarCoordinator.BuildSnapshot(
            hasTab: info != null,
            tabTitle: title,
            isStarting: isStarting,
            charKey: charKey,
            pid: pid,
            location: location,
            autoRunning: autoRunning,
            autoHeadless: autoHeadless,
            isHeadless: isHeadless,
            isGridView: isGridView,
            gridLayout: _gridLayout,
            stretchGame: stretchGame,
            follows: _follows);
    }
}
