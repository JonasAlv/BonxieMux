using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Manager.Avalonia.Converters;
using System;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class ManagerStatusBarViewModel : ObservableObject, IDisposable
{
    private readonly ArmyQueueViewModel? _armyQueueViewModel;
    private readonly AppUpdaterViewModel? _appUpdaterViewModel;
    private readonly ScriptUpdaterViewModel? _scriptUpdaterViewModel;
    private readonly IGetScriptsService? _getScriptsService;
    private readonly IDispatcherService? _dispatcherService;
    private Action<Type>? _selectTab;

    [ObservableProperty]
    private string _queueText = "Queue";

    [ObservableProperty]
    private StatusTone _queueTone = StatusTone.Muted;

    [ObservableProperty]
    private string _updatesText = "Updates";

    [ObservableProperty]
    private string _updatesTooltip = "Updater (click to open)";

    [ObservableProperty]
    private StatusTone _updatesIconTone = StatusTone.Muted;

    [ObservableProperty]
    private StatusTone _updatesTextTone = StatusTone.Muted;

    [ObservableProperty]
    private string _scriptsText = "Scripts";

    [ObservableProperty]
    private string _scriptsTooltip = "Scripts — click to open";

    [ObservableProperty]
    private StatusTone _scriptsTone = StatusTone.Muted;

    public ManagerStatusBarViewModel(
        ArmyQueueViewModel? armyQueueViewModel = null,
        AppUpdaterViewModel? appUpdaterViewModel = null,
        ScriptUpdaterViewModel? scriptUpdaterViewModel = null,
        IGetScriptsService? getScriptsService = null,
        IDispatcherService? dispatcherService = null)
    {
        _armyQueueViewModel = armyQueueViewModel;
        _appUpdaterViewModel = appUpdaterViewModel;
        _scriptUpdaterViewModel = scriptUpdaterViewModel;
        _getScriptsService = getScriptsService;
        _dispatcherService = dispatcherService;

        if (_armyQueueViewModel != null)
            _armyQueueViewModel.PropertyChanged += OnArmyQueuePropertyChanged;
        if (_appUpdaterViewModel != null)
            _appUpdaterViewModel.PropertyChanged += OnAppUpdaterPropertyChanged;
        if (_scriptUpdaterViewModel != null)
            _scriptUpdaterViewModel.PropertyChanged += OnScriptUpdaterPropertyChanged;
        if (_getScriptsService != null)
        {
            _getScriptsService.PropertyChanged += OnGetScriptsPropertyChanged;
            _getScriptsService.Scripts.CollectionChanged += OnScriptsCollectionChanged;
        }

        Refresh();
    }

    internal void SetTabSelector(Action<Type> selectTab) => _selectTab = selectTab;

    [RelayCommand]
    private void OpenQueue() => _selectTab?.Invoke(typeof(ArmyQueueViewModel));

    [RelayCommand]
    private void OpenUpdates() => _selectTab?.Invoke(typeof(AppUpdaterViewModel));

    [RelayCommand]
    private void OpenScripts() => _selectTab?.Invoke(typeof(ScriptUpdaterViewModel));

    public void Refresh()
    {
        if (_armyQueueViewModel is { IsRunning: true } q)
        {
            QueueTone = StatusTone.Normal;
            QueueText = q.IsPaused ? "Queue: Paused" : "Queue: Running";
        }
        else
        {
            QueueTone = StatusTone.Muted;
            QueueText = "Queue";
        }

        if (_appUpdaterViewModel != null)
        {
            AppUpdateState state = _appUpdaterViewModel.UpdateState;
            string status = _appUpdaterViewModel.UpdateStatus ?? string.Empty;

            UpdatesIconTone = state switch
            {
                AppUpdateState.Failed => StatusTone.Warning,
                AppUpdateState.UpdateAvailable => StatusTone.Normal,
                _ => StatusTone.Muted
            };
            UpdatesTextTone = state is AppUpdateState.Failed or AppUpdateState.UpdateAvailable
                ? StatusTone.Normal
                : StatusTone.Muted;
            UpdatesText = state switch
            {
                AppUpdateState.Checking => "Checking updates...",
                AppUpdateState.UpdateAvailable => "Update Available",
                AppUpdateState.Failed => "Update check failed",
                AppUpdateState.Ready => "Updates",
                _ => "Up to date"
            };
            UpdatesTooltip = string.IsNullOrWhiteSpace(status) ? "Updater (click to open)" : status;
        }
        else
        {
            UpdatesIconTone = StatusTone.Muted;
            UpdatesTextTone = StatusTone.Muted;
            UpdatesText = "Updates";
            UpdatesTooltip = "Updater (click to open)";
        }

        if (_scriptUpdaterViewModel is { IsBusy: true })
        {
            ScriptsTone = StatusTone.Normal;
            ScriptsText = "Updating scripts...";
            ScriptsTooltip = _scriptUpdaterViewModel.ProgressStatus ?? _scriptUpdaterViewModel.Status ?? "Updating scripts...";
        }
        else if (_getScriptsService != null && _getScriptsService.Total > 0)
        {
            int pending = _getScriptsService.Outdated + _getScriptsService.Missing;
            ScriptsTone = pending > 0 ? StatusTone.Normal : StatusTone.Muted;
            ScriptsText = pending > 0
                ? $"{pending} Script Update{(pending == 1 ? string.Empty : "s")}"
                : "Scripts";
            ScriptsTooltip = pending > 0
                ? $"Scripts: {_getScriptsService.Downloaded}/{_getScriptsService.Total} downloaded, {_getScriptsService.Outdated} outdated, {_getScriptsService.Missing} missing — click to open Scripts"
                : $"Scripts: All {_getScriptsService.Total} scripts up to date — click to open Scripts";
        }
        else
        {
            ScriptsTone = StatusTone.Muted;
            ScriptsText = "Scripts";
            ScriptsTooltip = "Scripts — click to open";
        }
    }

    private void PostRefresh()
    {
        if (_dispatcherService is not null)
            _dispatcherService.Invoke(Refresh);
        else
            Refresh();
    }

    private void OnArmyQueuePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ArmyQueueViewModel.IsRunning) or nameof(ArmyQueueViewModel.IsPaused) or nameof(ArmyQueueViewModel.StatusText))
            PostRefresh();
    }

    private void OnAppUpdaterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppUpdaterViewModel.UpdateAvailable) or nameof(AppUpdaterViewModel.IsChecking) or nameof(AppUpdaterViewModel.UpdateStatus) or nameof(AppUpdaterViewModel.UpdateState))
            PostRefresh();
    }

    private void OnScriptUpdaterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScriptUpdaterViewModel.IsBusy) or nameof(ScriptUpdaterViewModel.Status) or nameof(ScriptUpdaterViewModel.ProgressStatus))
            PostRefresh();
    }

    private void OnGetScriptsPropertyChanged(object? sender, PropertyChangedEventArgs e) => PostRefresh();

    private void OnScriptsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => PostRefresh();

    public void Dispose()
    {
        if (_armyQueueViewModel != null)
            _armyQueueViewModel.PropertyChanged -= OnArmyQueuePropertyChanged;
        if (_appUpdaterViewModel != null)
            _appUpdaterViewModel.PropertyChanged -= OnAppUpdaterPropertyChanged;
        if (_scriptUpdaterViewModel != null)
            _scriptUpdaterViewModel.PropertyChanged -= OnScriptUpdaterPropertyChanged;
        if (_getScriptsService != null)
        {
            _getScriptsService.PropertyChanged -= OnGetScriptsPropertyChanged;
            _getScriptsService.Scripts.CollectionChanged -= OnScriptsCollectionChanged;
        }
    }
}
