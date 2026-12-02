using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Items;
using Skua.Shared.Avalonia.ViewModels.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

namespace Skua.Shared.Avalonia.ViewModels;

public partial class LoadoutsViewModel : BotControlViewModelBase
{
    private readonly ILoadoutService _loadoutService;
    private readonly IDialogService _dialogService;
    private readonly IDispatcherService _dispatcherService;
    private readonly IScriptPlayer _player;
    private readonly Func<string?, IReadOnlyList<string>> _getConnectedAccounts;
    private readonly Action _onLoadoutsChanged;
    private bool _switchingProfile;

    [ObservableProperty]
    private ObservableCollection<LoadoutProfile> _loadouts;

    [ObservableProperty]
    private LoadoutProfile? _selectedLoadout;

    [ObservableProperty]
    private string _selectedLoadoutName = string.Empty;

    public ObservableCollection<string> Profiles { get; } = new();

    [ObservableProperty]
    private string? _selectedProfile;

    public LoadoutsViewModel(
        ILoadoutService loadoutService,
        IDialogService dialogService,
        IDispatcherService dispatcherService,
        IScriptPlayer player,
        Func<string?, IReadOnlyList<string>>? getConnectedAccounts = null)
        : base("Loadouts Manager", 600, 500)
    {
        _loadoutService = loadoutService;
        _dialogService = dialogService;
        _dispatcherService = dispatcherService;
        _player = player;
        _getConnectedAccounts = getConnectedAccounts ?? (self => ConnectedAccounts.Get(self));
        _onLoadoutsChanged = OnLoadoutsChanged;

        Loadouts = new ObservableCollection<LoadoutProfile>(_loadoutService.Loadouts);
    }

    protected override void OnActivated()
    {
        _loadoutService.LoadoutsChanged -= _onLoadoutsChanged;
        _loadoutService.LoadoutsChanged += _onLoadoutsChanged;
        SetProfileSilently(_player.Username);
        base.OnActivated();
    }

    protected override void OnDeactivated()
    {
        _loadoutService.LoadoutsChanged -= _onLoadoutsChanged;
        base.OnDeactivated();
    }

    private void OnLoadoutsChanged()
    {
        _dispatcherService.Invoke(() =>
        {
            Loadouts.Clear();
            foreach (LoadoutProfile l in _loadoutService.Loadouts)
                Loadouts.Add(l);
        });
    }

    public bool IsOwnProfile => string.IsNullOrEmpty(_loadoutService.Profile);

    public void RefreshProfiles() => SetProfileSilently(SelectedProfile);

    private void SetProfileSilently(string? selected)
    {
        _switchingProfile = true;
        try
        {
            Profiles.Clear();
            foreach (string name in _getConnectedAccounts(_player.Username))
                Profiles.Add(name);
            SelectedProfile = Profiles.FirstOrDefault(p => p.Equals(selected, StringComparison.OrdinalIgnoreCase)) ?? Profiles.FirstOrDefault();
        }
        finally
        {
            _switchingProfile = false;
        }
        ApplyProfile(SelectedProfile);
    }

    partial void OnSelectedProfileChanged(string? value)
    {
        if (!_switchingProfile)
            ApplyProfile(value);
    }

    private void ApplyProfile(string? profile)
    {
        string? other = string.IsNullOrEmpty(profile) || profile.Equals(_player.Username, StringComparison.OrdinalIgnoreCase) ? null : profile;
        if (other != _loadoutService.Profile)
            _loadoutService.Profile = other;
        OnPropertyChanged(nameof(IsOwnProfile));
    }

    private bool EnsureLoggedIn(string actionDescription)
    {
        if (_loadoutService.IsLoggedIn)
            return true;

        _dialogService.ShowMessageBox($"You must be logged in to {actionDescription}.", "Action Failed");
        return false;
    }

    [RelayCommand]
    private void Refresh() => _loadoutService.Refresh();

