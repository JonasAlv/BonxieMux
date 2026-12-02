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
    private Skua.App.Avalonia.Services.Host.ChildSessionController? _sessionController;

    private Skua.App.Avalonia.Services.Host.ChildSessionController SessionController =>
        _sessionController ??= Skua.App.Avalonia.Services.Host.ChildSessionController.CreateFromIoc(_mainMenuVm, () => App.HostPipeName);

    private Skua.Core.Services.EffectivePresentationState EvaluatePresentationState()
    {
        bool isStandalone = string.IsNullOrEmpty(App.HostPipeName) || HotKeys.IsDetachedMode;
        bool isVisibleWindow = WindowState != WindowState.Minimized && (!isStandalone || IsVisible);
        return SessionController.EvaluatePresentation(_tabVisibility, isStandalone, isVisibleWindow, _isWindowFocused);
    }

    private void UpdateQualityFocusState()
    {
        try
        {
            SessionController.ApplyQualityFocusAndMute(EvaluatePresentationState());
        }
        catch { }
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

    private void ReleaseAllPressedKeys() => Skua.App.Avalonia.Services.Host.GameInputForwarder.ReleaseKeys(_pressedKeys);

    private void OnKeyDown(object? sender, global::Avalonia.Input.KeyEventArgs e)
    {
        if (Skua.App.Avalonia.Services.Host.GameInputForwarder.IsTextBoxFocused(FocusManager))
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
        Skua.App.Avalonia.Services.Host.GameInputForwarder.ForwardKeyEvent(true, e);
    }

    private void OnKeyUp(object? sender, global::Avalonia.Input.KeyEventArgs e)
    {
        _pressedKeys.Remove(e.Key);

        if (Skua.App.Avalonia.Services.Host.GameInputForwarder.IsTextBoxFocused(FocusManager))
            return;

        Skua.App.Avalonia.Services.Host.GameInputForwarder.ForwardKeyEvent(false, e);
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

    public void HandleHostCommand(string cmd) => SessionController.HandleHostCommand(cmd);

    public IntPtr HandleIpcMessage(uint uMsg, IntPtr wParam, IntPtr lParam)
    {
        if (SessionController.TryHandleIpcCommand(uMsg, wParam, out IntPtr commandResult))
            return commandResult;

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
        else if (uMsg == SkuaIpcMessages.Throttle) // WM_SKUA_THROTTLE
        {
            bool throttle = wParam.ToInt32() == 1;
            UpdateBackgroundThrottleState(throttle);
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
        var state = EvaluatePresentationState();
        bool shouldRender = state.IsShown && !_options.IsHeadlessNow();
        FlashHost?.SetHostedVisible(shouldRender);
    }

    private void HandleBusMessage(HostToChildMessage message) =>
        SessionController.HandleBusMessage(message);

    internal static void BroadcastMugetsuSetting(string name, string value)
    {
        if (name == "uncapped")
            Controls.WaylandSessionAdapter.SetAllUncapped(value == "true");
        else if (name == "interpolation")
            Controls.WaylandSessionAdapter.SetAllInterpolation(value == "true");

        if (!string.IsNullOrEmpty(App.HostPipeName))
        {
            HostChildBus.SendToHost(App.HostPipeName, new MugetsuSettingMessage(name, value));
        }
        else if (Ioc.Default.GetService<IFlashUtil>() is FlashUtil player)
        {
            player.SendInput(new { input = "mugetsu_setting", name, value });
        }
    }

    private void SendHeadlessStateToHost() => SessionController.SendHeadlessStateToHost();

    private void EvaluateAutoHeadless() => SessionController.ApplyAutoHeadless(EvaluatePresentationState());

    private void SendAutoStateToHost() => SessionController.SendAutoStateToHost();

    private void SendScriptStateToHost() => SessionController.SendScriptStateToHost();

    private void SendJumpStateToHost() => SessionController.SendJumpStateToHost();

}
