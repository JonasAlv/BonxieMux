using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Processes;

public sealed record ClientLaunchRequest
{
    public string? Username { get; init; }
    public string? Password { get; init; }
    public string? DisplayName { get; init; }
    public string? Server { get; init; }
    public string? RunScriptPath { get; init; }
    public string? LoadScriptPath { get; init; }
    public string? PlaylistPath { get; init; }
    public string? ScriptOptionsStorage { get; init; }
    public string? ScriptOptionsProfile { get; init; }
    public string? HostInstanceId { get; init; }
    public string? GridBatchId { get; init; }
    public bool ExitOnScriptStop { get; init; }
    public bool IncludeSyncTheme { get; init; }
}

public interface IClientProcessService : IDisposable
{
    string ExecutablePath { get; }
    event Action<ProcessInfo>? ProcessAdded;
    event Action<ProcessInfo>? ProcessRemoved;

    IReadOnlyList<ProcessInfo> GetTrackedProcesses();
    ProcessStartInfo BuildStartInfo(ClientLaunchRequest request);
    Process? Launch(ClientLaunchRequest request);
    bool HasRunningProcessForAccount(string username);
    Task StopAsync(ProcessInfo procInfo);
    Task StopAsync(Process process);
    Task StopAllAsync();
    Task TerminateAccountProcessesAsync(string username);
}
