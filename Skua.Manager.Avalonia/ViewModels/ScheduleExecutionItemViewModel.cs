using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Manager.Avalonia.Services.Scheduler;
using Skua.Shared.Avalonia.Controls.Icons;
using Skua.Shared.Avalonia.Theming;
using System;
using System.Collections.ObjectModel;

namespace Skua.Manager.Avalonia.ViewModels;

internal static class ScheduleThemePalette
{
    public static IBrush ResolveJobStatus(JobStatusKind kind) => kind switch
    {
        JobStatusKind.Running => UiTokens.GetBrush(UiTokens.SkuaSuccessBrush, Brushes.Transparent),
        JobStatusKind.Scheduled => UiTokens.GetBrush(UiTokens.SkuaAccentBrush, Brushes.Transparent),
        JobStatusKind.Waiting => UiTokens.GetBrush(UiTokens.SkuaWarningBrush, Brushes.Transparent),
        JobStatusKind.Stopped => UiTokens.GetBrush(UiTokens.SkuaDangerBrush, Brushes.Transparent),
        _ => UiTokens.GetBrush(UiTokens.SkuaMutedTextBrush, Brushes.Transparent)
    };

    public static (IBrush Foreground, IBrush BadgeBg, IBrush BadgeText) ResolveLogCategory(ScheduleLogCategory category) => category switch
    {
        ScheduleLogCategory.Start => (
            UiTokens.GetBrush(UiTokens.SkuaAccentBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaAccentTintBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaAccentBrush, Brushes.Transparent)),
        ScheduleLogCategory.Error => (
            UiTokens.GetBrush(UiTokens.SkuaDangerBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaDangerTintBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaDangerBrush, Brushes.Transparent)),
        ScheduleLogCategory.Success => (
            UiTokens.GetBrush(UiTokens.SkuaSuccessBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaSuccessTintBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaSuccessBrush, Brushes.Transparent)),
        ScheduleLogCategory.Step => (
            UiTokens.GetBrush(UiTokens.SkuaAccentBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaAccentTintStrongBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaAccentBrush, Brushes.Transparent)),
        ScheduleLogCategory.Wait or ScheduleLogCategory.Retry or ScheduleLogCategory.Stop => (
            UiTokens.GetBrush(UiTokens.SkuaWarningBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaWarningTintBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaWarningBrush, Brushes.Transparent)),
        ScheduleLogCategory.Army => (
            UiTokens.GetBrush(UiTokens.SkuaAccentBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaAccentTintBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaAccentBrush, Brushes.Transparent)),
        ScheduleLogCategory.Client => (
            UiTokens.GetBrush(UiTokens.SkuaMutedTextBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaSurfaceSubtleBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaMutedTextBrush, Brushes.Transparent)),
        _ => (
            UiTokens.GetBrush(UiTokens.SkuaTextBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaSurfaceSubtleBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaMutedTextBrush, Brushes.Transparent))
    };

    public static (IBrush Foreground, IBrush Background, IBrush Border) ResolveExecutionStatus(ExecutionStatusKind kind) => kind switch
    {
        ExecutionStatusKind.Completed => (
            UiTokens.GetBrush(UiTokens.SkuaSuccessBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaSuccessTintBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaSuccessTintBorderBrush, Brushes.Transparent)),
        ExecutionStatusKind.Failed => (
            UiTokens.GetBrush(UiTokens.SkuaDangerBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaDangerTintBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaDangerSoftBorderBrush, Brushes.Transparent)),
        ExecutionStatusKind.Aborted => (
            UiTokens.GetBrush(UiTokens.SkuaWarningBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaWarningTintBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaWarningTintBorderBrush, Brushes.Transparent)),
        ExecutionStatusKind.Running => (
            UiTokens.GetBrush(UiTokens.SkuaAccentBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaAccentTintBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaAccentTintStrongBrush, Brushes.Transparent)),
        _ => (
            UiTokens.GetBrush(UiTokens.SkuaMutedTextBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaSurfaceSubtleBrush, Brushes.Transparent),
            UiTokens.GetBrush(UiTokens.SkuaBorderBrush, Brushes.Transparent))
    };
}

public class ScheduleLogEntry
{
    public string Timestamp { get; init; } = string.Empty;
    public string Category { get; init; } = "INFO";
    public string Message { get; init; } = string.Empty;
    public IBrush ForegroundColor { get; init; } = Brushes.Transparent;
    public IBrush BadgeBgColor { get; init; } = Brushes.Transparent;
    public IBrush BadgeTextColor { get; init; } = Brushes.Transparent;
    public FontWeight FontWeight { get; init; } = FontWeight.Normal;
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

    public IBrush StatusColor => ScheduleThemePalette.ResolveExecutionStatus(_statusKind).Foreground;
    public IBrush StatusBgColor => ScheduleThemePalette.ResolveExecutionStatus(_statusKind).Background;
    public IBrush StatusBorderColor => ScheduleThemePalette.ResolveExecutionStatus(_statusKind).Border;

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
