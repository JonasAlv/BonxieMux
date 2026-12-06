using System.Collections.Concurrent;

namespace Skua.Core.Scripts;

public class ConcurrentScriptExecutor : IDisposable
{
    private readonly SemaphoreSlim _executionSemaphore;
    private readonly ConcurrentDictionary<string, ScriptExecutionContext> _activeScripts = new();
    private int _disposed;

    public ConcurrentScriptExecutor(int maxConcurrentScripts = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrentScripts, 1);
        _executionSemaphore = new(maxConcurrentScripts, maxConcurrentScripts);
    }

    public async Task<ScriptExecutionContext> StartScriptAsync(
        string scriptId,
        Func<CancellationToken, Task> scriptAction)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _executionSemaphore.WaitAsync().ConfigureAwait(false);
        if (Volatile.Read(ref _disposed) != 0)
        {
            try { _executionSemaphore.Release(); } catch (ObjectDisposedException) { }
            throw new ObjectDisposedException(nameof(ConcurrentScriptExecutor));
        }

        ScriptExecutionContext context = new(scriptId);
        if (!_activeScripts.TryAdd(scriptId, context))
        {
            context.Dispose();
            _executionSemaphore.Release();
            throw new InvalidOperationException($"Script '{scriptId}' is already running.");
        }

        _ = ExecuteScriptInternalAsync(scriptId, scriptAction, context);

        return context;
    }

    private async Task ExecuteScriptInternalAsync(
        string scriptId,
        Func<CancellationToken, Task> scriptAction,
        ScriptExecutionContext context)
    {
        try
        {
            context.MarkRunning();
            await scriptAction(context.CancellationToken).ConfigureAwait(false);
            context.MarkCompleted();
        }
        catch (OperationCanceledException)
        {
            context.MarkCancelled();
        }
        catch (Exception ex)
        {
            context.MarkFailed(ex);
        }
        finally
        {
            _activeScripts.TryRemove(scriptId, out _);
            if (Volatile.Read(ref _disposed) == 0)
            {
                try
                {
                    _executionSemaphore.Release();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    public async Task StopScriptAsync(string scriptId)
    {
        if (_activeScripts.TryGetValue(scriptId, out ScriptExecutionContext? context))
        {
            context.Cancel();
            try
            {
                await context.WaitForCompletionAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    public IReadOnlyDictionary<string, ScriptExecutionContext> GetActiveScripts()
    {
        Dictionary<string, ScriptExecutionContext> dict = new();
        foreach (KeyValuePair<string, ScriptExecutionContext> kvp in _activeScripts)
        {
            dict.Add(kvp.Key, kvp.Value);
        }
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, ScriptExecutionContext>(dict);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        foreach (KeyValuePair<string, ScriptExecutionContext> kvp in _activeScripts)
        {
            kvp.Value.Cancel();
        }
        _executionSemaphore.Dispose();
    }
}

public class ScriptExecutionContext : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource _completionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DateTime _startTime;
    private volatile ExecutionState _state = ExecutionState.Pending;
    private volatile Exception? _error;
    private volatile bool _disposed;

    public string ScriptId { get; }
    public CancellationToken CancellationToken => _cts.Token;
    public ExecutionState State => _state;
    public Exception? Error => _error;
    public TimeSpan Elapsed => DateTime.UtcNow - _startTime;

    public ScriptExecutionContext(string scriptId)
    {
        ScriptId = scriptId;
        _startTime = DateTime.UtcNow;
    }

    public void Cancel()
    {
        if (_disposed)
            return;
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    internal void MarkRunning()
    {
        _state = ExecutionState.Running;
    }

    public void MarkCompleted()
    {
        _state = ExecutionState.Completed;
        _completionSource.TrySetResult();
    }

    public void MarkCancelled()
    {
        _state = ExecutionState.Cancelled;
        _completionSource.TrySetCanceled();
    }

    public void MarkFailed(Exception ex)
    {
        _error = ex;
        _state = ExecutionState.Failed;
        _completionSource.TrySetException(ex);
    }

    public async Task WaitForCompletionAsync()
    {
        await _completionSource.Task.ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cts.Dispose();
    }
}

public enum ExecutionState
{
    Pending,
    Running,
    Completed,
    Cancelled,
    Failed
}
