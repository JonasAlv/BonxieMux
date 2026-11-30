using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Backend.Perf;

public readonly record struct FrameTelemetrySnapshot(
    double HostPresentedFps,
    double AvgFrameMs,
    double MaxFrameMs,
    double OnePercentLowFps,
    long TotalPresentedFrames);

/// <summary>
/// Tracks presented host frames in a fixed ring buffer and writes atomic JSON snapshots
/// to /dev/shm/skua-host-perf-{pid}.json once per second for PerfRecorder.
/// </summary>
public sealed class HostFrameTelemetryRecorder
{
    private readonly double[] _frameIntervalsMs = new double[512];
    private int _intervalWriteIdx;
    private int _intervalCount;
    private long _lastFrameTimestamp;
    private long _windowStartTimestamp;
    private int _windowFrames;
    private long _totalPresentedFrames;
    private int _statsWriteInFlight;

    public static string GetHostPerfPath(int targetPid) =>
        Path.Combine(Directory.Exists("/dev/shm") ? "/dev/shm" : Path.GetTempPath(), $"skua-host-perf-{targetPid}.json");

    public static FrameTelemetrySnapshot ComputeSnapshot(
        ReadOnlySpan<double> intervalsMs,
        int windowFrames,
        double elapsedSec,
        long totalPresentedFrames)
    {
        double hostFps = windowFrames / elapsedSec;
        double avgMs = elapsedSec * 1000.0 / windowFrames;
        double maxMs = avgMs;
        double onePercentLowFps = hostFps;

        int n = intervalsMs.Length;
        if (n > 0)
        {
            Span<double> scratch = n <= 512 ? stackalloc double[n] : new double[n];
            intervalsMs.CopyTo(scratch);
            scratch.Sort();

            double sum = 0;
            for (int i = 0; i < n; i++)
                sum += scratch[i];
            avgMs = sum / n;
            maxMs = scratch[n - 1];

            int worstCount = Math.Max(1, (n + 99) / 100);
            double worstSum = 0;
            for (int i = n - worstCount; i < n; i++)
                worstSum += scratch[i];
            double onePercentLowMs = worstSum / worstCount;
            if (onePercentLowMs > 0.0)
                onePercentLowFps = 1000.0 / onePercentLowMs;
        }

        return new FrameTelemetrySnapshot(
            Math.Round(hostFps, 2),
            Math.Round(avgMs, 2),
            Math.Round(maxMs, 2),
            Math.Round(onePercentLowFps, 2),
            totalPresentedFrames);
    }

    public void RecordPresentedFrame(string mode, int targetPid)
    {
        long now = Stopwatch.GetTimestamp();
        if (_windowStartTimestamp == 0)
            _windowStartTimestamp = now;

        if (_lastFrameTimestamp != 0)
        {
            double dtMs = (double)(now - _lastFrameTimestamp) * 1000.0 / Stopwatch.Frequency;
            if (dtMs > 0.0 && dtMs < 5000.0)
            {
                _frameIntervalsMs[_intervalWriteIdx] = dtMs;
                _intervalWriteIdx = (_intervalWriteIdx + 1) % _frameIntervalsMs.Length;
                if (_intervalCount < _frameIntervalsMs.Length)
                    _intervalCount++;
            }
        }

        _lastFrameTimestamp = now;
        _windowFrames++;
        _totalPresentedFrames++;

        double elapsedSec = (double)(now - _windowStartTimestamp) / Stopwatch.Frequency;
        if (elapsedSec < 1.0 || _windowFrames <= 0)
            return;

        FrameTelemetrySnapshot snapshot = ComputeSnapshot(
            _frameIntervalsMs.AsSpan(0, _intervalCount),
            _windowFrames,
            elapsedSec,
            _totalPresentedFrames);

        _windowFrames = 0;
        _windowStartTimestamp = now;
        _intervalCount = 0;
        _intervalWriteIdx = 0;

        if (Interlocked.CompareExchange(ref _statsWriteInFlight, 1, 0) != 0)
            return;

        int hostPid = Environment.ProcessId;
        _ = Task.Run(() =>
        {
            try
            {
                string path = GetHostPerfPath(targetPid);
                string tmp = path + ".tmp";
                string json = JsonSerializer.Serialize(new
                {
                    HostPid = hostPid,
                    ChildPid = targetPid,
                    Mode = mode,
                    snapshot.HostPresentedFps,
                    snapshot.AvgFrameMs,
                    snapshot.MaxFrameMs,
                    snapshot.OnePercentLowFps,
                    snapshot.TotalPresentedFrames,
                    UpdatedAtUtc = DateTime.UtcNow
                });
                File.WriteAllText(tmp, json);
                File.Move(tmp, path, overwrite: true);
            }
            catch { }
            finally
            {
                Volatile.Write(ref _statsWriteInFlight, 0);
            }
        });
    }

    public static void TryDeletePerfFile(int targetPid)
    {
        try
        {
            string path = GetHostPerfPath(targetPid);
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }
}
