using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models.Items;
using Skua.Core.Models.Skills;
using Skua.Shared.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.ViewModels;

public partial class AutoViewModel : BotControlViewModelBase, IDisposable
{
    public const string CurrentClassOption = "Current";

    private CancellationTokenSource? _autoCts;

    public AutoViewModel(IScriptAuto auto, IScriptInventory inventory, IAdvancedSkillContainer advancedSkills)
        : base("Auto Attack")
    {
        StrongReferenceMessenger.Default.Register<AutoViewModel, StopAutoMessage>(this, async (r, m) => await r.RunSafeAsync(r.StopAutoAsync));
        StrongReferenceMessenger.Default.Register<AutoViewModel, StartAutoAttackMessage>(this, async (r, m) => await r.RunSafeAsync(r.StartAutoAttack));
        StrongReferenceMessenger.Default.Register<AutoViewModel, StartAutoHuntMessage>(this, async (r, m) => await r.RunSafeAsync(r.StartAutoHunt));

        Auto = auto;
        _inventory = inventory;
        _advancedSkills = advancedSkills;
        StopAutoAsyncCommand = new AsyncRelayCommand(StopAutoAsync);
        RefreshCurrentClassModes();
    }

    private readonly IScriptInventory _inventory;
    private readonly IAdvancedSkillContainer _advancedSkills;

    [ObservableProperty]
    private ClassUseMode? _selectedClassMode;

    [ObservableProperty]
    private string? _selectedClassModeString;

    [ObservableProperty]
    private string? _manualMapIDs;

    private async void OnSelectedClassStringChanged(string? value)
    {
        await EquipSelectedClassAsync();
    }

    async partial void OnSelectedClassModeStringChanged(string? value)
    {
        await LoadSelectedClassMode();
    }

    public IScriptAuto Auto { get; }
    public List<string>? PlayerClasses
    {
        get
        {
            List<string> classes = new() { CurrentClassOption };
            if (_inventory.Items is not null)
            {
                classes.AddRange(
                    _inventory.Items
                        .Where(item => item.Category == ItemCategory.Class)
                        .Select(item => item.Name)
                        .OrderBy(name => name, StringComparer.OrdinalIgnoreCase));
            }

            return classes;
        }
    }

    [ObservableProperty]
    private List<string> _currentClassModeStrings = new();

    private string? _selectedClassString = CurrentClassOption;

    public string? SelectedClass
    {
        get => _selectedClassString;
        set
        {
            string normalized = string.IsNullOrEmpty(value) ? CurrentClassOption : value;
            if (SetProperty(ref _selectedClassString, normalized))
            {
                RefreshCurrentClassModes();
                if (!IsCurrentClassSelected())
                    OnSelectedClassStringChanged(_selectedClassString);
            }
        }
    }

    private bool IsCurrentClassSelected() =>
        string.IsNullOrEmpty(_selectedClassString) ||
        string.Equals(_selectedClassString, CurrentClassOption, StringComparison.OrdinalIgnoreCase);

    private string? GetEquippedClassName()
    {
        if (_inventory.Items is null)
            return null;

        foreach (InventoryItem item in _inventory.Items)
        {
            if (item.Category == ItemCategory.Class && item.Equipped)
                return item.Name;
        }
        return null;
    }

    private string? ResolveEffectiveClassName() =>
        IsCurrentClassSelected() ? GetEquippedClassName() : _selectedClassString;

    public void RefreshCurrentClassModes()
    {
        string? effectiveClass = ResolveEffectiveClassName();
        CurrentClassModes = new();
        List<string> modeStrings = new();

        if (!string.IsNullOrEmpty(effectiveClass))
        {
            foreach (AdvancedSkill skill in _advancedSkills.LoadedSkills)
            {
                if (string.Equals(skill.ClassName, effectiveClass, StringComparison.OrdinalIgnoreCase))
                    CurrentClassModes.Add(skill.ClassUseMode);
            }

            Dictionary<string, List<string>> classModes = _advancedSkills.GetAvailableClassModes();
            if (classModes.TryGetValue(effectiveClass, out List<string>? modes))
            {
                modeStrings = new List<string>(modes.OrderBy(x => x));
            }
            else
            {
                KeyValuePair<string, List<string>> match = classModes.FirstOrDefault(
                    kv => string.Equals(kv.Key, effectiveClass, StringComparison.OrdinalIgnoreCase));
                if (match.Value is not null)
                    modeStrings = new List<string>(match.Value.OrderBy(x => x));
            }
        }

        CurrentClassModeStrings = modeStrings;
        OnPropertyChanged(nameof(CurrentClassModes));

        if (CurrentClassModeStrings.Count > 0)
        {
            if (SelectedClassModeString == null || !CurrentClassModeStrings.Contains(SelectedClassModeString))
                SelectedClassModeString = CurrentClassModeStrings[0];
            else
                _ = LoadSelectedClassMode();
        }
        else
        {
            SelectedClassModeString = null;
            SelectedClassMode = CurrentClassModes.Count > 0 ? CurrentClassModes.First() : null;
        }
    }

