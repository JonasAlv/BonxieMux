using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Skua.App.Avalonia.Services;
using Skua.Backend.Flash;
using Skua.Backend.Ipc;
using Skua.App.Avalonia.ViewModels;
using Skua.Core.AppStartup;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Messaging;
using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.Views;

public partial class MainWindow : Window
{

    private bool _isInGridView = false;
    private Skua.Core.Services.TabVisibilityMode _tabVisibility = Skua.Core.Services.TabVisibilityMode.DockedActive;
    private bool _isWindowFocused = true;
    private bool? _lastSentMuted;

    private Skua.Core.Services.EffectivePresentationState EvaluatePresentationState(IScriptOption options)
    {
        bool isStandalone = string.IsNullOrEmpty(App.HostPipeName) || HotKeys.IsDetachedMode;
        bool isVisibleWindow = WindowState != WindowState.Minimized && (!isStandalone || IsVisible);
        var ctx = new Skua.Core.Services.TabPresentationContext(
            _tabVisibility,
            IsStandaloneOrDetached: isStandalone,
            IsWindowVisible: isVisibleWindow,
            IsWindowFocused: _isWindowFocused,
            ManualHeadless: options.HeadlessMode);
        return Skua.Core.Services.TabPresentationPolicy.Evaluate(ctx, options);
    }

    private void UpdateQualityFocusState()
    {
        try
        {
            var options = Ioc.Default.GetRequiredService<IScriptOption>();
            var state = EvaluatePresentationState(options);
            options.SetAutoAntiLagContext(state.IsFocusedTab, state.IsFocusedGridTile);
            options.SetForegroundFocus(state.ForegroundFocused);
            ApplyEffectiveMute(state.EffectiveMuted);
        }
        catch { }
    }

    private void ApplyEffectiveMute(bool wantMuted)
    {
        if (_lastSentMuted == wantMuted)
            return;

        _lastSentMuted = wantMuted;
        if (Ioc.Default.GetService<IFlashUtil>() is FlashUtil player)
            player.SendInput(new { input = "muted", muted = wantMuted });
    }

    private readonly HashSet<Key> _pressedKeys = new();

    private void CloseDropdowns()
    {
        AutoToggle?.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        JumpToggle?.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        MainMenuControl?.Close();
    }

