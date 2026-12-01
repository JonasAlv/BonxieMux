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

public readonly record struct ChildScriptStatusInput(string ScriptName, bool IsRunning, bool IsPaused);

public readonly record struct HostStatusInput(
    bool HasTab,
    string TabTitle,
    bool IsStarting,
    string CharKey,
    ArmyClientLocation? Location,
    ChildScriptStatusInput? Script,
    bool AutoRunning,
    bool AutoHeadless,
    bool IsHeadless,
    bool IsGridView,
    string GridLayout,
    bool StretchGame,
    IReadOnlyDictionary<string, string> Follows,
    int ActiveFollowGroupCount,
    IReadOnlyDictionary<string, ScriptOption.RescueAccountInfo> WatchdogAccounts,
    bool WatchdogEnabled);

/// <summary>
/// Pure presenter computing the 8 status bar item states for both the docked host
/// status bar and every detached client window status bar.
/// </summary>
public static class HostStatusBarPresenter
{
    public static HostStatusSnapshot BuildSnapshot(HostStatusInput input)
    {
        return new HostStatusSnapshot(
            Butler: BuildButler(input),
            Watchdog: BuildWatchdog(input),
            Location: BuildLocation(input),
            Script: BuildScript(input),
            IsAutoVisible: input.AutoRunning,
            Headless: BuildHeadless(input),
            GridLayout: BuildGridLayout(input),
            GameSize: BuildGameSize(input));
    }

    private static HostStatusItemState BuildButler(HostStatusInput input)
    {
        if (!input.HasTab)
            return new(false, CodiconKind.Organization, "Butler", "ButlerV5 (click to open)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        string? master = null;
        if (!string.IsNullOrWhiteSpace(input.CharKey))
            input.Follows.TryGetValue(input.CharKey, out master);

        List<string> followers = string.IsNullOrWhiteSpace(input.CharKey)
            ? new List<string>()
            : input.Follows
                .Where(kv => kv.Value.Equals(input.CharKey, StringComparison.OrdinalIgnoreCase))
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

        if (input.Follows.Count > 0)
            return new(true, CodiconKind.Organization, $"{input.Follows.Count} Following",
                $"ButlerV5: {input.Follows.Count} active follow(s) across {input.ActiveFollowGroupCount} group(s) — click to open",
                UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        return new(true, CodiconKind.Organization, "Butler", "ButlerV5: No active follows — click to open",
            UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
    }

    private static HostStatusItemState BuildWatchdog(HostStatusInput input)
    {
        if (!input.HasTab)
            return new(false, CodiconKind.Shield, "Watchdog", "Watch Dog (click to open)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        ScriptOption.RescueAccountInfo? activeDog = null;
        if (!string.IsNullOrWhiteSpace(input.CharKey))
            input.WatchdogAccounts.TryGetValue(input.CharKey, out activeDog);

        ScriptOption.RescueAccountInfo? callingAccount = input.WatchdogAccounts.Values
            .FirstOrDefault(a => string.Equals(a.Status, "Help requested", StringComparison.OrdinalIgnoreCase));

        if (callingAccount != null)
            return new(true, CodiconKind.Shield, "Watchdog",
                $"Watch Dog: {callingAccount.Account} requested help in {callingAccount.Map} — click to open",
                UiTokens.SkuaWarningBrush, UiTokens.SkuaMutedTextBrush);

        string tip = activeDog != null && !string.IsNullOrWhiteSpace(activeDog.Status)
            ? $"Watch Dog ({activeDog.Account}): {activeDog.Status} ({input.WatchdogAccounts.Count} account(s)) — click to open"
            : input.WatchdogEnabled
                ? "Watch Dog: Rescue Allies enabled — click to open"
                : "Watch Dog: Rescue Allies is off — click to open";

        return new(true, CodiconKind.Shield, "Watchdog", tip, UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
    }

    private static HostStatusItemState BuildLocation(HostStatusInput input)
    {
        if (!input.HasTab)
            return new(true, CodiconKind.Location, "No tab", "No active tab", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        string text;
        string tip;
        if (input.Location != null && !string.IsNullOrWhiteSpace(input.Location.Map))
        {
            string mapDisplay = string.IsNullOrWhiteSpace(input.Location.Room)
                ? input.Location.Map
                : $"{input.Location.Map}-{input.Location.Room}";
            text = $"{input.TabTitle} · {mapDisplay}";
            tip = $"{input.TabTitle} in {mapDisplay} (click to open Omniscope)";
        }
        else
        {
            text = input.TabTitle;
            tip = $"{input.TabTitle} (click to open Omniscope)";
        }

        string fg = input.IsStarting ? UiTokens.SkuaMutedTextBrush : UiTokens.SkuaTextBrush;
        return new(true, CodiconKind.Location, text, tip, fg, fg);
    }

    private static HostStatusItemState BuildScript(HostStatusInput input)
    {
        if (!input.HasTab)
            return new(false, CodiconKind.FileCode, "No script", "No script loaded (click to open Script Loader)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        if (input.Script is { } script && !string.IsNullOrWhiteSpace(script.ScriptName))
        {
            if (script.IsPaused)
                return new(true, CodiconKind.DebugPause, script.ScriptName, $"Paused: {script.ScriptName} (click to open Script Loader)", UiTokens.SkuaTextBrush, UiTokens.SkuaTextBrush);
            if (script.IsRunning)
                return new(true, CodiconKind.PlayCircle, script.ScriptName, $"Running: {script.ScriptName} (click to open Script Loader)", UiTokens.SkuaTextBrush, UiTokens.SkuaTextBrush);

            return new(true, CodiconKind.FileCode, script.ScriptName, $"Loaded: {script.ScriptName} (click to open Script Loader)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
        }

        return new(true, CodiconKind.FileCode, "No script", "No script loaded (click to open Script Loader)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
    }

    private static HostStatusItemState BuildHeadless(HostStatusInput input)
    {
        if (!input.HasTab)
            return new(false, CodiconKind.EyeClosed, "Auto Headless", "Toggle Auto Headless", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);

        if (input.AutoHeadless)
            return new(true, CodiconKind.EyeClosed, "Auto Headless",
                "Auto Headless enabled (follows AutoHeadless rules) — click to disable",
                UiTokens.SkuaTextBrush, UiTokens.SkuaTextBrush);

        if (input.IsHeadless)
            return new(true, CodiconKind.EyeClosed, "Headless",
                "Headless active on current tab — click to enable Auto Headless",
                UiTokens.SkuaTextBrush, UiTokens.SkuaTextBrush);

        return new(true, CodiconKind.EyeClosed, "Auto Headless",
            "Auto Headless off — click to enable",
            UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
    }

    private static HostStatusItemState BuildGridLayout(HostStatusInput input)
    {
        string label = input.GridLayout switch
        {
            "vertical" => "Grid: Stack",
            "horizontal" => "Grid: Side",
            _ => "Grid: Auto"
        };
        return new(input.IsGridView, CodiconKind.Layout, label, "Grid View layout (click to cycle)", UiTokens.SkuaMutedTextBrush, UiTokens.SkuaMutedTextBrush);
    }

    private static HostStatusItemState BuildGameSize(HostStatusInput input)
    {
        return new(
            !input.IsGridView,
            CodiconKind.ScreenFull,
            input.StretchGame ? "Stretch" : "Fit",
            input.StretchGame ? "Viewport: Stretch (fills window) — click for Fit" : "Viewport: Fit (960:550) — click for Stretch",
            UiTokens.SkuaMutedTextBrush,
            UiTokens.SkuaMutedTextBrush);
    }
}
