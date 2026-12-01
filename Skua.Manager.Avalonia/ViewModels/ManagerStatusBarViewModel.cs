using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Shared.Avalonia.Theming;
using Skua.Shared.Avalonia.ViewModels;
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
    private Action<Type>? _selectTab;

    [ObservableProperty]
    private string _queueText = "Queue";

    [ObservableProperty]
    private IBrush _queueForeground = Brushes.Transparent;

    [ObservableProperty]
    private string _updatesText = "Updates";

    [ObservableProperty]
    private string _updatesTooltip = "Updater (click to open)";

    [ObservableProperty]
    private IBrush _updatesIconForeground = Brushes.Transparent;

    [ObservableProperty]
    private IBrush _updatesTextForeground = Brushes.Transparent;

    [ObservableProperty]
    private string _scriptsText = "Scripts";

    [ObservableProperty]
    private string _scriptsTooltip = "Scripts — click to open";

    [ObservableProperty]
    private IBrush _scriptsForeground = Brushes.Transparent;

    public ManagerStatusBarViewModel(
        ArmyQueueViewModel? armyQueueViewModel = null,
        AppUpdaterViewModel? appUpdaterViewModel = null,
        ScriptUpdaterViewModel? scriptUpdaterViewModel = null,
        IGetScriptsService? getScriptsService = null)
    {
        _armyQueueViewModel = armyQueueViewModel;
        _appUpdaterViewModel = appUpdaterViewModel;
        _scriptUpdaterViewModel = scriptUpdaterViewModel;
        _getScriptsService = getScriptsService;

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
        IBrush textBrush = UiTokens.GetBrush(UiTokens.SkuaTextBrush, Brushes.Transparent);
        IBrush mutedBrush = UiTokens.GetBrush(UiTokens.SkuaMutedTextBrush, Brushes.Transparent);
        IBrush warningBrush = UiTokens.GetBrush(UiTokens.SkuaWarningBrush, Brushes.Transparent);

        if (_armyQueueViewModel is { IsRunning: true } q)
        {
            QueueForeground = textBrush;
            QueueText = q.IsPaused ? "Queue: Paused" : "Queue: Running";
        }
        else
        {
            QueueForeground = mutedBrush;
            QueueText = "Queue";
        }

        if (_appUpdaterViewModel != null)
        {
            bool updateAvailable = _appUpdaterViewModel.UpdateAvailable;
            string status = _appUpdaterViewModel.UpdateStatus ?? string.Empty;
            bool checkFailed = status.Contains("failed", StringComparison.OrdinalIgnoreCase)
                || status.Contains("error", StringComparison.OrdinalIgnoreCase);
            bool notCheckedYet = status.StartsWith("Ready", StringComparison.OrdinalIgnoreCase);

            UpdatesIconForeground = checkFailed ? warningBrush : (updateAvailable ? textBrush : mutedBrush);
            UpdatesTextForeground = updateAvailable || checkFailed ? textBrush : mutedBrush;
            UpdatesText = _appUpdaterViewModel.IsChecking
                ? "Checking updates..."
                : updateAvailable
                    ? "Update Available"
                    : checkFailed
                        ? "Update check failed"
                        : notCheckedYet
                            ? "Updates"
                            : "Up to date";
            UpdatesTooltip = string.IsNullOrWhiteSpace(status) ? "Updater (click to open)" : status;
        }
        else
        {
            UpdatesIconForeground = mutedBrush;
            UpdatesTextForeground = mutedBrush;
            UpdatesText = "Updates";
            UpdatesTooltip = "Updater (click to open)";
        }

        if (_scriptUpdaterViewModel is { IsBusy: true })
        {
            ScriptsForeground = textBrush;
            ScriptsText = "Updating scripts...";
            ScriptsTooltip = _scriptUpdaterViewModel.ProgressStatus ?? _scriptUpdaterViewModel.Status ?? "Updating scripts...";
        }
        else if (_getScriptsService != null && _getScriptsService.Total > 0)
        {
            int pending = _getScriptsService.Outdated + _getScriptsService.Missing;
            ScriptsForeground = pending > 0 ? textBrush : mutedBrush;
            ScriptsText = pending > 0
                ? $"{pending} Script Update{(pending == 1 ? string.Empty : "s")}"
                : "Scripts";
            ScriptsTooltip = pending > 0
                ? $"Scripts: {_getScriptsService.Downloaded}/{_getScriptsService.Total} downloaded, {_getScriptsService.Outdated} outdated, {_getScriptsService.Missing} missing — click to open Scripts"
                : $"Scripts: All {_getScriptsService.Total} scripts up to date — click to open Scripts";
        }
        else
        {
            ScriptsForeground = mutedBrush;
            ScriptsText = "Scripts";
            ScriptsTooltip = "Scripts — click to open";
        }
    }

    private void OnArmyQueuePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ArmyQueueViewModel.IsRunning) or nameof(ArmyQueueViewModel.IsPaused) or nameof(ArmyQueueViewModel.StatusText))
            Dispatcher.UIThread.Post(Refresh);
    }

    private void OnAppUpdaterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppUpdaterViewModel.UpdateAvailable) or nameof(AppUpdaterViewModel.IsChecking) or nameof(AppUpdaterViewModel.UpdateStatus))
            Dispatcher.UIThread.Post(Refresh);
    }

    private void OnScriptUpdaterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScriptUpdaterViewModel.IsBusy) or nameof(ScriptUpdaterViewModel.Status) or nameof(ScriptUpdaterViewModel.ProgressStatus))
            Dispatcher.UIThread.Post(Refresh);
    }

    private void OnGetScriptsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => Dispatcher.UIThread.Post(Refresh);

    private void OnScriptsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => Dispatcher.UIThread.Post(Refresh);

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
