using System;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Manager.Avalonia.Services.Scheduler;
using Skua.Shared.Avalonia.ViewModels;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class SchedulerViewModel : BotControlViewModelBase, IDisposable
{
    private readonly ISchedulerService _schedulerService;
    private readonly ISettingsService _settingsService;
    private readonly IDialogService _dialogService;
    private readonly IDispatcherService _dispatcherService;
    private readonly IClipboardService? _clipboardService;
    private readonly Func<ScheduledJob, JobEditorDialogViewModel> _createJobEditor;

    public SchedulerViewModel(
        ISchedulerService schedulerService,
        ISettingsService settingsService,
        IDialogService dialogService,
        IDispatcherService dispatcherService,
        Func<ScheduledJob, JobEditorDialogViewModel> createJobEditor,
        IClipboardService? clipboardService = null)
        : base("Task Scheduler")
    {
        _schedulerService = schedulerService;
        _settingsService = settingsService;
        _dialogService = dialogService;
        _dispatcherService = dispatcherService;
        _createJobEditor = createJobEditor;
        _clipboardService = clipboardService;

        _isSchedulerActive = _schedulerService.IsRunning;
        _autoStartWithManager = _settingsService.Get("SchedulerAutoStart", true);
        _clockFormatIndex = _settingsService.Get("SchedulerUse24HourTime", false) ? 1 : 0;

        RebuildJobs();

        _schedulerService.JobsLoaded += OnJobsLoaded;
        _schedulerService.JobAdded += OnJobAdded;
        _schedulerService.JobRemoved += OnJobRemoved;
        _schedulerService.JobStatusChanged += OnJobStatusChanged;
        _schedulerService.JobLogged += OnJobLogged;
        _schedulerService.JobExecutionRecorded += OnJobExecutionRecorded;
        _schedulerService.JobCompleted += OnJobCompleted;
        _schedulerService.Tick += OnSchedulerTick;
    }

    public ObservableCollection<ScheduledJobViewModel> Jobs { get; } = new();

    [ObservableProperty]
    private ScheduledJobViewModel? _selectedJob;

    [ObservableProperty]
    private bool _isSchedulerActive;

    partial void OnIsSchedulerActiveChanged(bool value)
    {
        if (value)
            _schedulerService.Resume();
        else
            _schedulerService.Pause();

        OnPropertyChanged(nameof(EngineStatusText));
        OnPropertyChanged(nameof(EngineStatusKind));
    }

    public string EngineStatusText => IsSchedulerActive ? "Engine Active" : "Engine Paused";
    public JobStatusKind EngineStatusKind => IsSchedulerActive ? JobStatusKind.Running : JobStatusKind.Disabled;

    [ObservableProperty]
    private bool _autoStartWithManager;

    partial void OnAutoStartWithManagerChanged(bool value)
    {
        _settingsService.Set("SchedulerAutoStart", value);
    }

    [ObservableProperty]
    private int _clockFormatIndex;

    partial void OnClockFormatIndexChanged(int value)
    {
        bool use24H = value == 1;
        _settingsService.Set("SchedulerUse24HourTime", use24H);
        foreach (ScheduledJobViewModel job in Jobs)
            job.RefreshDisplayStrings(true, use24H);
    }

    [RelayCommand]
    private void AddJob()
    {
        ScheduledJob newJob = new()
        {
            Name = $"Task #{Jobs.Count + 1}",
            IsEnabled = true
        };

        JobEditorDialogViewModel dialogVm = _createJobEditor(newJob);

        if (_dialogService.ShowDialog(dialogVm, "Add Scheduled Task") == true)
        {
            _schedulerService.AddJob(newJob);
            ClockFormatIndex = _settingsService.Get("SchedulerUse24HourTime", false) ? 1 : 0;
        }
    }

    [RelayCommand]
    private void EditJob(ScheduledJobViewModel? jobVm)
    {
        jobVm ??= SelectedJob;
        if (jobVm == null) return;

        JobEditorDialogViewModel dialogVm = _createJobEditor(jobVm.Job);

        if (_dialogService.ShowDialog(dialogVm, $"Edit Task: {jobVm.Name}") == true)
        {
            if (jobVm.Job.IsEnabled)
                jobVm.Job.NextRunTime = ScheduleTriggerCalculator.CalculateNextRun(jobVm.Job.Trigger, DateTime.Now);
            jobVm.RefreshFromJob();
            _schedulerService.SaveJobs();
            ClockFormatIndex = _settingsService.Get("SchedulerUse24HourTime", false) ? 1 : 0;
        }
    }

    [RelayCommand]
    private void DuplicateJob(ScheduledJobViewModel? jobVm)
    {
        jobVm ??= SelectedJob;
        if (jobVm == null) return;

        ScheduledJob copy = ScheduledJobStore.DuplicateJob(jobVm.Job);
        _schedulerService.AddJob(copy);
    }

    [RelayCommand]
    private void DeleteJob(ScheduledJobViewModel? jobVm)
    {
        jobVm ??= SelectedJob;
        if (jobVm == null) return;

        if (_dialogService.ShowMessageBox($"Are you sure you want to delete scheduled task '{jobVm.Name}'?", "Delete Task", true) == true)
            _schedulerService.RemoveJob(jobVm.Job);
    }

    private ScheduledJobViewModel CreateJobVm(ScheduledJob job) =>
        new(job, _schedulerService, _settingsService, _clipboardService, _dispatcherService);

    private ScheduledJobViewModel? FindJobVm(Guid jobId) =>
        Jobs.FirstOrDefault(j => j.Job.Id == jobId);

    private void RebuildJobs()
    {
        Jobs.Clear();
        foreach (ScheduledJob job in _schedulerService.Jobs)
            Jobs.Add(CreateJobVm(job));
    }

    private void OnJobsLoaded() => _dispatcherService.Invoke(RebuildJobs);

    private void OnJobAdded(ScheduledJob job) => _dispatcherService.Invoke(() => Jobs.Add(CreateJobVm(job)));

    private void OnJobRemoved(Guid jobId) => _dispatcherService.Invoke(() =>
    {
        if (FindJobVm(jobId) is { } vm)
            Jobs.Remove(vm);
    });

    private void OnJobStatusChanged(Guid jobId, string status, JobStatusKind kind) =>
        _dispatcherService.Invoke(() => FindJobVm(jobId)?.SetStatus(status, kind));

    private void OnJobLogged(Guid jobId, string message) =>
        _dispatcherService.Invoke(() => FindJobVm(jobId)?.AddLog(message));

    private void OnJobExecutionRecorded(Guid jobId, DateTime startTime, DateTime endTime, string status, string? message) =>
        _dispatcherService.Invoke(() => FindJobVm(jobId)?.RecordExecution(startTime, endTime, status, message));

    private void OnJobCompleted(Guid jobId, bool disableOnce) => _dispatcherService.Invoke(() =>
    {
        if (FindJobVm(jobId) is not { } vm)
            return;
        if (disableOnce)
            vm.IsEnabled = false;
        vm.RefreshDisplayStrings();
    });

    private void OnSchedulerTick() => _dispatcherService.Invoke(() =>
    {
        foreach (ScheduledJobViewModel jobVm in Jobs.ToList())
            jobVm.RefreshCountdown();
    });

    public void Dispose()
    {
        _schedulerService.JobsLoaded -= OnJobsLoaded;
        _schedulerService.JobAdded -= OnJobAdded;
        _schedulerService.JobRemoved -= OnJobRemoved;
        _schedulerService.JobStatusChanged -= OnJobStatusChanged;
        _schedulerService.JobLogged -= OnJobLogged;
        _schedulerService.JobExecutionRecorded -= OnJobExecutionRecorded;
        _schedulerService.JobCompleted -= OnJobCompleted;
        _schedulerService.Tick -= OnSchedulerTick;
    }
}
