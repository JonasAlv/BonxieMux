using Skua.App.Avalonia.Services;
using Skua.Backend.Army;
using Skua.Backend.Ipc;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Shared.Avalonia.ViewModels;
using Skua.Shared.Avalonia.ViewModels.Dialogs;
using Skua.Shared.Avalonia.ViewModels.ScriptRepo;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.Services.Host;

/// <summary>
/// Narrow seam decoupling Army Control from host window tab internals.
/// </summary>
public interface IHostTabRegistry
{
    IEnumerable<IntPtr> ChildHandles { get; }
    int CountUnauthenticatedChildren();
    void PostBusMessage(IntPtr childHwnd, HostToChildMessage message);
    void PostIpcMessage(IntPtr childHwnd, uint msg, IntPtr wParam, IntPtr lParam);
    IReadOnlyList<string> GetLoggedInPlayers();
    ArmyClientLocation? GetSelectedClientLocation();
}

/// <summary>
/// Coordinates Army Control broadcasts, scheduler commands, map/server/quest actions,
/// and preset/history mutations across all hosted child client tabs.
/// </summary>
public sealed class ArmyControlCoordinator
{
    private readonly HostArmyJumpStore _armyJumpStore;
    private readonly IDialogService _dialogService;
    private readonly IWindowService _windowService;
    private readonly IScriptServers? _scriptServers;
    private readonly Func<ScriptSchedulerViewModel> _getSchedulerVm;
    private readonly Func<ScriptRepoViewModel> _getScriptRepoVm;
    private readonly IHostTabRegistry _tabRegistry;

    private string _lastAcceptQuestId = string.Empty;

    public ArmyControlCoordinator(
        HostArmyJumpStore armyJumpStore,
        IDialogService dialogService,
        IWindowService windowService,
        IScriptServers? scriptServers,
        Func<ScriptSchedulerViewModel> getSchedulerVm,
        Func<ScriptRepoViewModel> getScriptRepoVm,
        IHostTabRegistry tabRegistry)
    {
        _armyJumpStore = armyJumpStore;
        _dialogService = dialogService;
        _windowService = windowService;
        _scriptServers = scriptServers;
        _getSchedulerVm = getSchedulerVm;
        _getScriptRepoVm = getScriptRepoVm;
        _tabRegistry = tabRegistry;
    }

    public HostArmyJumpStore JumpStore => _armyJumpStore;

    public bool IsArmySchedulerVisible => _windowService.IsManagedWindowVisible("Scheduler");

    public void StartArmyScheduler(ScriptSchedulerViewModel.ArmySchedulerMessage message)
    {
        message.Handled = true;
        try
        {
            int notLoggedInCount = _tabRegistry.CountUnauthenticatedChildren();
            if (notLoggedInCount > 0)
            {
                _dialogService.ShowMessageBox(
                    $"Cannot start Army Scheduler! {notLoggedInCount} account(s) are not logged in. Please log them in first.",
                    "Army Scheduler Error");
                return;
            }

            var data = message.Queue
                .Select(x => new Skua.Shared.Avalonia.Services.Scripts.ScriptPlaylistEntry { Path = x.Path, Id = x.Id, Name = x.Name, OptionsProfile = x.OptionsProfile })
                .ToList();
            BroadcastBus(new ArmyPlaylistMessage(JsonSerializer.Serialize(data)));

            _dialogService.ShowMessageBox(
                "Army Scheduler payload has been broadcasted. All active accounts will now seamlessly rebuild their queues and begin executing the playlist.",
                "Army Scheduler Started");
        }
        catch { }
    }

    public void StopArmyScheduler(ScriptSchedulerViewModel.ArmySchedulerStopMessage message)
    {
        message.Handled = true;
        try
        {
            BroadcastIpc(SkuaIpcMessages.ArmySchedulerStop);
            _dialogService.ShowMessageBox(
                "Stop signal has been successfully broadcasted. All accounts are now halting their schedulers.",
                "Army Scheduler Stopped");
        }
        catch { }
    }

    public void OpenArmyScheduler()
    {
        try
        {
            var scheduler = _getSchedulerVm();
            scheduler.IsArmyMode = true;
            _windowService.RegisterManagedWindow("Scheduler", scheduler);
            _windowService.RegisterManagedWindow("Script Repo", _getScriptRepoVm());
            _windowService.ShowManagedWindow("Scheduler");
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox(ex.ToString(), "Error Opening Scheduler");
        }
    }

