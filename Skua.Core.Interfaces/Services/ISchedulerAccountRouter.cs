using System.Collections.Generic;

namespace Skua.Core.Interfaces;

public sealed record SchedulerAccountChoice(int ProcessId, string Name, bool IsSelf)
{
    public override string ToString() => IsSelf ? $"{Name} (this window)" : Name;
}

public interface ISchedulerAccountRouter
{
    SchedulerAccountChoice GetSelfAccount();
    IReadOnlyList<SchedulerAccountChoice> GetOtherAccounts();
    void StartRemoteQueue(int processId, string playlistJson);
    void StopRemoteQueue(int processId);
}
