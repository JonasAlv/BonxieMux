using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Skua.App.Avalonia.AppStartup;

/// <summary>
/// Unified CLI and environment-variable launch option parser shared by
/// <see cref="App"/> bootstrap and <see cref="Skua.App.Avalonia.Services.SkuaStartupHandler"/>.
/// Eliminates duplicate flag parsing and <c>BONXIEMUX_*</c> credential scrubbing.
/// </summary>
public sealed class AppLaunchOptions
{
    public bool HasEmbedFlag { get; init; }
    public long EmbedHwnd { get; init; }
    public int HostPid { get; init; }
    public string? HostInstanceId { get; init; }
    public string HostPipeName { get; init; } = Path.Combine(ClientFileSources.TabsDIR, "host.pipe");

    public string? Username { get; init; }
    public string? Password { get; init; }
    public string Server { get; init; } = "Twilly";
    public string? Script { get; init; }
    public string? ScriptOptionsStorage { get; init; }
    public string? ScriptOptionsProfile { get; init; }
    public bool SilentConfig { get; init; }
    public string? LoadScript { get; init; }
    public string? UseTheme { get; init; }
    public string? GitHubToken { get; init; }
    public bool ExitOnScriptStop { get; init; }

    /// <summary>
    /// Normalized client arguments for forwarding to an existing host or passing
    /// to <see cref="Views.TabbedHostWindow"/> (with <c>--host-instance</c> stripped
    /// and credentials merged from CLI/env).
    /// </summary>
    public string[] ClientForwardArgs { get; init; } = Array.Empty<string>();

    public int ParentHostProcessId => HasEmbedFlag ? HostPid : 0;

    public static AppLaunchOptions ParseFromEnvironment(bool scrubCredentialEnv = false)
    {
        string? envUser = Environment.GetEnvironmentVariable("BONXIEMUX_USERNAME");
        string? envPass = Environment.GetEnvironmentVariable("BONXIEMUX_PASSWORD");
        if (scrubCredentialEnv)
            ScrubCredentialEnvironment();

        return Parse(Environment.GetCommandLineArgs(), envUser, envPass, ClientFileSources.TabsDIR);
    }

    public static void ScrubCredentialEnvironment()
    {
        try
        {
            Environment.SetEnvironmentVariable("BONXIEMUX_USERNAME", null);
            Environment.SetEnvironmentVariable("BONXIEMUX_PASSWORD", null);
        }
        catch { }
    }

    public static AppLaunchOptions Parse(
        string[] args,
        string? envUsername = null,
        string? envPassword = null,
        string? tabsDir = null)
    {
        string resolvedTabsDir = string.IsNullOrEmpty(tabsDir) ? ClientFileSources.TabsDIR : tabsDir;
        bool hasEmbed = false;
        long embedHwnd = 0;
        int hostPid = 0;
        string? rawInstanceId = null;

        string? username = null;
        string? password = null;
        string server = "Twilly";
        string? script = null;
        string? scriptOptionsStorage = null;
        string? scriptOptionsProfile = null;
        bool silentConfig = false;
        string? loadScript = null;
        string? useTheme = null;
        string? gitHubToken = null;
        bool exitOnScriptStop = false;

        List<string> forwarded = new();

        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];

            string? NextValue()
            {
                if (i + 1 >= args.Length)
                    return null;
                i++;
                return args[i];
            }

            if (string.Equals(arg, "--embed", StringComparison.OrdinalIgnoreCase))
            {
                hasEmbed = true;
                string? val = NextValue();
                if (val is not null)
                {
                    _ = long.TryParse(val, out embedHwnd);
                    forwarded.Add(arg);
                    forwarded.Add(val);
                }
                else
                {
                    forwarded.Add(arg);
                }
                continue;
            }

            if (string.Equals(arg, "--host-pid", StringComparison.OrdinalIgnoreCase))
            {
                string? val = NextValue();
                if (val is not null)
                {
                    _ = int.TryParse(val, out hostPid);
                    forwarded.Add(arg);
                    forwarded.Add(val);
                }
                else
                {
                    forwarded.Add(arg);
                }
                continue;
            }

