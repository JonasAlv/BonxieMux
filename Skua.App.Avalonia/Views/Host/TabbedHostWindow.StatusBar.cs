using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.DependencyInjection;
using Skua.Shared.Avalonia.Controls.Icons;
using Skua.App.Avalonia.Services;
using Skua.Backend.Army;
using Skua.Backend.Ipc;
using Skua.Core.AppStartup;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Scripts;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Skua.App.Avalonia.Views;

public partial class TabbedHostWindow
{
    private readonly record struct ChildScriptState(string ScriptName, bool IsRunning, bool IsPaused);

    private static readonly ConditionalWeakTable<AvaloniaObject, Dictionary<AvaloniaProperty, string>> s_boundTokenKeys = new();

    private static void BindTokenIfChanged(AvaloniaObject target, AvaloniaProperty property, string tokenKey)
    {
        Dictionary<AvaloniaProperty, string> map = s_boundTokenKeys.GetOrCreateValue(target);
        if (map.TryGetValue(property, out string? existing) && string.Equals(existing, tokenKey, StringComparison.Ordinal))
            return;
        map[property] = tokenKey;
        UiTokens.Bind(target, property, tokenKey);
    }

    private static void SetTextIfChanged(TextBlock tb, string text)
    {
        if (!string.Equals(tb.Text, text, StringComparison.Ordinal))
            tb.Text = text;
    }

    private static void SetTipIfChanged(Control target, string? tip)
    {
        if (!string.Equals(ToolTip.GetTip(target) as string, tip, StringComparison.Ordinal))
            ToolTip.SetTip(target, tip);
    }

    private static void SetKindIfChanged(Codicon icon, CodiconKind kind)
    {
        if (icon.Kind != kind)
            icon.Kind = kind;
    }

    private static void SetVisibleIfChanged(Visual visual, bool visible)
    {
        if (visual.IsVisible != visible)
            visual.IsVisible = visible;
    }

