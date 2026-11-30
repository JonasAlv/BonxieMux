using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Skua.Backend.Flash;

/// <summary>
/// Parses Mugetsu stdout/stderr performance telemetry lines and writes atomic JSON snapshots
/// to /dev/shm/skua-mugetsu-perf-{pid}.json for PerfRecorder.
/// </summary>
internal sealed class MugetsuTelemetryTracker
{
    private static readonly Regex AnsiEscapeRegex = new(@"\x1B\[[0-9;]*[A-Za-z]", RegexOptions.Compiled);
    private static readonly Regex BackendRegex = new(@"Using (?:preferred|fallback) backend (.+)", RegexOptions.Compiled);
    private static readonly Regex GraphicsApiRegex = new(@"Using graphics API (\S+) on (.+?) \(type:\s*([^)]+)\)", RegexOptions.Compiled);
    private static readonly Regex SurfaceFormatRegex = new(@"Using surface format (.+)", RegexOptions.Compiled);
    private static readonly Regex InterpToggleRegex = new(@"Frame interpolation turned (on|off)", RegexOptions.Compiled);
    private static readonly Regex MonitorHzRegex = new(@"monitor refreshes at ([0-9.]+)\s*Hz", RegexOptions.Compiled);
    private static readonly Regex PerfSummaryRegex = new(
        @"game fps ([0-9.]+), drawn ([0-9.]+), presented ([0-9.]+) \| frame avg ([0-9.]+)ms max ([0-9.]+)ms \| worst gap ([0-9.]+)ms, hitches ([0-9]+) \| render avg ([0-9.]+)ms max ([0-9.]+)ms",
        RegexOptions.Compiled);
    private static readonly Regex PerDrawnRegex = new(@"per drawn frame:\s*(.+)", RegexOptions.Compiled);
    private static readonly Regex RenderBreakdownRegex = new(@"render time per drawn frame \(ms\):\s*(.+)", RegexOptions.Compiled);
    private static readonly Regex InterpInlineRegex = new(@";\s*interpolation\s+(.+)$", RegexOptions.Compiled);
    private static readonly Regex InterpReplayRegex = new(@"interpolation replay:\s*(.+)", RegexOptions.Compiled);
    private static readonly Regex ObjectsRegex = new(@"^objects:\s*(.+)", RegexOptions.Compiled);
    private static readonly Regex MemoryRegex = new(@"^memory:\s*(.+)", RegexOptions.Compiled);
    private static readonly Regex MemNumbersRegex = new(@"process commit ([0-9]+) MB,\s*rust heap ([0-9]+) MB", RegexOptions.Compiled);
    private static readonly Regex SlowFrameRegex = new(@"slow frame\b(.*)", RegexOptions.Compiled);
    private static readonly Regex SlowRenderRegex = new(@"slow render\b(.*)", RegexOptions.Compiled);

    private readonly object _lock = new();
    private MugetsuPerfSnapshot? _snapshot;

    public static string GetMugetsuPerfPath(int childPid) =>
        Path.Combine(Directory.Exists("/dev/shm") ? "/dev/shm" : Path.GetTempPath(), $"skua-mugetsu-perf-{childPid}.json");

    public void Start(int mugetsuPid, string transportMode)
    {
        lock (_lock)
        {
            _snapshot = new MugetsuPerfSnapshot
            {
                ChildPid = Environment.ProcessId,
                MugetsuPid = mugetsuPid,
                TransportMode = transportMode,
                StartedAtUtc = DateTime.UtcNow
            };
            WriteSnapshotLocked();
        }
    }

    public void ProcessLogLine(string rawLine)
    {
        string clean = AnsiEscapeRegex.Replace(rawLine, string.Empty).Trim();
        if (string.IsNullOrEmpty(clean))
            return;

        lock (_lock)
        {
            MugetsuPerfSnapshot? snap = _snapshot;
            if (snap == null)
                return;

            if (ApplyParsedLine(snap, clean))
                WriteSnapshotLocked();
        }
    }

