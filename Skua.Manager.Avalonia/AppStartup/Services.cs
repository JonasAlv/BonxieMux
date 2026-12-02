using Microsoft.Extensions.DependencyInjection;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.Services;
using Skua.Manager.Avalonia.Services;
using Skua.Manager.Avalonia.Services.Accounts;
using Skua.Manager.Avalonia.Services.ArmyQueue;
using Skua.Manager.Avalonia.Services.Processes;
using Skua.Manager.Avalonia.Services.Scheduler;
using Skua.Manager.Avalonia.Services.Scripts;
using Skua.Manager.Avalonia.Services.Servers;
using Skua.Manager.Avalonia.Services.Updates;
using Skua.Manager.Avalonia.ViewModels;
using Skua.Shared.Avalonia.ViewModels;
using Skua.Shared.Avalonia.ViewModels.ScriptRepo;

namespace Skua.Manager.Avalonia.AppStartup;

public static class Services
{
    public static IServiceCollection AddSkuaManagerViewModels(this IServiceCollection services)
    {
        services.AddSingleton<IClientProcessService, ClientProcessService>();
        services.AddSingleton<IAccountStore>(s => new AccountStore(s.GetRequiredService<ISettingsService>()));
        services.AddSingleton<IServerCatalogService, ServerCatalogService>();
        services.AddSingleton<IScriptConfigLauncher, ScriptConfigLauncher>();
        services.AddSingleton<IScriptTargetCoordinator, ScriptTargetCoordinator>();
        services.AddSingleton<IAppUpdateService>(s => new GitHubAppImageUpdater(s.GetRequiredService<ISettingsService>()));
        services.AddSingleton<IAppRestartService, AppRestartService>();
        services.AddSingleton<IArmyQueueStore>(_ => new ArmyQueueStore());
        services.AddSingleton<IArmyQueueRunner, ArmyQueueRunner>();
        services.AddSingleton(_ => new ScheduledJobStore());
        services.AddSingleton<ScheduledJobExecutor>();

        services.AddSingleton<ApplicationThemesViewModel>();
        services.AddSingleton<AccountManagerViewModel>();
        services.AddSingleton<ArmyQueueViewModel>();
        services.AddSingleton<ISchedulerService, SchedulerService>();
        services.AddSingleton<System.Func<Skua.Core.Models.ScheduledJob, JobEditorDialogViewModel>>(s => job => new JobEditorDialogViewModel(
            job,
            s.GetRequiredService<IAccountStore>(),
            s.GetRequiredService<IArmyQueueStore>(),
            s.GetRequiredService<IServerCatalogService>(),
            s.GetRequiredService<IScriptConfigLauncher>(),
            s.GetRequiredService<IFileDialogService>(),
            s.GetRequiredService<IDialogService>(),
            s.GetRequiredService<ISettingsService>(),
            s.GetRequiredService<IWindowService>(),
            s.GetRequiredService<System.Func<ScriptRepoViewModel>>()));
        services.AddSingleton<SchedulerViewModel>();
        services.AddSingleton<LauncherViewModel>();
        services.AddSingleton<AppUpdaterViewModel>();
        services.AddSingleton<ScriptUpdaterViewModel>();
        services.AddSingleton<System.Func<ScriptRepoViewModel>>(s => () => s.GetRequiredService<ScriptRepoViewModel>());
        services.AddSingleton<ScriptRepoViewModel>(s =>
        {
            ScriptRepoViewModel vm = new(
                s.GetRequiredService<IGetScriptsService>(),
                s.GetRequiredService<IProcessService>(),
                s.GetRequiredService<ICustomScriptService>(),
                s.GetRequiredService<ISettingsService>(),
                s.GetRequiredService<IFileDialogService>(),
                s.GetRequiredService<IDialogService>(),
                s.GetRequiredService<IDispatcherService>())
            {
                IsManagerMode = true
            };
            return vm;
        });
        services.AddSingleton<AboutViewModel>();
        services.AddSingleton<ManagerStatusBarViewModel>();
        services.AddSingleton(SkuaManager.CreateViewModel);
        services.AddSingleton(SkuaManager.CreateOptionsViewModel);
        services.AddSingleton<Views.MainWindow>();

        return services;
    }
}