    private void InitializeInput()
    {
        AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(InputElement.KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel);
        Skua.App.Avalonia.Controls.GameHost.GameClicked -= OnGameClicked;
        Skua.App.Avalonia.Controls.GameHost.GameClicked += OnGameClicked;

        Activated += (s, e) =>
        {
            if (string.IsNullOrEmpty(App.HostPipeName) || HotKeys.IsDetachedMode)
            {
                _isWindowFocused = true;
                EvaluateAutoHeadless();
                UpdateQualityFocusState();
            }
        };

        Deactivated += (s, e) =>
        {
            if (string.IsNullOrEmpty(App.HostPipeName) || HotKeys.IsDetachedMode)
            {
                _isWindowFocused = false;
                EvaluateAutoHeadless();
                UpdateQualityFocusState();
            }
        };

        PropertyChanged += (s, e) =>
        {
            if (e.Property != WindowStateProperty && e.Property != IsVisibleProperty)
                return;

            if ((e.Property == WindowStateProperty && WindowState == WindowState.Minimized) ||
                (e.Property == IsVisibleProperty && !IsVisible))
                CloseDropdowns();

            if (string.IsNullOrEmpty(App.HostPipeName) || HotKeys.IsDetachedMode)
            {
                EvaluateAutoHeadless();
                UpdateQualityFocusState();
            }
        };

        AddHandler(PointerPressedEvent, (s, e) =>
        {
            UpdateBackgroundThrottleState(false);
        }, RoutingStrategies.Tunnel);

        if (!string.IsNullOrEmpty(App.HostPipeName))
        {
            try
            {
                var autoVm = Ioc.Default.GetRequiredService<ViewModels.AutoViewModel>();
                if (autoVm.Auto is System.ComponentModel.INotifyPropertyChanged autoNpc)
                {
                    autoNpc.PropertyChanged += (_, args) =>
                    {
                        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName == nameof(autoVm.Auto.IsRunning))
                            Dispatcher.UIThread.Post(SendAutoStateToHost, DispatcherPriority.Background);
                    };
                }
            }
            catch { }
        }
    }

    private void OnGameClicked()
    {
        if (AutoToggle != null)
            AutoToggle.IsChecked = false;
        if (JumpToggle != null)
            JumpToggle.IsChecked = false;
        MainMenuControl?.Close();
        Activate();
        if (FlashHost != null && FlashHost.IsVisible)
            FlashHost.Focus();
        else
            Focus();

        UpdateBackgroundThrottleState(false);
    }

    private void UpdateBackgroundThrottleState(bool throttle)
    {
        try
        {
            var options = Ioc.Default.GetRequiredService<IScriptOption>();
            options.SetBackgroundThrottle(throttle && !_isInGridView);
        }
        catch { }
    }

    private void ScheduleScaleModeShowAll()
    {
        _ = Task.Run(() =>
        {
            try
            {
                _flash.TryCall<object?>("setGameObject", TimeSpan.FromMilliseconds(1500), System.Threading.CancellationToken.None, out _, "stage.scaleMode", "showAll");
            }
            catch { }
        });
    }

    private void EnsureTopNavVisible()
    {
        if (HotKeys.IsDetachedMode || _isInGridView || _gameOnly)
            return;

        if (TopNavBorder is { } topNav && !topNav.IsVisible)
        {
            topNav.IsVisible = true;
            topNav.InvalidateMeasure();
            topNav.InvalidateVisual();
        }

        this.InvalidateVisual();
    }

    private void ReleaseAllPressedKeys()
    {
        foreach (var key in _pressedKeys)
        {
            string keyStr = key.ToString();
            string? symbol = TryMapSpecialKeyToSymbol(key);
            string logical = !string.IsNullOrEmpty(symbol) ? symbol : (keyStr.Length == 1 && char.IsLetter(keyStr[0]) ? keyStr.ToLowerInvariant() : keyStr);
            Skua.App.Avalonia.Controls.GameHost.ForwardKey(false, keyStr, logical, false, false, false);
        }
        _pressedKeys.Clear();
        Skua.App.Avalonia.Controls.GameHost.ForwardClearKeys();
    }

    private void OnKeyDown(object? sender, global::Avalonia.Input.KeyEventArgs e)
    {
        if (FocusManager?.GetFocusedElement() is TextBox)
            return;

        if (FocusManager?.GetFocusedElement() is Button)
            FlashHost?.Focus();

        if (e.Key == Key.Escape && HotKeys.IsDetachedMode && _gameOnly)
        {
            ToggleDetachedGameOnly();
            e.Handled = true;
            return;
        }

        _pressedKeys.Add(e.Key);
        ForwardKeyEvent(true, e);
    }

    private void OnKeyUp(object? sender, global::Avalonia.Input.KeyEventArgs e)
    {
        _pressedKeys.Remove(e.Key);

        if (FocusManager?.GetFocusedElement() is TextBox)
            return;

        ForwardKeyEvent(false, e);
    }

    public static void ForwardKeyEvent(bool down, global::Avalonia.Input.KeyEventArgs e)
    {
        bool ctrl = e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Shift);
        bool alt = e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Alt);

        string physical = e.PhysicalKey != global::Avalonia.Input.PhysicalKey.None
            ? e.PhysicalKey.ToString()
            : e.Key.ToString();

        bool isNumPadDigit = e.Key is >= global::Avalonia.Input.Key.NumPad0 and <= global::Avalonia.Input.Key.NumPad9;
        string? symbol = (!string.IsNullOrEmpty(e.KeySymbol) && e.KeySymbol.Length == 1 && !char.IsControl(e.KeySymbol[0]))
            ? e.KeySymbol
            : TryMapSpecialKeyToSymbol(e.Key);

        string logical;
        if (!string.IsNullOrEmpty(symbol))
        {
            logical = (shift && !isNumPadDigit) ? ApplyShiftToSymbol(symbol) : symbol;
        }
        else
        {
            string keyStr = e.Key.ToString();
            logical = (keyStr.Length == 1 && char.IsLetter(keyStr[0]))
                ? (shift ? keyStr.ToUpperInvariant() : keyStr.ToLowerInvariant())
                : keyStr;
        }

        Skua.App.Avalonia.Controls.GameHost.ForwardKey(down, physical, logical, ctrl, shift, alt);
    }

    private static string? TryMapSpecialKeyToSymbol(global::Avalonia.Input.Key key) => key switch
    {
        global::Avalonia.Input.Key.D0 or global::Avalonia.Input.Key.NumPad0 => "0",
        global::Avalonia.Input.Key.D1 or global::Avalonia.Input.Key.NumPad1 => "1",
        global::Avalonia.Input.Key.D2 or global::Avalonia.Input.Key.NumPad2 => "2",
        global::Avalonia.Input.Key.D3 or global::Avalonia.Input.Key.NumPad3 => "3",
        global::Avalonia.Input.Key.D4 or global::Avalonia.Input.Key.NumPad4 => "4",
        global::Avalonia.Input.Key.D5 or global::Avalonia.Input.Key.NumPad5 => "5",
        global::Avalonia.Input.Key.D6 or global::Avalonia.Input.Key.NumPad6 => "6",
        global::Avalonia.Input.Key.D7 or global::Avalonia.Input.Key.NumPad7 => "7",
        global::Avalonia.Input.Key.D8 or global::Avalonia.Input.Key.NumPad8 => "8",
        global::Avalonia.Input.Key.D9 or global::Avalonia.Input.Key.NumPad9 => "9",
        global::Avalonia.Input.Key.Multiply => "*",
        global::Avalonia.Input.Key.Add => "+",
        global::Avalonia.Input.Key.Subtract => "-",
        global::Avalonia.Input.Key.Divide => "/",
        global::Avalonia.Input.Key.Decimal => ".",
        global::Avalonia.Input.Key.Space => " ",
        global::Avalonia.Input.Key.OemMinus => "-",
        global::Avalonia.Input.Key.OemPlus => "=",
        global::Avalonia.Input.Key.OemOpenBrackets => "[",
        global::Avalonia.Input.Key.OemCloseBrackets => "]",
        global::Avalonia.Input.Key.OemPipe or global::Avalonia.Input.Key.OemBackslash => "\\",
        global::Avalonia.Input.Key.OemSemicolon => ";",
        global::Avalonia.Input.Key.OemQuotes => "'",
        global::Avalonia.Input.Key.OemComma => ",",
        global::Avalonia.Input.Key.OemPeriod => ".",
        global::Avalonia.Input.Key.OemQuestion => "/",
        global::Avalonia.Input.Key.OemTilde => "`",
        _ => null
    };

    private static string ApplyShiftToSymbol(string symbol)
    {
        if (symbol.Length == 1 && char.IsLetter(symbol[0]))
            return symbol.ToUpperInvariant();

        return symbol switch
        {
            "1" => "!",
            "2" => "@",
            "3" => "#",
            "4" => "$",
            "5" => "%",
            "6" => "^",
            "7" => "&",
            "8" => "*",
            "9" => "(",
            "0" => ")",
            "-" => "_",
            "=" => "+",
            "[" => "{",
            "]" => "}",
            "\\" => "|",
            ";" => ":",
            "'" => "\"",
            "," => "<",
            "." => ">",
            "/" => "?",
            "`" => "~",
            _ => symbol
        };
    }

    private void OnFlashCall(string function, params object[] args)
    {
        if (function == "loaded" && !_isFlashLoaded)
        {
            _isFlashLoaded = true;
            try
            {
                string dir = ClientFileSources.TabsDIR;
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, $"loaded_{Environment.ProcessId}.txt"), "1");
            }
            catch { }

            Dispatcher.UIThread.Post(() =>
            {
                // Hiding alone leaves the indeterminate animation running at the monitor's refresh rate.
                LoadingBar.IsIndeterminate = false;
                LoadingBar.IsVisible = false;
                bool isHeadless = _options.IsHeadlessNow();
                FlashHost.IsVisible = !isHeadless;
                HeadlessOverlay.IsVisible = isHeadless;
                if (FlashHost != null && !isHeadless && FocusManager?.GetFocusedElement() is not TextBox)
                    FlashHost.Focus();
                try
                {
                    FlashHost?.SetScaleMode(false);
                }
                catch { }
                ScheduleScaleModeShowAll();
                try
                {
                    _options.Reset();
                    _options.EnforceRenderState(flushGamePref: false);
                }
                catch { }
                SyncHostedVisibility();
            });
        }
    }

    public void ForwardFlashInputJson(string json)
    {
        if (_flash is FlashUtil flashUtil)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                flashUtil.SendInput(doc.RootElement.Clone());
            }
            catch { }
        }
    }

    public void HandleHostCommand(string cmd)
    {
        try
        {
            switch (cmd)
            {
                case "BOT_WINDOW":
                    _mainMenuVm.ShowBotWindow();
                    return;
                case "BANK":
                    Ioc.Default.GetRequiredService<IScriptBank>().Open();
                    return;
                case "AUTO_ATTACK":
                    StrongReferenceMessenger.Default.Send<StartAutoAttackMessage>();
                    Dispatcher.UIThread.Post(SendAutoStateToHost, DispatcherPriority.Background);
                    return;
                case "AUTO_HUNT":
                    StrongReferenceMessenger.Default.Send<StartAutoHuntMessage>();
                    Dispatcher.UIThread.Post(SendAutoStateToHost, DispatcherPriority.Background);
                    return;
                case "AUTO_STOP":
                    StrongReferenceMessenger.Default.Send<StopAutoMessage>();
                    Dispatcher.UIThread.Post(SendAutoStateToHost, DispatcherPriority.Background);
                    return;
                case "GET_AUTO_STATE":
                    SendAutoStateToHost();
                    return;
                case "GET_SCRIPT_STATE":
                    SendScriptStateToHost();
                    return;
                case "OPEN_SCRIPT_LOADER":
                    Ioc.Default.GetRequiredService<IWindowService>().ShowManagedWindow("Script Loader");
                    return;
                case "GET_JUMP_STATE":
                    SendJumpStateToHost();
                    return;
                case "JUMP_CURRENT":
                    {
                        var jumpVm = Ioc.Default.GetRequiredService<ViewModels.JumpViewModel>();
                        jumpVm.GetCurrentCommand.Execute(null);
                        SendJumpStateToHost();
                        return;
                    }
                case "JUMP_WINDOW":
                    Ioc.Default.GetRequiredService<IWindowService>().ShowManagedWindow("Fast Travel");
                    return;
            }

            if (cmd.StartsWith("AUTO_CLASS|", StringComparison.Ordinal))
            {
                string cls = cmd["AUTO_CLASS|".Length..];
                var autoVm = Ioc.Default.GetRequiredService<ViewModels.AutoViewModel>();
                autoVm.SelectedClass = string.IsNullOrEmpty(cls) ? null : cls;
                Dispatcher.UIThread.Post(SendAutoStateToHost, DispatcherPriority.Background);
                return;
            }
            if (cmd.StartsWith("AUTO_MODE|", StringComparison.Ordinal))
            {
                string mode = cmd["AUTO_MODE|".Length..];
                var autoVm = Ioc.Default.GetRequiredService<ViewModels.AutoViewModel>();
                autoVm.SelectedClassModeString = string.IsNullOrEmpty(mode) ? null : mode;
                return;
            }
            if (cmd.StartsWith("AUTO_MAPS|", StringComparison.Ordinal))
            {
                string maps = cmd["AUTO_MAPS|".Length..];
                var autoVm = Ioc.Default.GetRequiredService<ViewModels.AutoViewModel>();
                autoVm.ManualMapIDs = maps;
                return;
            }
            if (cmd.StartsWith("JUMP_TO|", StringComparison.Ordinal))
            {
                string[] parts = cmd["JUMP_TO|".Length..].Split('|', 2);
                if (parts.Length == 2)
                {
                    var jumpVm = Ioc.Default.GetRequiredService<ViewModels.JumpViewModel>();
                    jumpVm.SelectedPad = parts[1];
                    jumpVm.SelectedCell = parts[0];
                    if (jumpVm.JumpToCommand.CanExecute(null))
                        jumpVm.JumpToCommand.Execute(null);
                }
                return;
            }

            if (cmd.StartsWith("MENU|", StringComparison.Ordinal))
            {
                string header = cmd["MENU|".Length..];
                string normalizedHeader = NormalizePluginMenuHeader(header);

                IPluginManager? pluginManager = Ioc.Default.GetService<IPluginManager>();
                if (pluginManager != null && pluginManager.Containers.Count == 0 && !string.Equals(normalizedHeader, "View Plugins", StringComparison.OrdinalIgnoreCase))
                {
                    pluginManager.Initialize();
                }

                IMainMenuItemViewModel? item = FindMenuItem(_mainMenuVm.MainMenuItems.Cast<IMainMenuItemViewModel>(), header, normalizedHeader)
                    ?? FindMenuItem(_mainMenuVm.Plugins, header, normalizedHeader)
                    ?? FindMenuItem(Ioc.Default.GetService<IPluginHelper>()?.MenuButtons ?? Array.Empty<IMainMenuItemViewModel>(), header, normalizedHeader);

                if (item?.Command != null && item.Command.CanExecute(null))
                {
                    item.Command.Execute(null);
                    return;
                }

                Ioc.Default.GetRequiredService<IWindowService>().ShowManagedWindow(normalizedHeader);
            }
        }
        catch { }
    }

    private static string NormalizePluginMenuHeader(string header) => header switch
    {
        "Butler" => "ButlerV5 Avalonia",
        "Daily & Weekly Tracker" => "Daily Tracker",
        "Cosmetics & Outfits" => "Cosmetics",
        _ => header
    };

    private static IMainMenuItemViewModel? FindMenuItem(IEnumerable<IMainMenuItemViewModel> items, string header, string normalizedHeader)
    {
        foreach (IMainMenuItemViewModel item in items)
        {
            if (string.Equals(item.Header, header, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Header, normalizedHeader, StringComparison.OrdinalIgnoreCase))
                return item;
            if (item.SubItems != null)
            {
                IMainMenuItemViewModel? found = FindMenuItem(item.SubItems, header, normalizedHeader);
                if (found != null)
                    return found;
            }
        }

        foreach (IMainMenuItemViewModel item in items)
        {
            if (!string.IsNullOrEmpty(item.Header) &&
                (item.Header.StartsWith(normalizedHeader, StringComparison.OrdinalIgnoreCase) ||
                 item.Header.StartsWith(header, StringComparison.OrdinalIgnoreCase)))
                return item;
        }
        return null;
    }

    public IntPtr HandleIpcMessage(uint uMsg, IntPtr wParam, IntPtr lParam)
    {
        if (uMsg == SkuaIpcMessages.GameOnly)
        {
            if (HotKeys.IsDetachedMode)
                return IntPtr.Zero;
            bool on = wParam.ToInt32() == 1;
            Dispatcher.UIThread.Post(() => ApplyGameOnly(on));
            return IntPtr.Zero;
        }

        if (uMsg == SkuaIpcMessages.GridView)
        {
            bool isGrid = wParam.ToInt32() == 1;
            _isInGridView = isGrid;

            void ApplyGridViewState()
            {
                if (!HotKeys.IsDetachedMode && !_gameOnly && TopNavBorder is { } topNav)
                    topNav.IsVisible = !isGrid;

                var titleBar = this.FindControl<global::Avalonia.Controls.Control>("TitleBar");
                if (titleBar != null && !_isTitleBarPermanentlyHidden)
                    titleBar.IsVisible = !isGrid;

                this.MinWidth = 0;
                this.MinHeight = 0;

                FlashHost?.SetScaleMode(false);
                ScheduleScaleModeShowAll();

                if (isGrid)
                {
                    // In Grid View, all windows are foreground visible windows. Restore full FPS and quality.
                    UpdateBackgroundThrottleState(false);
                    EvaluateAutoHeadless();
                    UpdateQualityFocusState();
                    SyncHostedVisibility();
                    SendHeadlessStateToHost();
                }
                else
                {
                    EnsureTopNavVisible();
                    EvaluateAutoHeadless();
                    UpdateQualityFocusState();
                    SyncHostedVisibility();
                    SendHeadlessStateToHost();
                    if (!_options.IsHeadlessNow())
                        FlashHost?.RefreshLayout();
                }
            }

            if (Dispatcher.UIThread.CheckAccess())
                ApplyGridViewState();
            else
                Dispatcher.UIThread.Post(ApplyGridViewState);
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.Visibility)
        {
            _tabVisibility = (Skua.Core.Services.TabVisibilityMode)wParam.ToInt32();
            void ApplyVisibilityState()
            {
                bool isShown = Skua.Core.Services.TabPresentationPolicy.IsShownMode(_tabVisibility);
                if (!isShown)
                    CloseDropdowns();
                else
                {
                    EnsureTopNavVisible();
                    UpdateBackgroundThrottleState(false);
                }
                EvaluateAutoHeadless();
                UpdateQualityFocusState();
                SyncHostedVisibility();
                SendHeadlessStateToHost();
                if (isShown && !_options.IsHeadlessNow() && FlashHost is { IsVisible: true })
                    FlashHost.RefreshLayout();
            }

            if (Dispatcher.UIThread.CheckAccess())
                ApplyVisibilityState();
            else
                Dispatcher.UIThread.Post(ApplyVisibilityState);
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.Login)
        {
            Task.Run(() => 
            {
                var options = Ioc.Default.GetRequiredService<IScriptOption>();
                var servers = Ioc.Default.GetRequiredService<IScriptServers>();
                string targetServer = string.IsNullOrWhiteSpace(options.ReloginServer) ? "Twilly" : options.ReloginServer;
                servers.Relogin(targetServer);
            });
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.Logout) // WM_SKUA_LOGOUT
        {
            Ioc.Default.GetRequiredService<IScriptServers>().Logout();
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.JumpHouse)
        {
            Task.Run(() =>
            {
                try
                {
                    var player = Ioc.Default.GetRequiredService<IScriptPlayer>();
                    if (player.LoggedIn && !string.IsNullOrWhiteSpace(player.Username))
                        Ioc.Default.GetRequiredService<IScriptSend>().Packet($"%xt%zm%house%1%{player.Username}%");
                }
                catch { }
            });
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.ArmySchedulerStop)
        {
            Dispatcher.UIThread.Post(() =>
            {
                var scheduler = Ioc.Default.GetRequiredService<Skua.Shared.Avalonia.ViewModels.ScriptSchedulerViewModel>();
                if (scheduler.StopQueueCommand.CanExecute(null))
                    scheduler.StopQueueCommand.Execute(null);
            });
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.CheckLogin)
        {
            var bot = Ioc.Default.GetRequiredService<IScriptInterface>();
            return new IntPtr(bot.Player.LoggedIn ? 1 : 0);
        }
        else if (uMsg == SkuaIpcMessages.AutoAttack)
        {
            bool start = wParam.ToInt32() == 1;
            Dispatcher.UIThread.Post(() =>
            {
                var autoVm = Ioc.Default.GetRequiredService<AutoViewModel>();
                if (start)
                    StrongReferenceMessenger.Default.Send<StartAutoAttackMessage>();
                else
                    StrongReferenceMessenger.Default.Send<StopAutoMessage>();
            });
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.Throttle) // WM_SKUA_THROTTLE
        {
            bool throttle = wParam.ToInt32() == 1;
            UpdateBackgroundThrottleState(throttle);
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.OpenBank)
        {
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    Ioc.Default.GetRequiredService<IScriptBank>().Open();
                }
                catch { }
            });
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.ExecuteHotkey)
        {
            int actionId = wParam.ToInt32();
            string? actionName = HotKeys.GetActionNameById(actionId);
            if (!string.IsNullOrEmpty(actionName))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        if (actionName == "OpenBank")
                            Ioc.Default.GetRequiredService<IScriptBank>().Open();
                        else
                            HotKeys.ExecuteHotkeyActionDirect(actionName);
                    }
                    catch { }
                });
            }
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.Focus)
        {
            bool focused = wParam != IntPtr.Zero;
            _isWindowFocused = focused;
            ReleaseAllPressedKeys();
            Skua.App.Avalonia.Controls.GameHost.ForwardFocus(focused);
            Dispatcher.UIThread.Post(() =>
            {
                if (focused)
                    UpdateBackgroundThrottleState(false);
                EvaluateAutoHeadless();
                UpdateQualityFocusState();
                SyncHostedVisibility();
                SendHeadlessStateToHost();
            });
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.ReloadHotkeys)
        {
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    Ioc.Default.GetRequiredService<IHotKeyService>().Reload();
                }
                catch { }
            });
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.Detach)
        {
            Dispatcher.UIThread.Post(() =>
            {
                _tabVisibility = Skua.Core.Services.TabVisibilityMode.DockedActive;
                HotKeys.IsDetachedMode = true;
                UpdateBackgroundThrottleState(false);
                EvaluateAutoHeadless();
                UpdateQualityFocusState();
                _isTitleBarPermanentlyHidden = false;
                var titleBar = this.FindControl<global::Avalonia.Controls.Control>("TitleBar");
                if (titleBar is Skua.Shared.Avalonia.Controls.Shell.WindowTitleBar wtb)
                {
                    wtb.IsVisible = true;
                    wtb.CanDock = true;
                }
                else if (titleBar != null)
                {
                    titleBar.IsVisible = true;
                }

                var topNav = this.FindControl<global::Avalonia.Controls.Control>("TopNavBorder");
                if (topNav != null)
                    topNav.IsVisible = true;

                this.ExtendClientAreaToDecorationsHint = true;
                this.ExtendClientAreaTitleBarHeightHint = Skua.Shared.Avalonia.Theming.UiTokens.GetDouble(Skua.Shared.Avalonia.Theming.UiTokens.UiTitleBarHeight, 30);
                this.WindowState = WindowState.Normal;
                this.ShowInTaskbar = true;
                this.Opacity = 1;
                this.Width = 948;
                this.Height = 600;
                this.Show();
                this.Activate();
                if (FlashHost != null)
                    FlashHost.IsVisible = !_options.IsHeadlessNow();
                SyncHostedVisibility();
                Dispatcher.UIThread.Post(() => FlashHost?.ForceRefreshFrame(), DispatcherPriority.Render);
                DispatcherTimer.RunOnce(() =>
                {
                    if (HotKeys.IsDetachedMode)
                        FlashHost?.ForceRefreshFrame();
                }, TimeSpan.FromMilliseconds(100));
            });
            return IntPtr.Zero;
        }
        else if (uMsg == SkuaIpcMessages.Dock)
        {
            Dispatcher.UIThread.Post(() =>
            {
                HotKeys.IsDetachedMode = false;
                if (_gameOnly)
                {
                    ApplyGameOnly(false);
                    if (_gameOnlySetFullScreen && WindowState == WindowState.FullScreen)
                        WindowState = WindowState.Normal;
                    _gameOnlySetFullScreen = false;
                }
                HideTitleBar();
                var titleBar = this.FindControl<global::Avalonia.Controls.Control>("TitleBar");
                if (titleBar is Skua.Shared.Avalonia.Controls.Shell.WindowTitleBar wtb)
                {
                    wtb.CanDock = false;
                }
                this.ShowInTaskbar = false;
                this.Hide();
                SyncHostedVisibility();
            });
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }

    private void SyncHostedVisibility()
    {
        var state = EvaluatePresentationState(_options);
        bool shouldRender = state.IsShown && !_options.IsHeadlessNow();
        FlashHost?.SetHostedVisible(shouldRender);
    }

    private void HandleBusMessage(HostToChildMessage message)
    {
        switch (message)
        {
            case JumpMapMessage jump:
                Task.Run(() =>
                {
                    try
                    {
                        string map = jump.Map.Trim();
                        string cell = string.IsNullOrWhiteSpace(jump.Cell) ? "Enter" : jump.Cell.Trim();
                        string pad = string.IsNullOrWhiteSpace(jump.Pad) ? "Spawn" : jump.Pad.Trim();
                        if (cell.Contains(','))
                        {
                            string[] cellParts = cell.Split(',');
                            cell = cellParts[0].Trim();
                            if (cellParts.Length > 1) pad = cellParts[1].Trim();
                        }

                        var mapService = Ioc.Default.GetRequiredService<IScriptMap>();
                        if (string.IsNullOrWhiteSpace(map) || mapService.Name.Equals(map.Split('-')[0], StringComparison.OrdinalIgnoreCase))
                            mapService.Jump(cell, pad, false);
                        else
                            mapService.Join(map, cell, pad, true, false);
                    }
                    catch { }
                });
                break;

            case JumpPlayerMessage jumpPlayer:
                if (!string.IsNullOrWhiteSpace(jumpPlayer.PlayerName))
                {
                    string target = jumpPlayer.PlayerName.Trim();
                    Task.Run(() =>
                    {
                        try { Ioc.Default.GetRequiredService<IScriptPlayer>().Goto(target); } catch { }
                    });
                }
                break;

            case ChangeServerMessage serverMsg:
                if (!string.IsNullOrWhiteSpace(serverMsg.ServerName))
                {
                    string targetServer = serverMsg.ServerName.Trim();
                    Task.Run(() =>
                    {
                        try { Ioc.Default.GetRequiredService<IScriptServers>().Relogin(targetServer); } catch { }
                    });
                }
                break;

            case LoadScriptBusMessage loadScript:
                if (!string.IsNullOrWhiteSpace(loadScript.ScriptPath) && System.IO.File.Exists(loadScript.ScriptPath))
                {
                    var sm = Ioc.Default.GetRequiredService<Skua.App.Avalonia.ViewModels.ScriptLoaderViewModel>();
                    if (sm.LoadScriptCommand.CanExecute(loadScript.ScriptPath))
                        sm.LoadScriptCommand.Execute(loadScript.ScriptPath);
                }
                break;

            case ArmyPlaylistMessage playlist:
                try
                {
                    var data = System.Text.Json.JsonSerializer.Deserialize<List<Skua.Shared.Avalonia.ViewModels.ScriptSchedulerViewModel.SavedScriptItem>>(playlist.PlaylistJson);
                    var scheduler = Ioc.Default.GetRequiredService<Skua.Shared.Avalonia.ViewModels.ScriptSchedulerViewModel>();
                    scheduler.ScriptQueue.Clear();
                    if (data != null)
                    {
                        foreach (var item in data)
                        {
                            if (System.IO.File.Exists(item.Path))
                            {
                                var vm = new Skua.Shared.Avalonia.ViewModels.ScriptItemViewModel(item.Path) { Id = item.Id };
                                if (!string.IsNullOrEmpty(item.Name)) vm.Name = item.Name;
                                scheduler.ScriptQueue.Add(vm);
                            }
                        }
                    }
                    if (scheduler.ScriptQueue.Count > 0 && !scheduler.IsRunningQueue && scheduler.StartQueueCommand.CanExecute(null))
                        scheduler.StartQueueCommand.Execute(null);
                }
                catch { }
                break;

            case AcceptQuestMessage questMsg:
                if (questMsg.QuestId > 0)
                {
                    Task.Run(() =>
                    {
                        try { Ioc.Default.GetRequiredService<IScriptQuest>().RegisterQuests((questMsg.QuestId, questMsg.RewardId)); } catch { }
                    });
                }
                break;

            case SetHostOptionMessage opt:
                ApplyHostOption(opt.Option, opt.Value);
                break;
        }
    }

    private static void ApplyHostOption(HostOptionKind option, bool value)
    {
        var options = Ioc.Default.GetRequiredService<IScriptOption>();
        switch (option)
        {
            case HostOptionKind.LagKiller: options.LagKiller = value; break;
            case HostOptionKind.HeadlessMode: options.HeadlessMode = value; break;
            case HostOptionKind.HidePlayers: options.HidePlayers = value; break;
            case HostOptionKind.DisableFX: options.DisableFX = value; break;
            case HostOptionKind.InfiniteRange: options.InfiniteRange = value; break;
            case HostOptionKind.Magnetise: options.Magnetise = value; break;
            case HostOptionKind.SkipCutscenes: options.SkipCutscenes = value; break;
            case HostOptionKind.UseFunctionBasedSkills: options.UseFunctionBasedSkills = value; break;
            case HostOptionKind.StreamerMode: options.StreamerMode = value; break;
            case HostOptionKind.AggroMonsters: options.AggroMonsters = value; break;
            case HostOptionKind.ShowCharNameInDetachedTitle:
                Ioc.Default.GetRequiredService<ISettingsService>().Set("ShowCharNameInDetachedTitle", value);
                StrongReferenceMessenger.Default.Send(new Skua.App.Avalonia.AppStartup.AppSettingChangedMessage("ShowCharNameInDetachedTitle", value));
                break;
            case HostOptionKind.ToggleScriptRun:
                var sm = Ioc.Default.GetRequiredService<Skua.App.Avalonia.ViewModels.ScriptLoaderViewModel>();
                var scheduler = Ioc.Default.GetRequiredService<Skua.Shared.Avalonia.ViewModels.ScriptSchedulerViewModel>();
                if (value)
                {
                    if (!sm.ScriptManager.ScriptRunning && sm.ToggleScriptCommand.CanExecute(null))
                        sm.ToggleScriptCommand.Execute(null);
                }
                else
                {
                    if (scheduler.IsRunningQueue && scheduler.StopQueueCommand.CanExecute(null))
                        scheduler.StopQueueCommand.Execute(null);
                    else if (sm.ScriptManager.ScriptRunning && sm.ToggleScriptCommand.CanExecute(null))
                        sm.ToggleScriptCommand.Execute(null);
                }
                break;
        }
    }

    private static long _headlessStateSeq;

    internal static void BroadcastMugetsuSetting(string name, string value)
    {
        if (name == "uncapped")
            Controls.GameHost.SetAllUncapped(value == "true");
        else if (name == "interpolation")
            Controls.GameHost.SetAllInterpolation(value == "true");

        if (!string.IsNullOrEmpty(App.HostPipeName))
        {
            HostChildBus.SendToHost(App.HostPipeName, new MugetsuSettingMessage(name, value));
        }
        else if (Ioc.Default.GetService<IFlashUtil>() is FlashUtil player)
        {
            player.SendInput(new { input = "mugetsu_setting", name, value });
        }
    }

    private void SendHeadlessStateToHost()
    {
        if (string.IsNullOrEmpty(App.HostPipeName))
            return;
        bool manual = _options.HeadlessMode;
        bool auto = _options.IsHeadlessNow() && !manual;
        long seq = System.Threading.Interlocked.Increment(ref _headlessStateSeq);
        HostChildBus.SendToHost(App.HostPipeName, new HeadlessStateMessage(Environment.ProcessId, manual, auto, seq));
    }

    private void EvaluateAutoHeadless()
    {
        IScriptOption options = Ioc.Default.GetRequiredService<IScriptOption>();
        bool want = false;
        try
        {
            want = EvaluatePresentationState(options).AutoHeadless;
        }
        catch { }
        options.SetAutoHeadless(want);
    }

    private void SendAutoStateToHost()
    {
        try
        {
            var vm = Ioc.Default.GetRequiredService<ViewModels.AutoViewModel>();
            vm.RefreshCurrentClassModes();
            var payload = new
            {
                isRunning = vm.Auto.IsRunning,
                selectedClass = vm.SelectedClass,
                selectedMode = vm.SelectedClassModeString,
                manualMapIds = vm.ManualMapIDs,
                classes = vm.PlayerClasses ?? new List<string>(),
                modes = vm.CurrentClassModeStrings ?? new List<string>()
            };
            HostChildBus.SendToHost(App.HostPipeName, new AutoStateMessage(Environment.ProcessId, Newtonsoft.Json.JsonConvert.SerializeObject(payload)));
        }
        catch { }
    }

    private void SendScriptStateToHost()
    {
        if (string.IsNullOrEmpty(App.HostPipeName))
            return;
        try
        {
            IScriptManager manager = Ioc.Default.GetRequiredService<IScriptManager>();
            string scriptName = string.IsNullOrWhiteSpace(manager.LoadedScript)
                ? string.Empty
                : System.IO.Path.GetFileName(manager.LoadedScript);
            bool running = manager.ScriptRunning;
            bool paused = running && manager.ScriptPaused;
            HostChildBus.SendToHost(App.HostPipeName, new ScriptStateMessage(Environment.ProcessId, running, paused, scriptName));
        }
        catch { }
    }

    private void SendJumpStateToHost()
    {
        try
        {
            var vm = Ioc.Default.GetRequiredService<ViewModels.JumpViewModel>();
            vm.UpdateCells();
            var payload = new
            {
                cells = vm.Cells.ToList(),
                pads = vm.Pads.ToList(),
                selectedCell = vm.SelectedCell,
                selectedPad = vm.SelectedPad
            };
            HostChildBus.SendToHost(App.HostPipeName, new JumpStateMessage(Environment.ProcessId, Newtonsoft.Json.JsonConvert.SerializeObject(payload)));
        }
        catch { }
    }

}
