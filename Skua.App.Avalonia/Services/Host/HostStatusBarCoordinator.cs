using Avalonia.Controls;
using Skua.App.Avalonia.Controls;
using Skua.Backend.Army;
using Skua.Core.Scripts;
using Skua.Shared.Avalonia.Controls.Icons;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skua.App.Avalonia.Services.Host;

public readonly record struct HostStatusItemState(
    bool IsVisible,
    CodiconKind Icon,
    string Text,
    string Tooltip,
    string IconBrushToken,
    string TextBrushToken);

public readonly record struct HostStatusSnapshot(
    HostStatusItemState Butler,
    HostStatusItemState Watchdog,
    HostStatusItemState Location,
    HostStatusItemState Script,
    bool IsAutoVisible,
    HostStatusItemState Headless,
    HostStatusItemState GridLayout,
    HostStatusItemState GameSize);

public readonly record struct HostStatusActions(
    Action OpenButler,
    Action OpenWatchdog,
    Action OpenLocation,
    Action OpenScriptLoader,
    Action ToggleAuto,
    Action ToggleAutoHeadless,
    Action? CycleGridLayout,
    Action ToggleGameSize);

/// <summary>
/// Deep status bar module owning child script/watchdog/follow status state,
/// docked/detached bar event wiring, and snapshot formatting.
/// </summary>
public sealed class HostStatusBarCoordinator
{
    public readonly record struct ChildScriptState(string ScriptName, bool IsRunning, bool IsPaused);

    private readonly Dictionary<int, ChildScriptState> _childScriptStates = new();
    private readonly Dictionary<string, ScriptOption.RescueAccountInfo> _watchdogAccounts = new(StringComparer.OrdinalIgnoreCase);
    private bool _watchdogEnabled;
    private int _activeFollowGroupCount;
    private bool _activeTabAutoRunning;

    public bool ActiveTabAutoRunning
    {
        get => _activeTabAutoRunning;
        set => _activeTabAutoRunning = value;
    }

    public int ActiveFollowGroupCount
    {
        get => _activeFollowGroupCount;
        set => _activeFollowGroupCount = value;
    }

    public bool WatchdogEnabled
    {
        get => _watchdogEnabled;
        set => _watchdogEnabled = value;
    }

    public IDictionary<string, ScriptOption.RescueAccountInfo> WatchdogAccounts => _watchdogAccounts;

    public void UpdateChildScriptState(int childPid, string scriptName, bool isRunning, bool isPaused)
    {
        _childScriptStates[childPid] = new ChildScriptState(scriptName, isRunning, isPaused);
    }

    public void SeedChildScriptStateIfMissing(int childPid, string scriptName, bool isRunning)
    {
        if (!_childScriptStates.ContainsKey(childPid))
            _childScriptStates[childPid] = new ChildScriptState(scriptName, isRunning, false);
    }

    public HashSet<int> GetKnownScriptPids() => _childScriptStates.Keys.ToHashSet();

    public void UpdateWatchdogState(bool enabled, IEnumerable<ScriptOption.RescueAccountInfo> accounts)
    {
        _watchdogEnabled = enabled;
        _watchdogAccounts.Clear();
        foreach (ScriptOption.RescueAccountInfo account in accounts)
            _watchdogAccounts[account.Account] = account;
    }

    public void Clear()
    {
        _childScriptStates.Clear();
        _watchdogAccounts.Clear();
    }

    public bool TryGetChildScriptState(int childPid, out ChildScriptState state)
        => _childScriptStates.TryGetValue(childPid, out state);

    public static void WireBar(HostStatusBarControl bar, HostStatusActions actions)
    {
        bar.ButlerClicked += (_, _) => actions.OpenButler();
        bar.WatchdogClicked += (_, _) => actions.OpenWatchdog();
        bar.LocationClicked += (_, _) => actions.OpenLocation();
        bar.ScriptClicked += (_, _) => actions.OpenScriptLoader();
        bar.AutoClicked += (_, _) => actions.ToggleAuto();
        bar.HeadlessClicked += (_, _) => actions.ToggleAutoHeadless();
        if (actions.CycleGridLayout is not null)
            bar.GridLayoutClicked += (_, _) => actions.CycleGridLayout();
        bar.GameSizeClicked += (_, _) => actions.ToggleGameSize();
    }

