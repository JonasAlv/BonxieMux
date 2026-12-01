using Skua.Core.Interfaces;

namespace Skua.Core.Threading;

public class GameApiThreadSafeWrapper : IGameApiThreadSafeWrapper, IDisposable
{
    private readonly IScriptInterface _scriptInterface;
    private readonly SemaphoreSlim _apiAccessSemaphore;
    private volatile bool _disposed;

    public GameApiThreadSafeWrapper(IScriptInterface scriptInterface, int maxConcurrentGameCalls = 1)
    {
        _scriptInterface = scriptInterface;
        _apiAccessSemaphore = new(maxConcurrentGameCalls, maxConcurrentGameCalls);
    }

    public void Start()
    {
    }

    public Task StopAsync()
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _apiAccessSemaphore.Dispose();
    }

    public async Task<T> ExecuteAsync<T>(Func<IScriptInterface, T> operation, string operationName = "")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _apiAccessSemaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            return operation(_scriptInterface);
        }
        finally
        {
            _apiAccessSemaphore.Release();
        }
    }

    public async Task ExecuteAsync(Action<IScriptInterface> operation, string operationName = "")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _apiAccessSemaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            operation(_scriptInterface);
        }
        finally
        {
            _apiAccessSemaphore.Release();
        }
    }

    public async Task<T> ExecuteAsyncTask<T>(Func<IScriptInterface, Task<T>> operation, string operationName = "")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _apiAccessSemaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            return await operation(_scriptInterface).ConfigureAwait(false);
        }
        finally
        {
            _apiAccessSemaphore.Release();
        }
    }

    public async Task ExecuteAsyncTask(Func<IScriptInterface, Task> operation, string operationName = "")
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _apiAccessSemaphore.WaitAsync().ConfigureAwait(false);
        try
        {
            await operation(_scriptInterface).ConfigureAwait(false);
        }
        finally
        {
            _apiAccessSemaphore.Release();
        }
    }

    public IReadOnlyCollection<GameApiCall> GetPendingCalls()
    {
        return Array.Empty<GameApiCall>();
    }

    public void ClearPendingCalls()
    {
    }
}

public interface IGameApiThreadSafeWrapper
{
    void Start();
    Task StopAsync();
    Task<T> ExecuteAsync<T>(Func<IScriptInterface, T> operation, string operationName = "");
    Task ExecuteAsync(Action<IScriptInterface> operation, string operationName = "");
    Task<T> ExecuteAsyncTask<T>(Func<IScriptInterface, Task<T>> operation, string operationName = "");
    Task ExecuteAsyncTask(Func<IScriptInterface, Task> operation, string operationName = "");
    IReadOnlyCollection<GameApiCall> GetPendingCalls();
    void ClearPendingCalls();
}

public class GameApiCall
{
    public string OperationName { get; set; } = string.Empty;
    public DateTime ExecutionTime { get; set; }
    public bool IsAsync { get; set; }
    public long DurationMs { get; set; }
    public Exception? Error { get; set; }
}
