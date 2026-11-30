using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Utils;
using Skua.Manager.Avalonia.Services.Processes;
using Skua.Shared.Avalonia.ViewModels;
using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class LauncherViewModel : BotControlViewModelBase, IDisposable
{
    private readonly IClientProcessService _clientProcessService;
    private readonly IDispatcherService _dispatcherService;
    private readonly IDialogService _dialogService;
    private bool _disposed;

    public RangedObservableCollection<ProcessInfo> SkuaProcesses { get; } = new();

    public LauncherViewModel(
        IClientProcessService clientProcessService,
        IDispatcherService dispatcherService,
        IDialogService dialogService)
        : base("Launcher")
    {
        _clientProcessService = clientProcessService;
        _dispatcherService = dispatcherService;
        _dialogService = dialogService;

        foreach (ProcessInfo existing in _clientProcessService.GetTrackedProcesses())
            SkuaProcesses.Add(existing);

        _clientProcessService.ProcessAdded += OnProcessAdded;
        _clientProcessService.ProcessRemoved += OnProcessRemoved;
    }

    private void OnProcessAdded(ProcessInfo procInfo)
    {
        _dispatcherService.Invoke(() =>
        {
            if (!SkuaProcesses.Contains(procInfo))
                SkuaProcesses.Add(procInfo);
        });
    }

    private void OnProcessRemoved(ProcessInfo procInfo)
    {
        _dispatcherService.Invoke(() => SkuaProcesses.Remove(procInfo));
    }

    [RelayCommand]
    public Task LaunchSkua()
    {
        return Task.Run(() =>
        {
            try
            {
                _clientProcessService.Launch(new ClientLaunchRequest());
            }
            catch
            {
                _dialogService.ShowMessageBox(
                    $"Failed to launch BonxieMux. Executable path: {_clientProcessService.ExecutablePath}",
                    "Error");
            }
        });
    }

    public Task KillAllSkuaProcesses() => _clientProcessService.StopAllAsync();

    [RelayCommand]
    public Task StopProcess(object? proc)
    {
        if (proc is ProcessInfo procInfo)
            return _clientProcessService.StopAsync(procInfo);
        if (proc is Process process)
            return _clientProcessService.StopAsync(process);

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _clientProcessService.ProcessAdded -= OnProcessAdded;
        _clientProcessService.ProcessRemoved -= OnProcessRemoved;
        SkuaProcesses.Clear();
        GC.SuppressFinalize(this);
    }
}
