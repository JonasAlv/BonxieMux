namespace Skua.Core.Utils;

public class TimeLimiter
{
    private readonly Dictionary<string, long> _last = new();
    private readonly Lock _sync = new();
    private const int MaxCacheSize = 1000; // Reasonable limit for cache size
    private const long CleanupThreshold = 5 * 60 * 1000; // 5 minutes in milliseconds

    /// <summary>
    /// Runs an <see cref="Action"/> if the specified <paramref name="delay"/> has passed since its last invoke.
    /// </summary>
    /// <param name="name">Name of the action (must be unique for your action).</param>
    /// <param name="delay">Delay between the invoking of the <paramref name="action"/></param>
    /// <param name="action"><see cref="Action"/> to invoke.</param>
    /// <returns><see langword="true"/> if the action was invoked.</returns>
    public bool LimitedRun(string name, int delay, Action action)
    {
        long now = Environment.TickCount64;
        lock (_sync)
        {
            // Perform periodic cleanup to prevent unbounded growth
            if (_last.Count > MaxCacheSize)
                CleanupOldEntries(now);

            if (_last.TryGetValue(name, out long time) && now - time < delay)
                return false;

            _last[name] = now;
        }

        action();
        return true;
    }

    /// <summary>
    /// Removes entries older than the cleanup threshold to prevent memory growth.
    /// </summary>
    private void CleanupOldEntries(long currentTick)
    {
        string[] keysToRemove = _last.Where(kvp => currentTick - kvp.Value > CleanupThreshold)
                                     .Select(kvp => kvp.Key)
                                     .ToArray();

        foreach (string key in keysToRemove)
        {
            _last.Remove(key);
        }
    }
}