    public static void UpdateTabScriptDot(Border? dot, int pid, ChildScriptState? state)
    {
        if (dot == null)
            return;

        if (pid > 0 && state is { } st && (st.IsRunning || st.IsPaused))
        {
            string label = string.IsNullOrWhiteSpace(st.ScriptName) ? "Script" : st.ScriptName;
            string tip = st.IsPaused ? $"Paused: {label}" : $"Running: {label}";
            HostStatusBarControl.ApplyScriptDot(dot, visible: true, st.IsPaused, tip);
        }
        else
        {
            HostStatusBarControl.ApplyScriptDot(dot, visible: false, isPaused: false, tip: null);
        }
    }

    public HostStatusSnapshot BuildSnapshot(
        bool hasTab,
        string tabTitle,
        bool isStarting,
        string charKey,
        int pid,
        ArmyClientLocation? location,
        bool autoRunning,
        bool autoHeadless,
        bool isHeadless,
        bool isGridView,
        string gridLayout,
        bool stretchGame,
        IReadOnlyDictionary<string, string> follows)
    {
        ChildScriptState? script = pid > 0 && _childScriptStates.TryGetValue(pid, out ChildScriptState st)
            ? st
            : null;

        return new HostStatusSnapshot(
            Butler: BuildButler(hasTab, charKey, follows),
            Watchdog: BuildWatchdog(hasTab, charKey),
            Location: BuildLocation(hasTab, tabTitle, isStarting, location),
            Script: BuildScript(hasTab, script),
            IsAutoVisible: autoRunning,
            Headless: BuildHeadless(hasTab, autoHeadless, isHeadless),
            GridLayout: BuildGridLayout(isGridView, gridLayout),
            GameSize: BuildGameSize(isGridView, stretchGame));
    }

