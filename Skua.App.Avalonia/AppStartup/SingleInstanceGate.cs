using Skua.Core.Models;
using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.AppStartup;

/// <summary>
/// Owns single-instance host lock acquisition, CLI argument forwarding over the host pipe,
/// fire-and-forget host command sending, and clean lock/pipe release on shutdown.
/// </summary>
internal sealed class SingleInstanceGate : IDisposable
{
    private readonly string _tabsDir;
    private FileStream? _lockStream;

    public string? HostInstanceId { get; private set; }
    public string HostPipeName { get; private set; }

    public SingleInstanceGate(string? tabsDir = null)
    {
        _tabsDir = string.IsNullOrEmpty(tabsDir) ? ClientFileSources.TabsDIR : tabsDir;
        HostPipeName = Path.Combine(_tabsDir, "host.pipe");
    }

    public void Configure(string? safeInstanceId, string pipeName)
    {
        HostInstanceId = safeInstanceId;
        HostPipeName = pipeName;
    }

    public bool TryAcquireLock(string? safeInstanceId = null)
    {
        string? effectiveId = safeInstanceId ?? HostInstanceId;
        string lockName = string.IsNullOrEmpty(effectiveId) ? "host.lock" : $"host-{effectiveId}.lock";
        string lockPath = Path.Combine(_tabsDir, lockName);
        try
        {
            _lockStream?.Dispose();
            _lockStream = new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
            ClientFileSources.RestrictFilePermissions(lockPath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Attempts to acquire the single-instance host lock. If another host already holds it,
    /// forwards <paramref name="clientArgs"/> over <see cref="HostPipeName"/> and returns
    /// <c>true</c> so the caller can exit cleanly.
    /// </summary>
    public bool TryAcquireOrForward(string[] clientArgs)
    {
        if (TryAcquireLock(HostInstanceId))
            return false;

        string payload = JsonSerializer.Serialize(clientArgs);
        if (TryForwardPayload(HostPipeName, payload))
            return true;

        // Existing instance may have just exited; best-effort re-acquire.
        try { TryAcquireLock(HostInstanceId); } catch { }
        return false;
    }

    public static bool TryForwardPayload(string pipeName, string payload, int maxAttempts = 5, int connectTimeoutMs = 1000, int retryDelayMs = 150)
    {
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                using NamedPipeClientStream pipeClient = new(".", pipeName, PipeDirection.Out, PipeOptions.None);
                pipeClient.Connect(connectTimeoutMs);
                using StreamWriter sw = new(pipeClient);
                sw.WriteLine(payload);
                sw.Flush();
                return true;
            }
            catch
            {
                Thread.Sleep(retryDelayMs);
            }
        }

        return false;
    }

    public void SendHostCommandFireAndForget(string command)
    {
        string pipeName = HostPipeName;
        Task.Run(async () =>
        {
            try
            {
                using NamedPipeClientStream client = new(".", pipeName, PipeDirection.Out);
                await client.ConnectAsync(500);
                using StreamWriter writer = new(client) { AutoFlush = true };
                await writer.WriteLineAsync(command);
            }
            catch { }
        });
    }

    public void Release()
    {
        try
        {
            _lockStream?.Dispose();
            _lockStream = null;
            if (Path.IsPathRooted(HostPipeName) && File.Exists(HostPipeName))
                File.Delete(HostPipeName);
        }
        catch { }
    }

    public void Dispose() => Release();
}
