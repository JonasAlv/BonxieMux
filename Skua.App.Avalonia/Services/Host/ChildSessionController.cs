using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Skua.App.Avalonia.AppStartup;
using Skua.App.Avalonia.ViewModels;
using Skua.App.Avalonia.ViewModels.MainMenu;
using Skua.Backend.Flash;
using Skua.Backend.Ipc;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Messaging;
using Skua.Core.Services;
using Skua.Shared.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.Services.Host;

/// <summary>
/// Deep controller owning child-side Host&lt;-&gt;Child bus/command dispatch,
/// presentation/mute policy application, and outbound state publishing.
/// </summary>
internal sealed class ChildSessionController
{
    private readonly IScriptOption _options;
    private readonly IScriptManager _scriptManager;
    private readonly IScriptMap _map;
    private readonly IScriptPlayer _player;
    private readonly IScriptServers _servers;
    private readonly IScriptQuest _quest;
    private readonly IScriptBank _bank;
    private readonly IScriptSend _send;
    private readonly IHotKeyService _hotKeys;
    private readonly ISettingsService _settings;
    private readonly IWindowService _windowService;
    private readonly IFlashUtil? _flash;
    private readonly IPluginManager? _pluginManager;
    private readonly IPluginHelper? _pluginHelper;
    private readonly Func<AutoViewModel> _autoVm;
    private readonly Func<JumpViewModel> _jumpVm;
    private readonly Func<ScriptLoaderViewModel> _scriptLoaderVm;
    private readonly Func<ScriptSchedulerViewModel> _schedulerVm;
    private readonly MainMenuViewModel _mainMenuVm;
    private readonly Func<string> _hostPipeName;
    private readonly IMessenger _messenger;
    private readonly Action<Action> _postToUi;
    private readonly Action<bool> _sendMuteState;

    private bool? _lastSentMuted;
    private long _headlessStateSeq;

    public ChildSessionController(
        IScriptOption options,
        IScriptManager scriptManager,
        IScriptMap map,
        IScriptPlayer player,
        IScriptServers servers,
        IScriptQuest quest,
        IScriptBank bank,
        IScriptSend send,
        IHotKeyService hotKeys,
        ISettingsService settings,
        IWindowService windowService,
        IFlashUtil? flash,
        IPluginManager? pluginManager,
        IPluginHelper? pluginHelper,
        Func<AutoViewModel> autoVm,
        Func<JumpViewModel> jumpVm,
        Func<ScriptLoaderViewModel> scriptLoaderVm,
        Func<ScriptSchedulerViewModel> schedulerVm,
        MainMenuViewModel mainMenuVm,
        Func<string> hostPipeName,
        IMessenger? messenger = null,
        Action<Action>? postToUi = null,
        Action<bool>? sendMuteState = null)
    {
        _options = options;
        _scriptManager = scriptManager;
        _map = map;
        _player = player;
        _servers = servers;
        _quest = quest;
        _bank = bank;
        _send = send;
        _hotKeys = hotKeys;
        _settings = settings;
        _windowService = windowService;
        _flash = flash;
        _pluginManager = pluginManager;
        _pluginHelper = pluginHelper;
        _autoVm = autoVm;
        _jumpVm = jumpVm;
        _scriptLoaderVm = scriptLoaderVm;
        _schedulerVm = schedulerVm;
        _mainMenuVm = mainMenuVm;
        _hostPipeName = hostPipeName;
        _messenger = messenger ?? StrongReferenceMessenger.Default;
        _postToUi = postToUi ?? (action => Dispatcher.UIThread.Post(action));
        _sendMuteState = sendMuteState ?? (muted =>
        {
            if (_flash is FlashUtil player)
                player.SendInput(new { input = "muted", muted });
        });
    }

