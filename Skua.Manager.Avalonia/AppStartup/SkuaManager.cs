using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.Services;
using Skua.Core.Messaging;
using Skua.Manager.Avalonia.ViewModels;
using Skua.Shared.Avalonia.Services;
using Skua.Shared.Avalonia.ViewModels;
using Skua.Shared.Avalonia.ViewModels.Options;
using Skua.Shared.Avalonia.ViewModels.ScriptRepo;
using System;
using System.Collections.Generic;

namespace Skua.Manager.Avalonia.AppStartup;

internal class SkuaManager
{
    internal static ManagerMainViewModel CreateViewModel(IServiceProvider s)
    {
        List<TabItemViewModel> tabs = new()
        {
            new((string)"Accounts", s.GetRequiredService<AccountManagerViewModel>()),
            new((string)"Army Queue", s.GetRequiredService<ArmyQueueViewModel>()),
            new((string)"Task Scheduler", s.GetRequiredService<SchedulerViewModel>()),
            new((string)"Launcher", s.GetRequiredService<LauncherViewModel>()),
            new((string)"Updater", s.GetRequiredService<AppUpdaterViewModel>()),
            new((string)"Scripts", s.GetRequiredService<ScriptUpdaterViewModel>()),
            new((string)"Options", s.GetRequiredService<ManagerOptionsViewModel>()),
            new((string)"Themes", s.GetRequiredService<ApplicationThemesViewModel>()),
            new((string)"About", s.GetRequiredService<AboutViewModel>()),
        };
        return new(tabs, s.GetRequiredService<IDialogService>(), s.GetRequiredService<ISettingsService>());
    }

    internal static ManagerOptionsViewModel CreateOptionsViewModel(IServiceProvider s)
    {
        ISettingsService settings = s.GetRequiredService<ISettingsService>();
        List<DisplayOptionItemViewModelBase> options = new()
        {
            new CommandOptionItemViewModel<int>("High Latency Threshold", "Servers at or above this ping are marked high latency in the Manager server list (default: 200 ms).", "ServerLatencyThresholdMs", "ms", new RelayCommand<string>(value =>
            {
                if (!int.TryParse(value, out int result) || result < 50 || result > 2000)
                    return;
                settings.Set("ServerLatencyThresholdMs", result);
            }), settings.Get<int>("ServerLatencyThresholdMs", 200))
            {
                MinValue = 50,
                MaxValue = 2000
            },
            new CommandOptionItemViewModel<int>("Approaching Latency Threshold", "The warning indicator starts at this percentage of the high-latency threshold (default: 75%).", "ServerLatencyNearThresholdPercent", "%", new RelayCommand<string>(value =>
            {
                if (!int.TryParse(value, out int result) || result < 50 || result > 95)
                    return;
                settings.Set("ServerLatencyNearThresholdPercent", result);
            }), settings.Get<int>("ServerLatencyNearThresholdPercent", 75))
            {
                MinValue = 50,
                MaxValue = 95
            }
        };

        return new(options, settings, s.GetRequiredService<IFileDialogService>());
    }
}
