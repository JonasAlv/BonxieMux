using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Manager.Avalonia.Services;
using Skua.Manager.Avalonia.Services.Accounts;
using Skua.Manager.Avalonia.Services.ArmyQueue;
using Skua.Manager.Avalonia.Services.Scheduler;
using Skua.Manager.Avalonia.Services.Scripts;
using Skua.Manager.Avalonia.Services.Servers;
using Skua.Shared.Avalonia.ViewModels;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class SchedulerViewModel : BotControlViewModelBase
{
    private readonly ISchedulerService _schedulerService;
    private readonly ISettingsService _settingsService;
    private readonly IDialogService _dialogService;
    private readonly Func<ScheduledJob, JobEditorDialogViewModel> _createJobEditor;

    public SchedulerViewModel(
        ISchedulerService schedulerService,
        ISettingsService settingsService,
        IDialogService dialogService,
        Func<ScheduledJob, JobEditorDialogViewModel> createJobEditor)
        : base("Task Scheduler")
    {
        _schedulerService = schedulerService;
        _settingsService = settingsService;
        _dialogService = dialogService;
        _createJobEditor = createJobEditor;

        _isSchedulerActive = _schedulerService.IsRunning;
        _autoStartWithManager = _settingsService.Get("SchedulerAutoStart", true);
        _clockFormatIndex = _settingsService.Get("SchedulerUse24HourTime", false) ? 1 : 0;
    }

    public ObservableCollection<ScheduledJobViewModel> Jobs => _schedulerService.Jobs;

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
        OnPropertyChanged(nameof(EngineStatusBrush));
    }

    public string EngineStatusText => IsSchedulerActive ? "Engine Active" : "Engine Paused";
    public IBrush EngineStatusBrush => ScheduleThemePalette.ResolveJobStatus(IsSchedulerActive ? JobStatusKind.Running : JobStatusKind.Disabled);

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
        foreach (var job in Jobs)
        {
            job.RefreshDisplayStrings(true, use24H);
        }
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
            {
                jobVm.Job.NextRunTime = _schedulerService.CalculateNextRun(jobVm.Job.Trigger, DateTime.Now);
            }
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

        ScheduledJob copy = _schedulerService.DuplicateJob(jobVm.Job);
        _schedulerService.AddJob(copy);
    }

    [RelayCommand]
    private void DeleteJob(ScheduledJobViewModel? jobVm)
    {
        jobVm ??= SelectedJob;
        if (jobVm == null) return;

        if (_dialogService.ShowMessageBox($"Are you sure you want to delete scheduled task '{jobVm.Name}'?", "Delete Task", true) == true)
        {
            _schedulerService.RemoveJob(jobVm);
        }
    }
}