            if (string.Equals(arg, "--host-instance", StringComparison.OrdinalIgnoreCase))
            {
                rawInstanceId ??= NextValue();
                continue;
            }

            if (string.Equals(arg, "-u", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "--user", StringComparison.OrdinalIgnoreCase))
            {
                string? val = NextValue();
                if (!string.IsNullOrWhiteSpace(val))
                    username = val;
                continue;
            }

            if (string.Equals(arg, "-p", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "--password", StringComparison.OrdinalIgnoreCase))
            {
                string? val = NextValue();
                if (!string.IsNullOrWhiteSpace(val))
                    password = val;
                continue;
            }

            forwarded.Add(arg);

            if (!arg.StartsWith('-'))
                continue;

            switch (arg)
            {
                case "-s":
                case "--server":
                    if (NextValue() is { } srv)
                    {
                        server = srv;
                        forwarded.Add(srv);
                    }
                    break;
                case "--run-script":
                    if (NextValue() is { } runScript)
                    {
                        script = runScript;
                        forwarded.Add(runScript);
                    }
                    break;
                case "--script-options-storage":
                    if (NextValue() is { } storage)
                    {
                        scriptOptionsStorage = storage;
                        forwarded.Add(storage);
                    }
                    break;
                case "--script-options-profile":
                    if (NextValue() is { } profile)
                    {
                        scriptOptionsProfile = profile;
                        forwarded.Add(profile);
                    }
                    break;
                case "--silent-config":
                    silentConfig = true;
                    break;
                case "--load-script":
                    if (NextValue() is { } load)
                    {
                        loadScript = load;
                        forwarded.Add(load);
                    }
                    break;
                case "--use-theme":
                    if (NextValue() is { } theme)
                    {
                        useTheme = theme;
                        forwarded.Add(theme);
                    }
                    break;
                case "--gh-token":
                    if (NextValue() is { } token)
                    {
                        gitHubToken = token;
                        forwarded.Add(token);
                    }
                    break;
                case "--exit-on-script-stop":
                case "--exit-on-finish":
                    exitOnScriptStop = true;
                    break;
            }
        }

        string? resolvedUser = !string.IsNullOrWhiteSpace(username)
            ? username
            : (!string.IsNullOrWhiteSpace(envUsername) ? envUsername : null);
        string? resolvedPass = !string.IsNullOrWhiteSpace(password)
            ? password
            : (!string.IsNullOrWhiteSpace(envPassword) ? envPassword : null);

        if (!string.IsNullOrWhiteSpace(resolvedUser))
        {
            forwarded.Add("-u");
            forwarded.Add(resolvedUser);
        }

        if (!string.IsNullOrWhiteSpace(resolvedPass))
        {
            forwarded.Add("-p");
            forwarded.Add(resolvedPass);
        }

        string? safeInstanceId = SanitizeInstanceId(rawInstanceId);
        string pipeName = string.IsNullOrEmpty(safeInstanceId)
            ? Path.Combine(resolvedTabsDir, "host.pipe")
            : Path.Combine(resolvedTabsDir, $"host-{safeInstanceId}.pipe");

        return new AppLaunchOptions
        {
            HasEmbedFlag = hasEmbed,
            EmbedHwnd = embedHwnd,
            HostPid = hostPid,
            HostInstanceId = safeInstanceId,
            HostPipeName = pipeName,
            Username = resolvedUser,
            Password = resolvedPass,
            Server = server,
            Script = script,
            ScriptOptionsStorage = scriptOptionsStorage,
            ScriptOptionsProfile = scriptOptionsProfile,
            SilentConfig = silentConfig,
            LoadScript = loadScript,
            UseTheme = useTheme,
            GitHubToken = gitHubToken,
            ExitOnScriptStop = exitOnScriptStop,
            ClientForwardArgs = forwarded.ToArray()
        };
    }

    public static string? SanitizeInstanceId(string? rawInstanceId)
    {
        if (string.IsNullOrWhiteSpace(rawInstanceId))
            return null;

        string safe = new(rawInstanceId.Where(char.IsLetterOrDigit).ToArray());
        if (string.IsNullOrWhiteSpace(safe))
            return null;

        return safe.Length > 24 ? safe[..24] : safe;
    }
}