    private readonly Dictionary<int, ChildScriptState> _childScriptStates = new();
    private readonly Dictionary<string, ScriptOption.RescueAccountInfo> _watchdogAccounts = new(StringComparer.OrdinalIgnoreCase);
    private bool _watchdogEnabled;
    private int _activeFollowGroupCount;
    private bool _activeTabAutoRunning;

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
                SetVisibleIfChanged(info.ScriptDot, true);
                BindTokenIfChanged(
                    info.ScriptDot,
                    Border.BackgroundProperty,
                    st.IsPaused ? UiTokens.SkuaWarningBrush : UiTokens.SkuaSuccessBrush);
                string label = string.IsNullOrWhiteSpace(st.ScriptName) ? "Script" : st.ScriptName;
                SetTipIfChanged(info.ScriptDot, st.IsPaused ? $"Paused: {label}" : $"Running: {label}");
            }
            else
            {
                SetVisibleIfChanged(info.ScriptDot, false);
                SetTipIfChanged(info.ScriptDot, null);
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
        if (HostStatusBarBorder == null || _isClosing)
            return;

        UpdateTabScriptIndicators();

        TabInfo? activeInfo = ResolveStatusTabInfo();
        string charKey = !string.IsNullOrWhiteSpace(activeInfo?.LastCharacterName)
            ? activeInfo.LastCharacterName
            : (activeInfo?.AccountOrderKey ?? string.Empty);

        // Left (workspace-scoped)
        UpdateButlerStatusItem(activeInfo, charKey);
        UpdateWatchdogStatusItem(activeInfo, charKey);

        // Right (active-tab / contextual)
        UpdateLocationStatusItem(activeInfo);
        UpdateScriptStatusItem(activeInfo);

        SetVisibleIfChanged(StatusAutoButton, _activeTabAutoRunning);

        bool autoHeadless = false;
        try { autoHeadless = Ioc.Default.GetService<IScriptOption>()?.AutoHeadless == true; } catch { }

        bool isHeadless = activeInfo != null
            && activeInfo.ChildHwnd != IntPtr.Zero
            && PredictEffectiveHeadless(activeInfo.ChildHwnd, _isGridViewEnabled, isShownTile: true);
        UpdateHeadlessStatusItemCore(activeInfo != null, autoHeadless, isHeadless, StatusHeadlessButton, StatusHeadlessIcon, StatusHeadlessText);

        SetVisibleIfChanged(StatusGridLayoutButton, _isGridViewEnabled);
        SetTextIfChanged(StatusGridLayoutText, _gridLayout switch
        {
            "vertical" => "Grid: Stack",
            "horizontal" => "Grid: Side",
            _ => "Grid: Auto"
        });

        SetVisibleIfChanged(StatusGameSizeButton, !_isGridViewEnabled);
        SetTextIfChanged(StatusGameSizeText, _stretchGame ? "Stretch" : "Fit");
        SetTipIfChanged(
            StatusGameSizeButton,
            _stretchGame
                ? "Viewport: Stretch (fills window) — click for Fit"
                : "Viewport: Fit (960:550) — click for Stretch");

        UpdateDetachedStatusBars(autoHeadless);
    }

    private Border BuildDetachedStatusBar(DetachedWindowContext ctx)
    {
        static (Button Btn, Codicon Icon, TextBlock Text) CreateItem(
            CodiconKind kind,
            string initialText,
            string tooltip,
            double maxTextWidth = double.PositiveInfinity)
        {
            Codicon icon = new()
            {
                Kind = kind,
                VerticalAlignment = VerticalAlignment.Center
            };
            UiTokens.Bind(icon, Codicon.WidthProperty, UiTokens.UiIconSm);
            UiTokens.Bind(icon, Codicon.HeightProperty, UiTokens.UiIconSm);
            UiTokens.Bind(icon, Codicon.ForegroundProperty, UiTokens.SkuaMutedTextBrush);

            TextBlock text = new()
            {
                Text = initialText,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = global::Avalonia.Media.TextTrimming.CharacterEllipsis,
                MaxWidth = maxTextWidth
            };
            UiTokens.Bind(text, TextBlock.ForegroundProperty, UiTokens.SkuaMutedTextBrush);

            StackPanel row = new()
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            UiTokens.Bind(row, StackPanel.SpacingProperty, UiTokens.UiGapXs);
            row.Children.Add(icon);
            row.Children.Add(text);

            Button btn = new() { Content = row };
            btn.Classes.Add("status-item");
            ToolTip.SetTip(btn, tooltip);
            return (btn, icon, text);
        }

        var (butlerBtn, butlerIcon, butlerText) = CreateItem(CodiconKind.Organization, "Butler", "ButlerV5 (click to open)", 140);
        butlerBtn.Click += (_, _) => TabIpc.SendCommand(ctx.ChildPid, "MENU|ButlerV5 Avalonia");
        ctx.ButlerButton = butlerBtn;
        ctx.ButlerIcon = butlerIcon;
        ctx.ButlerText = butlerText;

        var (watchdogBtn, watchdogIcon, watchdogText) = CreateItem(CodiconKind.Shield, "Watchdog", "Watch Dog (click to open)", 130);
        watchdogBtn.Click += (_, _) => TabIpc.SendCommand(ctx.ChildPid, "MENU|Watch Dog");
        ctx.WatchdogButton = watchdogBtn;
        ctx.WatchdogIcon = watchdogIcon;
        ctx.WatchdogText = watchdogText;

        StackPanel leftPanel = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTokens.Bind(leftPanel, StackPanel.SpacingProperty, UiTokens.UiGap2xs);
        leftPanel.Children.Add(butlerBtn);
        leftPanel.Children.Add(watchdogBtn);

        var (locBtn, locIcon, locText) = CreateItem(CodiconKind.Location, "Client", "Active tab session (click to open Omniscope)", 200);
        locBtn.Click += (_, _) => TabIpc.SendCommand(ctx.ChildPid, "MENU|OMNISCOPE");
        ctx.LocationButton = locBtn;
        ctx.LocationIcon = locIcon;
        ctx.LocationText = locText;

        var (scriptBtn, scriptIcon, scriptText) = CreateItem(CodiconKind.FileCode, "No script", "Script Loader (click to open)", 160);
        scriptBtn.Click += (_, _) => TabIpc.SendCommand(ctx.ChildPid, "OPEN_SCRIPT_LOADER");
        ctx.ScriptButton = scriptBtn;
        ctx.ScriptIcon = scriptIcon;
        ctx.ScriptText = scriptText;

        Codicon autoIcon = new()
        {
            Kind = CodiconKind.Flame,
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTokens.Bind(autoIcon, Codicon.WidthProperty, UiTokens.UiIconSm);
        UiTokens.Bind(autoIcon, Codicon.HeightProperty, UiTokens.UiIconSm);
        UiTokens.Bind(autoIcon, Codicon.ForegroundProperty, UiTokens.SkuaTextBrush);
        TextBlock autoLabel = new() { Text = "Auto", VerticalAlignment = VerticalAlignment.Center };
        UiTokens.Bind(autoLabel, TextBlock.ForegroundProperty, UiTokens.SkuaTextBrush);
        StackPanel autoRow = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        UiTokens.Bind(autoRow, StackPanel.SpacingProperty, UiTokens.UiGapXs);
        autoRow.Children.Add(autoIcon);
        autoRow.Children.Add(autoLabel);
        Button autoBtn = new() { Content = autoRow, IsVisible = false };
        autoBtn.Classes.Add("status-item");
        ToolTip.SetTip(autoBtn, "Auto combat active (click to open Auto controls)");
        autoBtn.Click += (_, _) =>
        {
            if (ctx.QuickBar.AutoToggle != null)
                ctx.QuickBar.AutoToggle.IsChecked = !(ctx.QuickBar.AutoToggle.IsChecked == true);
        };
        ctx.AutoButton = autoBtn;

        var (headlessBtn, headlessIcon, headlessText) = CreateItem(CodiconKind.EyeClosed, "Auto Headless", "Toggle Auto Headless");
        headlessBtn.Click += (_, _) => ToggleAutoHeadless();
        ctx.HeadlessButton = headlessBtn;
        ctx.HeadlessIcon = headlessIcon;
        ctx.HeadlessText = headlessText;

        var (sizeBtn, _, sizeText) = CreateItem(CodiconKind.ScreenFull, ctx.StretchGame ? "Stretch" : "Fit", "Viewport: Stretch (fills window) — click for Fit");
        sizeBtn.Click += (_, _) =>
        {
            ctx.StretchGame = !ctx.StretchGame;
            ApplyDetachedViewportSizing(ctx);
            UpdateDetachedStatusBars(Ioc.Default.GetService<IScriptOption>()?.AutoHeadless == true);
        };
        ctx.GameSizeButton = sizeBtn;
        ctx.GameSizeText = sizeText;

        StackPanel rightPanel = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTokens.Bind(rightPanel, StackPanel.SpacingProperty, UiTokens.UiGap2xs);
        rightPanel.Children.Add(locBtn);
        rightPanel.Children.Add(scriptBtn);
        rightPanel.Children.Add(autoBtn);
        rightPanel.Children.Add(headlessBtn);
        rightPanel.Children.Add(sizeBtn);

        Grid barGrid = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(leftPanel, 0);
        Grid.SetColumn(rightPanel, 1);
        barGrid.Children.Add(leftPanel);
        barGrid.Children.Add(rightPanel);

        Border statusBar = new() { Child = barGrid };
        statusBar.Classes.Add("status-bar");
        ctx.StatusBarBorder = statusBar;
        return statusBar;
    }

    private void UpdateDetachedStatusBars(bool autoHeadless)
    {
        foreach (DetachedWindowContext ctx in _detachedContexts.Values)
        {
            TabInfo? tabInfo = _tabs.Values.FirstOrDefault(t => t.ChildHwnd == ctx.ChildHwnd);
            if (tabInfo == null)
                continue;

            string charKey = !string.IsNullOrWhiteSpace(tabInfo.LastCharacterName)
                ? tabInfo.LastCharacterName
                : (tabInfo.AccountOrderKey ?? string.Empty);

            if (ctx.ButlerButton != null && ctx.ButlerIcon != null && ctx.ButlerText != null)
                UpdateButlerStatusItemCore(tabInfo, charKey, ctx.ButlerButton, ctx.ButlerIcon, ctx.ButlerText);

            if (ctx.WatchdogButton != null && ctx.WatchdogIcon != null && ctx.WatchdogText != null)
                UpdateWatchdogStatusItemCore(tabInfo, charKey, ctx.WatchdogButton, ctx.WatchdogIcon, ctx.WatchdogText);

            if (ctx.LocationButton != null && ctx.LocationIcon != null && ctx.LocationText != null)
                UpdateLocationStatusItemCore(tabInfo, ctx.LocationButton, ctx.LocationIcon, ctx.LocationText);

            if (ctx.ScriptButton != null && ctx.ScriptIcon != null && ctx.ScriptText != null)
                UpdateScriptStatusItemCore(tabInfo, ctx.ScriptButton, ctx.ScriptIcon, ctx.ScriptText);

            if (ctx.AutoButton != null)
                SetVisibleIfChanged(ctx.AutoButton, ctx.QuickBar.AutoActiveDot?.IsVisible == true);

            if (ctx.HeadlessButton != null && ctx.HeadlessIcon != null && ctx.HeadlessText != null)
            {
                bool isHeadless = PredictEffectiveHeadless(ctx.ChildHwnd, false, isShownTile: true);
                UpdateHeadlessStatusItemCore(true, autoHeadless, isHeadless, ctx.HeadlessButton, ctx.HeadlessIcon, ctx.HeadlessText);
            }

            if (ctx.GameSizeButton != null && ctx.GameSizeText != null)
            {
                SetTextIfChanged(ctx.GameSizeText, ctx.StretchGame ? "Stretch" : "Fit");
                SetTipIfChanged(
                    ctx.GameSizeButton,
                    ctx.StretchGame
                        ? "Viewport: Stretch (fills window) — click for Fit"
                        : "Viewport: Fit (960:550) — click for Stretch");
            }
        }
    }

    private static void UpdateHeadlessStatusItemCore(
        bool isVisible,
        bool autoHeadless,
        bool isHeadless,
        Button btn,
        Codicon icon,
        TextBlock text)
    {
        SetVisibleIfChanged(btn, isVisible);
        if (autoHeadless)
        {
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaTextBrush);
            BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaTextBrush);
            SetTextIfChanged(text, "Auto Headless");
            SetTipIfChanged(btn, "Auto Headless enabled (follows AutoHeadless rules) — click to disable");
        }
        else if (isHeadless)
        {
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaTextBrush);
            BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaTextBrush);
            SetTextIfChanged(text, "Headless");
            SetTipIfChanged(btn, "Headless active on current tab — click to enable Auto Headless");
        }
        else
        {
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
            BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
            SetTextIfChanged(text, "Auto Headless");
            SetTipIfChanged(btn, "Auto Headless off — click to enable");
        }
    }

    private void UpdateLocationStatusItem(TabInfo? activeInfo)
        => UpdateLocationStatusItemCore(activeInfo, StatusLocationButton, StatusLocationIcon, StatusLocationText);

    private void UpdateLocationStatusItemCore(TabInfo? activeInfo, Button btn, Codicon icon, TextBlock text)
    {
        if (activeInfo == null)
        {
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
            BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
            SetTextIfChanged(text, "No tab");
            SetTipIfChanged(btn, "No active tab");
            return;
        }

        string title = activeInfo.TabItem != null ? GetTabTitle(activeInfo.TabItem) : string.Empty;
        if (string.IsNullOrWhiteSpace(title))
            title = $"Client {activeInfo.ClientNumber}";

        int pid = activeInfo.Process?.Id ?? 0;
        if (pid > 0 &&
            _armyJumpStore.LatestClientLocations.TryGetValue(pid, out ArmyClientLocation? loc) &&
            !string.IsNullOrWhiteSpace(loc.Map))
        {
            string mapDisplay = string.IsNullOrWhiteSpace(loc.Room)
                ? loc.Map
                : $"{loc.Map}-{loc.Room}";
            SetTextIfChanged(text, $"{title} · {mapDisplay}");
            SetTipIfChanged(btn, $"{title} in {mapDisplay} (click to open Omniscope)");
        }
        else
        {
            SetTextIfChanged(text, title);
            SetTipIfChanged(btn, $"{title} (click to open Omniscope)");
        }

        bool isStarting = !activeInfo.IsLoaded && string.IsNullOrWhiteSpace(activeInfo.LastCharacterName);
        string fgToken = isStarting ? UiTokens.SkuaMutedTextBrush : UiTokens.SkuaTextBrush;
        BindTokenIfChanged(icon, Codicon.ForegroundProperty, fgToken);
        BindTokenIfChanged(text, TextBlock.ForegroundProperty, fgToken);
    }

    private void UpdateScriptStatusItem(TabInfo? activeInfo)
        => UpdateScriptStatusItemCore(activeInfo, StatusScriptButton, StatusScriptIcon, StatusScriptText);

    private void UpdateScriptStatusItemCore(TabInfo? activeInfo, Button btn, Codicon icon, TextBlock text)
    {
        SetVisibleIfChanged(btn, activeInfo != null);
        int activePid = activeInfo?.Process?.Id ?? 0;
        if (activePid > 0 &&
            _childScriptStates.TryGetValue(activePid, out ChildScriptState script) &&
            !string.IsNullOrWhiteSpace(script.ScriptName))
        {
            if (script.IsPaused)
            {
                SetKindIfChanged(icon, CodiconKind.DebugPause);
                BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaTextBrush);
                BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaTextBrush);
                SetTextIfChanged(text, script.ScriptName);
                SetTipIfChanged(btn, $"Paused: {script.ScriptName} (click to open Script Loader)");
            }
            else if (script.IsRunning)
            {
                SetKindIfChanged(icon, CodiconKind.PlayCircle);
                BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaTextBrush);
                BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaTextBrush);
                SetTextIfChanged(text, script.ScriptName);
                SetTipIfChanged(btn, $"Running: {script.ScriptName} (click to open Script Loader)");
            }
            else
            {
                SetKindIfChanged(icon, CodiconKind.FileCode);
                BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
                BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
                SetTextIfChanged(text, script.ScriptName);
                SetTipIfChanged(btn, $"Loaded: {script.ScriptName} (click to open Script Loader)");
            }
        }
        else
        {
            SetKindIfChanged(icon, CodiconKind.FileCode);
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
            BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
            SetTextIfChanged(text, "No script");
            SetTipIfChanged(btn, "No script loaded (click to open Script Loader)");
        }
    }

    private void UpdateButlerStatusItem(TabInfo? activeInfo, string charKey)
        => UpdateButlerStatusItemCore(activeInfo, charKey, StatusButlerButton, StatusButlerIcon, StatusButlerText);

    private void UpdateButlerStatusItemCore(TabInfo? activeInfo, string charKey, Button btn, Codicon icon, TextBlock text)
    {
        SetVisibleIfChanged(btn, activeInfo != null);
        if (activeInfo == null)
            return;

        string? master = null;
        if (!string.IsNullOrWhiteSpace(charKey))
            _follows.TryGetValue(charKey, out master);

        List<string> followers = string.IsNullOrWhiteSpace(charKey)
            ? new List<string>()
            : _follows
                .Where(kv => kv.Value.Equals(charKey, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();

        if (!string.IsNullOrWhiteSpace(master) && followers.Count > 0)
        {
            SetKindIfChanged(icon, CodiconKind.ArrowRight);
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaTextBrush);
            BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaTextBrush);
            SetTextIfChanged(text, $"Following {master} (+{followers.Count})");
            SetTipIfChanged(btn, $"ButlerV5: Following {master} and leading {followers.Count} follower(s) — click to open");
        }
        else if (!string.IsNullOrWhiteSpace(master))
        {
            SetKindIfChanged(icon, CodiconKind.ArrowRight);
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaTextBrush);
            BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaTextBrush);
            SetTextIfChanged(text, $"Following {master}");
            SetTipIfChanged(btn, $"ButlerV5: Following {master} — click to open");
        }
        else if (followers.Count > 0)
        {
            SetKindIfChanged(icon, CodiconKind.StarFull);
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaTextBrush);
            BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaTextBrush);
            SetTextIfChanged(text, followers.Count == 1 ? "1 Follower" : $"{followers.Count} Followers");
            SetTipIfChanged(btn, $"ButlerV5: Leading {followers.Count} follower(s): {string.Join(", ", followers)} — click to open");
        }
        else if (_follows.Count > 0)
        {
            SetKindIfChanged(icon, CodiconKind.Organization);
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
            BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
            SetTextIfChanged(text, $"{_follows.Count} Following");
            SetTipIfChanged(btn, $"ButlerV5: {_follows.Count} active follow(s) across {_activeFollowGroupCount} group(s) — click to open");
        }
        else
        {
            SetKindIfChanged(icon, CodiconKind.Organization);
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
            BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
            SetTextIfChanged(text, "Butler");
            SetTipIfChanged(btn, "ButlerV5: No active follows — click to open");
        }
    }

    private void UpdateWatchdogStatusItem(TabInfo? activeInfo, string charKey)
        => UpdateWatchdogStatusItemCore(activeInfo, charKey, StatusWatchdogButton, StatusWatchdogIcon, StatusWatchdogText);

    private void UpdateWatchdogStatusItemCore(TabInfo? activeInfo, string charKey, Button btn, Codicon icon, TextBlock text)
    {
        SetVisibleIfChanged(btn, activeInfo != null);
        if (activeInfo == null)
            return;

        ScriptOption.RescueAccountInfo? activeDog = null;
        if (!string.IsNullOrWhiteSpace(charKey))
            _watchdogAccounts.TryGetValue(charKey, out activeDog);

        ScriptOption.RescueAccountInfo? callingAccount = _watchdogAccounts.Values
            .FirstOrDefault(a => string.Equals(a.Status, "Help requested", StringComparison.OrdinalIgnoreCase));

        SetKindIfChanged(icon, CodiconKind.Shield);
        SetTextIfChanged(text, "Watchdog");
        BindTokenIfChanged(text, TextBlock.ForegroundProperty, UiTokens.SkuaMutedTextBrush);

        if (callingAccount != null)
        {
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaWarningBrush);
            SetTipIfChanged(btn, $"Watch Dog: {callingAccount.Account} requested help in {callingAccount.Map} — click to open");
        }
        else
        {
            BindTokenIfChanged(icon, Codicon.ForegroundProperty, UiTokens.SkuaMutedTextBrush);
            if (activeDog != null && !string.IsNullOrWhiteSpace(activeDog.Status))
            {
                SetTipIfChanged(btn, $"Watch Dog ({activeDog.Account}): {activeDog.Status} ({_watchdogAccounts.Count} account(s)) — click to open");
            }
            else if (_watchdogEnabled)
            {
                SetTipIfChanged(btn, "Watch Dog: Rescue Allies enabled — click to open");
            }
            else
            {
                SetTipIfChanged(btn, "Watch Dog: Rescue Allies is off — click to open");
            }
        }
    }

    private void StatusLocationButton_Click(object? sender, RoutedEventArgs e)
        => SendActiveChildCommand("MENU|OMNISCOPE");

    private void StatusScriptButton_Click(object? sender, RoutedEventArgs e)
        => SendActiveChildCommand("OPEN_SCRIPT_LOADER");

    private void StatusButlerButton_Click(object? sender, RoutedEventArgs e)
        => SendActiveChildCommand("MENU|ButlerV5 Avalonia");

    private void StatusWatchdogButton_Click(object? sender, RoutedEventArgs e)
        => SendActiveChildCommand("MENU|Watch Dog");

    private void StatusAutoButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_mainQuickBar.AutoToggle != null)
            _mainQuickBar.AutoToggle.IsChecked = !(_mainQuickBar.AutoToggle.IsChecked == true);
    }

    private void StatusHeadlessButton_Click(object? sender, RoutedEventArgs e)
        => ToggleAutoHeadless();

    private void StatusGridLayoutButton_Click(object? sender, RoutedEventArgs e)
        => CycleGridLayout();

    private void StatusGameSizeButton_Click(object? sender, RoutedEventArgs e)
        => CycleGameSize();
}
