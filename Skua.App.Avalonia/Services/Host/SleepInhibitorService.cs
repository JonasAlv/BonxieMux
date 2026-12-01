using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Skua.App.Avalonia.Services.Host;

/// <summary>
/// Prevents the operating system from automatically suspending while BonxieMux is running,
/// while still allowing the display/monitor to turn off or blank.
/// </summary>
public sealed class SleepInhibitorService : IDisposable
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    private readonly object _gate = new();
    private Process? _linuxInhibitProcess;
    private bool _enabled;
    private bool _disposed;

    public void SetEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (_disposed || _enabled == enabled)
                return;

            _enabled = enabled;
            if (enabled)
                Acquire();
            else
                Release();
        }
    }

    private void Acquire()
    {
        if (OperatingSystem.IsLinux())
        {
            _linuxInhibitProcess = TryStartInhibitor("systemd-inhibit") ?? TryStartInhibitor("elogind-inhibit");
        }
        else if (OperatingSystem.IsWindows())
        {
            try { _ = SetThreadExecutionState(EsContinuous | EsSystemRequired); } catch { }
        }
    }

    private static Process? TryStartInhibitor(string binaryName)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = binaryName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("--what=sleep");
            psi.ArgumentList.Add("--who=BonxieMux");
            psi.ArgumentList.Add("--why=Keeping active game sessions connected");
            psi.ArgumentList.Add("--mode=block");
            psi.ArgumentList.Add("cat");

            return Process.Start(psi);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[SleepInhibitor] {binaryName} unavailable: {ex.Message}");
            return null;
        }
    }

    private void Release()
    {
        if (OperatingSystem.IsLinux())
        {
            Process? proc = _linuxInhibitProcess;
            _linuxInhibitProcess = null;
            if (proc != null)
            {
                try { proc.StandardInput.Close(); } catch { }
                try
                {
                    if (!proc.HasExited && !proc.WaitForExit(150))
                        proc.Kill(entireProcessTree: true);
                }
                catch { }
                try { proc.Dispose(); } catch { }
            }
        }
        else if (OperatingSystem.IsWindows())
        {
            try { _ = SetThreadExecutionState(EsContinuous); } catch { }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _enabled = false;
            Release();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
