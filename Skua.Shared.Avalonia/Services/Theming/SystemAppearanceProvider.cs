using Avalonia;
using Avalonia.Media;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Shared.Avalonia.Services.Theming;

/// <summary>
/// Platform adapter querying system accent color via Avalonia <see cref="Avalonia.Platform.IPlatformSettings"/>
/// with a bounded Linux xdg-desktop-portal lookup.
/// </summary>
internal static class SystemAppearanceProvider
{
    private const int PortalTimeoutMs = 1000;

    public static Color? TryGetSystemAccentColor()
    {
        try
        {
            if (Application.Current?.PlatformSettings is { } platform)
            {
                Color accent = platform.GetColorValues().AccentColor1;
                if (accent.A > 0)
                    return accent;
            }
        }
        catch { }

        return OperatingSystem.IsLinux() ? ReadLinuxPortalAccentColor() : null;
    }

    private static Color? ReadLinuxPortalAccentColor()
    {
        try
        {
            using Process? proc = Process.Start(new ProcessStartInfo
            {
                FileName = "gdbus",
                Arguments = "call --session --dest org.freedesktop.portal.Desktop --object-path /org/freedesktop/portal/desktop --method org.freedesktop.portal.Settings.Read org.freedesktop.appearance accent-color",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null)
                return null;

            using CancellationTokenSource cts = new(PortalTimeoutMs);
            Task<string> readTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            if (!proc.WaitForExit(PortalTimeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }

            if (proc.ExitCode != 0)
                return null;

            string output = readTask.Wait(PortalTimeoutMs) ? readTask.Result : string.Empty;
            if (string.IsNullOrWhiteSpace(output))
                return null;

            Match match = Regex.Match(output, @"\(([0-9.]+),\s*([0-9.]+),\s*([0-9.]+)\)");
            if (match.Success &&
                double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) &&
                double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double g) &&
                double.TryParse(match.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double b))
            {
                return Color.FromRgb(
                    (byte)Math.Clamp(Math.Round(r * 255.0), 0, 255),
                    (byte)Math.Clamp(Math.Round(g * 255.0), 0, 255),
                    (byte)Math.Clamp(Math.Round(b * 255.0), 0, 255));
            }
        }
        catch { }

        return null;
    }
}
