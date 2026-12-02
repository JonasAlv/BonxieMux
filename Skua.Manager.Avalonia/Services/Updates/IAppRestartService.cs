using Skua.Core.Utils;
using System;
using System.Diagnostics;
using System.IO;

namespace Skua.Manager.Avalonia.Services.Updates;

public interface IAppRestartService
{
    void RestartToExecutable(string? executablePath);
}

public sealed class AppRestartService : IAppRestartService
{
    public void RestartToExecutable(string? executablePath)
    {
        if (!string.IsNullOrEmpty(executablePath) && File.Exists(executablePath))
        {
            SingleInstanceSocketGuard.Release();
            ProcessStartInfo psi = new(executablePath)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory
            };
            AppImageUtils.SanitizeAppImageEnvironment(psi);
            Process.Start(psi);
        }

        Environment.Exit(0);
    }
}
