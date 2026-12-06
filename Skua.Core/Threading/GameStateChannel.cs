using System.Diagnostics;
using System.Threading.Channels;

namespace Skua.Core.Threading;

public interface IGameStateChange
{
    string Category { get; }
    object? Data { get; }
    DateTime Timestamp { get; }
}

public class GameStateChange : IGameStateChange
{
    public string Category { get; set; } = string.Empty;
    public object? Data { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

public class GameStateChannel : IDisposable
{
    private readonly Channel<GameStateChange> _stateChannel;
    private readonly CancellationTokenSource _cts;
    private readonly CancellationToken _ct;
    private readonly object _lifecycleLock = new();
    private Task? _processingTask;
    private readonly Action<GameStateChange> _stateProcessor;
    private volatile bool _stopping;
    private volatile bool _disposed;

    public GameStateChannel(Action<GameStateChange> stateProcessor, int capacity = 100)
    {
        _stateProcessor = stateProcessor;
        _cts = new();
        _ct = _cts.Token;
        _stateChannel = Channel.CreateBounded<GameStateChange>(new BoundedChannelOptions(capacity > 0 ? capacity : 100)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });
    }

    public void Start()
    {
        lock (_lifecycleLock)
        {
            if (_disposed || _stopping || _processingTask != null)
                return;

            _processingTask = ProcessStateChangesAsync(_ct);
        }
    }

    public async ValueTask PublishAsync(IGameStateChange change)
    {
        if (_disposed || _stopping)
            return;

        GameStateChange gsc = ToGameStateChange(change);

        try
        {
            await _stateChannel.Writer.WriteAsync(gsc, _ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ChannelClosedException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Publish(IGameStateChange change)
    {
        if (_disposed || _stopping)
            return;

        _stateChannel.Writer.TryWrite(ToGameStateChange(change));
    }

    private static GameStateChange ToGameStateChange(IGameStateChange change)
    {
        return change as GameStateChange ?? new GameStateChange
        {
            Category = change.Category,
            Data = change.Data,
            Timestamp = change.Timestamp
        };
    }

    private async Task ProcessStateChangesAsync(CancellationToken ct)
    {
        try
        {
            await foreach (GameStateChange stateChange in _stateChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    _stateProcessor(stateChange);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"GameStateChannel processor error: {ex}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task StopAsync()
    {
        Task? processingTask;
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;

            _stopping = true;
            _stateChannel.Writer.TryComplete();
            _cts.Cancel();
            processingTask = _processingTask;
        }

        if (processingTask != null)
        {
            await processingTask.ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;

            _stopping = true;
            _disposed = true;
            _stateChannel.Writer.TryComplete();
            _cts.Cancel();
            _cts.Dispose();
        }
    }
}

public static class GameStateCategories
{
    public const string PlayerInventory = nameof(PlayerInventory);
    public const string PlayerStats = nameof(PlayerStats);
    public const string MapChanged = nameof(MapChanged);
    public const string MonsterSpawned = nameof(MonsterSpawned);
    public const string MonsterKilled = nameof(MonsterKilled);
    public const string ItemDropped = nameof(ItemDropped);
    public const string AuraApplied = nameof(AuraApplied);
    public const string AuraRemoved = nameof(AuraRemoved);
    public const string CombatStart = nameof(CombatStart);
    public const string CombatEnd = nameof(CombatEnd);
}