    public void OpenScriptRepo()
    {
        _windowService.RegisterManagedWindow("Script Repo", _getScriptRepoVm());
        _windowService.ShowManagedWindow("Script Repo");
    }

    public void BroadcastScript(string scriptPath)
    {
        try
        {
            BroadcastBus(new LoadScriptBusMessage(scriptPath));
        }
        catch { }
    }

    public void SetScriptsRunning(bool running)
        => BroadcastBus(new SetHostOptionMessage(HostOptionKind.ToggleScriptRun, running));

    public void SetAutoAttack(bool enabled)
        => BroadcastIpc(SkuaIpcMessages.AutoAttack, new IntPtr(enabled ? 1 : 0), IntPtr.Zero);

    public async Task LoginAllAsync(Action<int, int> onProgress)
    {
        List<IntPtr> handles = _tabRegistry.ChildHandles.ToList();
        int total = handles.Count;
        for (int i = 0; i < handles.Count; i++)
        {
            onProgress(i + 1, total);
            _tabRegistry.PostIpcMessage(handles[i], SkuaIpcMessages.Login, new IntPtr(1), IntPtr.Zero);
            await Task.Delay(2000);
        }
    }

    public void LogoutAll() => BroadcastIpc(SkuaIpcMessages.Logout);

    public void JumpHouseAll() => BroadcastIpc(SkuaIpcMessages.JumpHouse);

    public void PromptJumpMap()
    {
        InputDialogViewModel vm = new("Jump Army to Map / Cell", "Enter destination as Map,Room,Cell (room is optional):", "e.g., yulgar,12345,Enter", false)
        {
            DialogTextInput = $"{_armyJumpStore.LastJumpMap},{_armyJumpStore.LastJumpRoom},{_armyJumpStore.LastJumpCell}"
        };

        if (_dialogService.ShowDialog(vm) != true)
            return;

        string[] parts = (vm.DialogTextInput ?? string.Empty).Split(',');
        string targetMap = parts.Length > 0 ? parts[0].Trim() : string.Empty;
        string targetRoom = parts.Length > 2 ? parts[1].Trim() : string.Empty;
        string targetCell = parts.Length > 2 ? parts[2].Trim() : (parts.Length > 1 ? parts[1].Trim() : "Enter");

        if (!string.IsNullOrWhiteSpace(targetMap))
        {
            JumpToDestination(new ArmyJumpDestination
            {
                Map = targetMap,
                Room = targetRoom,
                Cell = string.IsNullOrWhiteSpace(targetCell) ? "Enter" : targetCell
            });
        }
    }

    public void JumpToDestination(ArmyJumpDestination destination)
    {
        _armyJumpStore.LastJumpMap = destination.Map.Trim();
        _armyJumpStore.LastJumpRoom = destination.Room.Trim();
        _armyJumpStore.LastJumpCell = string.IsNullOrWhiteSpace(destination.Cell) ? "Enter" : destination.Cell.Trim();
        _armyJumpStore.Save();

        string mapToJoin = string.IsNullOrWhiteSpace(_armyJumpStore.LastJumpRoom)
            ? _armyJumpStore.LastJumpMap
            : $"{_armyJumpStore.LastJumpMap}-{_armyJumpStore.LastJumpRoom}";
        string pad = string.IsNullOrWhiteSpace(destination.Pad) ? "Spawn" : destination.Pad.Trim();
        BroadcastBus(new JumpMapMessage(mapToJoin, _armyJumpStore.LastJumpCell, pad));
    }

    public void ClearHistory()
    {
        _armyJumpStore.History.Clear();
        _armyJumpStore.Save();
    }

    public void DeletePresetAt(int index)
    {
        if (index < 0 || index >= _armyJumpStore.Presets.Count)
            return;
        _armyJumpStore.Presets.RemoveAt(index);
        _armyJumpStore.Save();
    }

    public bool TrySavePreset(ArmyJumpDestination? existingPreset, string rawName, string rawMap, string rawRoom, string rawCell, string rawPad)
    {
        string name = rawName.Trim();
        string map = rawMap.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(map))
        {
            _dialogService.ShowMessageBox("Enter both a preset name and map name.", "Create Map Preset");
            return false;
        }

