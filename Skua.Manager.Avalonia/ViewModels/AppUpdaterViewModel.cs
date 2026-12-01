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

public partial class AppUpdaterViewModel : ObservableObject
{
    private readonly IDispatcherService _dispatcherService;
    private readonly IAppUpdateService _updateService;
    private AppUpdateRelease? _latestRelease;

    public AppUpdaterViewModel(IDispatcherService dispatcherService, IAppUpdateService updateService)
    {
        _dispatcherService = dispatcherService;
        _updateService = updateService;

        StrongReferenceMessenger.Default.Register<AppUpdaterViewModel, CheckClientUpdateMessage>(this, async (recipient, _) =>
        {
            await recipient.CheckForUpdateAsync();
            if (recipient.UpdateAvailable)
                StrongReferenceMessenger.Default.Send<ShowMainWindowMessage>();
        });
    }

    [ObservableProperty]
    private string _updateStatus = "Ready to check for updates.";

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
            });
        }
        catch (Exception ex)
        {
            _dispatcherService.Invoke(() =>
            {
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

            if (!string.IsNullOrEmpty(restartPath) && File.Exists(restartPath))
            {
                Program.ReleaseSingleInstanceLock();
                ProcessStartInfo psi = new(restartPath)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(restartPath) ?? AppContext.BaseDirectory
                };
                AppImageUtils.SanitizeAppImageEnvironment(psi);
                Process.Start(psi);
            }

            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            _dispatcherService.Invoke(() =>
            {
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
