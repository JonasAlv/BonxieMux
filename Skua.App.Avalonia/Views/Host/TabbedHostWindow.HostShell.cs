using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Skua.Shared.Avalonia.Controls.Icons;
using Newtonsoft.Json.Linq;
using Skua.App.Avalonia.Services.Host;
using Skua.Backend.Ipc;
using Skua.Shared.Avalonia.Controls.Shell;
using Skua.Shared.Avalonia.Services;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Skua.App.Avalonia.Controls;
using Skua.App.Avalonia.Services;
using Skua.Core.AppStartup;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Models;
using CommunityToolkit.Mvvm.DependencyInjection;

namespace Skua.App.Avalonia.Views;

public partial class TabbedHostWindow : Window
{
    private readonly HostViewportShellController _viewportShell = new();
    private Grid? _hostGrid;
    private Canvas? _viewportCanvas;
    private bool _hostInitialized;

    private void StartGridFocusTracking()
    {
        EnsureHostLayout();
    }

    private void EnsureHostLayout()
    {
        if (_hostInitialized)
            return;
        _hostInitialized = true;

        _viewportCanvas = new Canvas
        {
            ClipToBounds = true,
            Background = Brushes.Transparent
        };

        MainTitleBar.LeftContent = BuildTopMenuBar();
        BuildActivityBarControls();

        _hostGrid = new Grid
        {
            RowDefinitions = new RowDefinitions("*")
        };
        Grid.SetRow(_viewportCanvas, 0);
        _hostGrid.Children.Add(_viewportCanvas);

        HostContainer.Child = _hostGrid;
        HostContainer.SizeChanged += (_, _) => ScheduleReposition();

        AddHandler(InputElement.KeyDownEvent, OnHostKeyDown, RoutingStrategies.Tunnel);
        AddHandler(InputElement.KeyUpEvent, OnHostKeyUp, RoutingStrategies.Tunnel);

        Task.Run(SweepStaleProcessFiles);
        UpdateStatusBar();
    }

