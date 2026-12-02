using Newtonsoft.Json;
using Skua.Core.Interfaces;
using Skua.Core.Models.Servers;
using Skua.Core.Utils;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Servers;

/// <summary>
/// Single owner of AQW server list loading and latency measurement, shared across
/// AccountManagerViewModel and JobEditorDialogViewModel.
/// </summary>
public sealed class ServerCatalogService : IServerCatalogService
{
    private static readonly string[] s_defaultServerNames =
    [
        "Twilly", "Artix", "Gravelyn", "Sepulchure", "Yorumi", "Safiria", "Galanoth", "Sir Ver"
    ];

    private static readonly byte[] VersionCheckPacket =
        Encoding.ASCII.GetBytes("<msg t='sys'><body action='verChk' r='0'><ver v='165' /></body></msg>\0");

    private readonly ISettingsService _settingsService;
    private readonly IDispatcherService _dispatcherService;
    private readonly Func<string, int, Task<long?>> _pingProbe;
    private readonly Func<Task<string>> _fetchServers;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly object _pingGate = new();
    private Task? _activePingTask;
    private IReadOnlyList<Server> _servers = Array.Empty<Server>();
    private long _lastPingTicks;

    public IReadOnlyList<Server> Servers => Volatile.Read(ref _servers);

    public event Action<IReadOnlyList<Server>>? ServersLoaded;

    public ServerCatalogService(
        ISettingsService settingsService,
        IDispatcherService dispatcherService,
        Func<string, int, Task<long?>>? pingProbe = null,
        Func<Task<string>>? fetchServers = null)
    {
        _settingsService = settingsService;
        _dispatcherService = dispatcherService;
        _pingProbe = pingProbe ?? ((host, port) => MeasurePingAsync(host, port));
        _fetchServers = fetchServers ?? (() => ValidatedHttpExtensions.GetStringAsync(
            HttpClients.GetAQContent,
            "https://content.aq.com/game/api/data/servers"));
    }

    public async Task<IReadOnlyList<Server>> LoadServersAsync()
    {
        IReadOnlyList<Server> current = Volatile.Read(ref _servers);
        if (current.Count > 0)
            return current;

        await _loadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            current = Volatile.Read(ref _servers);
            if (current.Count > 0)
                return current;

            string response = await _fetchServers().ConfigureAwait(false);

            List<Server>? servers = JsonConvert.DeserializeObject<List<Server>>(response);
            if (servers is null || servers.Count == 0)
                return Volatile.Read(ref _servers);

            IReadOnlyList<Server> snapshot = servers.AsReadOnly();
            Volatile.Write(ref _servers, snapshot);
            ServersLoaded?.Invoke(snapshot);
            _ = RefreshPingsAsync(force: true);
            return snapshot;
        }
        catch
        {
            return Volatile.Read(ref _servers);
        }
        finally
        {
            _loadGate.Release();
        }
    }

    public Task RefreshPingsAsync(bool force = false)
    {
        IReadOnlyList<Server> current = Volatile.Read(ref _servers);
        if (current.Count == 0)
            return Task.CompletedTask;

        lock (_pingGate)
        {
            if (_activePingTask is { IsCompleted: false } running)
                return running;

            long nowTicks = DateTime.UtcNow.Ticks;
            long lastTicks = Volatile.Read(ref _lastPingTicks);
            if (!force && nowTicks - lastTicks < TimeSpan.FromSeconds(30).Ticks)
                return Task.CompletedTask;

            Volatile.Write(ref _lastPingTicks, nowTicks);
            List<Server> snapshot = current.ToList();
            Task pingTask = RunPingRefreshAsync(snapshot);
            _activePingTask = pingTask;
            return pingTask;
        }
    }

    private async Task RunPingRefreshAsync(List<Server> snapshot)
    {
        try
        {
            int thresholdMs = Math.Clamp(_settingsService.Get("ServerLatencyThresholdMs", ServerLatencyClassifier.DefaultThresholdMs), 50, 2000);
            int nearThresholdPercent = Math.Clamp(_settingsService.Get("ServerLatencyNearThresholdPercent", ServerLatencyClassifier.DefaultNearThresholdPercent), 50, 95);
            await Task.WhenAll(snapshot.Where(s => s.Online).Select(async server =>
            {
                long? ms = await _pingProbe(server.IP, server.Port);
                long ping = ms ?? Server.NoAnswer;
                ServerLatencyStatus status = ServerLatencyClassifier.Classify(ping, thresholdMs, nearThresholdPercent);
                _dispatcherService.Invoke(() =>
                {
                    server.Ping = ping;
                    server.LatencyStatus = status;
                });
            }));
        }
        catch { }
        finally
        {
            lock (_pingGate)
                _activePingTask = null;
        }
    }

    public IReadOnlyList<string> GetServerNames()
    {
        IReadOnlyList<Server> current = Volatile.Read(ref _servers);
        if (current.Count > 0)
            return current.Select(s => s.Name).ToList();

        return s_defaultServerNames;
    }

    public static async Task<long?> MeasurePingAsync(
        string host,
        int port,
        int samples = 3,
        int timeoutMs = 2500,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(host) || port <= 0)
            return null;

        List<long> times = new();
        for (int i = 0; i < samples && !token.IsCancellationRequested; i++)
        {
            try
            {
                using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(timeoutMs);
                using TcpClient client = new() { NoDelay = true };
                await client.ConnectAsync(host, port, limit.Token).ConfigureAwait(false);
                NetworkStream stream = client.GetStream();
                byte[] reply = new byte[256];
                Stopwatch watch = Stopwatch.StartNew();
                await stream.WriteAsync(VersionCheckPacket, limit.Token).ConfigureAwait(false);
                StringBuilder message = new();
                bool answered = false, refused = false;
                while (!answered && !refused)
                {
                    int read = await stream.ReadAsync(reply, limit.Token).ConfigureAwait(false);
                    if (read == 0)
                        break;
                    for (int b = 0; b < read && !answered && !refused; b++)
                    {
                        if (reply[b] != 0)
                        {
                            message.Append((char)reply[b]);
                            continue;
                        }
                        string text = message.ToString();
                        message.Clear();
                        if (text.Contains("action='apiOK'", StringComparison.OrdinalIgnoreCase)
                            || text.Contains("action=\"apiOK\"", StringComparison.OrdinalIgnoreCase))
                        {
                            times.Add(watch.ElapsedMilliseconds);
                            answered = true;
                        }
                        else if (text.Contains("apiKO", StringComparison.OrdinalIgnoreCase))
                        {
                            refused = true;
                        }
                    }
                }
            }
            catch
            {
            }
        }

        if (times.Count == 0)
            return null;
        times.Sort();
        return times[times.Count / 2];
    }
}
