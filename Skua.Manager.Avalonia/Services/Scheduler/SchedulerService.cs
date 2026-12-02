using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Timer = System.Timers.Timer;

namespace Skua.Manager.Avalonia.Services.Scheduler;

/// <summary>
/// Domain-only scheduler engine owning the 1 s tick timer, running-job cancellation map,
/// and <see cref="ScheduledJob"/> list while delegating trigger math, persistence,
/// and execution to <see cref="ScheduleTriggerCalculator"/>, <see cref="ScheduledJobStore"/>,
/// and <see cref="ScheduledJobExecutor"/>.
/// </summary>
public sealed class SchedulerService : ISchedulerService, IDisposable
{
    private readonly ScheduledJobStore _jobStore;
    private readonly ScheduledJobExecutor _executor;
    private readonly Timer _tickTimer;
    private readonly List<ScheduledJob> _jobs = new();
    private readonly Dictionary<Guid, CancellationTokenSource> _runningJobTokens = new();
    private readonly object _lock = new();
    private int _isEvaluating;

    public bool IsRunning { get; private set; } = true;

    public IReadOnlyList<ScheduledJob> Jobs
    {
        get
        {
            lock (_lock)
                return _jobs.ToList();
        }
    }

    public event Action? JobsLoaded;
    public event Action<ScheduledJob>? JobAdded;
    public event Action<Guid>? JobRemoved;
    public event Action<Guid, string, JobStatusKind>? JobStatusChanged;
    public event Action<Guid, string>? JobLogged;
    public event Action<Guid, DateTime, DateTime, string, string?>? JobExecutionRecorded;
    public event Action<Guid, bool>? JobCompleted;
    public event Action? Tick;

    public SchedulerService(ScheduledJobStore jobStore, ScheduledJobExecutor executor)
    {
        _jobStore = jobStore;
        _executor = executor;

        LoadJobs();

        _tickTimer = new Timer
        {
            Interval = 1000,
            AutoReset = true
        };
        _tickTimer.Elapsed += OnTimerTick;
        _tickTimer.Start();
    }

    public void Start()
    {
        IsRunning = true;
        _tickTimer.Start();
    }

    public void Pause() => IsRunning = false;

    public void Resume() => IsRunning = true;

    public void Stop()
    {
        IsRunning = false;
        _tickTimer.Stop();
        lock (_lock)
        {
            foreach (CancellationTokenSource cts in _runningJobTokens.Values)
            {
                try { cts.Cancel(); } catch { }
            }
            _runningJobTokens.Clear();
        }
    }

    public void AddJob(ScheduledJob job)
    {
        job.NextRunTime = ScheduleTriggerCalculator.CalculateNextRun(job.Trigger, DateTime.Now);
        lock (_lock)
            _jobs.Add(job);
        SaveJobs();
        JobAdded?.Invoke(job);
    }

    public void RemoveJob(ScheduledJob job)
    {
        AbortJob(job);
        lock (_lock)
            _jobs.Remove(job);
        SaveJobs();
        JobRemoved?.Invoke(job.Id);
    }

    public async Task RunJobNowAsync(ScheduledJob job)
    {
        lock (_lock)
        {
            if (_runningJobTokens.ContainsKey(job.Id))
                return;
        }

        await Task.Run(() => ExecuteJobAsync(job, isManualTrigger: true)).ConfigureAwait(false);
    }

    public void AbortJob(ScheduledJob job)
    {
        lock (_lock)
        {
            if (_runningJobTokens.TryGetValue(job.Id, out CancellationTokenSource? cts))
            {
                try { cts.Cancel(); } catch { }
                _runningJobTokens.Remove(job.Id);
            }
        }

        JobStatusChanged?.Invoke(job.Id, "Stopped", JobStatusKind.Stopped);
        JobLogged?.Invoke(job.Id, "Job manually stopped by user.");
    }

    public void SaveJobs()
    {
        List<ScheduledJob> snapshot;
        lock (_lock)
            snapshot = _jobs.ToList();
        _jobStore.SaveJobs(snapshot);
    }

