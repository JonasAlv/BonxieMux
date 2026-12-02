using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Skua.App.Avalonia.Services;
using Skua.App.Avalonia.Services.Host;
using Skua.Backend.Flash;
using Skua.Backend.Ipc;
using Skua.App.Avalonia.ViewModels;
using Skua.App.Avalonia.ViewModels.MainMenu;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Skua.Core.Interfaces.ViewModels;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;
using Skua.Core.AppStartup;

namespace Skua.App.Avalonia.Views;

public partial class MainWindow : Window
{
    private static readonly TimeSpan MetricRefreshInterval = TimeSpan.FromSeconds(1);

    private readonly IFlashUtil _flash;
    private readonly IScriptOption _options;
    private readonly SkuaStartupHandler _startup;
    private readonly MainMenuViewModel _mainMenuVm;
    private readonly MainViewModel _mainViewModel;
    private MenuItem? _pluginsMenuItem;
    private readonly CancellationTokenSource _ipcCancelCts = new();
    private readonly ChildTabSyncService _tabSyncService;
    private bool _isFlashLoaded;
    private bool _isTitleBarPermanentlyHidden = false;
    private bool _openedInitialized;

    public void HideTitleBar()
    {
        _isTitleBarPermanentlyHidden = true;
        var titleBar = this.FindControl<global::Avalonia.Controls.Control>("TitleBar");
        if (titleBar != null)
        {
            titleBar.IsVisible = false;
        }
        
        this.ExtendClientAreaToDecorationsHint = false;
    }

    public MainWindow()
    {
        InitializeComponent();
        Skua.Shared.Avalonia.Services.WindowResizeHelper.Attach(this);
        _mainViewModel = Ioc.Default.GetRequiredService<MainViewModel>();
        _mainMenuVm = Ioc.Default.GetRequiredService<MainMenuViewModel>();
        _flash = Ioc.Default.GetRequiredService<IFlashUtil>();
        _options = Ioc.Default.GetRequiredService<IScriptOption>();
        _startup = Ioc.Default.GetRequiredService<SkuaStartupHandler>();
        _tabSyncService = new ChildTabSyncService(
            Ioc.Default.GetRequiredService<IScriptInterface>(),
            Ioc.Default.GetRequiredService<IScriptMap>(),
            Ioc.Default.GetRequiredService<IScriptPlayer>(),
            _options,
            Ioc.Default.GetRequiredService<IScriptManager>(),
            SendScriptStateToHost,
            action => Dispatcher.UIThread.Post(action));
        
        DataContext = _mainViewModel;
        Skua.Shared.Avalonia.Controls.Shell.WindowTitleBar.SetArtworkPath(Ioc.Default.GetRequiredService<ISettingsService>().GetShared().TitleBarArtworkPath);
        MainMenuBar.DataContext = _mainMenuVm;
        var titleBar = this.FindControl<global::Avalonia.Controls.Control>("TitleBar");
        if (titleBar is Skua.Shared.Avalonia.Controls.Shell.WindowTitleBar wtb)
        {
            wtb.DockClicked += (s, e) => RequestDockToHost();
        }
        ConfigureMainMenu();
        RegisterLifecycleHandlers();
    }

    public static void RequestDockToHost()
    {
        HostChildBus.SendToHost(App.HostPipeName, new DockRequestMessage(Environment.ProcessId));
    }

    private bool _gameOnly;
    private bool _gameOnlySetFullScreen;

    public void ToggleDetachedGameOnly()
    {
        if (_gameOnly)
        {
            ApplyGameOnly(false);
            if (_gameOnlySetFullScreen && WindowState == WindowState.FullScreen)
                WindowState = WindowState.Normal;
            _gameOnlySetFullScreen = false;
            return;
        }

        _gameOnlySetFullScreen = WindowState != WindowState.FullScreen;
        if (_gameOnlySetFullScreen)
            WindowState = WindowState.FullScreen;
        ApplyGameOnly(true);
    }

    public void ApplyGameOnly(bool on)
    {
        _gameOnly = on;
        var topNav = this.FindControl<global::Avalonia.Controls.Control>("TopNavBorder");
        if (topNav != null)
            topNav.IsVisible = !on;
        var titleBar = this.FindControl<global::Avalonia.Controls.Control>("TitleBar");
        if (titleBar != null && !_isTitleBarPermanentlyHidden)
            titleBar.IsVisible = !on;
    }

