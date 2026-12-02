using System.Diagnostics;
using System.Threading.Channels;

namespace Skua.Core.Services;

public class ConcurrentLoggingService : IDisposable
{
    private readonly Channel<LogEntry> _logChannel = Channel.CreateUnbounded<LogEntry>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _cts = new();
    private readonly Action<LogEntry> _logAction;
    private readonly Task _processingTask;
    private int _disposed;

    public ConcurrentLoggingService(Action<LogEntry> logAction)
    {
        _logAction = logAction;
        _processingTask = ProcessLogsAsync(_cts.Token);
    }

    public void Log(string message, LogLevel level = LogLevel.Info, string? category = null)
    {
        if (Volatile.Read(ref _disposed) == 1)
            return;

        LogEntry entry = new()
        {
            Message = message,
            Level = level,
            Category = category,
            Timestamp = DateTime.UtcNow,
            ThreadId = Thread.CurrentThread.ManagedThreadId
        };

        _logChannel.Writer.TryWrite(entry);
    }

    private async Task ProcessLogsAsync(CancellationToken ct)
    {
        try
        {
            await foreach (LogEntry entry in _logChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    _logAction(entry);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"Error processing log: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        _logChannel.Writer.TryComplete();
        _cts.Cancel();
        _ = _processingTask.ContinueWith(_ => _cts.Dispose(), TaskScheduler.Default);
    }
}

public class LogEntry
{
    public string Message { get; set; } = string.Empty;
    public LogLevel Level { get; set; }
    public string? Category { get; set; }
    public DateTime Timestamp { get; set; }
    public int ThreadId { get; set; }
}

public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error
}