    private HostStatusItemState BuildButler(bool hasTab, string charKey, IReadOnlyDictionary<string, string> follows)
    {
        if (!hasTab)
            return new(false, CodiconKind.Organization, "Butler", "ButlerV5 (click to open)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        string? master = null;
        if (!string.IsNullOrWhiteSpace(charKey))
            follows.TryGetValue(charKey, out master);

        List<string> followers = string.IsNullOrWhiteSpace(charKey)
            ? new List<string>()
            : follows
                .Where(kv => kv.Value.Equals(charKey, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();

        if (!string.IsNullOrWhiteSpace(master) && followers.Count > 0)
            return new(true, CodiconKind.ArrowRight, $"Following {master} (+{followers.Count})",
                $"ButlerV5: Following {master} and leading {followers.Count} follower(s) — click to open",
                UiTokens.SkuaTextBrush, UiTokens.SkuaTextBrush);

        if (!string.IsNullOrWhiteSpace(master))
            return new(true, CodiconKind.ArrowRight, $"Following {master}",
                $"ButlerV5: Following {master} — click to open",
                UiTokens.SkuaTextBrush, UiTokens.SkuaTextBrush);

        if (followers.Count > 0)
            return new(true, CodiconKind.StarFull,
                followers.Count == 1 ? "1 Follower" : $"{followers.Count} Followers",
                $"ButlerV5: Leading {followers.Count} follower(s): {string.Join(", ", followers)} — click to open",
                UiTokens.SkuaTextBrush, UiTokens.SkuaTextBrush);

        if (follows.Count > 0)
            return new(true, CodiconKind.Organization, $"{follows.Count} Following",
                $"ButlerV5: {follows.Count} active follow(s) across {_activeFollowGroupCount} group(s) — click to open",
                UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        return new(true, CodiconKind.Organization, "Butler", "ButlerV5: No active follows — click to open",
            UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
    }

    private HostStatusItemState BuildWatchdog(bool hasTab, string charKey)
    {
        if (!hasTab)
            return new(false, CodiconKind.Shield, "Watchdog", "Watch Dog (click to open)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        ScriptOption.RescueAccountInfo? activeDog = null;
        if (!string.IsNullOrWhiteSpace(charKey))
            _watchdogAccounts.TryGetValue(charKey, out activeDog);

        ScriptOption.RescueAccountInfo? callingAccount = _watchdogAccounts.Values
            .FirstOrDefault(a => string.Equals(a.Status, "Help requested", StringComparison.OrdinalIgnoreCase));

        if (callingAccount != null)
            return new(true, CodiconKind.Shield, "Watchdog",
                $"Watch Dog: {callingAccount.Account} requested help in {callingAccount.Map} — click to open",
                UiTokens.SkuaWarningBrush, UiTokens.SkuaMutedTextBrush);

        string tip = activeDog != null && !string.IsNullOrWhiteSpace(activeDog.Status)
            ? $"Watch Dog ({activeDog.Account}): {activeDog.Status} ({_watchdogAccounts.Count} account(s)) — click to open"
            : _watchdogEnabled
                ? "Watch Dog: Rescue Allies enabled — click to open"
                : "Watch Dog: Rescue Allies is off — click to open";

        return new(true, CodiconKind.Shield, "Watchdog", tip, UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
    }

    private static HostStatusItemState BuildLocation(bool hasTab, string tabTitle, bool isStarting, ArmyClientLocation? location)
    {
        if (!hasTab)
            return new(true, CodiconKind.Location, "No tab", "No active tab", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        string text;
        string tip;
        if (location != null && !string.IsNullOrWhiteSpace(location.Map))
        {
            string mapDisplay = string.IsNullOrWhiteSpace(location.Room)
                ? location.Map
                : $"{location.Map}-{location.Room}";
            text = $"{tabTitle} · {mapDisplay}";
            tip = $"{tabTitle} in {mapDisplay} (click to open Omniscope)";
        }
        else
        {
            text = tabTitle;
            tip = $"{tabTitle} (click to open Omniscope)";
        }

        string fg = isStarting ? UiTokens.SkuaMutedTextBrush : UiTokens.SkuaTextBrush;
        return new(true, CodiconKind.Location, text, tip, fg, fg);
    }

    private static HostStatusItemState BuildScript(bool hasTab, ChildScriptState? script)
    {
        if (!hasTab)
            return new(false, CodiconKind.FileCode, "No script", "No script loaded (click to open Script Loader)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        if (script is { } st && !string.IsNullOrWhiteSpace(st.ScriptName))
        {
            if (st.IsPaused)
                return new(true, CodiconKind.DebugPause, st.ScriptName, $"Paused: {st.ScriptName} (click to open Script Loader)", UiTokens.SkuaTextBrush, UiTokens.SkuaTextBrush);
            if (st.IsRunning)
                return new(true, CodiconKind.PlayCircle, st.ScriptName, $"Running: {st.ScriptName} (click to open Script Loader)", UiTokens.SkuaTextBrush, UiTokens.SkuaTextBrush);

            return new(true, CodiconKind.FileCode, st.ScriptName, $"Loaded: {st.ScriptName} (click to open Script Loader)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
        }

        return new(true, CodiconKind.FileCode, "No script", "No script loaded (click to open Script Loader)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
    }

    private static HostStatusItemState BuildHeadless(bool hasTab, bool autoHeadless, bool isHeadless)
    {
        if (!hasTab)
            return new(false, CodiconKind.EyeClosed, "Auto Headless", "Toggle Auto Headless", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        if (autoHeadless)
            return new(true, CodiconKind.EyeClosed, "Auto Headless",
                "Auto Headless enabled (follows AutoHeadless rules) — click to disable",
                UiTokens.SkuaTextBrush, UiTokens.SkuaTextBrush);

        if (isHeadless)
            return new(true, CodiconKind.EyeClosed, "Headless",
                "Headless active on current tab — click to enable Auto Headless",
                UiTokens.SkuaTextBrush, UiTokens.SkuaTextBrush);

        return new(true, CodiconKind.EyeClosed, "Auto Headless",
            "Auto Headless off — click to enable",
            UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
    }

    private static HostStatusItemState BuildGridLayout(bool isGridView, string gridLayout)
    {
        string label = gridLayout switch
        {
            "vertical" => "Grid: Stack",
            "horizontal" => "Grid: Side",
            _ => "Grid: Auto"
        };
        return new(isGridView, CodiconKind.Layout, label, "Grid View layout (click to cycle)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
    }

    private static HostStatusItemState BuildGameSize(bool isGridView, bool stretchGame)
    {
        return new(
            !isGridView,
            CodiconKind.ScreenFull,
            stretchGame ? "Stretch" : "Fit",
            stretchGame ? "Viewport: Stretch (fills window) — click for Fit" : "Viewport: Fit (960:550) — click for Stretch",
            UiTokens.SkuaMutedTextBrush,
            UiTokens.SkuaMutedTextBrush);
    }
}
