using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Manager.Avalonia.Services.Accounts;
using Skua.Manager.Avalonia.Services.Processes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.ArmyQueue;

/// <summary>
/// Headless Army Queue execution engine shared by <see cref="ViewModels.ArmyQueueViewModel"/>
/// and the Scheduler so automated preset runs never hijack the UI editor's active selection.
/// </summary>
public sealed class ArmyQueueRunner : IArmyQueueRunner
{
    private readonly IAccountStore _accountStore;
    private readonly IClientProcessService _clientProcessService;
    private readonly ISettingsService _settingsService;

    public ArmyQueueRunner(
        IAccountStore accountStore,
        IClientProcessService clientProcessService,
        ISettingsService settingsService)
    {
        _accountStore = accountStore;
        _clientProcessService = clientProcessService;
        _settingsService = settingsService;
    }

    public async Task RunAsync(
        ArmyQueueConfig config,
        IArmyQueueRunObserver? observer = null,
        Func<string, string, CancellationToken, Task>? waitIfPausedAsync = null,
        CancellationToken ct = default)
    {
        if (config.Steps.Count == 0 || config.Steps.All(s => s.Accounts.Count == 0))
            throw new InvalidOperationException("Please add at least one squad with accounts to the queue.");

        int totalSteps = config.Steps.Count;
        int launchDelaySeconds = Math.Max(0, config.DelayBetweenLaunchesSeconds);
        int cooldownSeconds = Math.Max(1, config.DelayBetweenStepsSeconds);
        string server = _settingsService.Get("LastServer", "Twilly");

        observer?.OnQueueStarted(totalSteps);

        for (int i = 0; i < totalSteps; i++)
        {
            ct.ThrowIfCancellationRequested();

            ArmyQueueStep currentStep = config.Steps[i];
            int stepOneBased = i + 1;
            observer?.OnStepStatusChanged(i, "Running");
            observer?.OnProgressChanged(
                stepOneBased,
                $"Running Squad {stepOneBased}/{totalSteps}: '{currentStep.Name}' ({currentStep.Accounts.Count} accounts)...",
                (i * 100.0) / totalSteps);

            List<Process> activeProcesses = new();
            Dictionary<int, int> pidToMemberIndex = new();
            IReadOnlyList<AccountRecord> accounts = _accountStore.LoadAccounts();

            for (int mIdx = 0; mIdx < currentStep.Accounts.Count; mIdx++)
            {
                ct.ThrowIfCancellationRequested();
                ArmyQueueAccount member = currentStep.Accounts[mIdx];

                AccountRecord? acc = accounts.FirstOrDefault(a =>
                    a.Username.Equals(member.Username, StringComparison.OrdinalIgnoreCase));

                if (acc is null)
                {
                    observer?.OnMemberStatusChanged(i, mIdx, "Account Missing");
                    continue;
                }

                observer?.OnMemberStatusChanged(i, mIdx, "Launching...");
                string targetScript = !string.IsNullOrWhiteSpace(member.ScriptPath)
                    ? member.ScriptPath
                    : (currentStep.StepScriptPath ?? string.Empty);

                string? optionsProfile = !string.IsNullOrWhiteSpace(member.ScriptPath)
                    ? member.OptionsProfile
                    : currentStep.OptionsProfile;
                string? optionsStorage = null;
                if (!string.IsNullOrWhiteSpace(targetScript) && Skua.Shared.Avalonia.Services.ScriptOptionProfiles.IsOwnOptions(optionsProfile))
                {
                    optionsStorage = !string.IsNullOrWhiteSpace(member.ScriptPath)
                        ? ArmyQueueStore.GetMemberStorageName(currentStep.Name, member.Username, member.ScriptPath)
                        : ArmyQueueStore.GetStepStorageName(currentStep.Name, currentStep.StepScriptPath);
                }

                Process? proc = null;
                try
                {
                    proc = _clientProcessService.Launch(new ClientLaunchRequest
                    {
                        Username = acc.Username,
                        Password = acc.Password,
                        DisplayName = acc.DisplayOrUsername,
                        Server = server,
                        RunScriptPath = !string.IsNullOrWhiteSpace(targetScript) ? targetScript : null,
                        ScriptOptionsStorage = optionsStorage,
                        ScriptOptionsProfile = !string.IsNullOrWhiteSpace(targetScript) && optionsStorage is null ? optionsProfile : null,
                        ExitOnScriptStop = true
                    });
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"Error launching queue account {acc.Username}: {ex.Message}");
                }

                if (proc is not null)
                {
                    observer?.OnMemberStatusChanged(i, mIdx, "Running", proc.Id);
                    activeProcesses.Add(proc);
                    pidToMemberIndex[proc.Id] = mIdx;
                }
                else
                {
                    observer?.OnMemberStatusChanged(i, mIdx, "Launch Failed");
                }

                if (launchDelaySeconds > 0 && mIdx < currentStep.Accounts.Count - 1)
                    await Task.Delay(launchDelaySeconds * 1000, ct);
            }

            DateTime startTime = DateTime.UtcNow;
            HashSet<int> reportedFinished = new();

            try
            {
                while (activeProcesses.Any(p => !p.HasExited))
                {
                    ct.ThrowIfCancellationRequested();

                    int completedCount = activeProcesses.Count(p => p.HasExited);
                    int totalCount = activeProcesses.Count;
                    TimeSpan elapsed = DateTime.UtcNow - startTime;

                    foreach (Process p in activeProcesses)
                    {
                        if (p.HasExited && pidToMemberIndex.TryGetValue(p.Id, out int mIdx) && reportedFinished.Add(p.Id))
                            observer?.OnMemberStatusChanged(i, mIdx, "Finished", p.Id);
                    }

                    string elapsedStr = elapsed.TotalHours >= 1
                        ? $"{(int)elapsed.TotalHours}h {elapsed.Minutes:D2}m"
                        : $"{elapsed.Minutes}m {elapsed.Seconds:D2}s";

                    double pct = ((i * 100.0) / totalSteps) + ((completedCount * 100.0) / (totalSteps * Math.Max(1, totalCount)));
                    observer?.OnProgressChanged(
                        stepOneBased,
                        $"Squad {stepOneBased}/{totalSteps} '{currentStep.Name}': {completedCount}/{totalCount} accounts finished (Runtime: {elapsedStr})",
                        pct);

                    await Task.Delay(1000, ct);
                }
            }
            finally
            {
                foreach (Process p in activeProcesses)
                {
                    try { p.Dispose(); } catch { }
                }
            }

            observer?.OnStepStatusChanged(i, "Completed");
            foreach (KeyValuePair<int, int> kvp in pidToMemberIndex)
            {
                if (reportedFinished.Add(kvp.Key))
                    observer?.OnMemberStatusChanged(i, kvp.Value, "Finished", kvp.Key);
            }

            observer?.OnProgressChanged(stepOneBased, $"Squad '{currentStep.Name}' completed.", ((i + 1) * 100.0) / totalSteps);

            if (i < totalSteps - 1)
            {
                string nextSquad = config.Steps[i + 1].Name;
                if (waitIfPausedAsync is not null)
                    await waitIfPausedAsync(currentStep.Name, nextSquad, ct);

                for (int c = cooldownSeconds; c > 0; c--)
                {
                    ct.ThrowIfCancellationRequested();
                    if (waitIfPausedAsync is not null)
                        await waitIfPausedAsync(currentStep.Name, nextSquad, ct);

                    observer?.OnProgressChanged(
                        stepOneBased,
                        $"Squad '{currentStep.Name}' completed! Waiting {c}s ghost session cooldown before next squad...",
                        ((i + 1) * 100.0) / totalSteps);
                    await Task.Delay(1000, ct);
                }
            }
        }

        observer?.OnProgressChanged(totalSteps, "All Army Queue squads completed successfully!", 100);
    }
}