    [RelayCommand]
    private async Task EquipLoadoutAsync()
    {
        if (!EnsureLoggedIn("equip loadouts") || SelectedLoadout is not { } target)
            return;

        List<string> missingItems = await _loadoutService.EquipLoadoutAsync(target);

        if (missingItems is { Count: > 0 })
        {
            string missingList = string.Join("\n• ", missingItems);
            _dialogService.ShowMessageBox($"Loadout '{target.Name}' was partially equipped.\nThe following items were missing or failed to equip:\n• {missingList}", "Equip Incomplete");
        }
        else
        {
            _dialogService.ShowMessageBox($"Successfully equipped loadout: {target.Name}", "Loadout Equipped");
        }
    }

    [RelayCommand]
    private void SaveCurrent()
    {
        if (!EnsureLoggedIn("save loadouts"))
            return;

        InputDialogViewModel dialog = new("Save Loadout", "Enter Loadout Name:", false);
        if (_dialogService.ShowDialog(dialog) != true || string.IsNullOrWhiteSpace(dialog.DialogTextInput))
            return;

        string name = dialog.DialogTextInput.Trim();
        LoadoutProfile profile = _loadoutService.CreateFromCurrentEquipped(name);

        if (!_loadoutService.SaveLoadout(profile))
        {
            _dialogService.ShowMessageBox("You must be logged in to save loadouts.", "Save Failed");
            return;
        }

        ReloadAndSelect(profile.Name);
    }

    private void ReloadAndSelect(string name)
    {
        Loadouts.Clear();
        foreach (LoadoutProfile l in _loadoutService.Loadouts)
            Loadouts.Add(l);

        SelectedLoadout = Loadouts.FirstOrDefault(l => l.Name == name);
    }

    [RelayCommand]
    private void DeleteLoadout()
    {
        if (!EnsureLoggedIn("delete loadouts"))
            return;

        if (SelectedLoadout is null || SelectedLoadout.Name == "Currently Equipped")
            return;

        if (_dialogService.ShowMessageBox($"Are you sure you want to delete the '{SelectedLoadout.Name}' loadout?", "Confirm Deletion", true) != true)
            return;

        _loadoutService.DeleteLoadout(SelectedLoadout);
        Loadouts.Remove(SelectedLoadout);
        SelectedLoadout = null;
    }

    partial void OnSelectedLoadoutChanged(LoadoutProfile? value)
    {
        SelectedLoadoutName = value?.Name ?? string.Empty;
    }

    [RelayCommand]
    private void RenameLoadout()
    {
        if (!EnsureLoggedIn("rename loadouts"))
            return;

        string newName = SelectedLoadoutName.Trim();
        if (SelectedLoadout is null ||
            string.IsNullOrWhiteSpace(newName) ||
            SelectedLoadout.Name == "Currently Equipped" ||
            string.Equals(SelectedLoadout.Name, newName, StringComparison.Ordinal))
        {
            SelectedLoadoutName = SelectedLoadout?.Name ?? string.Empty;
            return;
        }

        if (_dialogService.ShowMessageBox($"Are you sure you want to rename '{SelectedLoadout.Name}' to '{newName}'?", "Confirm Rename", true) != true)
        {
            SelectedLoadoutName = SelectedLoadout.Name;
            return;
        }

        string previousName = SelectedLoadout.Name;
        SelectedLoadout.Name = newName;
        if (!_loadoutService.SaveLoadout(SelectedLoadout))
        {
            SelectedLoadout.Name = previousName;
            SelectedLoadoutName = previousName;
            _dialogService.ShowMessageBox("You must be logged in to rename loadouts.", "Rename Failed");
            return;
        }

        SelectedLoadoutName = newName;
    }

    [RelayCommand]
    private void ShowCurrent()
    {
        if (!EnsureLoggedIn("view your currently equipped items"))
            return;

        LoadoutProfile current = _loadoutService.CreateFromCurrentEquipped("Currently Equipped");
        LoadoutProfile? existing = Loadouts.FirstOrDefault(l => l.Name == "Currently Equipped");
        if (existing is not null)
            Loadouts.Remove(existing);

        Loadouts.Insert(0, current);
        SelectedLoadout = current;
    }
}
