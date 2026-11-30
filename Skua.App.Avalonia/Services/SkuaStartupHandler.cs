using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Skua.App.Avalonia.AppStartup;
using Skua.App.Avalonia.ViewModels;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.Services;

public sealed class SkuaStartupHandler : IDisposable
{
    private readonly IScriptInterface _bot;
    private readonly ISettingsService _settingsService;
    private readonly IThemeService _themeService;
    private readonly AppLaunchOptions _options;
    private bool _clientLoadRequested;
    private bool _loginTriggered;
    private bool _disposed;

    public SkuaStartupHandler(IScriptInterface bot, ISettingsService settingsService, IThemeService themeService)
    {
        _bot = bot;
        _settingsService = settingsService;
        _themeService = themeService;
        _options = AppLaunchOptions.ParseFromEnvironment(scrubCredentialEnv: true);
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
                    var scriptLoader = Ioc.Default.GetRequiredService<ScriptLoaderViewModel>();
                    scriptLoader.LoadScript(targetScript);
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
                        if (Skua.Core.Utils.CryptoUtils.IsEncrypted(password))
                            password = Skua.Core.Utils.CryptoUtils.Decrypt(password);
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
        if (function != "requestLoadGame" || _clientLoadRequested)
            return;

        _clientLoadRequested = true;
        _bot.Flash.Call("loadClient");
        _bot.Flash.FlashCall -= LoadGame;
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
                        var scriptLoader = Ioc.Default.GetRequiredService<ScriptLoaderViewModel>();
                        if (!string.IsNullOrWhiteSpace(_options.ScriptOptionsStorage))
                        {
                            scriptLoader.ScriptManager.OverrideStorage = _options.ScriptOptionsStorage;
                            scriptLoader.ScriptManager.SilentConfig = true;
                        }
                        scriptLoader.LoadScript(_options.Script);
                        await scriptLoader.StartScriptAsync(_options.Script);
                    }
                    catch { }
                });
            }
            else if (!string.IsNullOrWhiteSpace(_options.LoadScript))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    try
                    {
                        var scriptLoader = Ioc.Default.GetRequiredService<ScriptLoaderViewModel>();
                        scriptLoader.LoadScript(_options.LoadScript);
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
