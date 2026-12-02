using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Scheduler;

public interface ISchedulerService
{
    bool IsRunning { get; }
    IReadOnlyList<ScheduledJob> Jobs { get; }

    event Action? JobsLoaded;
    event Action<ScheduledJob>? JobAdded;
    event Action<Guid>? JobRemoved;
    event Action<Guid, string, JobStatusKind>? JobStatusChanged;
    event Action<Guid, string>? JobLogged;
    event Action<Guid, DateTime, DateTime, string, string?>? JobExecutionRecorded;
    event Action<Guid, bool>? JobCompleted;
    event Action? Tick;

    void Start();
    void Pause();
    void Resume();
    void Stop();

    Task RunJobNowAsync(ScheduledJob job);
    void AbortJob(ScheduledJob job);

    void AddJob(ScheduledJob job);
    void RemoveJob(ScheduledJob job);

    void SaveJobs();
    void LoadJobs();
}
