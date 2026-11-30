using Skua.Backend.Ipc;
using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace Skua.App.Avalonia.Services.Host;

/// <summary>
/// Deep coordinator owning non-UI host session state: serialized child spawn queue,
/// 5-in-30min crash-relaunch policy, /proc process-tree teardown, TabsDIR file cleanup,
/// and per-child headless state/sequence reconciliation.
/// </summary>
internal sealed class HostSessionCoordinator
{
    private readonly Dictionary<string, List<DateTime>> _relaunches = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<Action> _spawnQueue = new();
    private readonly Dictionary<IntPtr, bool> _manualHeadlessStates = new();
    private readonly Dictionary<IntPtr, bool> _autoHeadlessStates = new();
    private readonly Dictionary<IntPtr, long> _headlessSeq = new();
    private bool _isSpawning;

    public static string AccountKey(string[] args)
    {
        int i = Array.IndexOf(args, "-u");
        if (i < 0)
            i = Array.IndexOf(args, "--user");
        return i >= 0 && i + 1 < args.Length ? args[i + 1].ToLowerInvariant() : string.Empty;
    }

    public void EnqueueSpawn(Action spawnAction, Func<bool> isClosing)
    {
        _spawnQueue.Enqueue(spawnAction);
        ProcessNextSpawn(isClosing);
    }

    public void CompleteCurrentSpawn(Func<bool> isClosing)
    {
        _isSpawning = false;
        ProcessNextSpawn(isClosing);
    }

    private void ProcessNextSpawn(Func<bool> isClosing)
    {
        if (_isSpawning || _spawnQueue.Count == 0 || isClosing())
            return;

        _isSpawning = true;
        Action next = _spawnQueue.Dequeue();
        next.Invoke();
    }

    public bool AllowRelaunch(string[] args)
    {
        string key = AccountKey(args);
        if (key.Length == 0)
            return false;
        if (!_relaunches.TryGetValue(key, out List<DateTime>? times))
            _relaunches[key] = times = new();
        times.RemoveAll(t => DateTime.UtcNow - t > TimeSpan.FromMinutes(30));
        if (times.Count >= 5)
        {
            WriteRecoveryLog(args, " the client keeps crashing (5 times in 30 minutes); not starting it again.");
            return false;
        }
        times.Add(DateTime.UtcNow);
        return true;
    }

