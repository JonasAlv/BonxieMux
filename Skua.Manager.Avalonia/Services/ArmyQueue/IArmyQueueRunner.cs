using Skua.Core.Models;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.ArmyQueue;

public interface IArmyQueueRunObserver
{
    void OnQueueStarted(int totalSteps);
    void OnStepStatusChanged(int stepIndex, string status);
    void OnMemberStatusChanged(int stepIndex, int memberIndex, string status, int? processId = null);
    void OnProgressChanged(int activeStepOneBased, string statusText, double progressPercent);
}

public interface IArmyQueueRunner
{
    Task RunAsync(
        ArmyQueueConfig config,
        IArmyQueueRunObserver? observer = null,
        Func<string, string, CancellationToken, Task>? waitIfPausedAsync = null,
        CancellationToken ct = default);
}