    private void OnHostKeyDown(object? sender, KeyEventArgs e)
    {
        if (GameInputForwarder.TryDismissPopupOnEscape(e, _mainQuickBar.AutoToggle, _mainQuickBar.JumpToggle, AccountLaunchToggle))
            return;

        if (GameInputForwarder.IsTextBoxFocused(FocusManager))
            return;

        if (e.KeyModifiers == KeyModifiers.Control)
        {
            int tabIndex = e.Key switch
            {
                >= Key.D1 and <= Key.D9 => e.Key - Key.D1,
                >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad1,
                _ => -1
            };
            if (tabIndex >= 0 && tabIndex < InstancesTabControl.ItemCount)
            {
                InstancesTabControl.SelectedIndex = tabIndex;
                e.Handled = true;
                return;
            }

            if (e.Key == Key.K && (_tabs.Count == 0 || HotKeys.ActiveChildHwnd == IntPtr.Zero))
            {
                OpenHostCommandPalette();
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            int count = InstancesTabControl.ItemCount;
            if (count > 1)
            {
                int current = InstancesTabControl.SelectedIndex < 0 ? 0 : InstancesTabControl.SelectedIndex;
                int delta = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
                InstancesTabControl.SelectedIndex = (current + delta + count) % count;
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Escape && (_gameOnly || WindowState == WindowState.FullScreen))
            return;
        GameInputForwarder.ForwardKeyEvent(true, e);
    }

    private void OpenHostCommandPalette()
    {
        if (QuickPickWindow.DismissActive())
            return;

        Dictionary<string, string> hotkeys = CommandPaletteWindow.LoadHotKeyMap();
        string quickLaunchKey = hotkeys.GetValueOrDefault("OpenQuickLaunch", "Ctrl+Shift+L");
        string fullscreenKey = hotkeys.GetValueOrDefault("ToggleFullscreen", "F11");

        var items = new List<QuickPickItem>
        {
            new("Workspace", "Quick Launch Account", null, OpenQuickLaunchFromHotkey, quickLaunchKey),
            new("View", "Toggle Grid View", _isGridViewEnabled ? "Active" : null, () => { if (_isGridViewEnabled) ExitGridView(); else EnterGridView(); }),
            new("View", "Toggle Fullscreen", WindowState == WindowState.FullScreen ? "Active" : null, () => ToggleFullScreen(), fullscreenKey),
        };

        if (Ioc.Default.GetService<IThemeService>() is AvaloniaThemeService themeService)
            QuickPickWindow.AddThemePreferenceItems(items, themeService, this);

        new QuickPickWindow(items, "Command palette", "Type a host command or preference…").ShowModeless(this);
    }

    private void OnHostKeyUp(object? sender, KeyEventArgs e)
    {
        if (GameInputForwarder.IsTextBoxFocused(FocusManager))
            return;
        GameInputForwarder.ForwardKeyEvent(false, e);
    }

    #region Platform Window Operations
    private void PostChildMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        var tab = _tabs.Values.FirstOrDefault(t => t.ChildHwnd == hWnd);
        if (tab?.Process != null && !tab.Process.HasExited)
        {
            TabIpc.SendMessage(tab.Process.Id, msg, wParam, lParam);
        }
    }

    private void PostChildBusMessage(IntPtr hWnd, HostToChildMessage message)
    {
        var tab = _tabs.Values.FirstOrDefault(t => t.ChildHwnd == hWnd);
        if (tab?.Process != null && !tab.Process.HasExited)
        {
            TabIpc.SendBusMessage(tab.Process.Id, message);
        }
    }

    private void PlatformReparentChild(IntPtr childHwnd)
    {
        EnsureHostLayout();
        if (_viewportCanvas == null || _viewportShell.HasViewport(childHwnd))
            return;

        TabInfo? tab = _tabs.Values.FirstOrDefault(t => t.ChildHwnd == childHwnd);
        int childPid = tab?.Process?.Id ?? (int)childHwnd.ToInt64();
        if (childPid <= 0)
            return;

        GameHost viewport = new(childPid)
        {
            IsVisible = false
        };
        viewport.AddHandler(InputElement.PointerPressedEvent, (_, _) =>
        {
            HotKeys.ActiveChildHwnd = childHwnd;
            viewport.SetActiveInstance();
            if (_isGridViewEnabled)
            {
                KeyValuePair<TabItem, TabInfo> match = _tabs.FirstOrDefault(kvp => kvp.Value.ChildHwnd == childHwnd);
                if (match.Key != null)
                {
                    _lastSelectedTab = match.Key;
                    List<TabInfo> activeGrid = InstancesTabControl.Items.OfType<TabItem>()
                        .Where(t => _tabs.ContainsKey(t))
                        .Select(t => _tabs[t])
                        .Where(v => v.ChildHwnd != IntPtr.Zero && !v.IsDetached)
                        .ToList();
                    PublishChildVisibility(match.Key, activeGrid);
                }
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        _viewportShell.RegisterViewport(childHwnd, _viewportCanvas, viewport);
    }

    private void ApplyChildHeadlessState(int childPid, bool manual, bool auto, long seq)
    {
        TabInfo? tab = _tabs.Values.FirstOrDefault(t => t.Process != null && t.Process.Id == childPid);
        if (tab == null || tab.ChildHwnd == IntPtr.Zero)
            return;

        IntPtr childHwnd = tab.ChildHwnd;
        if (!_sessionCoordinator.TryAcceptHeadlessUpdate(childHwnd, manual, auto, seq))
            return;

        bool isHeadless = manual || auto;
        _viewportShell.ApplyHeadlessState(childHwnd, isHeadless, onlyIfShown: !tab.IsDetached);
        UpdateStatusBar();
    }

    private bool PredictEffectiveHeadless(IntPtr childHwnd, bool isGrid, bool isShownTile)
    {
        bool manual = _sessionCoordinator.GetManualHeadless(childHwnd);
        bool auto = false;
        try
        {
            IScriptOption options = Ioc.Default.GetRequiredService<IScriptOption>();
            bool isWindowVisible = WindowState != WindowState.Minimized && IsVisible;
            Skua.Core.Services.TabVisibilityMode mode = isGrid
                ? (childHwnd == HotKeys.ActiveChildHwnd
                    ? Skua.Core.Services.TabVisibilityMode.GridActive
                    : Skua.Core.Services.TabVisibilityMode.GridInactive)
                : (isShownTile
                    ? Skua.Core.Services.TabVisibilityMode.DockedActive
                    : Skua.Core.Services.TabVisibilityMode.DockedBackground);

            var ctx = new Skua.Core.Services.TabPresentationContext(
                mode,
                IsStandaloneOrDetached: _viewportShell.IsDetached(childHwnd),
                IsWindowVisible: isWindowVisible,
                IsWindowFocused: IsActive && isWindowVisible,
                ManualHeadless: manual);
            auto = Skua.Core.Services.TabPresentationPolicy.Evaluate(ctx, options).AutoHeadless;
        }
        catch { }
        _sessionCoordinator.SetAutoHeadless(childHwnd, auto);
        return manual || auto;
    }

    private void ToggleAutoHeadless()
    {
        try
        {
            IScriptOption hostOpts = Ioc.Default.GetRequiredService<IScriptOption>();
            bool next = !hostOpts.AutoHeadless;
            hostOpts.AutoHeadless = next;
            hostOpts.Save();
            string val = next ? "True" : "False";
            foreach (TabInfo tab in _tabs.Values)
            {
                if (tab.Process is { HasExited: false } proc)
                    Skua.Core.Services.OptionSharing.Send(proc.Id, new Skua.Core.Services.SharedOptionCommand("set", nameof(IScriptOption.AutoHeadless), val));
            }
            RefreshHeadlessOverlays();
        }
        catch { }
    }

    private void RefreshHeadlessOverlays()
    {
        _viewportShell.RefreshAllHeadless(
            (childHwnd, isGrid) => PredictEffectiveHeadless(childHwnd, isGrid, true),
            _isGridViewEnabled);
        UpdateStatusBar();
    }

    private void PlatformDetachChild(IntPtr childHwnd, int screenX, int screenY, int width, int height)
    {
        if (_viewportShell.TryGetDetached(childHwnd, out DetachedTabWindow? existing) && existing != null)
        {
            existing.Raise();
            return;
        }

        if (!_viewportShell.TryGetViewport(childHwnd, out GameHost? viewport) || viewport == null)
            return;

        Border overlay = _viewportShell.GetOrCreateOverlay(childHwnd);

        TabInfo? info = _tabs.Values.FirstOrDefault(t => t.ChildHwnd == childHwnd);
        int childPid = info?.Process?.Id ?? childHwnd.ToInt32();
        bool showDetachedChar = Skua.Core.Services.StreamerModePolicy.GetEffectiveSetting(
            Ioc.Default.GetService<ISettingsService>(),
            Ioc.Default.GetService<IScriptOption>(),
            "ShowCharNameInDetachedTitle",
            false);
        string title = showDetachedChar && info?.LastCharacterName is { Length: > 0 } lbl
            ? $"{lbl} — BonxieMux"
            : $"BonxieMux V{Skua.Core.Models.ClientFileSources.DisplayVersion}";

        if (viewport.Parent is Panel vpParent)
            vpParent.Children.Remove(viewport);
        else
            _viewportCanvas?.Children.Remove(viewport);

        if (overlay.Parent is Panel ovParent)
            ovParent.Children.Remove(overlay);
        else
            _viewportCanvas?.Children.Remove(overlay);

        Canvas.SetLeft(viewport, 0);
        Canvas.SetTop(viewport, 0);
        viewport.Width = double.NaN;
        viewport.Height = double.NaN;
        viewport.RenderResolutionScale = 1.0;
        viewport.HorizontalAlignment = HorizontalAlignment.Stretch;
        viewport.VerticalAlignment = VerticalAlignment.Stretch;

        Canvas.SetLeft(overlay, 0);
        Canvas.SetTop(overlay, 0);
        overlay.Width = double.NaN;
        overlay.Height = double.NaN;
        overlay.HorizontalAlignment = HorizontalAlignment.Stretch;
        overlay.VerticalAlignment = VerticalAlignment.Stretch;

        Grid viewportContainer = new()
        {
            Children = { viewport, overlay }
        };

        ContentControl viewportHost = new()
        {
            Content = viewportContainer,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };

        Menu detachedMenu = new()
        {
            VerticalAlignment = VerticalAlignment.Center
        };
        detachedMenu.Classes.Add("top-toolbar");
        MenuItem rootMenuItem = new()
        {
            Header = CreateNavIcon(CodiconKind.Menu, UiTokens.UiIconMd, UiTokens.SkuaTextBrush)
        };
        rootMenuItem.Classes.Add("top-nav-item");
        ToolTip.SetTip(rootMenuItem, "Application Menu");
        foreach (var entry in _topMenuEntries)
        {
            MenuItem sub = BuildTopMenuItemFromSpec(entry.Spec, childPid);
            sub.Classes.Remove("top-nav-item");
            rootMenuItem.Items.Add(sub);
        }
        detachedMenu.Items.Add(rootMenuItem);

        QuickBarControls detachedQuickBar = new();

        static Panel WrapTitleQuickToggle(ToggleButton toggle, Popup popup)
        {
            toggle.Classes.Remove("activity-item");
            toggle.Classes.Add("titlebar");
            UiTokens.Bind(toggle, Layoutable.WidthProperty, UiTokens.UiSmallControlHeight);
            UiTokens.Bind(toggle, Layoutable.HeightProperty, UiTokens.UiSmallControlHeight);
            UiTokens.Bind(toggle, TemplatedControl.CornerRadiusProperty, UiTokens.UiRadiusControl);
            Panel host = new() { Children = { toggle, popup } };
            UiTokens.Bind(host, Layoutable.WidthProperty, UiTokens.UiSmallControlHeight);
            UiTokens.Bind(host, Layoutable.HeightProperty, UiTokens.UiSmallControlHeight);
            return host;
        }

        var (autoToggle, autoPopup) = BuildAutoControls(detachedQuickBar, PlacementMode.BottomEdgeAlignedRight, childPid);
        Panel autoHost = WrapTitleQuickToggle(autoToggle, autoPopup);

        var (jumpToggle, jumpPopup) = BuildJumpControls(detachedQuickBar, PlacementMode.BottomEdgeAlignedRight, childPid);
        Panel jumpHost = WrapTitleQuickToggle(jumpToggle, jumpPopup);

        Button botWinBtn = CreateDetachedTitleButton(CodiconKind.Extensions, "Show All Bot Windows & Tools", () =>
            TabIpc.SendCommand(childPid, "BOT_WINDOW"));

        StackPanel rightButtons = new()
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { autoHost, jumpHost, botWinBtn }
        };
        UiTokens.Bind(rightButtons, StackPanel.SpacingProperty, UiTokens.UiGap2xs);

        var titleBar = new Skua.Shared.Avalonia.Controls.Shell.WindowTitleBar
        {
            TitleText = title,
            CanDock = true,
            LeftContent = detachedMenu,
            RightContent = rightButtons
        };
        titleBar.DockClicked += (_, _) => DockChildInstance(childPid);

        Grid layout = new() { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(titleBar, 0);
        Grid.SetRow(viewportHost, 1);
        layout.Children.Add(titleBar);
        layout.Children.Add(viewportHost);

        Border frame = new() { Child = layout };
        frame.Classes.Add("window-frame");

        Window detachedWindow = new()
        {
            Title = title,
            Width = Math.Max(640, width),
            Height = Math.Max(420, height),
            MinWidth = 640,
            MinHeight = 420,
            Position = new PixelPoint(screenX, screenY),
            WindowStartupLocation = WindowStartupLocation.Manual,
            CanResize = true,
            Icon = Skua.Shared.Avalonia.Controls.Shell.WindowTitleBar.DefaultWindowIcon,
            Content = frame
        };
        Skua.Shared.Avalonia.Services.ShellWindowHelper.ConfigureFramelessWindow(detachedWindow);

        DetachedTabWindow det = new()
        {
            ChildHwnd = childHwnd,
            ChildPid = childPid,
            Window = detachedWindow,
            Layout = layout,
            TitleBar = titleBar,
            ViewportHost = viewportHost,
            ViewportContainer = viewportContainer,
            Viewport = viewport,
            HeadlessOverlay = overlay,
            QuickBar = detachedQuickBar,
            StretchGame = _stretchGame
        };

        HostStatusBarControl statusBar = CreateDetachedStatusBar(det);
        Grid.SetRow(statusBar, 2);
        layout.Children.Add(statusBar);
        _viewportShell.SetDetached(childHwnd, det);

        viewportHost.SizeChanged += (_, _) => det.ApplyViewportSizing();
        det.ApplyViewportSizing();

        detachedWindow.Activated += (_, _) =>
        {
            HotKeys.ActiveChildHwnd = childHwnd;
            PostChildMessage(childHwnd, (uint)SkuaIpcMessages.Focus, new IntPtr(1), IntPtr.Zero);
            RefreshHeadlessOverlays();
        };
        detachedWindow.Deactivated += (_, _) =>
        {
            if (detachedQuickBar.AutoToggle != null) detachedQuickBar.AutoToggle.IsChecked = false;
            if (detachedQuickBar.JumpToggle != null) detachedQuickBar.JumpToggle.IsChecked = false;
            PostChildMessage(childHwnd, (uint)SkuaIpcMessages.Focus, IntPtr.Zero, IntPtr.Zero);
            RefreshHeadlessOverlays();
        };
        detachedWindow.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (GameInputForwarder.TryDismissPopupOnEscape(e, detachedQuickBar.AutoToggle, detachedQuickBar.JumpToggle))
                return;

            if (e.Key == Key.Escape)
            {
                if (det.GameOnly)
                {
                    det.ToggleGameOnly();
                    e.Handled = true;
                    return;
                }
                if (detachedWindow.WindowState == WindowState.FullScreen)
                {
                    det.ToggleFullScreen();
                    e.Handled = true;
                    return;
                }
            }
            if (GameInputForwarder.IsTextBoxFocused(detachedWindow.FocusManager))
                return;

            if (e.Key == Key.F11)
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                    det.ToggleGameOnly();
                else
                    det.ToggleFullScreen();
                e.Handled = true;
                return;
            }

            HotKeys.ActiveChildHwnd = childHwnd;
            GameInputForwarder.ForwardKeyEvent(true, e);
        }, RoutingStrategies.Tunnel);
        detachedWindow.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (GameInputForwarder.IsTextBoxFocused(detachedWindow.FocusManager))
                return;
            HotKeys.ActiveChildHwnd = childHwnd;
            GameInputForwarder.ForwardKeyEvent(false, e);
        }, RoutingStrategies.Tunnel);