    private async Task EquipSelectedClassAsync()
    {
        if (IsCurrentClassSelected())
            return;

        try
        {
            await Task.Run(() => _inventory.EquipItem(_selectedClassString)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    public List<ClassUseMode>? CurrentClassModes { get; private set; }
    public IAsyncRelayCommand StopAutoAsyncCommand { get; }

    [RelayCommand]
    private void ReloadClasses()
    {
        OnPropertyChanged(nameof(PlayerClasses));
        _selectedClassString = CurrentClassOption;
        OnPropertyChanged(nameof(SelectedClass));
        SelectedClassMode = null;
        SelectedClassModeString = null;
        RefreshCurrentClassModes();
    }

    private Task LoadSelectedClassMode()
    {
        if (string.IsNullOrEmpty(SelectedClassModeString))
            return Task.CompletedTask;

        string? effectiveClass = ResolveEffectiveClassName();
        if (string.IsNullOrEmpty(effectiveClass))
            return Task.CompletedTask;

        AdvancedSkill? skill = _advancedSkills.GetClassModeSkills(effectiveClass, SelectedClassModeString);
        if (skill != null)
        {
            SelectedClassMode = skill.ClassUseMode;
        }
        return Task.CompletedTask;
    }

    private async Task RunSafeAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine($"AutoViewModel action failed: {ex}");
        }
    }

    [RelayCommand]
    private async Task StartAutoHunt()
    {
        _autoCts?.Cancel();
        _autoCts?.Dispose();
        _autoCts = new CancellationTokenSource();

        int[]? manualMapIDs = ParseManualMapIDs();
        string? effectiveClass = ResolveEffectiveClassName();

        if (effectiveClass is not null && SelectedClassMode is not null)
        {
            await Task.Factory.StartNew(
                () => Auto.StartAutoHunt(effectiveClass, (ClassUseMode)SelectedClassMode, manualMapIDs),
                _autoCts.Token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            return;
        }

        await Task.Factory.StartNew(
            () => Auto.StartAutoHunt(null, ClassUseMode.Base, manualMapIDs),
            _autoCts.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    [RelayCommand]
    private async Task StartAutoAttack()
    {
        _autoCts?.Cancel();
        _autoCts?.Dispose();
        _autoCts = new CancellationTokenSource();

        int[]? manualMapIDs = ParseManualMapIDs();
        string? effectiveClass = ResolveEffectiveClassName();

        if (effectiveClass is not null && SelectedClassMode is not null)
        {
            await Task.Factory.StartNew(
                () => Auto.StartAutoAttack(effectiveClass, (ClassUseMode)SelectedClassMode, manualMapIDs),
                _autoCts.Token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            return;
        }

        await Task.Factory.StartNew(
            () => Auto.StartAutoAttack(null, ClassUseMode.Base, manualMapIDs),
            _autoCts.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    private int[]? ParseManualMapIDs()
    {
        if (string.IsNullOrWhiteSpace(ManualMapIDs))
            return null;

        List<int> mapIds = new();
        foreach (string part in ManualMapIDs.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(part.Trim(), out int id))
                mapIds.Add(id);
        }
        return mapIds.Count > 0 ? mapIds.ToArray() : null;
    }

    private async Task StopAutoAsync()
    {
        _autoCts?.Cancel();
        await Auto.StopAsync();
        _autoCts?.Dispose();
        _autoCts = null;
    }

    private bool _disposed = false;

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            if (disposing)
            {
                _autoCts?.Cancel();
                _autoCts?.Dispose();
                StrongReferenceMessenger.Default.UnregisterAll(this);
            }

            _disposed = true;
        }
    }

    ~AutoViewModel()
    {
        Dispose(false);
    }
}