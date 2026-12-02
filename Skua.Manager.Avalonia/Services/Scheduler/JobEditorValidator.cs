using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skua.Manager.Avalonia.Services.Scheduler;

public sealed record JobValidationResult(bool IsValid, string? ErrorTitle = null, string? ErrorMessage = null);

public sealed record JobValidationInput(
    string? Name,
    ScheduleTriggerType TriggerType,
    DateTimeOffset? SpecificDate,
    int TimeHours,
    int TimeMinutes,
    bool HasSelectedDaysOfWeek,
    int IntervalMinutes,
    ScheduleTargetType TargetType,
    string? SelectedAccount,
    IReadOnlyCollection<string> AvailableAccounts,
    string? SelectedGroup,
    IReadOnlyCollection<string> AvailableGroups,
    string? SelectedArmyPreset,
    IReadOnlyCollection<string> AvailableArmyPresets,
    int SelectedMultipleAccountsCount,
    SchedulePipelineMode PipelineMode,
    IReadOnlyList<(string Name, string? ScriptPath)> Steps,
    string? PlaylistPath,
    Func<string, bool>? fileExists = null,
    DateTimeOffset? currentTime = null)
{
    public Func<string, bool> FileExistsCheck { get; } = fileExists ?? File.Exists;
    public DateTimeOffset Now { get; } = currentTime ?? DateTimeOffset.Now;
}

public static class JobEditorValidator
{
    public static JobValidationResult Validate(JobValidationInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
            return Fail("Task Name Required", "Please enter a name for this scheduled task.");

        JobValidationResult triggerResult = ValidateTrigger(input);
        if (!triggerResult.IsValid)
            return triggerResult;

        JobValidationResult targetResult = ValidateTarget(input);
        if (!targetResult.IsValid)
            return targetResult;

        return ValidatePipeline(input);
    }

    private static JobValidationResult ValidateTrigger(JobValidationInput input)
    {
        switch (input.TriggerType)
        {
            case ScheduleTriggerType.Once:
                if (!input.SpecificDate.HasValue)
                    return Fail("Trigger Date Required", "Please select a date for this one-time task.");

                DateTime date = input.SpecificDate.Value.Date;
                DateTime localDateTime = new(date.Year, date.Month, date.Day, Math.Clamp(input.TimeHours, 0, 23), Math.Clamp(input.TimeMinutes, 0, 59), 0);
                if (new DateTimeOffset(localDateTime) <= input.Now)
                    return Fail("Invalid Trigger Date & Time", "The one-time execution date and time must be set in the future.");
                break;

            case ScheduleTriggerType.Weekly:
                if (!input.HasSelectedDaysOfWeek)
                    return Fail("Days Required", "Please select at least one day of the week to run this weekly task.");
                break;

            case ScheduleTriggerType.Interval:
                if (input.IntervalMinutes < 1)
                    return Fail("Invalid Interval", "Repeat interval must be at least 1 minute.");
                break;
        }

        return new(true);
    }

    private static JobValidationResult ValidateTarget(JobValidationInput input)
    {
        switch (input.TargetType)
        {
            case ScheduleTargetType.SingleAccount:
                if (string.IsNullOrWhiteSpace(input.SelectedAccount) || !input.AvailableAccounts.Contains(input.SelectedAccount))
                    return Fail("Account Required", "Please select an account to run this task on.\nIf you don't have any accounts added, please add one in the Account Manager tab first.");
                break;

            case ScheduleTargetType.AccountGroup:
                if (string.IsNullOrWhiteSpace(input.SelectedGroup) || !input.AvailableGroups.Contains(input.SelectedGroup))
                    return Fail("Account Group Required", "Please select an account group for this task.\nIf you haven't created a group yet, please create one in the Account Manager tab first.");
                break;

            case ScheduleTargetType.ArmyQueuePreset:
                if (string.IsNullOrWhiteSpace(input.SelectedArmyPreset) || !input.AvailableArmyPresets.Contains(input.SelectedArmyPreset))
                    return Fail("Army Preset Required", "Please select an Army Queue preset for this task.\nIf you haven't created any presets yet, please create one in the Army Queue tab first.");
                break;

            case ScheduleTargetType.MultipleAccounts:
                if (input.SelectedMultipleAccountsCount == 0)
                    return Fail("Target Accounts Required", "Please select at least one account from the list for Multiple Accounts mode.");
                break;
        }

        return new(true);
    }

    private static JobValidationResult ValidatePipeline(JobValidationInput input)
    {
        if (input.TargetType == ScheduleTargetType.ArmyQueuePreset)
            return new(true);

        if (input.PipelineMode == SchedulePipelineMode.CustomSteps)
        {
            if (input.Steps.Count == 0)
                return Fail("No Scripts Configured", "Please add at least one script to run in the 'Scripts' tab.\nYou can use 'Search Scripts...' to find scripts or click 'Add Script File' to browse a local file.");

            for (int i = 0; i < input.Steps.Count; i++)
            {
                (string stepName, string? scriptPath) = input.Steps[i];
                if (string.IsNullOrWhiteSpace(scriptPath) || !input.FileExistsCheck(scriptPath))
                    return Fail("Script File Missing", $"Script #{i + 1} ('{stepName}') does not exist on disk:\n{scriptPath}\nPlease remove or re-select this script file.");
            }
        }
        else if (input.PipelineMode == SchedulePipelineMode.PlaylistFile)
        {
            if (string.IsNullOrWhiteSpace(input.PlaylistPath))
                return Fail("Playlist File Required", "Please select a playlist (.json) file in the 'Scripts' tab.");

            if (!input.FileExistsCheck(input.PlaylistPath))
                return Fail("Playlist File Missing", $"The selected playlist file does not exist on disk:\n{input.PlaylistPath}\nPlease select a valid playlist file.");
        }

        return new(true);
    }

    private static JobValidationResult Fail(string title, string message) => new(false, title, message);
}
