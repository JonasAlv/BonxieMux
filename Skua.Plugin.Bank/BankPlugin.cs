using System;
using System.Collections.Generic;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Skua.Core.Interfaces;
using Skua.Plugin.Bank.Services;

namespace Skua.Plugin.Bank;

public sealed class BankPlugin : ISkuaPlugin
{
    public string Name => "Bank Window";
    public string Author => "BonxieMux";
    public string Description => "Standalone Bank & Inventory manager that stays open alongside in-game shops.";
    public List<IOption>? Options => [];

    private IServiceProvider? _provider;
    private IPluginHelper? _helper;
    private BankWindow? _window;

    public void Load(IServiceProvider provider, IPluginHelper helper)
    {
        _provider = provider;
        _helper = helper;
        _helper.AddMenuButton("Bank Window", ShowWindow);
    }

    public void Unload()
    {
        _helper?.RemoveMenuButton("Bank Window");
        Dispatcher.UIThread.Post(() =>
        {
            _window?.Close();
            _window = null;
        });
    }

    private void ShowWindow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_window == null || !_window.IsVisible)
            {
                IScriptInterface bot = _provider!.GetRequiredService<IScriptInterface>();
                _window = new BankWindow(new BankService(bot));
                _window.Closed += (_, _) => _window = null;
            }
            _window.Show();
            _window.Activate();
        });
    }
}
