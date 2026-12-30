using Skua.Core.Interfaces;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Shared.Avalonia.Services.Scripts;

public interface IScriptQueueObserver
{
    void OnIndexChanged(int index);
    void OnItemStatus(int index, string status, string? duration = null);
}

/// <summary>
/// Structured, fully cancellable async queue runner replacing <c>async void</c>
/// recursion and uncancelled delays in <see cref="ViewModels.ScriptSchedulerViewModel"/>.
/// </summary>
public sealed class ScriptQueueRunner
{
    private readonly IScriptManager _manager;
    private readonly IScriptPlayer? _player;
    private readonly Stopwatch _stopwatch = new();
    private TaskCompletionSource<bool>? _scriptStoppedTcs;

    public ScriptQueueRunner(IScriptManager manager, IScriptPlayer? player)
    {
        _manager = manager;
        _player = player;
    }

    public string FormattedDuration
    {
        get
        {
            TimeSpan ts = _stopwatch.Elapsed;
            return $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}";
        }
    }

    public void NotifyScriptStopped()
    {
        _manager.OverrideStorage = null;
        _stopwatch.Stop();
        Interlocked.Exchange(ref _scriptStoppedTcs, null)?.TrySetResult(true);
    }

    public async Task RunAsync(
        IReadOnlyList<(string Path, string Name, string? Storage)> items,
        IScriptQueueObserver observer,
        CancellationToken ct)
    {
        int index = 0;

        while (index < items.Count)
        {
            ct.ThrowIfCancellationRequested();
            observer.OnIndexChanged(index);

            if (_player is not null && !_player.LoggedIn)
            {
                while (!_player.LoggedIn)
                {
                    ct.ThrowIfCancellationRequested();
                    await Task.Delay(1500, ct);
                }
                await Task.Delay(3000, ct);
            }

            (string path, string name, string? storage) = items[index];
            if (!File.Exists(path))
            {
                observer.OnItemStatus(index, "File Not Found");
                index++;
                if (index < items.Count)
                    await Task.Delay(1500, ct);
                continue;
            }

            if (_manager.ScriptRunning)
            {
                if (IsSameLoadedScript(path) && string.Equals(_manager.RunOverrideStorage, storage, StringComparison.OrdinalIgnoreCase))
                {
                    observer.OnItemStatus(index, "Running");
                    _stopwatch.Restart();
                    if (!await WaitForScriptStopAsync(ct))
                        break;
                    index = AdvanceAfterStop(index, observer);
                    if (index < items.Count)
                        await Task.Delay(2000, ct);
                    continue;
                }

                Trace.WriteLine($"Stopping lingering script ({_manager.LoadedScript}) before launching scheduled script ({name})...");
                try { await _manager.StopScript(); } catch { }
                await Task.Delay(1500, ct);
            }

            observer.OnItemStatus(index, "Running");
            _stopwatch.Restart();

            TaskCompletionSource<bool> stoppedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _scriptStoppedTcs, stoppedTcs);

            try
            {
                try
                {
                    _manager.SetLoadedScript(path);
                    string? previousOverride = _manager.OverrideStorage;
                    bool previousSilentConfig = _manager.SilentConfig;
                    Task<Exception?> start;
                    try
                    {
                        _manager.OverrideStorage = storage;
                        _manager.SilentConfig = true;
                        start = _manager.StartScript();
                    }
                    finally
                    {
                        _manager.OverrideStorage = previousOverride;
                        _manager.SilentConfig = previousSilentConfig;
                    }
                    Exception? startEx = await start;

                    if (startEx is not null)
                    {
                        observer.OnItemStatus(index, "Failed", FormattedDuration);
                        Exception actual = startEx is TargetInvocationException && startEx.InnerException is not null
                            ? startEx.InnerException
                            : startEx;
                        Trace.WriteLine($"Scheduler script failed to start: {actual.Message}");
                        index++;
                        if (index < items.Count)
                            await Task.Delay(3000, ct);
                        continue;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    observer.OnItemStatus(index, "Crashed", FormattedDuration);
                    Exception actual = ex is TargetInvocationException && ex.InnerException is not null
                        ? ex.InnerException
                        : ex;
                    Trace.WriteLine($"Scheduler script crash: {actual.Message}");
                    index++;
                    if (index < items.Count)
                        await Task.Delay(3000, ct);
                    continue;
                }

                using (ct.Register(() => stoppedTcs.TrySetCanceled(ct)))
                {
                    await stoppedTcs.Task;
                }
            }
            finally
            {
                Interlocked.CompareExchange(ref _scriptStoppedTcs, null, stoppedTcs);
                _manager.OverrideStorage = null;
            }

            index = AdvanceAfterStop(index, observer);
            if (index < items.Count)
                await Task.Delay(2000, ct);
        }
    }

    private async Task<bool> WaitForScriptStopAsync(CancellationToken ct)
    {
        TaskCompletionSource<bool> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _scriptStoppedTcs, tcs);
        try
        {
            // Re-check after publishing _scriptStoppedTcs in case NotifyScriptStopped ran before Volatile.Write.
            if (!_manager.ScriptRunning)
                return true;

            using CancellationTokenRegistration reg = ct.Register(() => tcs.TrySetCanceled(ct));
            await tcs.Task;
            return true;
        }
        finally
        {
            Interlocked.CompareExchange(ref _scriptStoppedTcs, null, tcs);
        }
    }

    private int AdvanceAfterStop(int index, IScriptQueueObserver observer)
    {
        if (_player is not null && !_player.LoggedIn)
        {
            observer.OnItemStatus(index, "Disconnected");
            return index;
        }

        observer.OnItemStatus(index, "Completed", FormattedDuration);
        return index + 1;
    }

    private bool IsSameLoadedScript(string nextPath)
    {
        string currentLoaded = _manager.LoadedScript ?? string.Empty;
        if (string.IsNullOrEmpty(currentLoaded))
            return false;

        try
        {
            return string.Equals(
                Path.GetFullPath(currentLoaded),
                Path.GetFullPath(nextPath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(currentLoaded, nextPath, StringComparison.OrdinalIgnoreCase);
        }
    }
}
