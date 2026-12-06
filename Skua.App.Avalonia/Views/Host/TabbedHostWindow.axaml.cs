using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Shared.Avalonia.Controls.Icons;
using Skua.App.Avalonia.Services;
using Skua.App.Avalonia.Services.Host;
using Skua.Backend.Army;
using Skua.Backend.Ipc;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Core.AppStartup;
using Skua.Shared.Avalonia.Theming;
using Skua.Shared.Avalonia.ViewModels;
using Skua.Shared.Avalonia.ViewModels.ScriptRepo;
using Skua.Shared.Avalonia.ViewModels.Dialogs;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.Views;

public partial class TabbedHostWindow : Window
{
    private readonly SleepInhibitorService _sleepInhibitor = new();

    private IntPtr SendChildMessage(TabInfo info, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == (uint)SkuaIpcMessages.CheckLogin)
        {
            int pid = info.Process?.Id ?? 0;
            if (pid != 0)
            {
                string file = Path.Combine(ClientFileSources.TabsDIR, $"{pid}.txt");
                if (File.Exists(file) && !string.IsNullOrWhiteSpace(File.ReadAllText(file)))
                    return new IntPtr(1);
            }
        }
        return IntPtr.Zero;
    }

    #region Tab State
    private class TabInfo
    {
        public Process? Process { get; set; }
        public int Pid { get; set; }
        public volatile bool IsClosed;
        public IntPtr ChildHwnd { get; set; } = IntPtr.Zero;
        public bool IsThrottled { get; set; } = false;
        public Skua.Core.Services.TabVisibilityMode? LastVisibility { get; set; }
        public bool IsCustomNamed { get; set; } = false;
        public int ClientNumber { get; set; } = 1;
        public string LastCharacterName { get; set; } = string.Empty;
        public bool IsLoaded { get; set; } = false;
        public bool IsDetached { get; set; } = false;
        public bool WasDetachedBeforeGrid { get; set; } = false;
        public int DetachedScreenX { get; set; } = 0;
        public int DetachedScreenY { get; set; } = 0;
        public Codicon? DetachedIcon { get; set; }
        public TabItem? TabItem { get; set; }
        public string AccountOrderKey { get; set; } = "";
        public StackPanel? HeaderPanel { get; set; }
        public TextBlock? TitleBlock { get; set; }
        public Border? FocusDot { get; set; }
        public Border? ScriptDot { get; set; }
    }

    private readonly string[] _initialArgs;
    private bool _initialInstanceStarted = false;
    private readonly Dictionary<TabItem, TabInfo> _tabs = new();
    private bool _needsReposition = false;
    private bool _repositionScheduled = false;
    private bool _isRepositioning = false;
    private bool _isTogglingGridView = false;
    private DateTime _lastGridViewToggleTime = DateTime.MinValue;
    private readonly TimeSpan _gridViewToggleCooldown = TimeSpan.FromMilliseconds(300);
    private bool _isClosing = false;
    private bool _isGridViewEnabled = false;
    private TabItem? _lastSelectedTab;
    private IntPtr _hostHwnd = IntPtr.Zero;
    private int _lastX = -99999, _lastY = -99999, _lastW = -99999, _lastH = -99999;
    private IntPtr _lastActiveHwnd = IntPtr.Zero;
    private bool _lastGridViewState = false;
    private int _lastTabCount = 0;
    private int _childOffsetX = 0;
    private int _childOffsetY = 0;
    private int _childWidth = 0;
    private int _childHeight = 0;
    private bool _isDraggingWindow = false;

    private struct GridTile
    {
        public IntPtr Hwnd;
        public int OffsetX;
        public int OffsetY;
        public int Width;
        public int Height;
    }
    private readonly List<GridTile> _gridTiles = new();

    private readonly Skua.App.Avalonia.Services.Host.HostSessionCoordinator _sessionCoordinator = new();

    private void EnqueueSpawn(Action spawnAction) =>
        _sessionCoordinator.EnqueueSpawn(spawnAction, () => _isClosing);

    private void ProcessNextSpawn() =>
        _sessionCoordinator.CompleteCurrentSpawn(() => _isClosing);
    #endregion

    public TabbedHostWindow() : this(Array.Empty<string>()) { }

    internal static string AccountKey(string[] args) =>
        Skua.App.Avalonia.Services.Host.HostSessionCoordinator.AccountKey(args);

    private void RecordClientLocation(int pid, ArmyClientLocation location)
        => _armyJumpStore.RecordClientLocation(pid, location);

    public TabbedHostWindow(string rawInitialArgs) : this(ParseRawCommandLine(rawInitialArgs)) { }

    public TabbedHostWindow(string[]? initialArgs)
    {
        _initialArgs = initialArgs ?? Array.Empty<string>();
        InitializeComponent();
        Skua.Shared.Avalonia.Services.WindowPlacementHelper.CenterOnActiveScreen(this);
        Skua.Shared.Avalonia.Services.WindowResizeHelper.Attach(this);
        Title = $"BonxieMux V{Skua.Core.Models.ClientFileSources.DisplayVersion}";
        _armyJumpStore.Load();
        MainTitleBar.TitleText = Title;
        Skua.Core.AppStartup.HotKeys.OpenQuickLaunchRequested = OpenQuickLaunchFromHotkey;

        try
        {
            IThemeService? themeService = Ioc.Default.GetService<IThemeService>();
            Skua.Shared.Avalonia.Controls.Shell.WindowTitleBar.SetArtworkPath(
                Ioc.Default.GetRequiredService<ISettingsService>().GetShared().TitleBarArtworkPath);

            Skua.Shared.Avalonia.Services.ThemeResourceApplicator.ApplyTitleBarTheme(this, themeService?.IsDarkTheme);
        }
        catch { }

        var options = Ioc.Default.GetRequiredService<IScriptOption>();
        _subscribedOptions = options;
        MiscOptionsMenu.DataContext = options;
        options.PropertyChanged += Options_PropertyChanged;

        Opened += TabbedHostWindow_Opened;
        PositionChanged += (s, e) => OnWindowPositionChanged(e.Point);
        SizeChanged += (s, e) => { ScheduleReposition(); UpdateTabScrollButtons(); };
        ScalingChanged += (s, e) => Dispatcher.UIThread.Post(RepositionWithFreshCache, DispatcherPriority.Loaded);
        
        PropertyChanged += (s, e) =>
        {
            if (e.Property != WindowStateProperty && e.Property != IsVisibleProperty)
                return;

            if ((e.Property == WindowStateProperty && WindowState == WindowState.Minimized) ||
                (e.Property == IsVisibleProperty && !IsVisible))
                CloseHostDropdowns();

            if (WindowState != WindowState.Minimized && IsVisible)
            {
                _lastX = int.MinValue;
                _lastY = int.MinValue;
                _lastW = int.MinValue;
                _lastH = int.MinValue;
                _lastActiveHwnd = IntPtr.Zero;
                foreach (var info in _tabs.Values)
                    info.LastVisibility = null;
            }

            ScheduleReposition();
        };
        Activated += (s, e) =>
        {
            Controls.GameHost.ForwardClearKeys();
            _lastActiveHwnd = IntPtr.Zero;
            _lastGridViewState = false;
            ScheduleReposition();
            UpdateTabScrollButtons();
            RefreshHeadlessOverlays();
            if (_isGridViewEnabled)
            {
                foreach (var info in _tabs.Values)
                    if (!info.IsDetached && info.ChildHwnd != IntPtr.Zero)
                        PostChildMessage(info.ChildHwnd, (uint)SkuaIpcMessages.Focus, new IntPtr(1), IntPtr.Zero);
            }
            else if (HotKeys.ActiveChildHwnd != IntPtr.Zero)
            {
                PostChildMessage(HotKeys.ActiveChildHwnd, (uint)SkuaIpcMessages.Focus, new IntPtr(1), IntPtr.Zero);
            }
        };
        StartGridFocusTracking();
        Deactivated += (s, e) =>
        {
            Controls.GameHost.ForwardClearKeys();
            CloseHostDropdowns();
            RefreshHeadlessOverlays();
            foreach (var info in _tabs.Values)
            {
                if (!info.IsDetached && info.ChildHwnd != IntPtr.Zero)
                    PostChildMessage(info.ChildHwnd, (uint)SkuaIpcMessages.Focus, IntPtr.Zero, IntPtr.Zero);
            }
        };
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;

        StrongReferenceMessenger.Default.Register<TabbedHostWindow, LoadScriptMessage, int>(this, (int)MessageChannels.ScriptStatus, (r, m) => r.BroadcastScriptAction(m.Path));
        StrongReferenceMessenger.Default.Register<TabbedHostWindow, ScriptSchedulerViewModel.ArmySchedulerMessage>(this, (r, m) => r.OnArmySchedulerStart(m));
        StrongReferenceMessenger.Default.Register<TabbedHostWindow, ScriptSchedulerViewModel.ArmySchedulerStopMessage>(this, (r, m) => r.OnArmySchedulerStop(m));
        StrongReferenceMessenger.Default.Register<TabbedHostWindow, Skua.App.Avalonia.AppStartup.AppSettingChangedMessage>(this, (r, m) =>
        {
            if (m.Key == "ShowCharNameOnTabs")
                Dispatcher.UIThread.Post(r.RefreshAllTabTitles);
            else if (m.Key == "ShowCharNameInDetachedTitle" && m.Value is bool b)
            {
                var optMsg = new SetHostOptionMessage(HostOptionKind.ShowCharNameInDetachedTitle, b);
                foreach (var info in r._tabs.Values)
                    if (info.ChildHwnd != IntPtr.Zero)
                        r.PostChildBusMessage(info.ChildHwnd, optMsg);
            }
            else if (m.Key == "PreventSystemSleep" && m.Value is bool preventSleep)
            {
                r._sleepInhibitor.SetEnabled(preventSleep);
            }
        });

        StartPipeServer();

        TabScrollViewer.PointerWheelChanged += (s, e) =>
        {
            if (e.Delta.Y != 0)
            {
                var newOffset = TabScrollViewer.Offset.X - (e.Delta.Y * 80);
                TabScrollViewer.Offset = new Vector(Math.Max(0, newOffset), 0);
                UpdateTabScrollButtons();
                e.Handled = true;
            }
        };

        TabScrollViewer.PropertyChanged += (s, e) =>
        {
            if (e.Property == ScrollViewer.OffsetProperty ||
                e.Property == ScrollViewer.ExtentProperty ||
                e.Property == ScrollViewer.ViewportProperty)
            {
                UpdateTabScrollButtons();
            }
        };

        _titleSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _titleSyncTimer.Tick += (_, _) => SyncTabTitles();
        _titleSyncTimer.Start();

        _gridLayout = Skua.App.Avalonia.Services.Host.ViewportSizingCalculator.NormalizeGridLayout(Ioc.Default.GetService<ISettingsService>()?.Get("BonxieMuxGridLayout", "auto"));
        LoadGameSizeSetting(Ioc.Default.GetService<ISettingsService>()?.Get("BonxieMuxGameSize", "stretch"));
        _sleepInhibitor.SetEnabled(Ioc.Default.GetService<ISettingsService>()?.Get("PreventSystemSleep", true) ?? true);
        WireHostStatusBar();
        UpdateStatusBar();
        GridViewBorder.PointerEntered += GridViewBorder_PointerEntered;
        GridViewBorder.PointerExited += GridViewBorder_PointerExited;
        GlobeBorder.PointerEntered += GlobeBorder_PointerEntered;
        GlobeBorder.PointerExited += GlobeBorder_PointerExited;
        _tabDragController = new TabDragReorderController(
            this,
            InstancesTabControl,
            GetTabTitle,
            (tab, pos) => DetachTab(tab, pos),
            action =>
            {
                _ignoreSelectionChange = true;
                try { action(); }
                finally { _ignoreSelectionChange = false; }
            });

        AddHandler(InputElement.KeyDownEvent, (s, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (_gameOnly)
                {
                    ToggleGameOnly();
                    e.Handled = true;
                }
                else if (WindowState == WindowState.FullScreen)
                {
                    ToggleFullScreen();
                    e.Handled = true;
                }
            }
        }, RoutingStrategies.Tunnel);
    }

    private readonly TabDragReorderController _tabDragController;

    private int _syncTabTitlesInFlight;
    private readonly Dictionary<int, DateTime> _lastTitleWriteUtc = new();
    private readonly Dictionary<int, DateTime> _lastLocationWriteUtc = new();

    private void SyncTabTitles()
    {
        if (_isClosing || _tabs.Count == 0) return;
        if (Interlocked.CompareExchange(ref _syncTabTitlesInFlight, 1, 0) != 0) return;

        var entries = _tabs.Select(kvp => (Tab: kvp.Key, Pid: kvp.Value?.Process?.Id ?? 0)).ToList();
        var knownScriptPids = _statusBarCoordinator.GetKnownScriptPids();
        
        Task.Run(() =>
        {
            try
            {
                IReadOnlyDictionary<string, string>? refreshedFollows = TryReadFollowMapBackground();
                string dir = ClientFileSources.TabsDIR;
                if (!Directory.Exists(dir)) return;

                var updates = new List<(TabItem Tab, string Username)>();
                var locations = new List<(int Pid, ArmyClientLocation Location)>();
                var scripts = new List<(int Pid, string ScriptName, bool Running)>();
                bool dogEnabled = false;
                IReadOnlyList<Skua.Core.Scripts.ScriptOption.RescueAccountInfo> dogAccounts = Array.Empty<Skua.Core.Scripts.ScriptOption.RescueAccountInfo>();

                try
                {
                    if (Ioc.Default.GetService<IScriptOption>() is Skua.Core.Scripts.ScriptOption dogOpts)
                    {
                        dogEnabled = dogOpts.RescueAllies;
                        dogAccounts = dogOpts.RescueAccounts();
                    }
                }
                catch { }

                foreach (var (tab, pid) in entries)
                {
                    if (pid == 0) continue;
                    try
                    {
                        string file = Path.Combine(dir, $"{pid}.txt");
                        if (File.Exists(file))
                        {
                            DateTime mtime = File.GetLastWriteTimeUtc(file);
                            if (!_lastTitleWriteUtc.TryGetValue(pid, out DateTime prevMtime) || prevMtime != mtime)
                            {
                                _lastTitleWriteUtc[pid] = mtime;
                                string username = File.ReadAllText(file).Trim();
                                if (!string.IsNullOrWhiteSpace(username))
                                    updates.Add((tab, username));
                            }
                        }

                        string locationFile = Path.Combine(dir, $"{pid}.location.json");
                        if (File.Exists(locationFile))
                        {
                            DateTime locMtime = File.GetLastWriteTimeUtc(locationFile);
                            if (!_lastLocationWriteUtc.TryGetValue(pid, out DateTime prevLocMtime) || prevLocMtime != locMtime)
                            {
                                _lastLocationWriteUtc[pid] = locMtime;
                                ArmyClientLocation? location = JsonSerializer.Deserialize<ArmyClientLocation>(File.ReadAllText(locationFile));
                                if (location != null
                                    && !string.IsNullOrWhiteSpace(location.Map)
                                    && location.UpdatedUtc >= DateTime.UtcNow.AddSeconds(-5))
                                    locations.Add((pid, location));
                            }
                        }

                        if (!knownScriptPids.Contains(pid))
                        {
                            string stateFile = Path.Combine(dir, $"{pid}.state");
                            if (File.Exists(stateFile))
                            {
                                string[] lines = File.ReadAllLines(stateFile);
                                string sName = lines.Length > 0 && !string.IsNullOrWhiteSpace(lines[0])
                                    ? Path.GetFileName(lines[0].Trim())
                                    : string.Empty;
                                bool sRun = lines.Length > 1 && lines[1].Trim() == "1";
                                if (!string.IsNullOrWhiteSpace(sName) || sRun)
                                    scripts.Add((pid, sName, sRun));
                            }
                        }
                    }
                    catch { }
                }

                if (!_isClosing)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_isClosing) return;

                        if (refreshedFollows != null)
                            _follows = refreshedFollows;
                        try { UpdateFollowGroups(); } catch { }

                        _statusBarCoordinator.UpdateWatchdogState(dogEnabled, dogAccounts);

                        foreach (var (pid, location) in locations)
                            RecordClientLocation(pid, location);

                        foreach (var (pid, sName, sRun) in scripts)
                            _statusBarCoordinator.SeedChildScriptStateIfMissing(pid, sName, sRun);

                        foreach (var (tab, username) in updates)
                        {
                            if (!_tabs.TryGetValue(tab, out TabInfo? tInfo))
                                continue;

                            tInfo.LastCharacterName = username;
                            ApplyTabHeaderTitle(tab, tInfo);
                        }
                        UpdateStatusBar();
                    }, DispatcherPriority.Background);
                }
            }
            finally
            {
                Volatile.Write(ref _syncTabTitlesInFlight, 0);
            }
        });
    }

    private bool ShouldShowCharNameOnTabs()
    {
        try
        {
            var options = Ioc.Default.GetService<IScriptOption>();
            var settings = Ioc.Default.GetService<ISettingsService>();
            return Skua.Core.Services.StreamerModePolicy.GetEffectiveSetting(settings, options, "ShowCharNameOnTabs", true);
        }
        catch
        {
            return true;
        }
    }

    private void ApplyTabHeaderTitle(TabItem tab, TabInfo info)
    {
        if (tab.Header is not StackPanel headerPanel)
            return;

        bool showCharName = ShouldShowCharNameOnTabs();
        if (info.IsCustomNamed && showCharName)
            return;

        string displayName = showCharName && !string.IsNullOrWhiteSpace(info.LastCharacterName)
            ? info.LastCharacterName
            : $"Tab {info.ClientNumber}";

        var titleBlock = info.TitleBlock ?? headerPanel.Children.OfType<TextBlock>().FirstOrDefault(tb => tb.Text != "✕");
        var editBox = headerPanel.Children.OfType<TextBox>().FirstOrDefault();
        if (titleBlock != null && titleBlock.Text != displayName)
        {
            titleBlock.Text = displayName;
            if (editBox != null && !editBox.IsVisible)
                editBox.Text = displayName;
        }
    }

    private void RefreshAllTabTitles()
    {
        foreach (var kvp in _tabs)
            ApplyTabHeaderTitle(kvp.Key, kvp.Value);
    }

    #region Lifecycle
    private void TabbedHostWindow_Opened(object? sender, EventArgs e)
    {
        _hostHwnd = this.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (_hostHwnd == IntPtr.Zero)
            _hostHwnd = new IntPtr(Environment.ProcessId);

        HotKeys.ToggleFullscreenRequested = () => Dispatcher.UIThread.Post(() => ToggleFullScreen());
        HotKeys.ToggleGameFullScreenRequested = () => Dispatcher.UIThread.Post(ToggleGameOnly);

        HotKeys.RegisterSkuaPid((uint)Environment.ProcessId);
        HotKeys.GetChildHwndForPid = (pid) =>
        {
            var tab = _tabs.Values.FirstOrDefault(t => t.Process != null && (uint)t.Process.Id == pid);
            return tab?.ChildHwnd ?? IntPtr.Zero;
        };
        HotKeys.ForwardHotKeyAction = (actionName) =>
        {
            IntPtr childHwnd = HotKeys.ActiveChildHwnd;
            if (childHwnd != IntPtr.Zero)
            {
                if (actionName == "OpenBank")
                {
                    PostChildMessage(childHwnd, SkuaIpcMessages.OpenBank, IntPtr.Zero, IntPtr.Zero);
                    return;
                }

                int actionId = HotKeys.GetActionId(actionName);
                if (actionId >= 0)
                {
                    PostChildMessage(childHwnd, SkuaIpcMessages.ExecuteHotkey, new IntPtr(actionId), IntPtr.Zero);
                }
            }
        };
        HotKeys.BroadcastArmyMessageAction = (msg, wParam, lParam) =>
        {
            foreach (var info in _tabs.Values)
            {
                if (info.ChildHwnd != IntPtr.Zero)
                {
                    PostChildMessage(info.ChildHwnd, msg, new IntPtr(wParam), new IntPtr(lParam));
                }
            }
        };
        HotKeys.BroadcastReloadHotkeysAction = () =>
        {
            foreach (var info in _tabs.Values)
            {
                if (info.ChildHwnd != IntPtr.Zero)
                {
                    PostChildMessage(info.ChildHwnd, SkuaIpcMessages.ReloadHotkeys, IntPtr.Zero, IntPtr.Zero);
                }
            }
        };

        try
        {
            var themeService = Ioc.Default.GetService<IThemeService>();
            if (themeService != null)
            {
                _subscribedThemeService = themeService;
                _themeChangedHandler = _ => Dispatcher.UIThread.Post(RefreshNativeTitleBar, DispatcherPriority.Background);
                _schemeChangedHandler = (_, _) => Dispatcher.UIThread.Post(RefreshNativeTitleBar, DispatcherPriority.Background);
                themeService.ThemeChanged += _themeChangedHandler;
                themeService.SchemeChanged += _schemeChangedHandler;
                RefreshNativeTitleBar();

                void RefreshNativeTitleBar()
                {
                    Skua.Shared.Avalonia.Services.ThemeResourceApplicator.ApplyTitleBarTheme(this, themeService.IsDarkTheme);
                }
            }
        }
        catch { }

        try
        {
            Ioc.Default.GetRequiredService<IHotKeyService>().Reload();
        }
        catch { }

        if (!_initialInstanceStarted)
        {
            _initialInstanceStarted = true;
            AddNewInstance(_initialArgs);
        }
    }

    private readonly Skua.App.Avalonia.Services.Host.FullscreenStateMachine _fullscreen = new();
    private bool _gameOnly => _fullscreen.GameOnly;

    private void ToggleFullScreen(bool keepGameOnly = false) =>
        _fullscreen.ToggleFullScreen(this, ApplyGameOnly, keepGameOnly);

    private void ToggleGameOnly() =>
        _fullscreen.ToggleGameOnly(this, ApplyGameOnly);

    private void ApplyGameOnly(bool on)
    {
        if (on)
        {
            RootGrid.RowDefinitions = new RowDefinitions("0,*,0");
            HostContainer.Margin = new Thickness(0);
        }
        else
        {
            RootGrid.RowDefinitions = new RowDefinitions("Auto,*,Auto");
            HostContainer.Margin = new Thickness(0);
        }
        MainTitleBar.IsVisible = !on;
        ActivityBarBorder.IsVisible = !on;
        TabBarBorder.IsVisible = !on;
        if (HostStatusBar != null)
            HostStatusBar.IsVisible = !on;
        if (!on)
        {
            MainTitleBar.InvalidateMeasure();
            MainTitleBar.InvalidateVisual();
            RootGrid.InvalidateMeasure();
            RootGrid.InvalidateArrange();
        }

        foreach (var info in _tabs.Values)
            if (info.ChildHwnd != IntPtr.Zero && !info.IsDetached)
                PostChildMessage(info.ChildHwnd, (uint)SkuaIpcMessages.GameOnly, new IntPtr(on ? 1 : 0), IntPtr.Zero);

        _lastX = int.MinValue;
        _lastY = int.MinValue;
        _lastW = int.MinValue;
        _lastH = int.MinValue;
        _lastActiveHwnd = IntPtr.Zero;
        Dispatcher.UIThread.Post(DoReposition, DispatcherPriority.Background);
    }

    private void AttachChildWindow(TabInfo info, IntPtr childHwnd, bool advanceSpawnQueue = true)
    {
        if (_isClosing || info.IsClosed || info.TabItem is null || !_tabs.ContainsKey(info.TabItem))
        {
            if (advanceSpawnQueue)
                ProcessNextSpawn();
            return;
        }
        if (info.ChildHwnd != IntPtr.Zero) return;

        int pid = info.Pid;
        if (pid <= 0 && info.Process is { } infoProc)
        {
            try { pid = infoProc.Id; } catch { }
        }
        if (pid > 0)
            childHwnd = new IntPtr(pid);

        info.ChildHwnd = childHwnd;
        if (pid > 0)
        {
            HotKeys.RegisterSkuaPid((uint)pid);
            try
            {
                IScriptOption hostOpts = Ioc.Default.GetRequiredService<IScriptOption>();
                Skua.Core.Services.OptionSharing.Send(
                    pid,
                    new Skua.Core.Services.SharedOptionCommand(
                        "set",
                        nameof(IScriptOption.AutoHeadless),
                        hostOpts.AutoHeadless ? "True" : "False"));
                Skua.Core.Services.OptionSharing.Send(
                    pid,
                    new Skua.Core.Services.SharedOptionCommand(
                        "set",
                        nameof(IScriptOption.AutoHeadlessExcludeFocused),
                        hostOpts.AutoHeadlessExcludeFocused ? "True" : "False"));
                Skua.Core.Services.OptionSharing.Send(
                    pid,
                    new Skua.Core.Services.SharedOptionCommand(
                        "set",
                        nameof(IScriptOption.AutoHeadlessExcludeGridView),
                        hostOpts.AutoHeadlessExcludeGridView ? "True" : "False"));
                Skua.Core.Services.OptionSharing.Send(
                    pid,
                    new Skua.Core.Services.SharedOptionCommand(
                        "set",
                        nameof(IScriptOption.AutoAntiLag),
                        hostOpts.AutoAntiLag ? "True" : "False"));
                Skua.Core.Services.OptionSharing.Send(
                    pid,
                    new Skua.Core.Services.SharedOptionCommand(
                        "set",
                        nameof(IScriptOption.AutoAntiLagExcludeFocused),
                        hostOpts.AutoAntiLagExcludeFocused ? "True" : "False"));
                Skua.Core.Services.OptionSharing.Send(
                    pid,
                    new Skua.Core.Services.SharedOptionCommand(
                        "set",
                        nameof(IScriptOption.AutoAntiLagExcludeGridView),
                        hostOpts.AutoAntiLagExcludeGridView ? "True" : "False"));
                Skua.Core.Services.OptionSharing.Send(
                    pid,
                    new Skua.Core.Services.SharedOptionCommand(
                        "set",
                        nameof(IScriptOption.StreamerMode),
                        hostOpts.StreamerMode ? "True" : "False"));
            }
            catch { }
        }

        PlatformReparentChild(childHwnd);

        if (_gameOnly)
            PostChildMessage(childHwnd, (uint)SkuaIpcMessages.GameOnly, new IntPtr(1), IntPtr.Zero);

        TabItem? selectedTab = InstancesTabControl.SelectedItem as TabItem;
        bool isSelected = (selectedTab != null && _tabs.TryGetValue(selectedTab, out var selInfo) && selInfo == info);

        if (_isGridViewEnabled)
        {
            info.IsThrottled = false;
            PostChildMessage(childHwnd, SkuaIpcMessages.GridView, new IntPtr(1), IntPtr.Zero);
            PostChildMessage(childHwnd, SkuaIpcMessages.Throttle, IntPtr.Zero, IntPtr.Zero);
            DoReposition();
        }
        else if (isSelected)
        {
            HotKeys.ActiveChildHwnd = childHwnd;
            _lastActiveHwnd = IntPtr.Zero;
            DoReposition();
        }
        else
        {
            info.IsThrottled = true;
            PlatformHideChild(childHwnd);
            PostChildMessage(childHwnd, SkuaIpcMessages.Throttle, new IntPtr(1), IntPtr.Zero);
            PostChildMessage(childHwnd, (uint)SkuaIpcMessages.Focus, IntPtr.Zero, IntPtr.Zero);
        }

        if (info.Process != null && !info.IsLoaded)
        {
            Process proc = info.Process;
            int childPid = proc.Id;
            string lFile = Path.Combine(ClientFileSources.TabsDIR, $"loaded_{childPid}.txt");
            Task.Run(async () =>
            {
                for (int i = 0; !info.IsLoaded && info.ChildHwnd != IntPtr.Zero && !proc.HasExited && !_isClosing; i++)
                {
                    await Task.Delay(i < 600 ? 50 : 250);
                    if (info.IsLoaded || info.ChildHwnd == IntPtr.Zero || _isClosing) break;
                    if (File.Exists(lFile))
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            info.IsLoaded = true;
                            _lastActiveHwnd = IntPtr.Zero;
                            DoReposition();
                            UpdateStatusBar();
                        });
                        break;
                    }
                }
            });
        }

        if (advanceSpawnQueue)
            ProcessNextSpawn();
    }

    private DispatcherTimer? _titleSyncTimer;
    private IScriptOption? _subscribedOptions;
    private IThemeService? _subscribedThemeService;
    private ThemeChangedEventHandler? _themeChangedHandler;
    private SchemeChangedEventHandler? _schemeChangedHandler;

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        _isClosing = true;
        _titleSyncTimer?.Stop();
        _titleSyncTimer = null;
        if (_subscribedOptions is not null)
        {
            _subscribedOptions.PropertyChanged -= Options_PropertyChanged;
            _subscribedOptions = null;
        }
        if (_subscribedThemeService is not null)
        {
            if (_themeChangedHandler is not null)
                _subscribedThemeService.ThemeChanged -= _themeChangedHandler;
            if (_schemeChangedHandler is not null)
                _subscribedThemeService.SchemeChanged -= _schemeChangedHandler;
            _subscribedThemeService = null;
            _themeChangedHandler = null;
            _schemeChangedHandler = null;
        }
        StrongReferenceMessenger.Default.UnregisterAll(this);

        _sleepInhibitor.Dispose();
        App.DisposeTrayIcon();
        try { _ipcServer?.Dispose(); } catch { }
        _tabDragController.Dispose();

        PlatformClearAllViewports();

        var tabsToClose = _tabs.Values.ToList();
        _tabs.Clear();
        _armyJumpStore.ClearLocations();
        _statusBarCoordinator.Clear();

        foreach (var info in tabsToClose)
        {
            try
            {
                int childPid = info.Process?.Id ?? (int)info.ChildHwnd.ToInt64();
                Skua.App.Avalonia.Services.Host.HostSessionCoordinator.KillProcessTree(info.Process);
                info.Process?.Dispose();
                if (childPid > 0)
                    Skua.App.Avalonia.Services.Host.HostSessionCoordinator.CleanUpChildResources(childPid);
            }
            catch { }
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        App.DisposeTrayIcon();
        App.ReleaseHostInstance();

        Task.Run(async () =>
        {
            await Task.Delay(300);
            Environment.Exit(0);
        });
    }
    #endregion

    private static string[] ParseRawCommandLine(string? cmdLine)
    {
        if (string.IsNullOrWhiteSpace(cmdLine))
            return Array.Empty<string>();

        List<string> args = new();
        bool inQuotes = false;
        var current = new System.Text.StringBuilder();

        for (int i = 0; i < cmdLine.Length; i++)
        {
            char c = cmdLine[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    args.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
            args.Add(current.ToString());

        return args.ToArray();
    }
}
