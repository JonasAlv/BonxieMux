using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Utils;
using Skua.Manager.Avalonia.Services.Updates;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.ViewModels;

public enum AppUpdateState
{
    Ready,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    Failed
}

public partial class AppUpdaterViewModel : ObservableObject
{
    private readonly IDispatcherService _dispatcherService;
    private readonly IAppUpdateService _updateService;
    private readonly IAppRestartService _restartService;
    private AppUpdateRelease? _latestRelease;

    public AppUpdaterViewModel(
        IDispatcherService dispatcherService,
        IAppUpdateService updateService,
        IAppRestartService? restartService = null)
    {
        _dispatcherService = dispatcherService;
        _updateService = updateService;
        _restartService = restartService ?? new AppRestartService();

        StrongReferenceMessenger.Default.Register<AppUpdaterViewModel, CheckClientUpdateMessage>(this, async (recipient, _) =>
        {
            try
            {
                await recipient.CheckForUpdateAsync();
                if (recipient.UpdateAvailable)
                    StrongReferenceMessenger.Default.Send<ShowMainWindowMessage>();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[AppUpdaterViewModel] Background update check failed: {ex}");
            }
        });
    }

    [ObservableProperty]
    private string _updateStatus = "Ready to check for updates.";

    [ObservableProperty]
    private AppUpdateState _updateState = AppUpdateState.Ready;

    [ObservableProperty]
    private bool _isChecking;

    [ObservableProperty]
    private bool _updateAvailable;

    [ObservableProperty]
    private bool _canForceUpdate;

    [ObservableProperty]
    private int _progressValue;

    public async Task CheckForUpdateAsync()
    {
        _dispatcherService.Invoke(() =>
        {
            IsChecking = true;
            UpdateState = AppUpdateState.Checking;
            UpdateStatus = "Checking for updates...";
            UpdateAvailable = false;
            CanForceUpdate = false;
            ProgressValue = 0;
        });

        _latestRelease = null;

        try
        {
            AppUpdateCheckResult result = await _updateService.CheckForUpdateAsync();
            _latestRelease = result.Release;
            _dispatcherService.Invoke(() =>
            {
                UpdateStatus = result.StatusMessage;
                UpdateAvailable = result.UpdateAvailable;
                CanForceUpdate = result.CanForceUpdate;
                UpdateState = result.UpdateAvailable
                    ? AppUpdateState.UpdateAvailable
                    : (result.StatusMessage.Contains("failed", StringComparison.OrdinalIgnoreCase)
                        || result.StatusMessage.Contains("error", StringComparison.OrdinalIgnoreCase)
                        ? AppUpdateState.Failed
                        : AppUpdateState.UpToDate);
            });
        }
        catch (Exception ex)
        {
            _dispatcherService.Invoke(() =>
            {
                UpdateState = AppUpdateState.Failed;
                UpdateStatus = $"Error checking updates: {ex.Message}";
                UpdateAvailable = false;
                CanForceUpdate = false;
            });
        }
        finally
        {
            _dispatcherService.Invoke(() => IsChecking = false);
        }
    }

    public async Task DownloadAndInstallAsync()
    {
        if (_latestRelease is null)
            await CheckForUpdateAsync();

        if (_latestRelease is null)
            return;

        _dispatcherService.Invoke(() =>
        {
            IsChecking = true;
            UpdateState = AppUpdateState.Downloading;
            UpdateStatus = "Starting download...";
            ProgressValue = 0;
        });

        try
        {
            Progress<AppUpdateProgress> progress = new(p => _dispatcherService.Invoke(() =>
            {
                UpdateStatus = p.StatusMessage;
                if (p.Percent is int pct)
                    ProgressValue = pct;
            }));

            string? restartPath = await _updateService.DownloadAndInstallAsync(_latestRelease, progress);

            _dispatcherService.Invoke(() =>
            {
                UpdateStatus = "Update complete! Restarting BonxieMux Manager...";
                ProgressValue = 100;
            });

            await Task.Delay(1000);
            _restartService.RestartToExecutable(restartPath);
        }
        catch (Exception ex)
        {
            _dispatcherService.Invoke(() =>
            {
                UpdateState = AppUpdateState.Failed;
                UpdateStatus = $"Error updating: {ex.Message}";
                UpdateAvailable = true;
            });
        }
        finally
        {
            _dispatcherService.Invoke(() => IsChecking = false);
        }
    }

    [RelayCommand]
    private Task CheckForUpdate() => CheckForUpdateAsync();

    [RelayCommand]
    private Task ForceUpdate() => DownloadAndInstallAsync();

    [RelayCommand]
    private Task DownloadAndInstall() => DownloadAndInstallAsync();
}
