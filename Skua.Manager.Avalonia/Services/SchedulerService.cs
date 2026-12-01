using Avalonia.Threading;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Manager.Avalonia.Services.Scheduler;
using Skua.Manager.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Timer = System.Timers.Timer;

namespace Skua.Manager.Avalonia.Services;

/// <summary>
/// Slim scheduler coordinator owning the 1s tick timer, running-job cancellation map,
/// and UI-bound <see cref="Jobs"/> collection while delegating trigger math, persistence,
/// and execution to <see cref="ScheduleTriggerCalculator"/>, <see cref="ScheduledJobStore"/>,
/// and <see cref="ScheduledJobExecutor"/>.
/// </summary>
public sealed class SchedulerService : ISchedulerService, IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IClipboardService? _clipboardService;
    private readonly ScheduledJobStore _jobStore;
    private readonly ScheduledJobExecutor _executor;
    private readonly Timer _tickTimer;
    private readonly Dictionary<Guid, CancellationTokenSource> _runningJobTokens = new();
    private readonly object _lock = new();
    private bool _isEvaluating;

    public bool IsRunning { get; private set; } = true;
    public ObservableCollection<ScheduledJobViewModel> Jobs { get; } = new();

    public SchedulerService(
        ISettingsService settingsService,
        ScheduledJobStore jobStore,
        ScheduledJobExecutor executor,
        IClipboardService? clipboardService = null)
    {
        _settingsService = settingsService;
        _clipboardService = clipboardService;
        _jobStore = jobStore;
        _executor = executor;

        LoadJobs();

        _tickTimer = new Timer
        {
            Interval = 1000,
            AutoReset = true
        };
        _tickTimer.Elapsed += OnTimerTick!;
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
        job.NextRunTime = CalculateNextRun(job.Trigger, DateTime.Now);
        ScheduledJobViewModel vm = new(job, this, _settingsService, _clipboardService);
        Dispatcher.UIThread.Post(() =>
        {
            Jobs.Add(vm);
            SaveJobs();
        });
    }

    public void RemoveJob(ScheduledJobViewModel jobVm)
    {
        AbortJob(jobVm);
        Dispatcher.UIThread.Post(() =>
        {
            Jobs.Remove(jobVm);
            SaveJobs();
        });
    }

    public ScheduledJob DuplicateJob(ScheduledJob job) => ScheduledJobStore.DuplicateJob(job);

    public DateTime CalculateNextRun(ScheduleTriggerConfig trigger, DateTime fromLocal)
        => ScheduleTriggerCalculator.CalculateNextRun(trigger, fromLocal);

    public async Task RunJobNowAsync(ScheduledJobViewModel jobVm)
    {
        if (jobVm.IsRunning)
            return;

        await Task.Run(() => ExecuteJobAsync(jobVm, isManualTrigger: true));
    }

    public void AbortJob(ScheduledJobViewModel jobVm)
    {
        lock (_lock)
        {
            if (_runningJobTokens.TryGetValue(jobVm.Job.Id, out CancellationTokenSource? cts))
            {
                try { cts.Cancel(); } catch { }
                _runningJobTokens.Remove(jobVm.Job.Id);
            }
        }

        jobVm.SetStatus("Stopped", JobStatusKind.Stopped);
        jobVm.AddLog("Job manually stopped by user.");
    }

    public void SaveJobs()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(SaveJobs);
            return;
        }

        _jobStore.SaveJobs(Jobs.Select(j => j.Job).ToList());
    }

    public void LoadJobs()
    {
        List<ScheduledJob> list = _jobStore.LoadJobs();
        if (list.Count == 0)
            return;

        Jobs.Clear();
        foreach (ScheduledJob job in list)
        {
            if (job.IsEnabled && (!job.NextRunTime.HasValue || job.NextRunTime.Value < DateTime.Now))
                job.NextRunTime = CalculateNextRun(job.Trigger, DateTime.Now);

            Jobs.Add(new ScheduledJobViewModel(job, this, _settingsService, _clipboardService));
        }
    }

    private void OnTimerTick(object? sender, System.Timers.ElapsedEventArgs e)
    {
        if (!IsRunning || _isEvaluating)
            return;

        _isEvaluating = true;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (!IsRunning)
                    return;

                DateTime now = DateTime.Now;
                foreach (ScheduledJobViewModel jobVm in Jobs.ToList())
                {
                    jobVm.RefreshCountdown();

                    if (!jobVm.IsEnabled || jobVm.IsRunning)
                        continue;

                    if (!jobVm.Job.NextRunTime.HasValue)
                    {
                        jobVm.Job.NextRunTime = CalculateNextRun(jobVm.Job.Trigger, now);
                        continue;
                    }

                    if (now >= jobVm.Job.NextRunTime.Value)
                        _ = Task.Run(() => ExecuteJobAsync(jobVm, isManualTrigger: false));
                }
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"[SchedulerService] Tick error: {ex.Message}");
            }
            finally
            {
                _isEvaluating = false;
            }
        });
    }

    private async Task ExecuteJobAsync(ScheduledJobViewModel jobVm, bool isManualTrigger)
    {
        Guid jobId = jobVm.Job.Id;
        CancellationTokenSource cts = new();
        lock (_lock)
        {
            if (_runningJobTokens.ContainsKey(jobId))
                return;
            _runningJobTokens[jobId] = cts;
        }

        CancellationToken token = cts.Token;
        DateTime startTime = DateTime.Now;
        string finalStatus = "Completed";
        string? finalMessage = null;
        JobViewModelObserver observer = new(jobVm);

        try
        {
            Dispatcher.UIThread.Post(() => jobVm.SetStatus("Running", JobStatusKind.Running));
            jobVm.AddLog($"--- Job '{jobVm.Name}' Started {(isManualTrigger ? "(Manual Run)" : "(Scheduled)")} ---");

            await _executor.ExecuteAsync(jobVm.Job, observer, token);

            finalStatus = "Completed";
            finalMessage = "All scripts finished successfully.";
            jobVm.AddLog($"Job '{jobVm.Name}' finished successfully.");
        }
        catch (OperationCanceledException)
        {
            finalStatus = "Aborted";
            finalMessage = "Execution cancelled.";
            jobVm.AddLog("Execution cancelled.");
        }
        catch (Exception ex)
        {
            finalStatus = "Failed";
            finalMessage = ex.Message;
            jobVm.AddLog($"ERROR: {ex.Message}");
        }
        finally
        {
            lock (_lock)
            {
                _runningJobTokens.Remove(jobId);
                cts.Dispose();
            }

            DateTime endTime = DateTime.Now;
            jobVm.RecordExecution(startTime, endTime, finalStatus, finalMessage);

            bool disableOnce = jobVm.Job.Trigger.TriggerType == ScheduleTriggerType.Once;
            if (disableOnce)
                jobVm.Job.NextRunTime = null;
            else
                jobVm.Job.NextRunTime = CalculateNextRun(jobVm.Job.Trigger, DateTime.Now);

            Dispatcher.UIThread.Post(() =>
            {
                if (disableOnce)
                    jobVm.IsEnabled = false;
                jobVm.RefreshDisplayStrings();
                SaveJobs();
            });
        }
    }

    public void Dispose()
    {
        Stop();
        _tickTimer.Dispose();
    }

    private sealed class JobViewModelObserver(ScheduledJobViewModel vm) : IScheduledJobObserver
    {
        public void OnLog(string message) => vm.AddLog(message);
        public void OnStatusChanged(string status, JobStatusKind kind) => vm.SetStatus(status, kind);
    }
}