        detachedWindow.Closing += (_, e) =>
        {
            if (_viewportShell.IsDetached(childHwnd))
            {
                e.Cancel = true;
                DockChildInstance(childPid);
            }
        };

        detachedWindow.Show();
        detachedWindow.Activate();
        HotKeys.ActiveChildHwnd = childHwnd;

        bool isHeadless = PredictEffectiveHeadless(childHwnd, false, isShownTile: true);
        viewport.IsVisible = !isHeadless;
        overlay.IsVisible = isHeadless;
        viewport.SetHostedVisible(true);
        UpdateStatusBar();
        Dispatcher.UIThread.Post(() =>
        {
            if (!isHeadless)
                viewport.ForceRefreshFrame();
        }, DispatcherPriority.Render);
    }

    private static Button CreateDetachedTitleButton(CodiconKind kind, string tooltip, Action onClick)
    {
        Button btn = new()
        {
            Padding = new Thickness(0),
            Content = CreateNavIcon(kind, UiTokens.UiIconSm, UiTokens.SkuaMutedTextBrush)
        };
        btn.Classes.Add("titlebar");
        UiTokens.Bind(btn, Layoutable.WidthProperty, UiTokens.UiSmallControlHeight);
        UiTokens.Bind(btn, Layoutable.HeightProperty, UiTokens.UiSmallControlHeight);
        UiTokens.Bind(btn, TemplatedControl.CornerRadiusProperty, UiTokens.UiRadiusControl);
        ToolTip.SetTip(btn, tooltip);
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void PlatformReattachChild(IntPtr childHwnd) =>
        _viewportShell.ReattachChild(childHwnd, _viewportCanvas, () =>
        {
            _lastActiveHwnd = IntPtr.Zero;
            DoReposition();
        });

    private void PlatformRaiseChild(IntPtr childHwnd) =>
        _viewportShell.RaiseChild(childHwnd);

    private void PlatformMoveResizeChild(IntPtr childHwnd, int x, int y, int width, int height, bool focus = false)
    {
        if (_viewportShell.IsDetached(childHwnd))
            return;

        EnsureHostLayout();
        if (!_viewportShell.TryGetViewport(childHwnd, out GameHost? viewport) || viewport == null)
        {
            PlatformReparentChild(childHwnd);
            if (!_viewportShell.TryGetViewport(childHwnd, out viewport) || viewport == null)
                return;
        }

        double topNavH = 0.0;
        Point? hostPos = HostContainer.TranslatePoint(new Point(0, 0), this);
        double hostX = hostPos?.X ?? 0.0;
        double hostY = Math.Max(hostPos?.Y ?? 0.0, 0.0);

        double containerW = HostContainer.Bounds.Width > 1 ? HostContainer.Bounds.Width : Math.Max(width, 1);
        double containerH = HostContainer.Bounds.Height > 1 ? HostContainer.Bounds.Height : Math.Max(height, 1);
        double canvasW = Math.Max(containerW, 1.0);
        double canvasH = Math.Max(containerH - topNavH, 1.0);

        double left;
        double top;
        double targetW;
        double targetH;

        bool stretch = (_stretchGame || _gameOnly) && !_isGridViewEnabled;

        if (_isGridViewEnabled)
        {
            left = Math.Max(0.0, x - hostX);
            top = Math.Max(0.0, y - hostY);
            targetW = Math.Max(1.0, Math.Min(width, canvasW - left));
            targetH = Math.Max(1.0, Math.Min(height, canvasH - top));
        }
        else if (stretch)
        {
            left = 0.0;
            top = 0.0;
            targetW = canvasW;
            targetH = canvasH;
        }
        else
        {
            (left, top, targetW, targetH) = Skua.App.Avalonia.Services.Host.ViewportSizingCalculator.ComputeFitRect(canvasW, canvasH);
        }

        if (!_isGridViewEnabled)
            _viewportShell.HideOtherChildren(childHwnd);

        bool isHeadless = PredictEffectiveHeadless(childHwnd, _isGridViewEnabled, true);

        Canvas.SetLeft(viewport, left);
        Canvas.SetTop(viewport, top);
        viewport.StretchToFill = stretch;
        viewport.RenderResolutionScale = 1.0;
        viewport.Width = targetW;
        viewport.Height = targetH;
        viewport.IsVisible = !isHeadless;

        if (_viewportShell.TryGetOverlay(childHwnd, out Border? overlay) && overlay != null)
        {
            Canvas.SetLeft(overlay, left);
            Canvas.SetTop(overlay, top);
            overlay.Width = targetW;
            overlay.Height = targetH;
            overlay.IsVisible = isHeadless;
        }

        if (focus && !isHeadless)
            viewport.SetActiveInstance();
        if (!isHeadless)
            viewport.RefreshLayout();
    }

    private void PlatformHideChild(IntPtr childHwnd)
    {
        if (_viewportShell.IsDetached(childHwnd))
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => PlatformHideChild(childHwnd));
            return;
        }

        _viewportShell.HideChild(childHwnd);
    }

    private void PlatformUnmapChild(IntPtr childHwnd)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => PlatformUnmapChild(childHwnd));
            return;
        }

        _viewportShell.UnmapChild(childHwnd, _viewportCanvas);
        _sessionCoordinator.RemoveChildState(childHwnd);
    }

    private void PlatformClearAllViewports()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(PlatformClearAllViewports);
            return;
        }

        if (LoadingIndicator != null)
            LoadingIndicator.IsVisible = false;
        if (DetachedPlaceholder != null)
            DetachedPlaceholder.IsVisible = false;

        _viewportShell.ClearAll(_viewportCanvas);
        _sessionCoordinator.ClearAllChildStates();
        HotKeys.ActiveChildHwnd = IntPtr.Zero;
    }

    private static void CleanUpChildResources(int pid) =>
        Skua.App.Avalonia.Services.Host.HostSessionCoordinator.CleanUpChildResources(pid);

    private static void SweepStaleProcessFiles() =>
        Skua.App.Avalonia.Services.Host.HostSessionCoordinator.SweepStaleProcessFiles();
    #endregion
}
