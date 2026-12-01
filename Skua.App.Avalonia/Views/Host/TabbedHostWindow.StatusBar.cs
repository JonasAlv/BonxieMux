using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using Skua.App.Avalonia.Controls;
using Skua.App.Avalonia.Services.Host;
using Skua.Backend.Army;
using Skua.Backend.Ipc;
using Skua.Core.AppStartup;
using Skua.Core.Interfaces;
using Skua.Core.Scripts;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skua.App.Avalonia.Views;

public partial class TabbedHostWindow
{
    private readonly record struct ChildScriptState(string ScriptName, bool IsRunning, bool IsPaused);

    private readonly Dictionary<int, ChildScriptState> _childScriptStates = new();
    private readonly Dictionary<string, ScriptOption.RescueAccountInfo> _watchdogAccounts = new(StringComparer.OrdinalIgnoreCase);
    private bool _watchdogEnabled;
    private int _activeFollowGroupCount;
    private bool _activeTabAutoRunning;

    private static void SetTipIfChanged(Control target, string? tip)
    {
        if (!string.Equals(ToolTip.GetTip(target) as string, tip, StringComparison.Ordinal))
            ToolTip.SetTip(target, tip);
    }

    private void WireHostStatusBar()
    {
        if (HostStatusBar == null)
            return;

        HostStatusBar.ButlerClicked += (_, _) => SendActiveChildCommand("MENU|ButlerV5 Avalonia");
        HostStatusBar.WatchdogClicked += (_, _) => SendActiveChildCommand("MENU|Watch Dog");
        HostStatusBar.LocationClicked += (_, _) => SendActiveChildCommand("MENU|OMNISCOPE");
        HostStatusBar.ScriptClicked += (_, _) => SendActiveChildCommand("OPEN_SCRIPT_LOADER");
        HostStatusBar.AutoClicked += (_, _) =>
        {
            if (_mainQuickBar.AutoToggle != null)
                _mainQuickBar.AutoToggle.IsChecked = !(_mainQuickBar.AutoToggle.IsChecked == true);
        };
        HostStatusBar.HeadlessClicked += (_, _) => ToggleAutoHeadless();
        HostStatusBar.GridLayoutClicked += (_, _) => CycleGridLayout();
        HostStatusBar.GameSizeClicked += (_, _) => CycleGameSize();
    }

    private HostStatusBarControl CreateDetachedStatusBar(DetachedTabWindow ctx)
    {
        HostStatusBarControl bar = new();
        bar.ButlerClicked += (_, _) => TabIpc.SendCommand(ctx.ChildPid, "MENU|ButlerV5 Avalonia");
        bar.WatchdogClicked += (_, _) => TabIpc.SendCommand(ctx.ChildPid, "MENU|Watch Dog");
        bar.LocationClicked += (_, _) => TabIpc.SendCommand(ctx.ChildPid, "MENU|OMNISCOPE");
        bar.ScriptClicked += (_, _) => TabIpc.SendCommand(ctx.ChildPid, "OPEN_SCRIPT_LOADER");
        bar.AutoClicked += (_, _) =>
        {
            if (ctx.QuickBar.AutoToggle != null)
                ctx.QuickBar.AutoToggle.IsChecked = !(ctx.QuickBar.AutoToggle.IsChecked == true);
        };
        bar.HeadlessClicked += (_, _) => ToggleAutoHeadless();
        bar.GameSizeClicked += (_, _) =>
        {
            ctx.StretchGame = !ctx.StretchGame;
            ctx.ApplyViewportSizing();
            UpdateStatusBar();
        };
        ctx.StatusBar = bar;
        return bar;
    }

    private void ApplyChildScriptState(int childPid, bool isRunning, bool isPaused, string scriptName)
    {
        _childScriptStates[childPid] = new ChildScriptState(scriptName, isRunning, isPaused);
        UpdateStatusBar();
    }

    private void UpdateTabScriptIndicators()
    {
        foreach (TabInfo info in _tabs.Values)
        {
            if (info.ScriptDot == null)
                continue;

            int pid = info.Process?.Id ?? 0;
            if (pid > 0 && _childScriptStates.TryGetValue(pid, out ChildScriptState st) && (st.IsRunning || st.IsPaused))
            {
                HostStatusBarControl.SetVisibleIfChanged(info.ScriptDot, true);
                HostStatusBarControl.BindTokenIfChanged(
                    info.ScriptDot,
                    Border.BackgroundProperty,
                    st.IsPaused ? UiTokens.SkuaWarningBrush : UiTokens.SkuaSuccessBrush);
                string label = string.IsNullOrWhiteSpace(st.ScriptName) ? "Script" : st.ScriptName;
                string tip = st.IsPaused ? $"Paused: {label}" : $"Running: {label}";
                if (!string.Equals(ToolTip.GetTip(info.ScriptDot) as string, tip, StringComparison.Ordinal))
                    ToolTip.SetTip(info.ScriptDot, tip);
            }
            else
            {
                HostStatusBarControl.SetVisibleIfChanged(info.ScriptDot, false);
                if (ToolTip.GetTip(info.ScriptDot) != null)
                    ToolTip.SetTip(info.ScriptDot, null);
            }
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
        HostStatusBar.ApplySnapshot(BuildStatusSnapshot(activeInfo, _isGridViewEnabled, _stretchGame, _activeTabAutoRunning, autoHeadless));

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
        ChildScriptStatusInput? script = pid > 0 && _childScriptStates.TryGetValue(pid, out ChildScriptState st)
            ? new ChildScriptStatusInput(st.ScriptName, st.IsRunning, st.IsPaused)
            : null;

        bool isStarting = info != null && !info.IsLoaded && string.IsNullOrWhiteSpace(info.LastCharacterName);
        bool isHeadless = info != null
            && info.ChildHwnd != IntPtr.Zero
            && PredictEffectiveHeadless(info.ChildHwnd, isGridView, isShownTile: true);

        return HostStatusBarPresenter.BuildSnapshot(new HostStatusInput(
            HasTab: info != null,
            TabTitle: title,
            IsStarting: isStarting,
            CharKey: charKey,
            Location: location,
            Script: script,
            AutoRunning: autoRunning,
            AutoHeadless: autoHeadless,
            IsHeadless: isHeadless,
            IsGridView: isGridView,
            GridLayout: _gridLayout,
            StretchGame: stretchGame,
            Follows: _follows,
            ActiveFollowGroupCount: _activeFollowGroupCount,
            WatchdogAccounts: _watchdogAccounts,
            WatchdogEnabled: _watchdogEnabled));
    }
}