    public static ChildSessionController CreateFromIoc(MainMenuViewModel mainMenuVm, Func<string> hostPipeName) =>
        new(
            Ioc.Default.GetRequiredService<IScriptOption>(),
            Ioc.Default.GetRequiredService<IScriptManager>(),
            Ioc.Default.GetRequiredService<IScriptMap>(),
            Ioc.Default.GetRequiredService<IScriptPlayer>(),
            Ioc.Default.GetRequiredService<IScriptServers>(),
            Ioc.Default.GetRequiredService<IScriptQuest>(),
            Ioc.Default.GetRequiredService<IScriptBank>(),
            Ioc.Default.GetRequiredService<IScriptSend>(),
            Ioc.Default.GetRequiredService<IHotKeyService>(),
            Ioc.Default.GetRequiredService<ISettingsService>(),
            Ioc.Default.GetRequiredService<IWindowService>(),
            Ioc.Default.GetService<IFlashUtil>(),
            Ioc.Default.GetService<IPluginManager>(),
            Ioc.Default.GetService<IPluginHelper>(),
            static () => Ioc.Default.GetRequiredService<AutoViewModel>(),
            static () => Ioc.Default.GetRequiredService<JumpViewModel>(),
            static () => Ioc.Default.GetRequiredService<ScriptLoaderViewModel>(),
            static () => Ioc.Default.GetRequiredService<ScriptSchedulerViewModel>(),
            mainMenuVm,
            hostPipeName);

