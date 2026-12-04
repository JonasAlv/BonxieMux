using Skua.Backend.Ipc;
using Skua.Core.Interfaces;
using Skua.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skua.App.Avalonia.Services.Host;

internal sealed class SchedulerAccountRouter : ISchedulerAccountRouter
{
    private readonly IScriptPlayer _player;

    public SchedulerAccountRouter(IScriptPlayer player)
    {
        _player = player;
    }

    public SchedulerAccountChoice GetSelfAccount()
    {
        string name = "This client";
        try
        {
            if (_player is { LoggedIn: true } && !string.IsNullOrWhiteSpace(_player.Username))
                name = _player.Username;
        }
        catch { }

        return new SchedulerAccountChoice(Environment.ProcessId, name, IsSelf: true);
    }

    public IReadOnlyList<SchedulerAccountChoice> GetOtherAccounts()
        => OptionSharing.OtherClients(Environment.ProcessId)
            .Select(c => new SchedulerAccountChoice(c.ProcessId, c.Account, IsSelf: false))
            .ToList();

    public void StartRemoteQueue(int processId, string playlistJson)
        => TabIpc.SendBusMessage(processId, new ArmyPlaylistMessage(playlistJson));

    public void StopRemoteQueue(int processId)
        => TabIpc.SendCommand(processId, "ARMY_SCHEDULER_STOP");
}
