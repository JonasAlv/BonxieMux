using Skua.Core.Models;
using System;
using System.IO;
using System.Linq;

namespace Skua.Manager.Avalonia.Services.Scheduler;

public enum JobStatusKind
{
    Disabled,
    Scheduled,
    Running,
    Waiting,
    Stopped
}

public enum ScheduleLogCategory
{
    Info,
    Start,
    Error,
    Success,
    Step,
    Wait,
    Retry,
    Stop,
    Client,
    Army
}

public enum ExecutionStatusKind
{
    Info,
    Completed,
    Failed,
    Aborted,
    Running
}

/// <summary>
/// Pure, UI-free formatting and log-classification helpers for scheduled jobs and execution history.
/// </summary>
public static class ScheduleDisplayFormatter
{
    public static (ScheduleLogCategory Category, string Badge, string Message, bool IsEmphasized) ClassifyLogEntry(string rawMessage)
    {
        string trimmed = rawMessage.Trim();

        if (trimmed.StartsWith("--- Job") || (trimmed.StartsWith("---") && trimmed.EndsWith("---")))
            return (ScheduleLogCategory.Start, "START", trimmed.Trim('-', ' '), true);

        if (trimmed.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("abnormally with code", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Failed to", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("timed out after", StringComparison.OrdinalIgnoreCase))
        {
            string message = trimmed.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase)
                ? trimmed.Substring(6).Trim()
                : trimmed;
            return (ScheduleLogCategory.Error, "ERROR", message, true);
        }

        if (trimmed.Contains("finished successfully", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("All sequential script steps completed", StringComparison.OrdinalIgnoreCase))
            return (ScheduleLogCategory.Success, "SUCCESS", trimmed, true);

        if (trimmed.Contains("Starting '", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("[Script ", StringComparison.OrdinalIgnoreCase))
            return (ScheduleLogCategory.Step, "STEP", trimmed, true);

        if (trimmed.Contains("Cooldown", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Waiting for", StringComparison.OrdinalIgnoreCase))
            return (ScheduleLogCategory.Wait, "WAIT", trimmed, false);

        if (trimmed.Contains("Retrying", StringComparison.OrdinalIgnoreCase))
            return (ScheduleLogCategory.Retry, "RETRY", trimmed, true);

        if (trimmed.Contains("stopped by user", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Execution cancelled", StringComparison.OrdinalIgnoreCase))
            return (ScheduleLogCategory.Stop, "STOP", trimmed, true);

        if (trimmed.Contains("Client process", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("Launching client", StringComparison.OrdinalIgnoreCase))
            return (ScheduleLogCategory.Client, "CLIENT", trimmed, false);

        if (trimmed.Contains("Army Queue", StringComparison.OrdinalIgnoreCase))
            return (ScheduleLogCategory.Army, "ARMY", trimmed, false);

        return (ScheduleLogCategory.Info, "INFO", trimmed, false);
    }

    public static (string Timestamp, string Message) SplitTimestampedLogLine(string line, DateTime fallbackTimestamp)
    {
        if (line.StartsWith('[') && line.Length >= 10 && line[9] == ']')
            return (line.Substring(1, 8), line.Substring(10).Trim());

        return (fallbackTimestamp.ToString("HH:mm:ss"), line);
    }

    public static ExecutionStatusKind ClassifyExecutionStatus(string? status)
    {
        return (status ?? string.Empty).ToLowerInvariant() switch
        {
            "completed" or "success" => ExecutionStatusKind.Completed,
            "failed" or "error" => ExecutionStatusKind.Failed,
            "stopped" or "cancelled" or "aborted" => ExecutionStatusKind.Aborted,
            "running" => ExecutionStatusKind.Running,
            _ => ExecutionStatusKind.Info
        };
    }

    public static (string Display, string Tooltip) FormatTarget(ScheduledJob job)
    {
        string display = job.Target.TargetType switch
        {
            ScheduleTargetType.SingleAccount => $"Account: {job.Target.TargetName ?? "None"}",
            ScheduleTargetType.AccountGroup => $"Group: {job.Target.TargetName ?? "None"}",
            ScheduleTargetType.ArmyQueuePreset => $"Army Preset: {job.Target.TargetName ?? "None"}",
            ScheduleTargetType.MultipleAccounts => $"{job.Target.TargetAccounts.Count} Accounts",
            _ => "Unknown Target"
        };

        string tooltip = job.Target.TargetType switch
        {
            ScheduleTargetType.SingleAccount => $"Target: Single Account ({job.Target.TargetName ?? "None"})\nServer: {job.Target.Server ?? "Twilly"}",
            ScheduleTargetType.AccountGroup => $"Target: Account Group ({job.Target.TargetName ?? "None"})\nServer: {job.Target.Server ?? "Twilly"}",
            ScheduleTargetType.ArmyQueuePreset => $"Target: Army Queue Preset ({job.Target.TargetName ?? "None"})",
            ScheduleTargetType.MultipleAccounts => $"Target: {job.Target.TargetAccounts.Count} Accounts\nAccounts: {string.Join(", ", job.Target.TargetAccounts)}\nServer: {job.Target.Server ?? "Twilly"}",
            _ => "No target specified"
        };

        return (display, tooltip);
    }

    public static (string Display, string Tooltip) FormatPipeline(ScheduledJob job)
    {
        string display = job.Pipeline.PipelineMode switch
        {
            SchedulePipelineMode.PlaylistFile => !string.IsNullOrWhiteSpace(job.Pipeline.PlaylistPath)
                ? $"Playlist: {Path.GetFileName(job.Pipeline.PlaylistPath)}"
                : "Playlist: None selected",
            SchedulePipelineMode.CustomSteps => job.Pipeline.Steps.Count == 1 ? "1 Script" : $"{job.Pipeline.Steps.Count} Scripts",
            _ => "No Scripts Configured"
        };

        string tooltip = job.Pipeline.PipelineMode switch
        {
            SchedulePipelineMode.PlaylistFile => !string.IsNullOrWhiteSpace(job.Pipeline.PlaylistPath)
                ? $"Playlist File:\n{job.Pipeline.PlaylistPath}"
                : "No playlist file selected",
            SchedulePipelineMode.CustomSteps => job.Pipeline.Steps.Count > 0
                ? "Configured Scripts in Sequence:\n" + string.Join(Environment.NewLine, job.Pipeline.Steps.Select((s, i) => $"{i + 1}. {(!string.IsNullOrWhiteSpace(s.Name) ? s.Name : Path.GetFileNameWithoutExtension(s.ScriptPath))}"))
                : "No scripts configured",
            _ => "No scripts configured"
        };

        return (display, tooltip);
    }

    public static (string Display, string Tooltip) FormatTrigger(ScheduleTriggerConfig trigger, bool use24H)
    {
        string timeStr = FormatTimeOfDay(trigger.TimeOfDay, use24H);

        string display = trigger.TriggerType switch
        {
            ScheduleTriggerType.Once => trigger.SpecificDateTime.HasValue
                ? $"Once at {FormatDateTime(trigger.SpecificDateTime.Value.LocalDateTime, use24H)}"
                : "Once (Date not set)",
            ScheduleTriggerType.Daily => $"Daily at {timeStr}",
            ScheduleTriggerType.Weekly => $"Weekly ({(trigger.DaysOfWeek.Count == 7 ? "Everyday" : string.Join(", ", trigger.DaysOfWeek.Select(d => d.ToString().Substring(0, 3))))}) at {timeStr}",
            ScheduleTriggerType.Interval => $"Every {trigger.IntervalMinutes} minutes",
            ScheduleTriggerType.DailyResetSync => trigger.ServerResetOffsetMinutes == 0
                ? "Daily Reset (00:00 EST)"
                : trigger.ServerResetOffsetMinutes > 0
                    ? $"Daily Reset +{trigger.ServerResetOffsetMinutes}m (EST)"
                    : $"Daily Reset {trigger.ServerResetOffsetMinutes}m (EST)",
            ScheduleTriggerType.WeeklyResetSync => trigger.ServerResetOffsetMinutes == 0
                ? "Weekly Reset (Fri 00:00 EST)"
                : trigger.ServerResetOffsetMinutes > 0
                    ? $"Weekly Reset +{trigger.ServerResetOffsetMinutes}m (EST)"
                    : $"Weekly Reset {trigger.ServerResetOffsetMinutes}m (EST)",
            _ => "Manual"
        };

        string tooltip = trigger.TriggerType switch
        {
            ScheduleTriggerType.Once => trigger.SpecificDateTime.HasValue
                ? $"Runs once on: {FormatDateTimeFull(trigger.SpecificDateTime.Value.LocalDateTime, use24H)}"
                : "One-time execution",
            ScheduleTriggerType.Daily => $"Recurring daily at {timeStr} local time.",
            ScheduleTriggerType.Weekly => $"Runs weekly on: {string.Join(", ", trigger.DaysOfWeek)} at {timeStr} local time.",
            ScheduleTriggerType.Interval => $"Runs continuously every {trigger.IntervalMinutes} minutes.",
            ScheduleTriggerType.DailyResetSync => $"Synchronized with AQWorlds Daily Server Reset (Midnight 00:00 EST / UTC-5).\nOffset: {trigger.ServerResetOffsetMinutes} minute(s).",
            ScheduleTriggerType.WeeklyResetSync => $"Synchronized with AQWorlds Weekly Server Reset (Friday Midnight 00:00 EST / UTC-5, when Ultra Boss insignias & weekly quests refresh).\nOffset: {trigger.ServerResetOffsetMinutes} minute(s).",
            _ => "Schedule trigger"
        };

        return (display, tooltip);
    }

    public static (string Countdown, string FormattedNextRun) FormatNextRun(DateTime nextRunTime, DateTime now, bool use24H)
    {
        TimeSpan delta = nextRunTime - now;
        string countdown;
        if (delta.TotalSeconds <= 0)
            countdown = "Due Now";
        else if (delta.TotalDays >= 1)
            countdown = $"In {(int)delta.TotalDays}d {delta.Hours}h";
        else if (delta.TotalHours >= 1)
            countdown = $"In {(int)delta.TotalHours}h {delta.Minutes}m";
        else if (delta.Minutes >= 1)
            countdown = $"In {delta.Minutes}m {delta.Seconds:D2}s";
        else
            countdown = $"In {delta.Seconds}s";

        string formatted = use24H
            ? $"{nextRunTime:ddd, MMM d @ HH:mm:ss}"
            : $"{nextRunTime:ddd, MMM d @ h:mm:ss tt}";

        return (countdown, formatted);
    }

    public static (string Summary, string DisplayText, string TooltipText) FormatLastRun(ScheduledJob job, bool use24H)
    {
        if (!job.LastRunTime.HasValue)
            return ("Last Run: Never", "Last Run: Never", "This task has not been executed yet.");

        string durStr = job.LastDuration.HasValue
            ? $" · {(int)job.LastDuration.Value.TotalMinutes}m {job.LastDuration.Value.Seconds}s"
            : string.Empty;
        string resStr = !string.IsNullOrWhiteSpace(job.LastResult) ? $" · {job.LastResult}" : string.Empty;
        string timePart = use24H ? $"{job.LastRunTime.Value:MMM d, HH:mm}" : $"{job.LastRunTime.Value:MMM d, h:mm tt}";

        string summary = $"Last Run: {timePart}{durStr}{resStr}";
        string display = $"Last Run: {timePart}{resStr}";
        string tooltip = $"Last executed on: {FormatDateTimeFull(job.LastRunTime.Value, use24H)}\nStatus: {job.LastResult ?? "Completed"}\nDuration: {(job.LastDuration.HasValue ? $"{(int)job.LastDuration.Value.TotalMinutes}m {job.LastDuration.Value.Seconds}s" : "N/A")}";

        return (summary, display, tooltip);
    }

    public static string FormatExecutionDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
            return $"{(int)duration.TotalHours}h {duration.Minutes}m {duration.Seconds}s";
        if (duration.TotalMinutes >= 1)
            return $"{(int)duration.TotalMinutes}m {duration.Seconds}s";
        return $"{Math.Max(0, duration.Seconds)}s";
    }

    public static (string FormattedTime, string FullTime) FormatExecutionTimestamp(DateTime timestamp, bool use24H)
    {
        string formatted = use24H ? timestamp.ToString("MMM d, HH:mm") : timestamp.ToString("MMM d, h:mm tt");
        string full = FormatDateTimeFull(timestamp, use24H);
        return (formatted, full);
    }

    private static string FormatTimeOfDay(TimeSpan tod, bool use24H)
    {
        DateTime dt = DateTime.Today.Add(tod);
        return use24H ? dt.ToString("HH:mm") : dt.ToString("h:mm tt");
    }

    private static string FormatDateTime(DateTime dt, bool use24H)
        => use24H ? dt.ToString("yyyy-MM-dd HH:mm") : dt.ToString("yyyy-MM-dd h:mm tt");

    private static string FormatDateTimeFull(DateTime dt, bool use24H)
        => use24H ? dt.ToString("dddd, MMMM d, yyyy HH:mm:ss") : dt.ToString("dddd, MMMM d, yyyy h:mm:ss tt");
}
