using Skua.Core.Interfaces;
using Skua.Core.Interfaces.Services;
using Skua.Core.Models.Auras;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace Skua.Core.Services;

/// <summary>
/// Service that monitors aura changes and publishes events.
/// </summary>
public class AuraMonitorService : IAuraMonitorService, IDisposable, IAsyncDisposable
{
    private readonly IScriptSelfAuras _selfAuras;
    private readonly IScriptTargetAuras _targetAuras;
    private readonly Timer _pollTimer;
    private readonly ConcurrentDictionary<string, AuraState> _selfAuraStates = new();
    private readonly ConcurrentDictionary<string, AuraState> _targetAuraStates = new();
    private readonly HashSet<string> _scratchAuraNames = new(StringComparer.Ordinal);
    private readonly List<string> _scratchKeysToRemove = new();
    private readonly object _lockObject = new();
    private volatile bool _disposed;
    private volatile bool _isMonitoring;
    private int _polling;


    public event Action<string, DateTimeOffset, float, float, SubjectType>? AuraActivated;


    public event Action<string, SubjectType>? AuraDeactivated;


    public event Action<string, float, float, SubjectType>? AuraStackChanged;

    public bool IsMonitoring
    {
        get => _isMonitoring;
        private set => _isMonitoring = value;
    }

    public int SubscriberCount =>
        (AuraActivated?.GetInvocationList().Length ?? 0) +
        (AuraDeactivated?.GetInvocationList().Length ?? 0) +
        (AuraStackChanged?.GetInvocationList().Length ?? 0);

    private class AuraState
    {
        public string Name { get; init; } = string.Empty;
        public float StackValue { get; set; }
        public DateTimeOffset TimeStarted { get; init; }
        public int DurationSeconds { get; init; }
        public bool IsActive { get; set; }
    }

    public AuraMonitorService(
        IScriptSelfAuras selfAuras,
        IScriptTargetAuras targetAuras)
    {
        _selfAuras = selfAuras;
        _targetAuras = targetAuras;
        _pollTimer = new Timer(PollAuras, null, Timeout.Infinite, Timeout.Infinite);
    }

    public void EnsureMonitoring(int pollIntervalMs = 100)
    {
        lock (_lockObject)
        {
            if (_disposed)
                return;

            switch (IsMonitoring)
            {
                case false when SubscriberCount > 0:
                    IsMonitoring = true;
                    _pollTimer.Change(0, pollIntervalMs);
                    break;
                case true when SubscriberCount == 0:
                    IsMonitoring = false;
                    _pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
                    _selfAuraStates.Clear();
                    _targetAuraStates.Clear();
                    break;
            }
        }
    }

    public void StartMonitoring(int pollIntervalMs = 100)
    {
        lock (_lockObject)
        {
            if (_disposed || IsMonitoring)
                return;

            IsMonitoring = true;
            _pollTimer.Change(0, pollIntervalMs);
        }
    }

    public void StopMonitoring()
    {
        lock (_lockObject)
        {
            if (_disposed || !IsMonitoring)
                return;

            IsMonitoring = false;
            _pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
        }
    }

    private void PollAuras(object? state)
    {
        if (_disposed || !_isMonitoring)
            return;

        if (Interlocked.Exchange(ref _polling, 1) != 0)
            return;

        try
        {
            if (_disposed || !_isMonitoring)
                return;

            if (SubscriberCount == 0)
            {
                StopMonitoring();
                return;
            }

            CheckAuras(_selfAuras.Auras, _selfAuraStates, SubjectType.Self);
            CheckAuras(_targetAuras.Auras, _targetAuraStates, SubjectType.Target);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"AuraMonitorService.PollAuras error: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _polling, 0);
        }
    }

    private void CheckAuras(List<Aura>? currentAuras, ConcurrentDictionary<string, AuraState> stateDict, SubjectType subject)
    {
        if (currentAuras == null) return;

        _scratchAuraNames.Clear();
        foreach (Aura aura in currentAuras)
        {
            if (string.IsNullOrEmpty(aura.Name)) continue;
            _scratchAuraNames.Add(aura.Name);

            float stackValue = aura.Value;

            if (stateDict.TryGetValue(aura.Name, out AuraState? existingState))
            {
                if (existingState.StackValue == stackValue)
                    continue;

                float oldValue = existingState.StackValue;
                existingState.StackValue = stackValue;

                AuraStackChanged?.Invoke(aura.Name, oldValue, stackValue, subject);
            }
            else
            {
                AuraState newState = new()
                {
                    Name = aura.Name,
                    StackValue = stackValue,
                    TimeStarted = aura.TimeStamp,
                    DurationSeconds = aura.Duration,
                    IsActive = true
                };

                stateDict[aura.Name] = newState;

                AuraActivated?.Invoke(
                    aura.Name,
                    newState.TimeStarted,
                    newState.DurationSeconds,
                    stackValue,
                    subject
                );
            }
        }

        _scratchKeysToRemove.Clear();
        foreach (KeyValuePair<string, AuraState> kvp in stateDict)
        {
            if (!_scratchAuraNames.Contains(kvp.Key))
                _scratchKeysToRemove.Add(kvp.Key);
        }

        foreach (string key in _scratchKeysToRemove)
        {
            if (stateDict.TryRemove(key, out AuraState? removedState))
            {
                AuraDeactivated?.Invoke(removedState.Name, subject);
            }
        }
    }

    public void Dispose()
    {
        lock (_lockObject)
        {
            if (_disposed)
                return;
            _disposed = true;
            IsMonitoring = false;
            _pollTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _pollTimer.Dispose();
            _selfAuraStates.Clear();
            _targetAuraStates.Clear();
        }
        GC.SuppressFinalize(this);
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return default;
    }
}