        ArmyJumpDestination preset = existingPreset ?? new ArmyJumpDestination();
        preset.Name = name;
        preset.Map = map;
        preset.Room = rawRoom.Trim();
        preset.Cell = string.IsNullOrWhiteSpace(rawCell) ? "Enter" : rawCell.Trim();
        preset.Pad = string.IsNullOrWhiteSpace(rawPad) ? "Spawn" : rawPad.Trim();

        _armyJumpStore.Presets.RemoveAll(item => !ReferenceEquals(item, preset) && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existingPreset == null)
            _armyJumpStore.Presets.Add(preset);
        _armyJumpStore.Save();
        return true;
    }

    public ArmyClientLocation? GetRecentSelectedClientLocation()
    {
        ArmyClientLocation? loc = _tabRegistry.GetSelectedClientLocation();
        if (loc == null || loc.UpdatedUtc < DateTime.UtcNow.AddSeconds(-5) || string.IsNullOrWhiteSpace(loc.Map))
            return null;
        return loc;
    }

    public void ShowMessage(string message, string title)
        => _dialogService.ShowMessageBox(message, title);

    public IReadOnlyList<string> GetAvailablePlayers()
        => _tabRegistry.GetLoggedInPlayers();

    public void JumpToPlayer(string targetPlayer)
    {
        _armyJumpStore.LastJumpPlayer = targetPlayer;
        _armyJumpStore.Save();
        BroadcastBus(new JumpPlayerMessage(targetPlayer));
    }

    public async Task<List<string>?> LoadOnlineServerNamesAsync()
    {
        try
        {
            if (_scriptServers is null)
            {
                _dialogService.ShowMessageBox("The server service is unavailable. Please restart BonxieMux and try again.", "Change Server for All");
                return null;
            }

            List<Skua.Core.Models.Servers.Server> servers = await _scriptServers.GetServers(true);
            List<string> serverNames = servers
                .Where(server => server.Online && !string.IsNullOrWhiteSpace(server.Name) && !string.IsNullOrWhiteSpace(server.IP))
                .Select(server => server.Name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (serverNames.Count == 0)
            {
                _dialogService.ShowMessageBox("The server API did not return any online servers.", "Change Server for All");
                return null;
            }

            return serverNames;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to load Army Control servers: {ex.GetType().Name}: {ex.Message}");
            _dialogService.ShowMessageBox("Could not load the current server list. Check your connection and try again.", "Change Server for All");
            return null;
        }
    }

    public void BroadcastServerChange(string targetServer)
    {
        try
        {
            int sentCount = BroadcastBus(new ChangeServerMessage(targetServer));
            if (sentCount == 0)
                _dialogService.ShowMessageBox("No active client windows were available to receive the server change.", "Change Server for All");
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to broadcast Army Control server change: {ex.GetType().Name}: {ex.Message}");
            _dialogService.ShowMessageBox("Could not send the server change to the clients.", "Change Server for All");
        }
    }

    public void PromptAcceptQuest()
    {
        InputDialogViewModel vm = new("Accept Quest (Army)", "Enter quest ID to accept/register on all accounts:", "e.g., 1907", false)
        {
            DialogTextInput = _lastAcceptQuestId
        };

        if (_dialogService.ShowDialog(vm) != true)
            return;

        string questId = vm.DialogTextInput?.Trim() ?? string.Empty;
        if (int.TryParse(questId, out int parsedQuestId) && parsedQuestId > 0)
        {
            _lastAcceptQuestId = questId;
            BroadcastBus(new AcceptQuestMessage(parsedQuestId, -1));
        }
    }

    private int BroadcastBus(HostToChildMessage message)
    {
        int count = 0;
        foreach (IntPtr hwnd in _tabRegistry.ChildHandles)
        {
            _tabRegistry.PostBusMessage(hwnd, message);
            count++;
        }
        return count;
    }

    private void BroadcastIpc(uint message, IntPtr wParam = default, IntPtr lParam = default)
    {
        foreach (IntPtr hwnd in _tabRegistry.ChildHandles)
            _tabRegistry.PostIpcMessage(hwnd, message, wParam, lParam);
    }
}
