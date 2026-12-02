using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Manager.Avalonia.Services.Scheduler;
using Skua.Shared.Avalonia.Controls.Icons;
using System;
using System.Collections.ObjectModel;

namespace Skua.Manager.Avalonia.ViewModels;

public class ScheduleLogEntry
{
    public string Timestamp { get; init; } = string.Empty;
    public string Category { get; init; } = "INFO";
    public ScheduleLogCategory CategoryKind { get; init; }
    public string Message { get; init; } = string.Empty;
    public bool IsEmphasized { get; init; }
    public string RawEntry => $"[{Timestamp}] [{Category}] {Message}";
    public override string ToString() => RawEntry;
}

public partial class ScheduleExecutionItemViewModel : ObservableObject
{
    private readonly ISettingsService? _settingsService;
    private readonly Action<ScheduleExecutionItemViewModel>? _onSelect;
    private readonly ExecutionStatusKind _statusKind;

    public ScheduleExecutionRecord Record { get; }

    public ObservableCollection<ScheduleLogEntry> ExecutionLogs { get; } = new();

    public ScheduleExecutionItemViewModel(
        ScheduleExecutionRecord record,
        ISettingsService? settingsService = null,
        Action<ScheduleExecutionItemViewModel>? onSelect = null)
    {
        Record = record;
        _settingsService = settingsService;
        _onSelect = onSelect;
        _statusKind = ScheduleDisplayFormatter.ClassifyExecutionStatus(record.Status);

        PopulateExecutionLogs();
        Refresh();
    }

    private void PopulateExecutionLogs()
    {
        if (Record.Logs != null && Record.Logs.Count > 0)
        {
            foreach (string line in Record.Logs)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                (string timePart, string msgPart) = ScheduleDisplayFormatter.SplitTimestampedLogLine(line, Record.Timestamp);
                ExecutionLogs.Add(ScheduledJobViewModel.CreateLogEntry(timePart, msgPart));
            }
        }

        if (ExecutionLogs.Count == 0)
        {
            string timePart = Record.Timestamp.ToString("HH:mm:ss");
            ExecutionLogs.Add(ScheduledJobViewModel.CreateLogEntry(
                timePart,
                $"--- Execution record: {Record.Status} (Duration: {FormattedDuration}) ---"));

            ExecutionLogs.Add(ScheduledJobViewModel.CreateLogEntry(
                timePart,
                HasMessage
                    ? $"ERROR: {Record.Message}"
                    : $"Run completed with status '{Record.Status}'. No detailed console logs were captured for this session."));
        }
    }

    [ObservableProperty]
    private bool _isSelected;

    [RelayCommand]
    private void Select() => _onSelect?.Invoke(this);

    public string Status => Record.Status ?? "Completed";
    public string? Message => Record.Message;
    public bool HasMessage => !string.IsNullOrWhiteSpace(Record.Message);

    public ExecutionStatusKind StatusKind => _statusKind;

    public CodiconKind StatusIcon => _statusKind switch
    {
        ExecutionStatusKind.Completed => CodiconKind.Pass,
        ExecutionStatusKind.Failed => CodiconKind.Error,
        ExecutionStatusKind.Aborted => CodiconKind.StopCircle,
        ExecutionStatusKind.Running => CodiconKind.Clockface,
        _ => CodiconKind.Info
    };

    public string FormattedDuration => ScheduleDisplayFormatter.FormatExecutionDuration(Record.Duration);

    [ObservableProperty]
    private string _formattedTime = string.Empty;

    [ObservableProperty]
    private string _tooltip = string.Empty;

    public void Refresh(bool? use24H = null)
    {
        bool is24H = use24H ?? (_settingsService?.Get("SchedulerUse24HourTime", false) ?? false);
        (FormattedTime, string fullTime) = ScheduleDisplayFormatter.FormatExecutionTimestamp(Record.Timestamp, is24H);

        Tooltip = $"Execution Time: {fullTime}\nStatus: {Status}\nDuration: {FormattedDuration}" +
                  (HasMessage ? $"\nDetails: {Message}" : string.Empty);
    }
}