    private void ConfigureMainMenu()
    {
        BuildMainMenu();
        _mainMenuVm.MainMenuItems.CollectionChanged += MainMenuItemsChanged;
        if (_mainMenuVm.Plugins is INotifyCollectionChanged notifyPlugins)
        {
            notifyPlugins.CollectionChanged += (s, e) => Dispatcher.UIThread.Post(BuildMainMenu);
        }
    }

    private void MainMenuItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(BuildMainMenu);
    }

    private void BuildMainMenu()
    {
        MainMenuControl.Items.Clear();
        foreach (MainMenuItemViewModel item in _mainMenuVm.MainMenuItems)
            MainMenuControl.Items.Add(CreateMainMenuItem(item, isTopLevel: true));
    }

    private global::Avalonia.Controls.MenuItem CreateMainMenuItem(IMainMenuItemViewModel viewModel, bool isTopLevel = false)
    {
        global::Avalonia.Controls.MenuItem menuItem = new()
        {
            Command = viewModel.Command
        };

        if (isTopLevel)
        {
            menuItem.Classes.Add("top-nav-item");
            menuItem.Header = viewModel.Header;
        }
        else
        {
            menuItem.Header = viewModel.Header;
        }

        if (viewModel.Header == "Plugins")
            _pluginsMenuItem = menuItem;

        if (viewModel is MainMenuItemViewModel item && item.SubItems != null && item.SubItems.Any())
        {
            foreach (IMainMenuItemViewModel subItem in item.SubItems)
                menuItem.Items.Add(CreateMainMenuItem(subItem, isTopLevel: false));
        }
        else if (viewModel.SubItems != null && viewModel.SubItems.Any())
        {
            foreach (IMainMenuItemViewModel subItem in viewModel.SubItems)
                menuItem.Items.Add(CreateMainMenuItem(subItem, isTopLevel: false));
        }

        return menuItem;
    }

    private void RegisterLifecycleHandlers()
    {
        Opened += MainWindow_Opened;
        Closing += (s, e) => App.DisposeTrayIcon();
        Closed += MainWindow_Closed;

        Deactivated += (s, e) =>
        {
            CloseDropdowns();
            if (string.IsNullOrEmpty(App.HostPipeName) || HotKeys.IsDetachedMode)
            {
                _isWindowFocused = false;
                ReleaseAllPressedKeys();
                EvaluateAutoHeadless();
                Dispatcher.UIThread.Post(UpdateQualityFocusState);
            }
        };
        Activated += (s, e) =>
        {
            if (string.IsNullOrEmpty(App.HostPipeName) || HotKeys.IsDetachedMode)
            {
                _isWindowFocused = true;
                ReleaseAllPressedKeys();
                EvaluateAutoHeadless();
                Dispatcher.UIThread.Post(UpdateQualityFocusState);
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
                Dispatcher.UIThread.Post(UpdateQualityFocusState);
            }
        };

        if (_options is INotifyPropertyChanged notifyOptions)
        {
            notifyOptions.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName is nameof(IScriptOption.AutoHeadless)
                    or nameof(IScriptOption.AutoHeadlessExcludeFocused)
                    or nameof(IScriptOption.AutoHeadlessExcludeGridView)
                    or nameof(IScriptOption.AutoMute)
                    or nameof(IScriptOption.AutoMuteExcludeFocused)
                    or nameof(IScriptOption.AutoMuteExcludeGridView))
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        EvaluateAutoHeadless();
                        UpdateQualityFocusState();
                    });
                }
                else if (e.PropertyName is nameof(IScriptOption.HeadlessMode) or Skua.Core.Scripts.ScriptOption.AutoHeadlessActiveChanged)
                {
                    if (Dispatcher.UIThread.CheckAccess())
                        UpdateHeadlessHostVisibility();
                    else
                        Dispatcher.UIThread.Post(UpdateHeadlessHostVisibility);
                }

                if (!string.IsNullOrEmpty(App.HostPipeName) && Skua.Core.Scripts.ScriptOption.IsGlobalSyncedOption(e.PropertyName))
                {
                    try
                    {
                        var prop = _options.GetType().GetProperty(e.PropertyName!);
                        if (prop is not null)
                        {
                            string valStr = Convert.ToString(prop.GetValue(_options), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                            HostChildBus.SendToHost(App.HostPipeName, new GlobalOptionMessage(e.PropertyName!, valStr));
                        }
                    }
                    catch { }
                }
            };
        }

        if (Ioc.Default.GetService<IScriptManager>() is INotifyPropertyChanged notifyScriptManager)
        {
            notifyScriptManager.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(IScriptManager.LoadedScript)
                    or nameof(IScriptManager.ScriptRunning)
                    or nameof(IScriptManager.ScriptPaused))
                {
                    SendScriptStateToHost();
                }
            };
        }
    }

    private void UpdateHeadlessHostVisibility()
    {
        bool isHeadless = _options.IsHeadlessNow();
        if (HeadlessOverlay != null) HeadlessOverlay.IsVisible = isHeadless;
        if (FlashHost != null)
        {
            bool shouldShowFlash = !isHeadless && _isFlashLoaded;
            bool wasVisible = FlashHost.IsVisible;
            FlashHost.IsVisible = shouldShowFlash;
            if (!wasVisible && shouldShowFlash)
            {
                TopNavBorder?.InvalidateMeasure();
                TopNavBorder?.InvalidateVisual();
                _options.EnforceRenderState(flushGamePref: false);
            }
        }
        SyncHostedVisibility();
        SendHeadlessStateToHost();
    }

    private void MainWindow_Opened(object? sender, EventArgs e)
    {
        if (_openedInitialized)
            return;
        _openedInitialized = true;

        _startup.Execute();
        HotKeys.OpenCommandPaletteRequested = () => Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (Skua.Shared.Avalonia.Controls.Shell.QuickPickWindow.DismissActive())
                    return;
                new CommandPaletteWindow(_mainMenuVm.MainMenuItems, _mainMenuVm.Plugins).ShowModeless(IsVisible ? this : null);
            }
            catch { }
        });
        HotKeys.ToggleDetachedGameFullScreenRequested = () => Dispatcher.UIThread.Post(ToggleDetachedGameOnly);
        if (HotKeys.IsHostProcess)
        {
            HotKeys.ToggleFullscreenRequested = () => Dispatcher.UIThread.Post(() =>
            {
                if (_gameOnly)
                {
                    _gameOnlySetFullScreen = false;
                    ApplyGameOnly(false);
                }
                WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
            });
            HotKeys.ToggleGameFullScreenRequested = () => Dispatcher.UIThread.Post(() =>
            {
                if (!_gameOnly)
                {
                    _gameOnlySetFullScreen = WindowState != WindowState.FullScreen;
                    if (_gameOnlySetFullScreen)
                        WindowState = WindowState.FullScreen;
                    ApplyGameOnly(true);
                }
                else
                {
                    ApplyGameOnly(false);
                    if (_gameOnlySetFullScreen && WindowState == WindowState.FullScreen)
                        WindowState = WindowState.Normal;
                    _gameOnlySetFullScreen = false;
                }
            });
        }
        _flash.FlashCall += OnFlashCall;

        try
        {
            var themeService = Ioc.Default.GetService<IThemeService>();
            bool isDark = themeService?.IsDarkTheme ?? true;
            Skua.Shared.Avalonia.Services.ThemeResourceApplicator.ApplyTitleBarTheme(this, isDark);
        }
        catch { }

        Focusable = true;
        InitializeInput();

        if (FlashHost != null)
        {
            bool isHeadless = _options.IsHeadlessNow();
            FlashHost.IsVisible = !isHeadless;
            Dispatcher.UIThread.RunJobs();
            if (!isHeadless)
                FlashHost.Focus();
        }
        if (_flash is FlashUtil player)
        {
            FlashHost?.AttachFlash(player);
            if (!player.IsPlayerRunning)
                _flash.InitializeFlash();
        }
        else
        {
            _flash.InitializeFlash();
        }
        TabIpc.StartListener(
            Environment.ProcessId,
            ForwardFlashInputJson,
            HandleHostCommand,
            (msg, wp, lp) => HandleIpcMessage(msg, wp, lp),
            action => Dispatcher.UIThread.Post(action),
            _ipcCancelCts.Token,
            HandleBusMessage);

        _tabSyncService.Start();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        App.DisposeTrayIcon();
        _ipcCancelCts.Cancel();
        _ipcCancelCts.Dispose();
        _tabSyncService.Dispose();
        Skua.App.Avalonia.Controls.GameHost.GameClicked -= OnGameClicked;
        FlashHost?.DisposeResources();

        _flash.FlashCall -= OnFlashCall;
        _startup.Dispose();
        _flash.Dispose();
        StrongReferenceMessenger.Default.UnregisterAll(this);
        WeakReferenceMessenger.Default.UnregisterAll(this);
    }
}