    internal static bool ApplyParsedLine(MugetsuPerfSnapshot snap, string clean)
    {
        bool dirty = false;
        Match m;

        if ((m = BackendRegex.Match(clean)).Success)
        {
            snap.PreferredBackend = m.Groups[1].Value.Trim();
            dirty = true;
        }
        if ((m = GraphicsApiRegex.Match(clean)).Success)
        {
            string api = m.Groups[1].Value.Trim();
            snap.GraphicsApi = api.Equals("gl", StringComparison.OrdinalIgnoreCase)
                ? "OpenGL"
                : api.Equals("vulkan", StringComparison.OrdinalIgnoreCase)
                    ? "Vulkan"
                    : api;
            snap.GpuAdapter = m.Groups[2].Value.Trim();
            snap.GpuType = m.Groups[3].Value.Trim();
            dirty = true;
        }
        if ((m = SurfaceFormatRegex.Match(clean)).Success)
        {
            snap.SurfaceFormat = m.Groups[1].Value.Trim();
            dirty = true;
        }
        if ((m = InterpToggleRegex.Match(clean)).Success)
        {
            snap.InterpolationState = m.Groups[1].Value.Trim();
            dirty = true;
        }
        if ((m = MonitorHzRegex.Match(clean)).Success)
        {
            int hz = (int)Math.Round(ParseDoubleInvariant(m.Groups[1].Value));
            if (hz > 0)
            {
                snap.MonitorRefreshHz = hz;
                dirty = true;
            }
        }

        string perfPayload = string.Empty;
        if (clean.Contains("ruffle_aqw_perf", StringComparison.Ordinal))
        {
            int colonIdx = clean.IndexOf("ruffle_aqw_perf:", StringComparison.Ordinal);
            perfPayload = colonIdx >= 0
                ? clean[(colonIdx + "ruffle_aqw_perf:".Length)..].Trim()
                : clean;

            snap.RecentPerfLogs.Add($"[{DateTime.Now:HH:mm:ss}] {perfPayload}");
            if (snap.RecentPerfLogs.Count > 60)
                snap.RecentPerfLogs.RemoveAt(0);
            dirty = true;
        }

        if ((m = PerfSummaryRegex.Match(clean)).Success)
        {
            snap.GameFps = ParseDoubleInvariant(m.Groups[1].Value);
            snap.DrawnFps = ParseDoubleInvariant(m.Groups[2].Value);
            snap.PresentedFps = ParseDoubleInvariant(m.Groups[3].Value);
            snap.FrameAvgMs = ParseDoubleInvariant(m.Groups[4].Value);
            snap.FrameMaxMs = ParseDoubleInvariant(m.Groups[5].Value);
            snap.WorstGapMs = ParseDoubleInvariant(m.Groups[6].Value);
            snap.Hitches = int.TryParse(m.Groups[7].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) ? h : 0;
            snap.RenderAvgMs = ParseDoubleInvariant(m.Groups[8].Value);
            snap.RenderMaxMs = ParseDoubleInvariant(m.Groups[9].Value);
            snap.WindowCount++;
            snap.LastPerfUpdateUtc = DateTime.UtcNow;
            dirty = true;
        }
        else if ((m = PerDrawnRegex.Match(clean)).Success)
        {
            snap.PerDrawnFrameCounters = m.Groups[1].Value.Trim();
            dirty = true;
        }
        else if ((m = RenderBreakdownRegex.Match(clean)).Success)
        {
            string breakdown = m.Groups[1].Value.Trim();
            snap.RenderTimeBreakdown = breakdown;
            Match im = InterpInlineRegex.Match(breakdown);
            if (im.Success)
                snap.InterpolationState = im.Groups[1].Value.Trim();
            dirty = true;
        }
        else if ((m = InterpReplayRegex.Match(clean)).Success)
        {
            snap.InterpolationReplay = m.Groups[1].Value.Trim();
            dirty = true;
        }
        else if (!string.IsNullOrEmpty(perfPayload) && (m = ObjectsRegex.Match(perfPayload)).Success)
        {
            snap.ObjectsReport = m.Groups[1].Value.Trim();
            dirty = true;
        }
        else if (!string.IsNullOrEmpty(perfPayload) && (m = MemoryRegex.Match(perfPayload)).Success)
        {
            string memText = m.Groups[1].Value.Trim();
            snap.MemoryReport = memText;
            Match nm = MemNumbersRegex.Match(memText);
            if (nm.Success)
            {
                if (long.TryParse(nm.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long commitMb))
                    snap.ProcessCommitMb = commitMb;
                if (long.TryParse(nm.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long heapMb))
                    snap.RustHeapMb = heapMb;
            }
            dirty = true;
        }
        else if ((m = SlowFrameRegex.Match(clean)).Success)
        {
            snap.SlowFrameCount++;
            snap.LastSlowEvent = $"[{DateTime.Now:HH:mm:ss}] slow frame{m.Groups[1].Value}";
            dirty = true;
        }
        else if ((m = SlowRenderRegex.Match(clean)).Success)
        {
            snap.SlowRenderCount++;
            snap.LastSlowEvent = $"[{DateTime.Now:HH:mm:ss}] slow render{m.Groups[1].Value}";
            dirty = true;
        }

        return dirty;
    }

    public void StopAndDeleteFile()
    {
        lock (_lock)
        {
            _snapshot = null;
        }
        try
        {
            string path = GetMugetsuPerfPath(Environment.ProcessId);
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private void WriteSnapshotLocked()
    {
        if (_snapshot == null)
            return;
        try
        {
            string path = GetMugetsuPerfPath(Environment.ProcessId);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(_snapshot));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private static double ParseDoubleInvariant(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

    internal sealed class MugetsuPerfSnapshot
    {
        public int ChildPid { get; set; }
        public int MugetsuPid { get; set; }
        public string TransportMode { get; set; } = string.Empty;
        public DateTime StartedAtUtc { get; set; }
        public DateTime? LastPerfUpdateUtc { get; set; }
        public string? PreferredBackend { get; set; }
        public string? GraphicsApi { get; set; }
        public string? GpuAdapter { get; set; }
        public string? GpuType { get; set; }
        public string? SurfaceFormat { get; set; }
        public string? InterpolationState { get; set; }
        public int MonitorRefreshHz { get; set; } = 60;
        public double GameFps { get; set; }
        public double DrawnFps { get; set; }
        public double PresentedFps { get; set; }
        public double FrameAvgMs { get; set; }
        public double FrameMaxMs { get; set; }
        public double WorstGapMs { get; set; }
        public int Hitches { get; set; }
        public double RenderAvgMs { get; set; }
        public double RenderMaxMs { get; set; }
        public int WindowCount { get; set; }
        public string? PerDrawnFrameCounters { get; set; }
        public string? RenderTimeBreakdown { get; set; }
        public string? InterpolationReplay { get; set; }
        public string? ObjectsReport { get; set; }
        public string? MemoryReport { get; set; }
        public long ProcessCommitMb { get; set; }
        public long RustHeapMb { get; set; }
        public int SlowFrameCount { get; set; }
        public int SlowRenderCount { get; set; }
        public string? LastSlowEvent { get; set; }
        public List<string> RecentPerfLogs { get; } = new();
    }
}
