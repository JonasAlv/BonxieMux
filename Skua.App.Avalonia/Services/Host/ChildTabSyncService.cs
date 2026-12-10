using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Services;
using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.Services.Host;

/// <summary>
/// Manages the child client process's background tab-sync loops: publishing username,
/// map/cell/pad location, script state, and shared options, and polling shared option commands.
/// </summary>
public sealed class ChildTabSyncService : IDisposable
{
    private readonly IScriptInterface _bot;
    private readonly IScriptMap _map;
    private readonly IScriptPlayer _player;
    private readonly IScriptOption _options;
    private readonly IScriptManager _scriptManager;
    private readonly Action _sendScriptStateToHost;
    private readonly Action<Action> _postToUi;
    private readonly int _processId;

    private string _lastTabState = string.Empty;
    private DateTime _lastScriptRunning = DateTime.MinValue;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    public ChildTabSyncService(
        IScriptInterface bot,
        IScriptMap map,
        IScriptPlayer player,
        IScriptOption options,
        IScriptManager scriptManager,
        Action sendScriptStateToHost,
        Action<Action> postToUi)
    {
        _bot = bot;
        _map = map;
        _player = player;
        _options = options;
        _scriptManager = scriptManager;
        _sendScriptStateToHost = sendScriptStateToHost;
        _postToUi = postToUi;
        _processId = Environment.ProcessId;
    }

    public void Start()
    {
        if (_disposed || _cts != null)
            return;

        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;
        _ = Task.Run(() => RunBackgroundTabSyncLoopAsync(ct));
        _ = Task.Run(() => RunOptionCommandLoopAsync(ct));
    }

    private async Task RunBackgroundTabSyncLoopAsync(CancellationToken ct)
    {
        string lastWrittenUsername = string.Empty;
        string lastLocationKey = string.Empty;
        DateTime lastLocationWriteUtc = DateTime.MinValue;
        int tick = 0;

        try
        {
            PublishSharedOptions();
            _sendScriptStateToHost();

            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
                tick++;

                try
                {
                    if (_bot.Player.LoggedIn && !string.IsNullOrWhiteSpace(_bot.Player.Username))
                    {
                        string username = _bot.Player.Username;
                        string dir = ClientFileSources.TabsDIR;
                        Directory.CreateDirectory(dir);

                        if (username != lastWrittenUsername)
                        {
                            lastWrittenUsername = username;
                            string usernameFile = Path.Combine(dir, $"{_processId}.txt");
                            File.WriteAllText(usernameFile, username);
                        }

                        if (_map.Loaded && !string.IsNullOrWhiteSpace(_map.Name) && !string.IsNullOrWhiteSpace(_player.Cell))
                        {
                            string room = _map.RoomNumber > 0 ? _map.RoomNumber.ToString() : string.Empty;
                            string pad = string.IsNullOrWhiteSpace(_player.Pad) ? "Spawn" : _player.Pad;
                            string locationKey = $"{username}\n{_map.Name}\n{room}\n{_player.Cell}\n{pad}";
                            DateTime nowUtc = DateTime.UtcNow;

                            // Readers enforce a 5s staleness window on UpdatedUtc; write immediately on change
                            // or every 3s as a lightweight heartbeat while stationary.
                            if (locationKey != lastLocationKey || (nowUtc - lastLocationWriteUtc) >= TimeSpan.FromSeconds(3))
                            {
                                lastLocationKey = locationKey;
                                lastLocationWriteUtc = nowUtc;
                                string locationFile = Path.Combine(dir, $"{_processId}.location.json");
                                string temporaryFile = locationFile + ".tmp";
                                string locationJson = JsonSerializer.Serialize(new
                                {
                                    Map = _map.Name,
                                    Room = room,
                                    Cell = _player.Cell,
                                    Pad = pad,
                                    Username = username,
                                    UpdatedUtc = nowUtc
                                });
                                File.WriteAllText(temporaryFile, locationJson);
                                File.Move(temporaryFile, locationFile, true);
                            }
                        }
                    }
                }
                catch { }

                if ((tick & 1) == 0)
                    WriteTabState();

                // OptionSharing TTL is 15s; refreshing every 6s keeps it well within the window with 3x fewer writes.
                if (tick % 6 == 0)
                    PublishSharedOptions();
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task RunOptionCommandLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
                ApplySharedOptionCommands();
            }
        }
        catch (OperationCanceledException) { }
    }

    private void WriteTabState()
    {
        try
        {
            ArmyOptionFeedback.Publish(_options, _processId);
            if (_scriptManager.ScriptRunning)
                _lastScriptRunning = DateTime.UtcNow;
            bool running = _scriptManager.ScriptRunning
                || (DateTime.UtcNow - _lastScriptRunning < TimeSpan.FromMinutes(5) && !_player.Playing);
            string state = $"{_scriptManager.LoadedScript}\n{(running ? 1 : 0)}";
            if (state == _lastTabState)
                return;

            _lastTabState = state;
            string dir = ClientFileSources.TabsDIR;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, $"{_processId}.state"), state);
        }
        catch { }
    }

    private void PublishSharedOptions()
    {
        try
        {
            string account = $"Not logged in ({_processId})";
            if (_player.LoggedIn && !string.IsNullOrWhiteSpace(_player.Username))
                account = _player.Username;
            OptionSharing.Publish(_options, _processId, account);
        }
        catch { }
    }

    private void ApplySharedOptionCommands()
    {
        try
        {
            var commands = OptionSharing.Take(_processId);
            if (commands.Count == 0)
                return;

            _postToUi(() =>
            {
                foreach (var command in commands)
                {
                    try { OptionSharing.Apply(_options, command); }
                    catch { }
                }
                PublishSharedOptions();
            });
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        OptionSharing.Remove(_processId);
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;

        try
        {
            string dir = ClientFileSources.TabsDIR;
            DeleteIfExists(Path.Combine(dir, $"{_processId}.txt"));
            DeleteIfExists(Path.Combine(dir, $"{_processId}.state"));
            string locationFile = Path.Combine(dir, $"{_processId}.location.json");
            DeleteIfExists(locationFile);
            DeleteIfExists(locationFile + ".tmp");
        }
        catch { }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }
}
