using Newtonsoft.Json;
using Skua.Core.Interfaces;
using Skua.Core.Models.Servers;
using Skua.Core.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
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

    private readonly ISettingsService _settingsService;
    private readonly IDispatcherService _dispatcherService;
    private List<Server> _servers = new();
    private DateTime _lastPingRun = DateTime.MinValue;
    private int _pingRunning;

    public IReadOnlyList<Server> Servers => _servers;

    public event Action<IReadOnlyList<Server>>? ServersLoaded;

    public ServerCatalogService(ISettingsService settingsService, IDispatcherService dispatcherService)
    {
        _settingsService = settingsService;
        _dispatcherService = dispatcherService;
    }

    public async Task<IReadOnlyList<Server>> LoadServersAsync()
    {
        if (_servers.Count > 0)
            return _servers;

        try
        {
            string response = await ValidatedHttpExtensions.GetStringAsync(
                HttpClients.GetAQContent,
                "https://content.aq.com/game/api/data/servers");

            List<Server>? servers = JsonConvert.DeserializeObject<List<Server>>(response);
            if (servers is null || servers.Count == 0)
                return _servers;

            _servers = servers;
            ServersLoaded?.Invoke(_servers);
            _ = RefreshPingsAsync(force: true);
        }
        catch { }

        return _servers;
    }

    public Task RefreshPingsAsync(bool force = false)
    {
        if (_servers.Count == 0)
            return Task.CompletedTask;
        if (!force && DateTime.UtcNow - _lastPingRun < TimeSpan.FromSeconds(30))
            return Task.CompletedTask;
        if (Interlocked.Exchange(ref _pingRunning, 1) == 1)
            return Task.CompletedTask;

        _lastPingRun = DateTime.UtcNow;
        List<Server> snapshot = _servers.ToList();
        return Task.Run(async () =>
        {
            try
            {
                int thresholdMs = Math.Clamp(_settingsService.Get("ServerLatencyThresholdMs", ServerLatencyClassifier.DefaultThresholdMs), 50, 2000);
                int nearThresholdPercent = Math.Clamp(_settingsService.Get("ServerLatencyNearThresholdPercent", ServerLatencyClassifier.DefaultNearThresholdPercent), 50, 95);
                await Task.WhenAll(snapshot.Where(s => s.Online).Select(async server =>
                {
                    long? ms = await ServerPing.MeasureAsync(server.IP, server.Port);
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
                Interlocked.Exchange(ref _pingRunning, 0);
            }
        });
    }

    public IReadOnlyList<string> GetServerNames()
    {
        if (_servers.Count > 0)
            return _servers.Select(s => s.Name).ToList();

        return s_defaultServerNames;
    }
}
