using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Core.Utils;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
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
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);
    private const int SigTerm = 15;

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);
    private readonly ISettingsService _settingsService;
    private readonly Lazy<string> _executablePath;
    private readonly object _lock = new();
    private readonly List<ProcessInfo> _tracked = new();
    private readonly Timer _pruneTimer;
    private bool _disposed;

    public string ExecutablePath => _executablePath.Value;

    public event Action<ProcessInfo>? ProcessAdded;
    public event Action<ProcessInfo>? ProcessRemoved;

    public ClientProcessService(ISettingsService settingsService, Func<string>? executableResolver = null)
    {
        _settingsService = settingsService;
        _executablePath = new Lazy<string>(executableResolver ?? ResolveExecutablePath);
        _pruneTimer = new Timer(1000) { AutoReset = true };
        _pruneTimer.Elapsed += (_, _) => PruneExitedProcesses();
        _pruneTimer.Start();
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

        string executable = ExecutablePath;
        ProcessStartInfo psi = new(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory
        };
        if (!string.IsNullOrWhiteSpace(server))
        {
            psi.ArgumentList.Add("-s");
            psi.ArgumentList.Add(server);
        }
        AppImageUtils.SanitizeAppImageEnvironment(psi);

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
            else if (!string.IsNullOrWhiteSpace(request.ScriptOptionsProfile))
            {
                psi.ArgumentList.Add("--script-options-profile");
                psi.ArgumentList.Add(request.ScriptOptionsProfile);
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

        // Track an independent Process handle so callers disposing the returned Process never corrupt _tracked.
        try
        {
            Process trackedHandle = Process.GetProcessById(process.Id);
            TrackProcess(trackedHandle, label);
        }
        catch (ArgumentException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        return process;
    }

    public bool HasRunningProcessForAccount(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return false;

        foreach (ProcessInfo pInfo in GetTrackedProcesses())
        {
            try
            {
                if (pInfo.AccountName.Equals(username, StringComparison.OrdinalIgnoreCase) && !pInfo.Process.HasExited)
                    return true;
            }
            catch { }
        }

        try
        {
            int? externalPid = ConnectedAccounts.FindTab(username);
            if (externalPid is int pid)
            {
                using Process proc = Process.GetProcessById(pid);
                if (!proc.HasExited)
                    return true;
            }
        }
        catch { }

        return false;
    }

    private List<Process> FindProcessesForAccount(string username)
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
                else
                    proc.Dispose();
            }
        }
        catch { }

        return result;
    }

    public async Task StopAsync(ProcessInfo procInfo)
    {
        try
        {
            await CloseProcessAsync(procInfo.Process, CloseTimeout).ConfigureAwait(false);
            UntrackProcess(procInfo);
            procInfo.Process.Dispose();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to stop process {procInfo.Process.Id}: {ex.Message}");
        }
    }

    public async Task StopAsync(Process process)
    {
        int pid = TryGetProcessId(process);
        ProcessInfo? tracked;
        lock (_lock)
            tracked = _tracked.FirstOrDefault(p => p.Process == process || (pid > 0 && TryGetProcessId(p.Process) == pid));

        if (tracked is not null)
        {
            await StopAsync(tracked).ConfigureAwait(false);
            return;
        }

        try
        {
            await CloseProcessAsync(process, CloseTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Failed to stop process {pid}: {ex.Message}");
        }
    }

    private static int TryGetProcessId(Process process)
    {
        try { return process.Id; }
        catch { return -1; }
    }

    public async Task StopAllAsync()
    {
        IReadOnlyList<ProcessInfo> snapshot = GetTrackedProcesses();
        await Task.WhenAll(snapshot.Select(StopAsync)).ConfigureAwait(false);
    }

    public async Task TerminateAccountProcessesAsync(string username)
    {
        List<Process> busyProcs = FindProcessesForAccount(username);
        if (busyProcs.Count == 0)
            return;

        HashSet<Process> trackedSet = GetTrackedProcesses().Select(p => p.Process).ToHashSet();
        try
        {
            await Task.WhenAll(busyProcs.Select(StopAsync)).ConfigureAwait(false);
        }
        finally
        {
            foreach (Process proc in busyProcs)
            {
                if (!trackedSet.Contains(proc))
                    proc.Dispose();
            }
        }
    }

    private static bool RequestClose(Process process)
    {
        try
        {
            return kill(process.Id, SigTerm) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task CloseProcessAsync(Process process, TimeSpan timeout)
    {
        if (process.HasExited)
            return;

        if (RequestClose(process))
        {
            using CancellationTokenSource cts = new(timeout);
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException)
            {
                Trace.WriteLine($"Process {process.Id} did not close within {timeout.TotalSeconds:0.#}s, killing it.");
            }
        }

        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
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
        {
            ProcessRemoved?.Invoke(info);
            info.Process.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _pruneTimer.Stop();
        _pruneTimer.Dispose();
        List<ProcessInfo> remaining;
        lock (_lock)
        {
            remaining = _tracked.ToList();
            _tracked.Clear();
        }
        foreach (ProcessInfo info in remaining)
        {
            try { info.Process.Dispose(); } catch { }
        }
    }

    private static string ResolveExecutablePath()
    {
        string? appImageEnv = Environment.GetEnvironmentVariable("APPIMAGE");
        if (!string.IsNullOrEmpty(appImageEnv))
        {
            string? hostDir = Path.GetDirectoryName(appImageEnv);
            if (!string.IsNullOrEmpty(hostDir))
            {
                string? foundInHost = TryFindInDirectory(hostDir, appImageEnv);
                if (!string.IsNullOrEmpty(foundInHost))
                    return foundInHost;
            }
        }

        string? foundInBase = TryFindInDirectory(AppContext.BaseDirectory, appImageEnv);
        if (!string.IsNullOrEmpty(foundInBase))
            return foundInBase;

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string? found = TryFindInDirectory(dir, appImageEnv);
                if (!string.IsNullOrEmpty(found))
                    return found;
            }
        }

        throw new FileNotFoundException(
            "Could not locate the BonxieMux client executable in the AppImage directory, application base directory, or PATH.");
    }

    private static string? TryFindInDirectory(string dir, string? excludePath)
    {
        if (!Directory.Exists(dir))
            return null;

        string currentVersionAppImage = $"BonxieMux-{ClientFileSources.ClientVersion}-x86_64.AppImage";
        string exactVersionPath = Path.Combine(dir, currentVersionAppImage);
        if (File.Exists(exactVersionPath) && !string.Equals(exactVersionPath, excludePath, StringComparison.Ordinal))
            return exactVersionPath;

        try
        {
            string? matchedAppImage = Directory.EnumerateFiles(dir, "BonxieMux-*-x86_64.AppImage")
                .Where(p => !Path.GetFileName(p).StartsWith("BonxieMux-Manager-", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(p, excludePath, StringComparison.Ordinal))
                .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

            if (!string.IsNullOrEmpty(matchedAppImage))
                return matchedAppImage;
        }
        catch { }

        string[] directCandidates = ["BonxieMux.AppImage", "BonxieMux"];
        foreach (string name in directCandidates)
        {
            string p = Path.Combine(dir, name);
            if (File.Exists(p) && !string.Equals(p, excludePath, StringComparison.Ordinal))
                return p;
        }

        return null;
    }
}
