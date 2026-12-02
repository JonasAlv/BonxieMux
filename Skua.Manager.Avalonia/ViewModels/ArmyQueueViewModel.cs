using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Manager.Avalonia.Services.ArmyQueue;
using Skua.Manager.Avalonia.Services.Scripts;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class ArmyQueueViewModel : ObservableRecipient
{
    private readonly AccountManagerViewModel _accountManager;
    private readonly ISettingsService _settingsService;
    private readonly IDialogService _dialogService;
    private readonly IFileDialogService _fileService;
    private readonly IProcessService? _processService;
    private readonly IScriptConfigLauncher _scriptConfigLauncher;
    private readonly IArmyQueueStore _armyQueueStore;
    private readonly IArmyQueueRunner _armyQueueRunner;
    private readonly List<AccountPickerItemViewModel> _allPickerAccounts = new();
    private CancellationTokenSource? _accountPickerSearchCts;
    private CancellationTokenSource? _queueCts;

    private ArmyQueueStepViewModel? _pendingScriptTargetStep;
    private ArmyQueueMemberViewModel? _pendingScriptTargetMember;
    public bool HasPendingScriptTarget => _pendingScriptTargetStep != null || _pendingScriptTargetMember != null;

    private readonly IWindowService _windowService;
    private readonly IScriptTargetCoordinator _scriptTargetCoordinator;
    private readonly Func<Skua.Shared.Avalonia.ViewModels.ScriptRepo.ScriptRepoViewModel> _getScriptRepoVm;

    public ArmyQueueViewModel(
        AccountManagerViewModel accountManager,
        ISettingsService settingsService,
        IDialogService dialogService,
        IFileDialogService fileService,
        IScriptConfigLauncher scriptConfigLauncher,
        IArmyQueueStore armyQueueStore,
        IArmyQueueRunner armyQueueRunner,
        IWindowService windowService,
        IScriptTargetCoordinator scriptTargetCoordinator,
        Func<Skua.Shared.Avalonia.ViewModels.ScriptRepo.ScriptRepoViewModel> getScriptRepoVm,
        IProcessService? processService = null)
    {
        _accountManager = accountManager;
        _settingsService = settingsService;
        _dialogService = dialogService;
        _fileService = fileService;
        _processService = processService;
        _scriptConfigLauncher = scriptConfigLauncher;
        _armyQueueStore = armyQueueStore;
        _armyQueueRunner = armyQueueRunner;
        _windowService = windowService;
        _scriptTargetCoordinator = scriptTargetCoordinator;
        _getScriptRepoVm = getScriptRepoVm;

        Steps = new ObservableCollection<ArmyQueueStepViewModel>();
        Presets = new ObservableCollection<string>();
        AvailableAccounts = new ObservableCollection<AccountPickerItemViewModel>();

        _showHelpGuide = !_settingsService.Get("ArmyQueueHelpDismissed", false);

        StrongReferenceMessenger.Default.Register<ArmyQueueViewModel, LoadScriptMessage, int>(this,
            (int)MessageChannels.ScriptStatus, (r, m) => r.HandleLoadScript(m));

        LoadPresetsList();
        LoadActiveQueueOrDefaults();
        EnsureSelection();
    }

    private void OpenScriptRepo()
    {
        _windowService.RegisterManagedWindow("Script Repo", _getScriptRepoVm());
        _windowService.ShowManagedWindow("Script Repo");
    }

    [RelayCommand]
    public void OpenScriptRepoForStep(ArmyQueueStepViewModel? step)
    {
        _pendingScriptTargetStep = step ?? SelectedStep;
        _pendingScriptTargetMember = null;
        _scriptTargetCoordinator.HasPendingArmyQueueTarget = HasPendingScriptTarget;
        OpenScriptRepo();
    }

    [RelayCommand]
    public void OpenScriptRepoForMember(ArmyQueueMemberViewModel? member)
    {
        if (member == null) return;
        _pendingScriptTargetMember = member;
        _pendingScriptTargetStep = null;
        _scriptTargetCoordinator.HasPendingArmyQueueTarget = true;
        OpenScriptRepo();
    }

    private void HandleLoadScript(LoadScriptMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.Path))
            return;

        if (_pendingScriptTargetMember != null)
        {
            _pendingScriptTargetMember.ScriptPath = message.Path;
            _pendingScriptTargetMember = null;
            _scriptTargetCoordinator.HasPendingArmyQueueTarget = false;
            AutoSave();
        }
        else if (_pendingScriptTargetStep != null)
        {
            _pendingScriptTargetStep.StepScriptPath = message.Path;
            _pendingScriptTargetStep = null;
            _scriptTargetCoordinator.HasPendingArmyQueueTarget = false;
            AutoSave();
        }
    }

    public static string GetStepStorageName(ArmyQueueStepViewModel step)
        => ArmyQueueStore.GetStepStorageName(step?.Name, step?.StepScriptPath);

    public static string GetMemberStorageName(ArmyQueueStepViewModel? step, ArmyQueueMemberViewModel member)
        => ArmyQueueStore.GetMemberStorageName(step?.Name, member?.Username, member?.ScriptPath);

    [RelayCommand]
    public Task EditStepScriptConfig(ArmyQueueStepViewModel? step)
    {
        step ??= SelectedStep;
        if (step == null || string.IsNullOrWhiteSpace(step.StepScriptPath))
        {
            _dialogService.ShowMessageBox("Please select a script for this squad first.", "No Script Selected");
            return Task.CompletedTask;
        }

        return _scriptConfigLauncher.ConfigureScriptAsync(step.StepScriptPath, GetStepStorageName(step));
    }

    [RelayCommand]
    public Task EditMemberScriptConfig(ArmyQueueMemberViewModel? member)
    {
        if (member == null || string.IsNullOrWhiteSpace(member.ScriptPath))
        {
            _dialogService.ShowMessageBox("Please assign a script to this account first.", "No Script Selected");
            return Task.CompletedTask;
        }

        return _scriptConfigLauncher.ConfigureScriptAsync(member.ScriptPath, GetMemberStorageName(SelectedStep, member));
    }

    public ObservableCollection<ArmyQueueStepViewModel> Steps { get; }
    public ObservableCollection<string> Presets { get; }
    public ObservableCollection<AccountPickerItemViewModel> AvailableAccounts { get; private set; }

    [ObservableProperty]
    private ArmyQueueStepViewModel? _selectedStep;

    partial void OnSelectedStepChanged(ArmyQueueStepViewModel? value)
    {
        if (value != null)
            AutoSave();
    }

    [ObservableProperty]
    private string _queueName = "Daily Ultras";

    [ObservableProperty]
    private string? _selectedPreset;

    [ObservableProperty]
    private int _delayBetweenStepsSeconds = 5;

    [ObservableProperty]
    private int _delayBetweenLaunchesSeconds = 3;

    [ObservableProperty]
    private int _timeoutMinutes = 30;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPause))]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPause))]
    [NotifyPropertyChangedFor(nameof(CanResume))]
    private bool _isPaused;

    public bool CanPause => IsRunning && !IsPaused;
    public bool CanResume => IsRunning && IsPaused;

    private TaskCompletionSource<bool>? _pauseTcs;

    [ObservableProperty]
    private string _statusText = "Ready to start queue.";

    [ObservableProperty]
    private int _activeStepIndex;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private bool _showHelpGuide;

    [ObservableProperty]
    private bool _showAccountPicker;

    [ObservableProperty]
    private string _accountPickerSearchText = string.Empty;

    partial void OnAccountPickerSearchTextChanged(string value) => _ = FilterAvailableAccountsAsync(value);

    private async Task FilterAvailableAccountsAsync(string searchText)
    {
        CancellationTokenSource searchCts = new();
        CancellationToken searchToken = searchCts.Token;
        CancellationTokenSource? previousCts = Interlocked.Exchange(ref _accountPickerSearchCts, searchCts);
        previousCts?.Cancel();
        previousCts?.Dispose();

        try
        {
            await Task.Delay(200, searchToken);

            AccountPickerItemViewModel[] accounts = _allPickerAccounts.ToArray();
            string normalizedSearchText = searchText.Trim();
            AccountPickerItemViewModel[] matches = await Task.Run(() => accounts
                .Where(account => string.IsNullOrEmpty(normalizedSearchText) ||
                    account.DisplayName.Contains(normalizedSearchText, StringComparison.OrdinalIgnoreCase) ||
                    account.Username.Contains(normalizedSearchText, StringComparison.OrdinalIgnoreCase))
                .ToArray(), searchToken);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (searchToken.IsCancellationRequested || !ReferenceEquals(_accountPickerSearchCts, searchCts))
                    return;

                AvailableAccounts = new ObservableCollection<AccountPickerItemViewModel>(matches);
                OnPropertyChanged(nameof(AvailableAccounts));
            });
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (ReferenceEquals(Interlocked.CompareExchange(ref _accountPickerSearchCts, null, searchCts), searchCts))
                searchCts.Dispose();
        }
    }

    public void EnsureSelection()
    {
        if (SelectedStep == null && Steps.Count > 0)
        {
            SelectedStep = Steps[0];
        }
    }

    [RelayCommand]
    public void ToggleHelpGuide()
    {
        ShowHelpGuide = !ShowHelpGuide;
    }

    [RelayCommand]
    public void DismissHelpGuide()
    {
        ShowHelpGuide = false;
        _settingsService.Set("ArmyQueueHelpDismissed", true);
    }

    [RelayCommand]
    public void AddStep()
    {
        ArmyQueueStepViewModel step = new(_fileService, _processService, $"Squad {Steps.Count + 1}");
        AttachStepEvents(step);
        Steps.Add(step);
        SelectedStep = step;
        AutoSave();
    }

    [RelayCommand]
    public void RemoveStep(ArmyQueueStepViewModel? step)
    {
        RemoveStepSpecific(step ?? SelectedStep);
    }

    [RelayCommand]
    public void RemoveStepSpecific(ArmyQueueStepViewModel? step)
    {
        step ??= SelectedStep;
        if (step is null)
            return;

        if (Steps.Count <= 1)
        {
            step.Name = "Squad 1";
            step.StepScriptPath = null;
            step.Members.Clear();
            SelectedStep = step;
            AutoSave();
            return;
        }

        int index = Steps.IndexOf(step);
        Steps.Remove(step);
        if (SelectedStep == step)
        {
            int newIndex = Math.Clamp(index, 0, Steps.Count - 1);
            SelectedStep = Steps[newIndex];
        }
        AutoSave();
    }

    [RelayCommand]
    public void MoveStepUp(ArmyQueueStepViewModel? step)
    {
        step ??= SelectedStep;
        if (step is null) return;

        int index = Steps.IndexOf(step);
        if (index > 0)
        {
            Steps.Move(index, index - 1);
            SelectedStep = step;
            AutoSave();
        }
    }

    public void ReorderStep(ArmyQueueStepViewModel? draggedStep, ArmyQueueStepViewModel? targetStep)
    {
        if (IsRunning || draggedStep == null || targetStep == null || draggedStep == targetStep)
            return;

        int oldIndex = Steps.IndexOf(draggedStep);
        int newIndex = Steps.IndexOf(targetStep);
        if (oldIndex < 0 || newIndex < 0 || oldIndex == newIndex)
            return;

        Steps.Move(oldIndex, newIndex);
        SelectedStep = draggedStep;
        AutoSave();
    }

    [RelayCommand]
    public void MoveStepDown(ArmyQueueStepViewModel? step)
    {
        step ??= SelectedStep;
        if (step is null) return;

        int index = Steps.IndexOf(step);
        if (index < Steps.Count - 1)
        {
            Steps.Move(index, index + 1);
            SelectedStep = step;
            AutoSave();
        }
    }

    [RelayCommand]
    public void PauseQueue()
    {
        if (!IsRunning || IsPaused)
            return;

        IsPaused = true;
        _pauseTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        StatusText = "Queue PAUSED. Current squad will finish, but won't start next squad until resumed.";
    }

    [RelayCommand]
    public void ResumeQueue()
    {
        if (!IsRunning || !IsPaused)
            return;

        IsPaused = false;
        _pauseTcs?.TrySetResult(true);
        StatusText = "Queue resumed. Proceeding...";
    }

    [RelayCommand]
    public void OpenAccountPicker()
    {
        if (SelectedStep is null)
        {
            _dialogService.ShowMessageBox("Please create or select a squad first.", "Army Queue");
            return;
        }

        HashSet<string> currentMembers = new(
            SelectedStep.Members.Select(m => m.Username),
            StringComparer.OrdinalIgnoreCase);

        AccountPickerSearchText = string.Empty;
        _allPickerAccounts.Clear();

        foreach (IAccountItemViewModel acc in _accountManager.Accounts)
        {
            _allPickerAccounts.Add(new AccountPickerItemViewModel(acc)
            {
                IsSelected = currentMembers.Contains(acc.Username)
            });
        }

        _ = FilterAvailableAccountsAsync(AccountPickerSearchText);
        ShowAccountPicker = true;
    }

    [RelayCommand]
    public void ConfirmAccountPicker()
    {
        if (SelectedStep is null)
        {
            ShowAccountPicker = false;
            return;
        }

        List<AccountPickerItemViewModel> selected = _allPickerAccounts.Where(a => a.IsSelected).ToList();
        var selectedUsernames = new HashSet<string>(selected.Select(s => s.Username), StringComparer.OrdinalIgnoreCase);

        for (int i = SelectedStep.Members.Count - 1; i >= 0; i--)
        {
            if (!selectedUsernames.Contains(SelectedStep.Members[i].Username))
                SelectedStep.Members.RemoveAt(i);
        }

        foreach (var item in selected)
        {
            if (!SelectedStep.Members.Any(m => m.Username.Equals(item.Username, StringComparison.OrdinalIgnoreCase)))
            {
                var newMember = new ArmyQueueMemberViewModel(item.Username, item.DisplayName, _fileService, _processService);
                newMember.PropertyChanged += OnMemberPropertyChanged;
                SelectedStep.Members.Add(newMember);
            }
        }

        ShowAccountPicker = false;
        AutoSave();
    }

    [RelayCommand]
    public void CancelAccountPicker()
    {
        ShowAccountPicker = false;
    }

    [RelayCommand]
    public void SelectAllPicker()
    {
        foreach (var item in AvailableAccounts)
            item.IsSelected = true;
    }

    [RelayCommand]
    public void DeselectAllPicker()
    {
        foreach (AccountPickerItemViewModel item in _allPickerAccounts)
            item.IsSelected = false;
    }

    [RelayCommand]
    public void RemoveMember(ArmyQueueMemberViewModel? member)
    {
        if (SelectedStep != null && member != null)
        {
            member.PropertyChanged -= OnMemberPropertyChanged;
            SelectedStep.Members.Remove(member);
            AutoSave();
        }
    }

    [RelayCommand]
    public void ImportGroupAsStep()
    {
        ListSelectionDialogViewModel<IGroupItemViewModel> dialog = new(_accountManager.Groups, g => g.Name, "Select group");
        if (_dialogService.ShowDialog(dialog, "Import Group as Squad") == true && dialog.Selected != null)
        {
            ArmyQueueStepViewModel step = new(_fileService, _processService, dialog.Selected.Name);
            foreach (IAccountItemViewModel acc in dialog.Selected.Accounts)
            {
                step.Members.Add(new ArmyQueueMemberViewModel(acc.Username, acc.DisplayOrUsername, _fileService, _processService));
            }
            AttachStepEvents(step);
            Steps.Add(step);
            SelectedStep = step;
            AutoSave();
        }
    }


    private ArmyQueueConfig BuildCurrentConfig(string? overrideName = null) => new()
    {
        Name = !string.IsNullOrWhiteSpace(overrideName)
            ? overrideName.Trim()
            : (string.IsNullOrWhiteSpace(QueueName) ? "Daily Ultras" : QueueName.Trim()),
        DelayBetweenStepsSeconds = DelayBetweenStepsSeconds,
        DelayBetweenLaunchesSeconds = DelayBetweenLaunchesSeconds,
        TimeoutMinutes = TimeoutMinutes,
        Steps = Steps.Select(s => new ArmyQueueStep
        {
            Name = s.Name,
            StepScriptPath = s.StepScriptPath,
            Accounts = s.Members.Select(m => new ArmyQueueAccount
            {
                Username = m.Username,
                DisplayName = m.DisplayName,
                ScriptPath = m.ScriptPath
            }).ToList()
        }).ToList()
    };

    [RelayCommand]
    public void SavePreset()
    {
        if (string.IsNullOrWhiteSpace(QueueName))
        {
            _dialogService.ShowMessageBox("Please enter a name for this Army Queue preset.", "Save Preset");
            return;
        }

        try
        {
            ArmyQueueConfig config = BuildCurrentConfig(QueueName);
            _armyQueueStore.SavePreset(config);
            LoadPresetsList();
            SelectedPreset = config.Name;
            _dialogService.ShowMessageBox($"Preset '{config.Name}' saved successfully!", "Preset Saved");
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Failed to save preset: {ex.Message}", "Save Error");
        }
    }

    [RelayCommand]
    public void LoadSelectedPreset()
    {
        if (string.IsNullOrWhiteSpace(SelectedPreset))
            return;

        try
        {
            ArmyQueueConfig? config = _armyQueueStore.GetPreset(SelectedPreset);
            if (config == null)
            {
                _dialogService.ShowMessageBox($"Preset '{SelectedPreset}' not found.", "Load Error");
                return;
            }

            QueueName = config.Name;
            DelayBetweenStepsSeconds = config.DelayBetweenStepsSeconds > 0 ? config.DelayBetweenStepsSeconds : 5;
            DelayBetweenLaunchesSeconds = config.DelayBetweenLaunchesSeconds > 0 ? config.DelayBetweenLaunchesSeconds : 3;
            TimeoutMinutes = config.TimeoutMinutes > 0 ? config.TimeoutMinutes : 30;

            ApplyStepsFromConfig(config);
            StatusText = $"Loaded preset '{config.Name}'.";
            AutoSave();
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Failed to load preset: {ex.Message}", "Load Error");
        }
    }

    [RelayCommand]
    public void DeleteSelectedPreset()
    {
        if (string.IsNullOrWhiteSpace(SelectedPreset))
            return;

        if (_dialogService.ShowMessageBox($"Are you sure you want to delete preset '{SelectedPreset}'?", "Delete Preset", true) != true)
            return;

        try
        {
            _armyQueueStore.DeletePreset(SelectedPreset);
            LoadPresetsList();
            SelectedPreset = Presets.FirstOrDefault();
        }
        catch (Exception ex)
        {
            _dialogService.ShowMessageBox($"Failed to delete preset: {ex.Message}", "Delete Error");
        }
    }

    private void LoadPresetsList()
    {
        Presets.Clear();
        Dictionary<string, ArmyQueueConfig> configs = _armyQueueStore.LoadPresets();
        foreach (string name in configs.Keys)
            Presets.Add(name);

        if (string.IsNullOrWhiteSpace(SelectedPreset) && Presets.Count > 0)
            SelectedPreset = Presets[0];
    }

    private void ApplyStepsFromConfig(ArmyQueueConfig config)
    {
        Steps.Clear();
        foreach (ArmyQueueStep s in config.Steps)
        {
            ArmyQueueStepViewModel stepVm = new(_fileService, _processService, s.Name)
            {
                StepScriptPath = s.StepScriptPath
            };
            foreach (ArmyQueueAccount a in s.Accounts)
                stepVm.Members.Add(new ArmyQueueMemberViewModel(a.Username, a.DisplayName, _fileService, _processService, a.ScriptPath));
            AttachStepEvents(stepVm);
            Steps.Add(stepVm);
        }

        SelectedStep = Steps.FirstOrDefault();
    }

    private void AttachStepEvents(ArmyQueueStepViewModel step)
    {
        step.PropertyChanged -= OnStepPropertyChanged;
        step.PropertyChanged += OnStepPropertyChanged;
        step.Members.CollectionChanged -= OnMembersCollectionChanged;
        step.Members.CollectionChanged += OnMembersCollectionChanged;
        foreach (var m in step.Members)
        {
            m.PropertyChanged -= OnMemberPropertyChanged;
            m.PropertyChanged += OnMemberPropertyChanged;
        }
    }

    private void OnStepPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        AutoSave();
    }

    private void OnMembersCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null)
        {
            foreach (ArmyQueueMemberViewModel m in e.NewItems)
            {
                m.PropertyChanged -= OnMemberPropertyChanged;
                m.PropertyChanged += OnMemberPropertyChanged;
            }
        }
        AutoSave();
    }

    private void OnMemberPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        AutoSave();
    }

    public void AutoSave()
    {
        if (IsRunning)
            return;

        try
        {
            _armyQueueStore.SaveActiveQueue(BuildCurrentConfig());
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Error auto-saving Army Queue: {ex.Message}");
        }
    }

    private void LoadActiveQueueOrDefaults()
    {
        try
        {
            ArmyQueueConfig? config = _armyQueueStore.LoadActiveQueue();
            if (config != null && config.Steps.Count > 0)
            {
                QueueName = string.IsNullOrWhiteSpace(config.Name) ? "Daily Ultras" : config.Name;
                ApplyStepsFromConfig(config);
                return;
            }
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Error loading active Army Queue: {ex.Message}");
        }

        AddDefaultStep();
    }

    private void AddDefaultStep()
    {
        ArmyQueueStepViewModel step1 = new(_fileService, _processService, "Squad 1");
        AttachStepEvents(step1);
        Steps.Add(step1);
        SelectedStep = step1;
        AutoSave();
    }
}
