using Skua.Core.Interfaces;
using Skua.Core.Models;
using System.Diagnostics;

namespace Skua.Core.Services;

public class ProcessStartService : IProcessService
{
    public ProcessStartService(ISettingsService settingsService, IDialogService dialogService, IDispatcherService dispatcherService)
    {
        _settingsService = settingsService;
        _dialogService = dialogService;
        _dispatcherService = dispatcherService;
    }

    private readonly string _vscPath = Path.Combine(AppContext.BaseDirectory, "VSCode", "code");
    private readonly string _scriptsPath = ClientFileSources.SkuaScriptsDIR;
    private readonly ISettingsService _settingsService;
    private readonly IDialogService _dialogService;
    private readonly IDispatcherService _dispatcherService;

    private void ShowMessageOnUi(string message, string title)
    {
        _dispatcherService.Invoke(() => _dialogService.ShowMessageBox(message, title));
    }

    public void OpenLink(string link)
    {
        if (string.IsNullOrWhiteSpace(link)
            || !Uri.TryCreate(link, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                ProcessStartInfo psi = new("xdg-open")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add(uri.AbsoluteUri);
                using Process? proc = Process.Start(psi);
                if (proc is not null && proc.WaitForExit(1500) && proc.ExitCode != 0)
                    ShowMessageOnUi($"Could not open link (xdg-open exited with code {proc.ExitCode}).", "Open Link Error");
            }
            catch (Exception ex)
            {
                ShowMessageOnUi($"Could not open link:\r\n{ex.Message}", "Open Link Error");
            }
        });
    }

    public void OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(path))
                    Directory.CreateDirectory(path);

                ProcessStartInfo psi = new("xdg-open")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add(path);
                using Process? proc = Process.Start(psi);
                if (proc is not null && (!proc.WaitForExit(1500) || proc.ExitCode == 0))
                    return;
            }
            catch (Exception ex)
            {
                ShowMessageOnUi($"Could not open folder '{path}':\r\n{ex.Message}", "File Manager Error");
                return;
            }

            ShowMessageOnUi($"Could not open file manager for folder:\r\n{path}", "File Manager Error");
        });
    }

    public void OpenVSC()
    {
        _ = System.Threading.Tasks.Task.Run(OpenVSCLinux);
    }

    public void OpenVSC(string path)
    {
        _ = System.Threading.Tasks.Task.Run(() => OpenVSCLinux(path));
    }

    private void OpenVSCLinux()
    {
        try
        {
            if (!Directory.Exists(_scriptsPath))
                Directory.CreateDirectory(_scriptsPath);
        }
        catch (Exception ex)
        {
            ShowMessageOnUi($"Could not create scripts directory:\r\n{ex.Message}", "Directory Error");
            return;
        }

        if (_settingsService.Get("UseLocalVSC", false) && File.Exists(_vscPath))
        {
            try
            {
                using Process? proc = Process.Start(new ProcessStartInfo(_vscPath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    ArgumentList = { _scriptsPath }
                });
                if (proc is not null)
                    return;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Failed to start local VSCode '{_vscPath}': {ex.Message}");
            }
        }

        var vsc = FindVSCode();
        if (vsc == null)
        {
            ShowMessageOnUi(
                "Visual Studio Code is not installed on this system or 'code' was not found in your PATH.",
                "VSCode Not Found");
            return;
        }

        try
        {
            ProcessStartInfo psi = new(vsc.Value.Exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            if (vsc.Value.PrefixArgs != null)
            {
                foreach (string arg in vsc.Value.PrefixArgs)
                    psi.ArgumentList.Add(arg);
            }
            psi.ArgumentList.Add(_scriptsPath);
            using Process? proc = Process.Start(psi);
        }
        catch (Exception ex)
        {
            ShowMessageOnUi($"Failed to launch VSCode:\r\n{ex.Message}", "VSCode Launch Error");
        }
    }

    private void OpenVSCLinux(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        if (_settingsService.Get("UseLocalVSC", false) && File.Exists(_vscPath))
        {
            try
            {
                using Process? proc = Process.Start(new ProcessStartInfo(_vscPath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    ArgumentList = { _scriptsPath, path, "--reuse-window" }
                });
                if (proc is not null)
                    return;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Failed to start local VSCode '{_vscPath}': {ex.Message}");
            }
        }

        var vsc = FindVSCode();
        if (vsc != null)
        {
            try
            {
                ProcessStartInfo psi = new(vsc.Value.Exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                if (vsc.Value.PrefixArgs != null)
                {
                    foreach (string arg in vsc.Value.PrefixArgs)
                        psi.ArgumentList.Add(arg);
                }
                psi.ArgumentList.Add("--reuse-window");
                psi.ArgumentList.Add(path);
                using Process? proc = Process.Start(psi);
                if (proc is not null)
                    return;
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Failed to launch VSCode: {ex.Message}");
            }
        }

        OpenFileInTextEditor(path);
    }

    private void OpenFileInTextEditor(string path)
    {
        try
        {
            ProcessStartInfo psi = new("xdg-open")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(path);
            using Process? proc = Process.Start(psi);
            if (proc is not null && (!proc.WaitForExit(1500) || proc.ExitCode == 0))
                return;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"xdg-open failed for '{path}': {ex.Message}");
        }

        ShowMessageOnUi(
            $"Neither Visual Studio Code nor a system text editor could be opened for:\r\n{path}",
            "Editor Not Found");
    }

    private static (string Exe, string[]? PrefixArgs)? FindVSCode()
    {
        string[] cmds = { "code", "codium", "code-oss" };
        foreach (string cmd in cmds)
        {
            if (FindInPath(cmd) is { } found)
                return (found, null);
        }

        string[] directPaths =
        {
            "/usr/bin/code",
            "/usr/local/bin/code",
            "/snap/bin/code",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/bin/code"),
            "/var/lib/flatpak/exports/bin/com.visualstudio.code",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/flatpak/exports/bin/com.visualstudio.code")
        };

        foreach (string p in directPaths)
        {
            if (File.Exists(p))
                return (p, null);
        }

        if (FindInPath("flatpak") != null)
        {
            try
            {
                using Process p = Process.Start(new ProcessStartInfo
                {
                    FileName = "flatpak",
                    ArgumentList = { "info", "com.visualstudio.code" },
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                })!;
                if (!p.WaitForExit(1500))
                {
                    try { p.Kill(); } catch { }
                }
                else if (p.ExitCode == 0)
                {
                    return ("flatpak", new[] { "run", "com.visualstudio.code" });
                }
            }
            catch { }
        }

        return null;
    }

    private static string? FindInPath(string binaryName)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv))
            return null;

        foreach (string dir in pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string full = Path.Combine(dir.Trim(), binaryName);
                if (File.Exists(full))
                    return full;
            }
            catch { }
        }
        return null;
    }
}