    public bool TryHandleIpcCommand(uint uMsg, IntPtr wParam, out IntPtr result)
    {
        result = IntPtr.Zero;

        if (uMsg == SkuaIpcMessages.Login)
        {
            if (wParam != IntPtr.Zero && (_player.LoggedIn || _servers.IsReloginInProgress))
                return true;

            Task.Run(() =>
            {
                string targetServer = string.IsNullOrWhiteSpace(_options.ReloginServer) ? "Twilly" : _options.ReloginServer;
                _servers.Relogin(targetServer);
            });
            return true;
        }

        if (uMsg == SkuaIpcMessages.Logout)
        {
            _servers.Logout();
            return true;
        }

        if (uMsg == SkuaIpcMessages.JumpHouse)
        {
            Task.Run(() =>
            {
                try
                {
                    if (_player.LoggedIn && !string.IsNullOrWhiteSpace(_player.Username))
                        _send.Packet($"%xt%zm%house%1%{_player.Username}%");
                }
                catch { }
            });
            return true;
        }

        if (uMsg == SkuaIpcMessages.ArmySchedulerStop)
        {
            Dispatcher.UIThread.Post(() =>
            {
                var scheduler = _schedulerVm();
                if (scheduler.StopQueueCommand.CanExecute(null))
                    scheduler.StopQueueCommand.Execute(null);
            });
            return true;
        }

        if (uMsg == SkuaIpcMessages.CheckLogin)
        {
            result = new IntPtr(_player.LoggedIn ? 1 : 0);
            return true;
        }

        if (uMsg == SkuaIpcMessages.AutoAttack)
        {
            bool start = wParam.ToInt32() == 1;
            _postToUi(() =>
            {
                _ = _autoVm();
                DispatchAutoCommand(start ? AutoCommandKind.Attack : AutoCommandKind.Stop);
            });
            return true;
        }

        if (uMsg == SkuaIpcMessages.OpenBank)
        {
            _postToUi(OpenBankSafely);
            return true;
        }

        if (uMsg == SkuaIpcMessages.ExecuteHotkey)
        {
            int actionId = wParam.ToInt32();
            string? actionName = Skua.Core.AppStartup.HotKeys.GetActionNameById(actionId);
            if (!string.IsNullOrEmpty(actionName))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        if (actionName == "OpenBank")
                            _bank.Open();
                        else
                            Skua.Core.AppStartup.HotKeys.ExecuteHotkeyActionDirect(actionName);
                    }
                    catch { }
                });
            }
            return true;
        }

        if (uMsg == SkuaIpcMessages.ReloadHotkeys)
        {
            Dispatcher.UIThread.Post(() =>
            {
                try { _hotKeys.Reload(); } catch { }
            });
            return true;
        }

        return false;
    }

    public EffectivePresentationState EvaluatePresentation(
        TabVisibilityMode visibility,
        bool isStandaloneOrDetached,
        bool isWindowVisible,
        bool isWindowFocused)
    {
        var ctx = new TabPresentationContext(
            visibility,
            IsStandaloneOrDetached: isStandaloneOrDetached,
            IsWindowVisible: isWindowVisible,
            IsWindowFocused: isWindowFocused);
        return TabPresentationPolicy.Evaluate(ctx, _options);
    }

    public void ApplyQualityFocusAndMute(EffectivePresentationState state)
    {
        try
        {
            _options.SetAutoAntiLagContext(state.IsFocusedTab, state.IsFocusedGridTile);
            _options.SetForegroundFocus(state.ForegroundFocused);
            ApplyEffectiveMute(state.EffectiveMuted);
        }
        catch { }
    }

    public void ApplyAutoHeadless(EffectivePresentationState state)
    {
        try
        {
            _options.SetAutoHeadless(state.AutoHeadless);
        }
        catch { }
    }

    private enum AutoCommandKind { Attack, Hunt, Stop }

    private void DispatchAutoCommand(AutoCommandKind kind)
    {
        switch (kind)
        {
            case AutoCommandKind.Attack:
                _messenger.Send<StartAutoAttackMessage>();
                break;
            case AutoCommandKind.Hunt:
                _messenger.Send<StartAutoHuntMessage>();
                break;
            case AutoCommandKind.Stop:
                _messenger.Send<StopAutoMessage>();
                break;
        }
    }

    private void OpenBankSafely()
    {
        try { _bank.Open(); } catch { }
    }

    private void ApplyEffectiveMute(bool wantMuted)
    {
        if (_lastSentMuted == wantMuted)
            return;

        _lastSentMuted = wantMuted;
        _sendMuteState(wantMuted);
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
                    OpenBankSafely();
                    return;
                case "AUTO_ATTACK":
                    DispatchAutoCommand(AutoCommandKind.Attack);
                    _postToUi(SendAutoStateToHost);
                    return;
                case "AUTO_HUNT":
                    DispatchAutoCommand(AutoCommandKind.Hunt);
                    _postToUi(SendAutoStateToHost);
                    return;
                case "AUTO_STOP":
                    DispatchAutoCommand(AutoCommandKind.Stop);
                    _postToUi(SendAutoStateToHost);
                    return;
                case "GET_AUTO_STATE":
                    SendAutoStateToHost();
                    return;
                case "GET_SCRIPT_STATE":
                    SendScriptStateToHost();
                    return;
                case "OPEN_SCRIPT_LOADER":
                    _windowService.ShowManagedWindow("Script Loader");
                    return;
                case "GET_JUMP_STATE":
                    SendJumpStateToHost();
                    return;
                case "JUMP_CURRENT":
                    {
                        var jumpVm = _jumpVm();
                        jumpVm.GetCurrentCommand.Execute(null);
                        SendJumpStateToHost();
                        return;
                    }
                case "JUMP_WINDOW":
                    _windowService.ShowManagedWindow("Fast Travel");
                    return;
                case "ARMY_SCHEDULER_STOP":
                    {
                        var scheduler = _schedulerVm();
                        if (scheduler.StopQueueCommand.CanExecute(null))
                            scheduler.StopQueueCommand.Execute(null);
                        return;
                    }
            }

            if (cmd.StartsWith("AUTO_CLASS|", StringComparison.Ordinal))
            {
                string cls = cmd["AUTO_CLASS|".Length..];
                _autoVm().SelectedClass = string.IsNullOrEmpty(cls) ? null : cls;
                Dispatcher.UIThread.Post(SendAutoStateToHost, DispatcherPriority.Background);
                return;
            }
            if (cmd.StartsWith("AUTO_MODE|", StringComparison.Ordinal))
            {
                string mode = cmd["AUTO_MODE|".Length..];
                _autoVm().SelectedClassModeString = string.IsNullOrEmpty(mode) ? null : mode;
                return;
            }
            if (cmd.StartsWith("AUTO_MAPS|", StringComparison.Ordinal))
            {
                _autoVm().ManualMapIDs = cmd["AUTO_MAPS|".Length..];
                return;
            }
            if (cmd.StartsWith("JUMP_TO|", StringComparison.Ordinal))
            {
                string[] parts = cmd["JUMP_TO|".Length..].Split('|', 2);
                if (parts.Length == 2)
                {
                    var jumpVm = _jumpVm();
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

                if (_pluginManager != null && _pluginManager.Containers.Count == 0 && !string.Equals(normalizedHeader, "View Plugins", StringComparison.OrdinalIgnoreCase))
                    _pluginManager.Initialize();

                IMainMenuItemViewModel? item = FindMenuItem(_mainMenuVm.MainMenuItems.Cast<IMainMenuItemViewModel>(), header, normalizedHeader)
                    ?? FindMenuItem(_mainMenuVm.Plugins, header, normalizedHeader)
                    ?? FindMenuItem(_pluginHelper?.MenuButtons ?? Array.Empty<IMainMenuItemViewModel>(), header, normalizedHeader);

                if (item?.Command != null && item.Command.CanExecute(null))
                {
                    item.Command.Execute(null);
                    return;
                }

                _windowService.ShowManagedWindow(normalizedHeader);
            }
        }
        catch { }
    }

    public void HandleBusMessage(HostToChildMessage message)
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

                        if (string.IsNullOrWhiteSpace(map) || _map.Name.Equals(map.Split('-')[0], StringComparison.OrdinalIgnoreCase))
                            _map.Jump(cell, pad, false);
                        else
                            _map.Join(map, cell, pad, true, false);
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
                        try { _player.Goto(target); } catch { }
                    });
                }
                break;

            case ChangeServerMessage serverMsg:
                if (!string.IsNullOrWhiteSpace(serverMsg.ServerName))
                {
                    string targetServer = serverMsg.ServerName.Trim();
                    Task.Run(() =>
                    {
                        try { _servers.Relogin(targetServer); } catch { }
                    });
                }
                break;

            case LoadScriptBusMessage loadScript:
                if (!string.IsNullOrWhiteSpace(loadScript.ScriptPath) && File.Exists(loadScript.ScriptPath))
                {
                    var sm = _scriptLoaderVm();
                    if (sm.LoadScriptCommand.CanExecute(loadScript.ScriptPath))
                        sm.LoadScriptCommand.Execute(loadScript.ScriptPath);
                }
                break;

            case ArmyPlaylistMessage playlist:
                try
                {
                    var data = JsonSerializer.Deserialize<List<Skua.Shared.Avalonia.Services.Scripts.ScriptPlaylistEntry>>(playlist.PlaylistJson);
                    var scheduler = _schedulerVm();
                    scheduler.ScriptQueue.Clear();
                    if (data != null)
                    {
                        foreach (var item in data)
                        {
                            if (File.Exists(item.Path))
                            {
                                var vm = new ScriptItemViewModel(item.Path) { Id = item.Id, OptionsProfile = item.OptionsProfile };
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
                        try { _quest.RegisterQuests((questMsg.QuestId, questMsg.RewardId)); } catch { }
                    });
                }
                break;

            case SetHostOptionMessage opt:
                ApplyHostOption(opt.Option, opt.Value);
                break;

            case ExportScriptLogsMessage export:
                Task.Run(() =>
                {
                    var logService = CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService<ILogService>();
                    if (logService is not null)
                        Skua.Core.Services.ScriptLogExport.WriteLog(export.Token, export.Position, _scriptManager.LoadedScript, () => logService.GetLogs(Skua.Core.Models.LogType.Script));
                });
                break;
        }
    }

    private void ApplyHostOption(HostOptionKind option, bool value)
    {
        switch (option)
        {
            case HostOptionKind.LagKiller: _options.LagKiller = value; break;
            case HostOptionKind.HidePlayers: _options.HidePlayers = value; break;
            case HostOptionKind.DisableFX: _options.DisableFX = value; break;
            case HostOptionKind.InfiniteRange: _options.InfiniteRange = value; break;
            case HostOptionKind.Magnetise: _options.Magnetise = value; break;
            case HostOptionKind.SkipCutscenes: _options.SkipCutscenes = value; break;
            case HostOptionKind.UseFunctionBasedSkills: _options.UseFunctionBasedSkills = value; break;
            case HostOptionKind.StreamerMode: _options.StreamerMode = value; break;
            case HostOptionKind.AggroMonsters: _options.AggroMonsters = value; break;
            case HostOptionKind.AutoAntiLag:
                Skua.Core.Services.OptionSharing.Apply(
                    _options,
                    new Skua.Core.Services.SharedOptionCommand("set", nameof(IScriptOption.AutoAntiLag), value ? "True" : "False"));
                break;
            case HostOptionKind.AutoHeadless:
                Skua.Core.Services.OptionSharing.Apply(
                    _options,
                    new Skua.Core.Services.SharedOptionCommand("set", nameof(IScriptOption.AutoHeadless), value ? "True" : "False"));
                break;
            case HostOptionKind.ShowCharNameInDetachedTitle:
                _settings.Set("ShowCharNameInDetachedTitle", value);
                StrongReferenceMessenger.Default.Send(new AppSettingChangedMessage("ShowCharNameInDetachedTitle", value));
                break;
            case HostOptionKind.ToggleScriptRun:
                var sm = _scriptLoaderVm();
                var scheduler = _schedulerVm();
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

    public void SendHeadlessStateToHost()
    {
        string pipe = _hostPipeName();
        if (string.IsNullOrEmpty(pipe))
            return;
        bool auto = _options.IsHeadlessNow();
        long seq = Interlocked.Increment(ref _headlessStateSeq);
        HostChildBus.SendToHost(pipe, new HeadlessStateMessage(Environment.ProcessId, auto, seq));
    }

    public void SendAutoStateToHost()
    {
        string pipe = _hostPipeName();
        if (string.IsNullOrEmpty(pipe))
            return;
        try
        {
            var vm = _autoVm();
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
            HostChildBus.SendToHost(pipe, new AutoStateMessage(Environment.ProcessId, JsonSerializer.Serialize(payload)));
        }
        catch { }
    }

    public void SendScriptStateToHost()
    {
        string pipe = _hostPipeName();
        if (string.IsNullOrEmpty(pipe))
            return;
        try
        {
            string scriptName = string.IsNullOrWhiteSpace(_scriptManager.LoadedScript)
                ? string.Empty
                : Path.GetFileName(_scriptManager.LoadedScript);
            bool running = _scriptManager.ScriptRunning;
            bool paused = running && _scriptManager.ScriptPaused;
            HostChildBus.SendToHost(pipe, new ScriptStateMessage(Environment.ProcessId, running, paused, scriptName));
        }
        catch { }
    }

    public void SendJumpStateToHost()
    {
        string pipe = _hostPipeName();
        if (string.IsNullOrEmpty(pipe))
            return;
        try
        {
            var vm = _jumpVm();
            vm.UpdateCells();
            var payload = new
            {
                cells = vm.Cells.ToList(),
                pads = vm.Pads.ToList(),
                selectedCell = vm.SelectedCell,
                selectedPad = vm.SelectedPad
            };
            HostChildBus.SendToHost(pipe, new JumpStateMessage(Environment.ProcessId, JsonSerializer.Serialize(payload)));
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
}
