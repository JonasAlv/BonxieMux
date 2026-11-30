using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Timer = System.Timers.Timer;

namespace Skua.Manager.Avalonia.Services.Processes;

/// <summary>
/// Single deep owner of BonxieMux client launching, AppImage env sanitization,
/// <c>BONXIEMUX_*</c> credential passing, live process tracking, <c>TabsDIR</c>
/// external-tab discovery, and graceful SIGTERM teardown.
/// </summary>
public sealed class ClientProcessService : IClientProcessService
{
    private readonly ISettingsService _settingsService;
    private readonly object _lock = new();
    private readonly List<ProcessInfo> _tracked = new();
    private readonly Timer _pruneTimer;
    private bool _disposed;

    public string ExecutablePath => SkuaExecutableLocator.ExecutablePath;

    public event Action<ProcessInfo>? ProcessAdded;
    public event Action<ProcessInfo>? ProcessRemoved;

    public ClientProcessService(ISettingsService settingsService)
    {
        _settingsService = settingsService;
        _pruneTimer = new Timer(1000) { AutoReset = true };
        _pruneTimer.Elapsed += (_, _) => PruneExitedProcesses();
        _pruneTimer.Start();

        StrongReferenceMessenger.Default.Register<ClientProcessService, UpdateStartedMessage>(this, async (r, m) =>
        {
            await r.StopAllAsync();
            m.Reply(r.GetTrackedProcesses().Count == 0);
        });
    }

    public IReadOnlyList<ProcessInfo> GetTrackedProcesses()
    {
        lock (_lock)
            return _tracked.ToList();
    }

    public ProcessStartInfo BuildStartInfo(ClientLaunchRequest request)
    {
        string server = !string.IsNullOrWhiteSpace(request.Server)
            ? request.Server!
            : _settingsService.Get("LastServer", "Twilly");

        List<string> args = new();
        if (!string.IsNullOrWhiteSpace(server))
        {
            args.Add("-s");
            args.Add(server);
        }

        ProcessStartInfo psi = SkuaExecutableLocator.CreateProcessStartInfo(args);

        if (!string.IsNullOrWhiteSpace(request.Username))
            psi.EnvironmentVariables["BONXIEMUX_USERNAME"] = request.Username;

        if (!string.IsNullOrWhiteSpace(request.Password))
            psi.EnvironmentVariables["BONXIEMUX_PASSWORD"] = request.Password;

        if (!string.IsNullOrWhiteSpace(request.HostInstanceId))
        {
            psi.ArgumentList.Add("--host-instance");
            psi.ArgumentList.Add(request.HostInstanceId);
        }

        if (!string.IsNullOrWhiteSpace(request.GridBatchId))
        {
            psi.ArgumentList.Add("--grid-view");
            psi.ArgumentList.Add(request.GridBatchId);
        }

        if (!string.IsNullOrWhiteSpace(request.RunScriptPath))
        {
            psi.ArgumentList.Add("--run-script");
            psi.ArgumentList.Add(request.RunScriptPath);

            if (!string.IsNullOrWhiteSpace(request.ScriptOptionsStorage))
            {
                psi.ArgumentList.Add("--script-options-storage");
                psi.ArgumentList.Add(request.ScriptOptionsStorage);
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.PlaylistPath))
        {
            psi.ArgumentList.Add("--run-playlist");
            psi.ArgumentList.Add(request.PlaylistPath);
        }
        else if (!string.IsNullOrWhiteSpace(request.LoadScriptPath))
        {
            psi.ArgumentList.Add("--load-script");
            psi.ArgumentList.Add(request.LoadScriptPath);
        }

        if (request.ExitOnScriptStop)
            psi.ArgumentList.Add("--exit-on-script-stop");

        if (request.IncludeSyncTheme && _settingsService.Get("syncTheme", false))
        {
            psi.ArgumentList.Add("--use-theme");
            psi.ArgumentList.Add(_settingsService.Get("CurrentTheme", "no-theme"));
        }

        return psi;
    }

    public Process? Launch(ClientLaunchRequest request)
    {
        ProcessStartInfo psi = BuildStartInfo(request);
        Process? process = Process.Start(psi);
        if (process is null)
            return null;

        string label = !string.IsNullOrWhiteSpace(request.DisplayName)
            ? request.DisplayName!
            : (!string.IsNullOrWhiteSpace(request.Username) ? request.Username! : $"BonxieMux #{process.Id}");

        TrackProcess(process, label);
        return process;
    }

    public IReadOnlyList<Process> FindProcessesForAccount(string username)
    {
        List<Process> result = new();
        if (string.IsNullOrWhiteSpace(username))
            return result;

        foreach (ProcessInfo pInfo in GetTrackedProcesses())
        {
            try
            {
                if (pInfo.AccountName.Equals(username, StringComparison.OrdinalIgnoreCase) && !pInfo.Process.HasExited)
                    result.Add(pInfo.Process);
            }
            catch { }
        }

        try
        {
            int? externalPid = ConnectedAccounts.FindTab(username);
            if (externalPid is int pid && result.All(p => p.Id != pid))
            {
                Process proc = Process.GetProcessById(pid);
                if (!proc.HasExited)
                    result.Add(proc);
            }
        }
        catch { }

        return result;
    }

    public async Task StopAsync(ProcessInfo procInfo)
    {
        try
        {
            await ProcessCloser.CloseAsync(procInfo.Process, ProcessCloser.DefaultTimeout);
            UntrackProcess(procInfo);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to stop process {procInfo.Process.Id}: {ex.Message}");
        }
    }

    public async Task StopAsync(Process process)
    {
        ProcessInfo? tracked;
        lock (_lock)
            tracked = _tracked.FirstOrDefault(p => p.Process == process || p.Process.Id == process.Id);

        if (tracked is not null)
        {
            await StopAsync(tracked);
            return;
        }

        try
        {
            await ProcessCloser.CloseAsync(process, ProcessCloser.DefaultTimeout);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to stop process {process.Id}: {ex.Message}");
        }
    }

    public async Task StopAllAsync()
    {
        IReadOnlyList<ProcessInfo> snapshot = GetTrackedProcesses();
        await Task.WhenAll(snapshot.Select(StopAsync));
    }

    public async Task TerminateAccountProcessesAsync(string username)
    {
        IReadOnlyList<Process> busyProcs = FindProcessesForAccount(username);
        foreach (Process proc in busyProcs)
        {
            try
            {
                if (!ProcessCloser.RequestClose(proc))
                    proc.Kill(true);
            }
            catch { }
        }

        await Task.CompletedTask;
    }

    private void TrackProcess(Process process, string label)
    {
        ProcessInfo info = new(process, label);
        lock (_lock)
            _tracked.Add(info);
        ProcessAdded?.Invoke(info);
    }

    private void UntrackProcess(ProcessInfo info)
    {
        bool removed;
        lock (_lock)
            removed = _tracked.Remove(info);
        if (removed)
            ProcessRemoved?.Invoke(info);
    }

    private void PruneExitedProcesses()
    {
        List<ProcessInfo> exited = new();
        lock (_lock)
        {
            for (int i = _tracked.Count - 1; i >= 0; i--)
            {
                if (_tracked[i].HasExited)
                {
                    exited.Add(_tracked[i]);
                    _tracked.RemoveAt(i);
                }
            }
        }

        foreach (ProcessInfo info in exited)
            ProcessRemoved?.Invoke(info);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _pruneTimer.Stop();
        _pruneTimer.Dispose();
        StrongReferenceMessenger.Default.Unregister<UpdateStartedMessage>(this);
        lock (_lock)
            _tracked.Clear();
    }
}
