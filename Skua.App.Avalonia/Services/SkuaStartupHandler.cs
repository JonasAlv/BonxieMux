using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Skua.App.Avalonia.AppStartup;
using Skua.App.Avalonia.ViewModels;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Shared.Avalonia.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.Services;

public sealed class SkuaStartupHandler : IDisposable
{
    private readonly IScriptInterface _bot;
    private readonly ISettingsService _settingsService;
    private readonly IThemeService _themeService;
    private readonly Lazy<ScriptLoaderViewModel> _scriptLoader;
    private readonly AppLaunchOptions _options;
    private bool _loginTriggered;
    private bool _disposed;

    public SkuaStartupHandler(
        IScriptInterface bot,
        ISettingsService settingsService,
        IThemeService themeService,
        Lazy<ScriptLoaderViewModel> scriptLoader,
        AppLaunchOptions options)
    {
        _bot = bot;
        _settingsService = settingsService;
        _themeService = themeService;
        _scriptLoader = scriptLoader;
        _options = options;
    }

    public void Execute()
    {
        _bot.Flash.FlashCall -= LoadGame;
        _bot.Flash.FlashCall += LoadGame;
        _bot.Flash.FlashCall -= Login;

        if (!string.IsNullOrWhiteSpace(_options.GitHubToken))
            _settingsService.Set("UserGitHubToken", _options.GitHubToken!);

        if (!string.IsNullOrWhiteSpace(_options.UseTheme) && !string.Equals(_options.UseTheme, "no-theme", StringComparison.OrdinalIgnoreCase))
            _themeService.SetCurrentTheme(_options.UseTheme!);

        string? targetScript = !string.IsNullOrWhiteSpace(_options.Script) ? _options.Script : _options.LoadScript;
        if (!string.IsNullOrWhiteSpace(targetScript))
        {
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    _scriptLoader.Value.LoadScript(targetScript);
                }
                catch { }
            });
        }

        if (!string.IsNullOrWhiteSpace(_options.Username))
        {
            string? password = _options.Password;
            if (string.IsNullOrWhiteSpace(password))
            {
                try
                {
                    var accounts = _settingsService.Get<Dictionary<string, AccountData>>("ManagedAccounts");
                    if (accounts != null && accounts.TryGetValue(_options.Username!, out var acc) && !string.IsNullOrWhiteSpace(acc.Password))
                    {
                        password = acc.Password;
                        if (Skua.Core.Utils.CryptoUtils.IsEncrypted(password) && !Skua.Core.Utils.CryptoUtils.TryDecrypt(password, out password))
                            password = string.Empty;
                    }
                }
                catch { }
            }

            _bot.Servers.SetLoginInfo(_options.Username!, password ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(password))
                _bot.Flash.FlashCall += Login;
        }

        if (_options.ExitOnScriptStop)
        {
            StrongReferenceMessenger.Default.Register<SkuaStartupHandler, ScriptStoppedMessage, int>(this, (int)MessageChannels.ScriptStatus, async (r, m) =>
            {
                await Task.Delay(2000);
                try { _bot.Servers.Logout(); } catch { }
                await Task.Delay(1000);
                Environment.Exit(0);
            });
        }
    }

    private void LoadGame(string function, params object[] args)
    {
        if (function != "requestLoadGame")
            return;

        _bot.Flash.Call("loadClient");
    }

    private void Login(string function, params object[] args)
    {
        if (function == "loaded")
        {
            try { _bot.Options.Reset(); } catch { }
        }

        if (_loginTriggered || function != "loaded")
            return;

        _loginTriggered = true;
        _bot.Flash.FlashCall -= Login;

        Task.Factory.StartNew(async () =>
        {
            _bot.Servers.EnsureRelogin(string.IsNullOrWhiteSpace(_options.Server) ? "Twilly" : _options.Server!);

            int wait = 0;
            while (!_bot.Player.Playing && wait < 80)
            {
                await Task.Delay(250);
                wait++;
            }

            if (!_bot.Player.Playing)
                return;

            await Task.Delay(1000);
            try { _bot.Options.Reset(); } catch { }

            if (!string.IsNullOrWhiteSpace(_options.Script))
            {
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    try
                    {
                        ScriptLoaderViewModel scriptLoader = _scriptLoader.Value;
                        IScriptManager scriptManager = scriptLoader.ScriptManager;
                        scriptLoader.LoadScript(_options.Script);
                        bool previousSilentConfig = scriptManager.SilentConfig;
                        if (!string.IsNullOrWhiteSpace(_options.ScriptOptionsStorage))
                        {
                            if (ScriptOptionProfiles.IsValidStorage(_options.ScriptOptionsStorage))
                                scriptManager.OverrideStorage = _options.ScriptOptionsStorage;
                            else
                                Ioc.Default.GetService<ILogService>()?.ScriptLog($"[Options] \"{_options.ScriptOptionsStorage}\" is not a valid options storage; ignored.");
                        }
                        else if (_options.ScriptOptionsProfile is not null)
                        {
                            string? storage = ScriptOptionProfiles.Resolve(_options.Script, _options.ScriptOptionsProfile, out string? problem);
                            if (problem is not null)
                                Ioc.Default.GetService<ILogService>()?.ScriptLog($"[Options] {problem}");
                            scriptLoader.UseProfileForNextStart(_options.Script, storage, remember: problem is null);
                        }
                        if (_options.SilentConfig || !string.IsNullOrWhiteSpace(_options.ScriptOptionsStorage))
                            scriptManager.SilentConfig = true;
                        try
                        {
                            await scriptLoader.StartScriptAsync(_options.Script);
                        }
                        finally
                        {
                            scriptManager.SilentConfig = previousSilentConfig;
                        }
                    }
                    catch (Exception ex)
                    {
                        string message = $"Failed to start startup script {Path.GetFileName(_options.Script)}: {ex.Message}";
                        System.Diagnostics.Trace.WriteLine(message);
                        Ioc.Default.GetService<ILogService>()?.ScriptLog($"[Startup] {message}");
                    }
                });
            }
            else if (!string.IsNullOrWhiteSpace(_options.LoadScript))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    try
                    {
                        _scriptLoader.Value.LoadScript(_options.LoadScript);
                    }
                    catch { }
                });
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _bot.Flash.FlashCall -= LoadGame;
        _bot.Flash.FlashCall -= Login;
        StrongReferenceMessenger.Default.Unregister<ScriptStoppedMessage, int>(this, (int)MessageChannels.ScriptStatus);
        GC.SuppressFinalize(this);
    }
}
