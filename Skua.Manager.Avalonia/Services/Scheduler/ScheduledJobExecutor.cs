using Skua.Core.Models;
using Skua.Manager.Avalonia.Services.Accounts;
using Skua.Manager.Avalonia.Services.ArmyQueue;
using Skua.Manager.Avalonia.Services.Processes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Scheduler;

public interface IScheduledJobObserver
{
    void OnLog(string message);
    void OnStatusChanged(string status, string colorHex);
}

/// <summary>
/// UI-free scheduled job execution engine. Unifies single/multi/group pipelines and
/// login-timeout retries, delegates client launching &amp; conflict detection to
/// <see cref="IClientProcessService"/>, and runs Army Queue presets headlessly via
/// <see cref="IArmyQueueRunner"/>.
/// </summary>
public sealed class ScheduledJobExecutor
{
    private const int MaxLoginRetries = 2;
    private const int LoginTimeoutExitCode = 101;

    private readonly IAccountStore _accountStore;
    private readonly IClientProcessService _clientProcessService;
    private readonly IArmyQueueStore _armyQueueStore;
    private readonly IArmyQueueRunner _armyQueueRunner;
    private readonly ScheduledJobStore _jobStore;

    public ScheduledJobExecutor(
        IAccountStore accountStore,
        IClientProcessService clientProcessService,
        IArmyQueueStore armyQueueStore,
        IArmyQueueRunner armyQueueRunner,
        ScheduledJobStore jobStore)
    {
        _accountStore = accountStore;
        _clientProcessService = clientProcessService;
        _armyQueueStore = armyQueueStore;
        _armyQueueRunner = armyQueueRunner;
        _jobStore = jobStore;
    }

    public async Task ExecuteAsync(ScheduledJob job, IScheduledJobObserver observer, CancellationToken token)
    {
        ScheduleTargetConfig target = job.Target;
        switch (target.TargetType)
        {
            case ScheduleTargetType.ArmyQueuePreset:
                await ExecuteArmyPresetAsync(target.TargetName, observer, token);
                break;

            case ScheduleTargetType.SingleAccount:
            {
                if (string.IsNullOrWhiteSpace(target.TargetName))
                    throw new InvalidOperationException("No account username specified.");
                AccountRecord acc = _accountStore.FindAccount(target.TargetName)
                    ?? throw new InvalidOperationException($"Account '{target.TargetName}' not found in Account Manager.");
                await ExecuteSingleAccountPipelineAsync(job, acc, target.Server, observer, token);
                break;
            }

            case ScheduleTargetType.AccountGroup:
            {
                if (string.IsNullOrWhiteSpace(target.TargetName))
                    throw new InvalidOperationException("No account group specified.");
                IReadOnlyList<AccountRecord> accounts = _accountStore.GetGroupAccounts(target.TargetName);
                if (accounts.Count == 0)
                    throw new InvalidOperationException($"Account group '{target.TargetName}' not found or has no accounts.");
                await ExecuteBatchPipelineAsync(job, accounts, $"group '{target.TargetName}'", target.Server, observer, token);
                break;
            }

            case ScheduleTargetType.MultipleAccounts:
            {
                if (target.TargetAccounts is null || target.TargetAccounts.Count == 0)
                    throw new InvalidOperationException("No accounts selected for execution.");

                Dictionary<string, AccountRecord> byUser = _accountStore.LoadAccounts()
                    .ToDictionary(a => a.Username, StringComparer.OrdinalIgnoreCase);
                List<AccountRecord> accounts = target.TargetAccounts
                    .Where(u => byUser.ContainsKey(u))
                    .Select(u => byUser[u])
                    .ToList();
                if (accounts.Count == 0)
                    throw new InvalidOperationException("None of the selected accounts could be found in Account Manager.");

                await ExecuteBatchPipelineAsync(job, accounts, $"{accounts.Count} accounts", target.Server, observer, token);
                break;
            }
        }

        ExecuteSystemPowerAction(job.PostRun.PowerAction, observer);
    }

    private async Task ExecuteArmyPresetAsync(string? presetName, IScheduledJobObserver observer, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(presetName))
            throw new InvalidOperationException("No Army Queue preset specified.");

        observer.OnLog($"Loading Army Queue preset: '{presetName}'...");
        ArmyQueueConfig config = _armyQueueStore.GetPreset(presetName)
            ?? throw new InvalidOperationException($"Army Queue preset '{presetName}' not found.");

