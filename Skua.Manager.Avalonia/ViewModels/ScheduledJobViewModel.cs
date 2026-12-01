using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Manager.Avalonia.Services;
using Skua.Manager.Avalonia.Services.Scheduler;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class ScheduledJobViewModel : ObservableObject
{
    private readonly ISchedulerService _schedulerService;
    private readonly ISettingsService? _settingsService;
    private readonly IClipboardService? _clipboardService;

    public ScheduledJob Job { get; }

    public ScheduledJobViewModel(
        ScheduledJob job,
        ISchedulerService schedulerService,
        ISettingsService? settingsService = null,
        IClipboardService? clipboardService = null)
    {
        Job = job;
        _schedulerService = schedulerService;
        _settingsService = settingsService;
        _clipboardService = clipboardService;
        _isEnabled = job.IsEnabled;
        _name = job.Name;
        _description = job.Description;

        History = new ObservableCollection<ScheduleExecutionItemViewModel>(
            (job.History ?? new()).Select(r => new ScheduleExecutionItemViewModel(r, _settingsService, SelectExecution))
        );
        LiveLogs = new ObservableCollection<string>();
        StructuredLogs = new ObservableCollection<ScheduleLogEntry>();

        RefreshDisplayStrings(true);
    }

    [ObservableProperty]
    private string _name;

    partial void OnNameChanged(string value)
    {
        Job.Name = value;
        _schedulerService.SaveJobs();
    }

    [ObservableProperty]
    private string? _description;

    partial void OnDescriptionChanged(string? value)
    {
        Job.Description = value;
        _schedulerService.SaveJobs();
    }

    [ObservableProperty]
    private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value)
    {
        Job.IsEnabled = value;
        RefreshDisplayStrings();
        _schedulerService.SaveJobs();
    }

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private bool _isExpanded;

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ExpandIconKind));
    }

    public Skua.Shared.Avalonia.Controls.Icons.CodiconKind ExpandIconKind => IsExpanded
        ? Skua.Shared.Avalonia.Controls.Icons.CodiconKind.ChevronUp
        : Skua.Shared.Avalonia.Controls.Icons.CodiconKind.ChevronDown;

    [ObservableProperty]
    private string _statusText = "Idle";

    [ObservableProperty]
    private IBrush _statusBrush = ScheduleThemePalette.ResolveJobStatus(JobStatusKind.Disabled);

    [ObservableProperty]
    private string _nextRunCountdownText = string.Empty;

    [ObservableProperty]
    private string _nextRunFormatted = string.Empty;

    [ObservableProperty]
    private string _targetDisplayText = string.Empty;

    [ObservableProperty]
    private string _targetTooltipText = string.Empty;

    [ObservableProperty]
    private string _pipelineDisplayText = string.Empty;

    [ObservableProperty]
    private string _scriptsTooltipText = string.Empty;

    [ObservableProperty]
    private string _triggerDisplayText = string.Empty;

    [ObservableProperty]
    private string _triggerTooltipText = string.Empty;

    [ObservableProperty]
    private string _lastRunSummary = "Last Run: Never";

    [ObservableProperty]
    private string _lastRunDisplayText = "Last Run: Never";

    [ObservableProperty]
    private string _lastRunTooltipText = "This task has not been executed yet.";

    public ObservableCollection<ScheduleExecutionItemViewModel> History { get; }
    public ObservableCollection<string> LiveLogs { get; }
    public ObservableCollection<ScheduleLogEntry> StructuredLogs { get; }

    [ObservableProperty]
    private ScheduleExecutionItemViewModel? _selectedExecution;

    partial void OnSelectedExecutionChanged(ScheduleExecutionItemViewModel? value)
    {
        foreach (var item in History)
            item.IsSelected = (item == value);

        OnPropertyChanged(nameof(IsViewingHistoricalRun));
        OnPropertyChanged(nameof(ActiveLogs));
        OnPropertyChanged(nameof(ActiveLogsCountText));
        OnPropertyChanged(nameof(ActiveConsoleTitle));
        OnPropertyChanged(nameof(HasActiveLogs));
    }

    public bool IsViewingHistoricalRun => SelectedExecution != null;

    public ObservableCollection<ScheduleLogEntry> ActiveLogs => 
        SelectedExecution != null ? SelectedExecution.ExecutionLogs : StructuredLogs;

    public bool HasActiveLogs => ActiveLogs.Count > 0;

    public string ActiveLogsCountText => ActiveLogs.Count > 0 ? $"{ActiveLogs.Count}" : string.Empty;

    public string ActiveConsoleTitle => SelectedExecution != null
        ? $"Logs for Run · {SelectedExecution.FormattedTime}"
        : "Live Output & Diagnostics";

    [RelayCommand]
    public void SelectExecution(ScheduleExecutionItemViewModel? item)
    {
        if (SelectedExecution == item)
            SelectedExecution = null;
        else
            SelectedExecution = item;
    }

    [RelayCommand]
    public void ReturnToLiveLogs()
    {
        SelectedExecution = null;
    }

    public bool HasHistory => History.Count > 0;
    public bool HasStructuredLogs => StructuredLogs.Count > 0;
    public string HistoryCountText => History.Count > 0 ? $"{History.Count}" : string.Empty;
    public string LogsCountText => StructuredLogs.Count > 0 ? $"{StructuredLogs.Count}" : string.Empty;

    [ObservableProperty]
    private string _copyLogsButtonText = "Copy";

    public void AddLog(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        string timeStr = DateTime.Now.ToString("HH:mm:ss");
        string rawLine = $"[{timeStr}] {message}";
        var entry = CreateLogEntry(timeStr, message);

        Dispatcher.UIThread.Post(() =>
        {
            LiveLogs.Add(rawLine);
            if (LiveLogs.Count > 150)
                LiveLogs.RemoveAt(0);

            StructuredLogs.Add(entry);
            if (StructuredLogs.Count > 150)
                StructuredLogs.RemoveAt(0);

            OnPropertyChanged(nameof(HasStructuredLogs));
            OnPropertyChanged(nameof(LogsCountText));
            if (!IsViewingHistoricalRun)
            {
                OnPropertyChanged(nameof(ActiveLogs));
                OnPropertyChanged(nameof(ActiveLogsCountText));
                OnPropertyChanged(nameof(HasActiveLogs));
            }
        });
    }

    public static ScheduleLogEntry CreateLogEntry(string timestamp, string message)
    {
        (ScheduleLogCategory category, string badge, string displayMessage, bool isEmphasized) =
            ScheduleDisplayFormatter.ClassifyLogEntry(message);
        (IBrush fgColor, IBrush badgeBg, IBrush badgeText) =
            ScheduleThemePalette.ResolveLogCategory(category);

        return new ScheduleLogEntry
        {
            Timestamp = timestamp,
            Category = badge,
            Message = displayMessage,
            ForegroundColor = fgColor,
            BadgeBgColor = badgeBg,
            BadgeTextColor = badgeText,
            FontWeight = isEmphasized ? FontWeight.SemiBold : FontWeight.Normal
        };
    }

    public void RecordExecution(DateTime startTime, DateTime endTime, string status, string? message)
    {
        TimeSpan duration = endTime - startTime;
        var record = new ScheduleExecutionRecord
        {
            Id = Guid.NewGuid(),
            Timestamp = startTime,
            Duration = duration,
            Status = status,
            Message = message,
            Logs = LiveLogs.TakeLast(100).ToList()
        };

        Job.LastRunTime = startTime;
        Job.LastDuration = duration;
        Job.LastResult = status;

        var itemVm = new ScheduleExecutionItemViewModel(record, _settingsService, SelectExecution);

        Dispatcher.UIThread.Post(() =>
        {
            History.Insert(0, itemVm);
            if (History.Count > 20)
                History.RemoveAt(History.Count - 1);

            Job.History = History.Select(h => h.Record).ToList();
            OnPropertyChanged(nameof(HasHistory));
            OnPropertyChanged(nameof(HistoryCountText));
            RefreshDisplayStrings(true);
            _schedulerService.SaveJobs();
        });
    }

    public void SetStatus(string status, JobStatusKind kind)
    {
        StatusText = status;
        StatusBrush = ScheduleThemePalette.ResolveJobStatus(kind);
        IsRunning = status.StartsWith("Running", StringComparison.OrdinalIgnoreCase);
    }

    public void RefreshFromJob()
    {
        if (Name != Job.Name)
            Name = Job.Name;
        if (Description != Job.Description)
            Description = Job.Description;
        if (IsEnabled != Job.IsEnabled)
            IsEnabled = Job.IsEnabled;

        RefreshDisplayStrings(true);
    }

    public void RefreshDisplayStrings() => RefreshDisplayStrings(true, null);

    public void RefreshCountdown()
    {
        if (!IsEnabled)
        {
            if (NextRunCountdownText != "Disabled")
                NextRunCountdownText = "Disabled";
            if (NextRunFormatted != "Schedule paused")
                NextRunFormatted = "Schedule paused";
            return;
        }

        if (Job.NextRunTime.HasValue)
        {
            bool use24H = _settingsService?.Get("SchedulerUse24HourTime", false) ?? false;
            (NextRunCountdownText, NextRunFormatted) = ScheduleDisplayFormatter.FormatNextRun(Job.NextRunTime.Value, DateTime.Now, use24H);
            if (!IsRunning && StatusText != "Scheduled")
                SetStatus("Scheduled", JobStatusKind.Scheduled);
        }
    }

    public void RefreshDisplayStrings(bool fullRefresh, bool? override24H = null)
    {
        if (Name != Job.Name)
            Name = Job.Name;
        if (Description != Job.Description)
            Description = Job.Description;
        if (IsEnabled != Job.IsEnabled)
            IsEnabled = Job.IsEnabled;

        bool use24H = override24H ?? (_settingsService?.Get("SchedulerUse24HourTime", false) ?? false);
        (TargetDisplayText, TargetTooltipText) = ScheduleDisplayFormatter.FormatTarget(Job);
        (PipelineDisplayText, ScriptsTooltipText) = ScheduleDisplayFormatter.FormatPipeline(Job);
        (TriggerDisplayText, TriggerTooltipText) = ScheduleDisplayFormatter.FormatTrigger(Job.Trigger, use24H);

        if (!IsEnabled)
        {
            NextRunCountdownText = "Disabled";
            NextRunFormatted = "Schedule paused";
            SetStatus("Disabled", JobStatusKind.Disabled);
        }
        else if (Job.NextRunTime.HasValue)
        {
            (NextRunCountdownText, NextRunFormatted) = ScheduleDisplayFormatter.FormatNextRun(Job.NextRunTime.Value, DateTime.Now, use24H);

            if (!IsRunning)
                SetStatus("Scheduled", JobStatusKind.Scheduled);
        }
        else
        {
            NextRunCountdownText = "Calculating...";
            NextRunFormatted = string.Empty;
        }

        (LastRunSummary, LastRunDisplayText, LastRunTooltipText) = ScheduleDisplayFormatter.FormatLastRun(Job, use24H);

        if (fullRefresh)
        {
            foreach (var h in History)
                h.Refresh(use24H);

            if (SelectedExecution != null)
            {
                SelectedExecution.Refresh(use24H);
                OnPropertyChanged(nameof(ActiveConsoleTitle));
            }
        }
    }

    [RelayCommand]
    private async Task RunNow()
    {
        await _schedulerService.RunJobNowAsync(this);
    }

    [RelayCommand]
    private void StopJob()
    {
        _schedulerService.AbortJob(this);
    }

    [RelayCommand]
    private void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
    }

    [RelayCommand]
    private void ClearLogs()
    {
        LiveLogs.Clear();
        StructuredLogs.Clear();
        OnPropertyChanged(nameof(HasStructuredLogs));
        OnPropertyChanged(nameof(LogsCountText));
        if (!IsViewingHistoricalRun)
        {
            OnPropertyChanged(nameof(ActiveLogs));
            OnPropertyChanged(nameof(ActiveLogsCountText));
            OnPropertyChanged(nameof(HasActiveLogs));
        }
    }

    [RelayCommand]
    private void ClearHistory()
    {
        SelectedExecution = null;
        History.Clear();
        Job.History = new();
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(HistoryCountText));
        RefreshDisplayStrings(true);
        _schedulerService.SaveJobs();
    }

    [RelayCommand]
    private void CopyLogs()
    {
        var logsToCopy = ActiveLogs;
        if (logsToCopy.Count == 0 && LiveLogs.Count == 0)
            return;

        string text = string.Join(Environment.NewLine, logsToCopy.Select(l => l.RawEntry));
        if (string.IsNullOrWhiteSpace(text) && !IsViewingHistoricalRun)
            text = string.Join(Environment.NewLine, LiveLogs);

        if (_clipboardService == null)
            return;

        try
        {
            _clipboardService.SetText(text);
            CopyLogsButtonText = "Copied!";
            _ = Task.Delay(2000).ContinueWith(_ =>
            {
                Dispatcher.UIThread.Post(() => CopyLogsButtonText = "Copy");
            });
        }
        catch
        {
            // Clipboard unavailable in current desktop session; leave button label unchanged.
        }
    }
}