    public static string[] WithLastScript(string[] args, int pid)
    {
        try
        {
            string file = Path.Combine(ClientFileSources.TabsDIR, $"{pid}.state");
            if (!File.Exists(file))
                return args;
            string[] lines = File.ReadAllLines(file);
            File.Delete(file);
            string script = lines.Length > 0 ? lines[0].Trim() : string.Empty;
            bool running = lines.Length > 1 && lines[1].Trim() == "1";
            if (script.Length == 0 || !File.Exists(script))
                return args;

            List<string> result = new();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] is "--run-script" or "--load-script")
                {
                    i++;
                    continue;
                }
                if (args[i] == "--unattended")
                    continue;
                result.Add(args[i]);
            }
            result.Add(running ? "--run-script" : "--load-script");
            result.Add(script);
            if (running)
                result.Add("--unattended");
            return result.ToArray();
        }
        catch
        {
            return args;
        }
    }

    public static void WriteRecoveryLog(string[] args, string message)
    {
        try
        {
            string who = AccountKey(args);
            string path = Path.Combine(ClientFileSources.SkuaDIR, "client-recovery.log");
            FileInfo info = new(path);
            if (info.Exists && info.Length > 200_000)
                info.Delete();
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{(who.Length > 0 ? who : "?")}] (tab host){message}{Environment.NewLine}");
        }
        catch { }
    }

    public bool TryAcceptHeadlessUpdate(IntPtr childHwnd, bool manual, bool auto, long seq)
    {
        if (_headlessSeq.TryGetValue(childHwnd, out long prevSeq) && seq < prevSeq)
            return false;

        _headlessSeq[childHwnd] = seq;
        _manualHeadlessStates[childHwnd] = manual;
        _autoHeadlessStates[childHwnd] = auto;
        return true;
    }

    public bool GetManualHeadless(IntPtr childHwnd) =>
        _manualHeadlessStates.TryGetValue(childHwnd, out bool manual) && manual;

    public void SetAutoHeadless(IntPtr childHwnd, bool auto) =>
        _autoHeadlessStates[childHwnd] = auto;

    public void RemoveChildState(IntPtr childHwnd)
    {
        _manualHeadlessStates.Remove(childHwnd);
        _autoHeadlessStates.Remove(childHwnd);
        _headlessSeq.Remove(childHwnd);
    }

    public void ClearAllChildStates()
    {
        _manualHeadlessStates.Clear();
        _autoHeadlessStates.Clear();
        _headlessSeq.Clear();
    }

    public static List<int> CollectDescendantPids(int rootPid)
    {
        List<int> result = new();
        HashSet<int> visited = new() { rootPid };
        Queue<int> queue = new();
        queue.Enqueue(rootPid);

        while (queue.Count > 0)
        {
            int pid = queue.Dequeue();
            string taskDir = $"/proc/{pid}/task";
            if (!Directory.Exists(taskDir))
                continue;

            try
            {
                foreach (string tidDir in Directory.EnumerateDirectories(taskDir))
                {
                    string childrenFile = Path.Combine(tidDir, "children");
                    if (!File.Exists(childrenFile))
                        continue;

                    string content = File.ReadAllText(childrenFile);
                    foreach (string token in content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (int.TryParse(token, out int childPid) && childPid > 0 && visited.Add(childPid))
                        {
                            result.Add(childPid);
                            queue.Enqueue(childPid);
                        }
                    }
                }
            }
            catch { }
        }

        return result;
    }

    public static void KillProcessTree(Process? process)
    {
        if (process == null) return;
        int rootPid = 0;
        try { rootPid = process.Id; } catch { }
        if (rootPid <= 0) return;

        List<int> descendants = CollectDescendantPids(rootPid);

        try
        {
            try
            {
                using var pkill = Process.Start(new ProcessStartInfo
                {
                    FileName = "pkill",
                    Arguments = $"-9 -P {rootPid}",
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                pkill?.WaitForExit(100);
            }
            catch { }

            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(200);
            }
        }
        catch { }

        for (int i = descendants.Count - 1; i >= 0; i--)
        {
            int descPid = descendants[i];
            if (!Directory.Exists($"/proc/{descPid}"))
                continue;

            try
            {
                using Process descProc = Process.GetProcessById(descPid);
                if (!descProc.HasExited)
                {
                    descProc.Kill(entireProcessTree: true);
                    descProc.WaitForExit(100);
                }
            }
            catch { }
        }
    }

    public static void CleanUpChildResources(int pid)
    {
        if (pid <= 0)
            return;

        TabIpc.CleanUp(pid);

        string dir = ClientFileSources.TabsDIR;
        string[] perPidFiles =
        {
            $"{pid}.txt",
            $"ready_{pid}.txt",
            $"loaded_{pid}.txt",
            $"{pid}.state",
            $"{pid}.location.json",
            $"{pid}.army-options.json",
            $"{pid}.options-full.json",
            $"{pid}.dog-notice.json"
        };

        foreach (string fileName in perPidFiles)
        {
            try
            {
                string path = Path.Combine(dir, fileName);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }
    }

    public static void SweepStaleProcessFiles()
    {
        static bool IsProcessAlive(int pid) => pid > 0 && Directory.Exists($"/proc/{pid}");

        try
        {
            string tabsDir = ClientFileSources.TabsDIR;
            if (!Directory.Exists(tabsDir))
                return;

            foreach (string path in Directory.EnumerateFiles(tabsDir))
            {
                string fileName = Path.GetFileName(path);
                int pid = 0;
                bool isPerPid = false;

                if ((fileName.StartsWith("ready_", StringComparison.Ordinal) ||
                     fileName.StartsWith("loaded_", StringComparison.Ordinal) ||
                     fileName.StartsWith("child_", StringComparison.Ordinal)) &&
                    (fileName.EndsWith(".txt", StringComparison.Ordinal) || fileName.EndsWith(".pipe", StringComparison.Ordinal)))
                {
                    int us = fileName.IndexOf('_');
                    int dot = fileName.LastIndexOf('.');
                    if (us >= 0 && dot > us + 1 && int.TryParse(fileName[(us + 1)..dot], out pid))
                        isPerPid = true;
                }
                else
                {
                    int dot = fileName.IndexOf('.');
                    if (dot > 0 && int.TryParse(fileName[..dot], out pid))
                        isPerPid = true;
                }

                if (isPerPid && !IsProcessAlive(pid))
                {
                    try { File.Delete(path); } catch { }
                }
            }
        }
        catch { }
    }
}