        observer.OnLog($"Starting Army Queue preset '{config.Name}'...");
        await _armyQueueRunner.RunAsync(config, observer: null, waitIfPausedAsync: null, ct: token);
    }

    private async Task ExecuteSingleAccountPipelineAsync(
        ScheduledJob job,
        AccountRecord acc,
        string? server,
        IScheduledJobObserver observer,
        CancellationToken token)
    {
        await HandleConcurrencyPolicyAsync(job.ConflictPolicy, acc.Username, observer, token);

        SchedulePipelineConfig pipeline = job.Pipeline;
        List<ScheduleScriptStep> steps = await _jobStore.ResolvePipelineStepsAsync(pipeline, token);
        if (steps.Count == 0)
            throw new InvalidOperationException("No scripts configured in pipeline.");

        if (pipeline.RestartClientBetweenScripts && steps.Count > 1)
        {
            observer.OnLog($"Pipeline configured with 'Restart client between each script' ({steps.Count} scripts).");
            for (int i = 0; i < steps.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                ScheduleScriptStep step = steps[i];
                bool isLast = i == steps.Count - 1;
                bool exitOnStop = !isLast || job.PostRun.ExitClientOnFinish;

                observer.OnLog($"[Script {i + 1}/{steps.Count}] Starting '{step.Name}'...");
                await ExecuteWithLoginRetryAsync(
                    acc,
                    scriptPath: step.ScriptPath,
                    optionsStorage: step.Storage,
                    playlistPath: null,
                    server: server,
                    exitOnFinish: exitOnStop,
                    stepLabel: $"script '{step.Name}'",
                    observer: observer,
                    token: token);

                if (!isLast)
                {
                    observer.OnLog($"[Script {i + 1}/{steps.Count}] '{step.Name}' completed. Cooldown before restarting client for next script...");
                    await Task.Delay(4000, token);
                }
            }

            observer.OnLog("All sequential script steps completed.");
        }
        else
        {
            (string playlistFile, bool isTemp) = await _jobStore.PreparePlaylistFileAsync(job, token);
            try
            {
                await ExecuteWithLoginRetryAsync(
                    acc,
                    scriptPath: null,
                    optionsStorage: null,
                    playlistPath: playlistFile,
                    server: server,
                    exitOnFinish: job.PostRun.ExitClientOnFinish,
                    stepLabel: null,
                    observer: observer,
                    token: token);
            }
            finally
            {
                if (isTemp && File.Exists(playlistFile))
                {
                    try { File.Delete(playlistFile); } catch { }
                }
            }
        }
    }

    private async Task ExecuteBatchPipelineAsync(
        ScheduledJob job,
        IReadOnlyList<AccountRecord> accounts,
        string batchLabel,
        string? server,
        IScheduledJobObserver observer,
        CancellationToken token)
    {
        SchedulePipelineConfig pipeline = job.Pipeline;
        List<ScheduleScriptStep> steps = await _jobStore.ResolvePipelineStepsAsync(pipeline, token);
        if (steps.Count == 0)
            throw new InvalidOperationException("No scripts configured in pipeline.");

        if (pipeline.RestartClientBetweenScripts && steps.Count > 1)
        {
            observer.OnLog($"Pipeline configured with 'Restart client between each script' ({steps.Count} scripts, {batchLabel}).");
            for (int i = 0; i < steps.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                ScheduleScriptStep step = steps[i];
                bool isLast = i == steps.Count - 1;
                bool exitOnStop = !isLast || job.PostRun.ExitClientOnFinish;

                observer.OnLog($"[Script {i + 1}/{steps.Count}] Starting '{step.Name}' across {batchLabel}...");
                List<Process> stepProcs = new();

                foreach (AccountRecord acc in accounts)
                {
                    token.ThrowIfCancellationRequested();
                    await HandleConcurrencyPolicyAsync(job.ConflictPolicy, acc.Username, observer, token);

                    Process? proc = LaunchAccount(acc, step.ScriptPath, step.Storage, null, server, exitOnStop);
                    if (proc is not null)
                        stepProcs.Add(proc);

                    await Task.Delay(3000, token);
                }

                while (stepProcs.Any(p => !p.HasExited))
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Delay(1500, token);
                }

                if (!isLast)
                {
                    observer.OnLog($"[Script {i + 1}/{steps.Count}] Finished for {batchLabel}. Cooldown before restarting clients for next script...");
                    await Task.Delay(4000, token);
                }
            }

            observer.OnLog($"All sequential script steps completed for {batchLabel}.");
        }
        else
        {
            (string playlistFile, bool isTemp) = await _jobStore.PreparePlaylistFileAsync(job, token);
            try
            {
                List<Process> procs = new();
                foreach (AccountRecord acc in accounts)
                {
                    token.ThrowIfCancellationRequested();
                    await HandleConcurrencyPolicyAsync(job.ConflictPolicy, acc.Username, observer, token);

                    observer.OnLog($"Launching account '{acc.DisplayOrUsername}'...");
                    Process? proc = LaunchAccount(acc, null, null, playlistFile, server, job.PostRun.ExitClientOnFinish);
                    if (proc is not null)
                        procs.Add(proc);

                    await Task.Delay(3000, token);
                }

                observer.OnLog($"All {procs.Count} clients launched. Awaiting completion...");
                while (procs.Any(p => !p.HasExited))
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Delay(1500, token);
                }
            }
            finally
            {
                if (isTemp && File.Exists(playlistFile))
                {
                    try { File.Delete(playlistFile); } catch { }
                }
            }
        }
    }

    private async Task ExecuteWithLoginRetryAsync(
        AccountRecord acc,
        string? scriptPath,
        string? optionsStorage,
        string? playlistPath,
        string? server,
        bool exitOnFinish,
        string? stepLabel,
        IScheduledJobObserver observer,
        CancellationToken token)
    {
        int attempt = 0;
        while (true)
        {
            attempt++;
            token.ThrowIfCancellationRequested();

            string attemptStr = attempt > 1 ? $" (Retry {attempt - 1}/{MaxLoginRetries})" : string.Empty;
            string launchDesc = stepLabel is not null
                ? $"Launching client for '{acc.DisplayOrUsername}' with {stepLabel}{attemptStr}..."
                : $"Launching client for '{acc.DisplayOrUsername}' on server '{server ?? "Twilly"}'{attemptStr}...";
            observer.OnLog(launchDesc);

            Process? proc = LaunchAccount(acc, scriptPath, optionsStorage, playlistPath, server, exitOnFinish);
            if (proc is null)
                throw new InvalidOperationException($"Failed to launch client process for account '{acc.Username}'.");

            observer.OnLog($"Client process started (PID: {proc.Id}). Waiting for completion...");
            while (!proc.HasExited)
            {
                token.ThrowIfCancellationRequested();
                await Task.Delay(1000, token);
            }

            observer.OnLog($"Client process (PID: {proc.Id}) exited with code {proc.ExitCode}.");

            if (proc.ExitCode == LoginTimeoutExitCode)
            {
                if (attempt <= MaxLoginRetries)
                {
                    observer.OnLog($"Login timed out (Exit code 101). Server may be full or restarting. Retrying in 120s (Attempt {attempt}/{MaxLoginRetries})...");
                    await Task.Delay(120_000, token);
                    continue;
                }

                string suffix = stepLabel is not null ? $" for {stepLabel}" : string.Empty;
                throw new InvalidOperationException($"Login timed out after {MaxLoginRetries + 1} attempts{suffix}. Server was unreachable or full.");
            }

            if (proc.ExitCode != 0)
            {
                string suffix = stepLabel is not null ? $" for {stepLabel}" : string.Empty;
                throw new InvalidOperationException($"Client process{suffix} exited abnormally with code {proc.ExitCode}.");
            }

            break;
        }
    }

    private Process? LaunchAccount(
        AccountRecord acc,
        string? scriptPath,
        string? optionsStorage,
        string? playlistPath,
        string? server,
        bool exitOnFinish)
    {
        try
        {
            return _clientProcessService.Launch(new ClientLaunchRequest
            {
                Username = acc.Username,
                Password = acc.Password,
                DisplayName = acc.DisplayOrUsername,
                Server = server,
                RunScriptPath = scriptPath,
                ScriptOptionsStorage = optionsStorage,
                PlaylistPath = playlistPath,
                ExitOnScriptStop = exitOnFinish,
                IncludeSyncTheme = true
            });
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[ScheduledJobExecutor] Error launching client: {ex.Message}");
            return null;
        }
    }

    private async Task HandleConcurrencyPolicyAsync(
        ScheduleConflictPolicy policy,
        string username,
        IScheduledJobObserver observer,
        CancellationToken token)
    {
        bool IsAccountBusy() => _clientProcessService.FindProcessesForAccount(username).Count > 0;

        if (!IsAccountBusy())
            return;

        observer.OnLog($"Account '{username}' is currently busy in an active session.");

        switch (policy)
        {
            case ScheduleConflictPolicy.SkipTrigger:
                throw new OperationCanceledException($"Account '{username}' is busy; trigger skipped as per conflict policy.");

            case ScheduleConflictPolicy.ForceTerminateAndStart:
                observer.OnLog($"Force-terminating existing process(es) for '{username}'...");
                await _clientProcessService.TerminateAccountProcessesAsync(username);
                await Task.Delay(2500, token);
                break;

            case ScheduleConflictPolicy.WaitUntilFree:
            default:
                observer.OnStatusChanged("Waiting for Account", "#FF9800");
                observer.OnLog($"Waiting for account '{username}' to exit...");
                while (IsAccountBusy())
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Delay(3000, token);
                }
                observer.OnStatusChanged("Running", "#4CAF50");
                observer.OnLog($"Account '{username}' is now free. Proceeding with launch...");
                break;
        }
    }

    private static void ExecuteSystemPowerAction(SystemPowerAction action, IScheduledJobObserver observer)
    {
        if (action == SystemPowerAction.None)
            return;

        try
        {
            if (action == SystemPowerAction.SleepPC)
            {
                observer.OnLog("Post-run action: Putting PC to sleep...");
                Process.Start("systemctl", "suspend");
            }
            else if (action == SystemPowerAction.ShutdownPC)
            {
                observer.OnLog("Post-run action: Initiating PC shutdown...");
                Process.Start("systemctl", "poweroff");
            }
        }
        catch (Exception ex)
        {
            observer.OnLog($"Failed to execute system power action: {ex.Message}");
        }
    }
}