    public void LoadJobs()
    {
        List<ScheduledJob> list = _jobStore.LoadJobs();
        if (list.Count == 0)
            return;

        DateTime now = DateTime.Now;
        lock (_lock)
        {
            _jobs.Clear();
            foreach (ScheduledJob job in list)
            {
                if (job.IsEnabled && (!job.NextRunTime.HasValue || job.NextRunTime.Value < now))
                    job.NextRunTime = ScheduleTriggerCalculator.CalculateNextRun(job.Trigger, now);

                _jobs.Add(job);
            }
        }
        JobsLoaded?.Invoke();
    }

    private void OnTimerTick(object? sender, System.Timers.ElapsedEventArgs e)
    {
        if (!IsRunning || Interlocked.Exchange(ref _isEvaluating, 1) == 1)
            return;

        try
        {
            DateTime now = DateTime.Now;
            List<ScheduledJob> snapshot = Jobs.ToList();
            foreach (ScheduledJob job in snapshot)
            {
                bool isRunning;
                lock (_lock)
                    isRunning = _runningJobTokens.ContainsKey(job.Id);

                if (!job.IsEnabled || isRunning)
                    continue;

                if (!job.NextRunTime.HasValue)
                {
                    job.NextRunTime = ScheduleTriggerCalculator.CalculateNextRun(job.Trigger, now);
                    continue;
                }

                if (now >= job.NextRunTime.Value)
                    _ = Task.Run(() => ExecuteJobAsync(job, isManualTrigger: false));
            }

            Tick?.Invoke();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[SchedulerService] Tick error: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _isEvaluating, 0);
        }
    }

    private async Task ExecuteJobAsync(ScheduledJob job, bool isManualTrigger)
    {
        Guid jobId = job.Id;
        CancellationTokenSource cts = new();
        lock (_lock)
        {
            if (_runningJobTokens.ContainsKey(jobId))
            {
                cts.Dispose();
                return;
            }
            _runningJobTokens[jobId] = cts;
        }

        CancellationToken token = cts.Token;
        DateTime startTime = DateTime.Now;
        string finalStatus = "Completed";
        string? finalMessage = null;
        JobObserver observer = new(this, jobId);

        try
        {
            JobStatusChanged?.Invoke(jobId, "Running", JobStatusKind.Running);
            JobLogged?.Invoke(jobId, $"--- Job '{job.Name}' Started {(isManualTrigger ? "(Manual Run)" : "(Scheduled)")} ---");

            await _executor.ExecuteAsync(job, observer, token).ConfigureAwait(false);

            finalStatus = "Completed";
            finalMessage = "All scripts finished successfully.";
            JobLogged?.Invoke(jobId, $"Job '{job.Name}' finished successfully.");
        }
        catch (OperationCanceledException)
        {
            finalStatus = "Aborted";
            finalMessage = "Execution cancelled.";
            JobLogged?.Invoke(jobId, "Execution cancelled.");
        }
        catch (Exception ex)
        {
            finalStatus = "Failed";
            finalMessage = ex.Message;
            JobLogged?.Invoke(jobId, $"ERROR: {ex.Message}");
        }
        finally
        {
            lock (_lock)
            {
                _runningJobTokens.Remove(jobId);
                cts.Dispose();
            }

            DateTime endTime = DateTime.Now;
            JobExecutionRecorded?.Invoke(jobId, startTime, endTime, finalStatus, finalMessage);

            bool disableOnce = job.Trigger.TriggerType == ScheduleTriggerType.Once;
            if (disableOnce)
            {
                job.IsEnabled = false;
                job.NextRunTime = null;
            }
            else
            {
                job.NextRunTime = ScheduleTriggerCalculator.CalculateNextRun(job.Trigger, DateTime.Now);
            }

            SaveJobs();
            JobCompleted?.Invoke(jobId, disableOnce);
        }
    }

    public void Dispose()
    {
        Stop();
        _tickTimer.Dispose();
    }

    private sealed class JobObserver(SchedulerService owner, Guid jobId) : IScheduledJobObserver
    {
        public void OnLog(string message) => owner.JobLogged?.Invoke(jobId, message);
        public void OnStatusChanged(string status, JobStatusKind kind) => owner.JobStatusChanged?.Invoke(jobId, status, kind);
    }
}
