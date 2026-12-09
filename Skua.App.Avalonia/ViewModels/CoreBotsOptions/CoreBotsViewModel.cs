using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Shared.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Skua.App.Avalonia.ViewModels.CoreBotsOptions;

public partial class CoreBotsViewModel : BotControlViewModelBase
{
    public CoreBotsViewModel(List<TabItemViewModel> tabs, IScriptPlayer player, IDialogService dialogService)
        : base("CoreBots Options", 800, 608)
    {
        CoreBotsTabs = tabs;
        _selectedTab = CoreBotsTabs[0];
        _player = player;
        _dialogService = dialogService;

        foreach (TabItemViewModel tab in CoreBotsTabs)
        {
            if (tab.Content is CBOClassEnhanceViewModel classEnhance)
                classEnhance.RequestSave += () => SaveInternal(showDialog: false);
        }
    }

    protected override void OnActivated()
    {
        SetAccountPolling(true);
        LoadInternal(showDialog: false);
        foreach (TabItemViewModel tab in CoreBotsTabs)
        {
            if (tab.Content is CBOClassEnhanceViewModel classEnhance)
                classEnhance.RefreshOwnedClasses();
        }
    }

    protected override void OnDeactivated()
    {
        SetAccountPolling(false);
        if (!string.IsNullOrEmpty(TargetName))
        {
            SaveInternal(showDialog: false);
        }
        base.OnDeactivated();
    }

    private readonly IScriptPlayer _player;
    private readonly IDialogService _dialogService;
    private Dictionary<string, Dictionary<string, string>> _readValues = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOptionsTabSelected))]
    private TabItemViewModel _selectedTab;

    public CBOptionsViewModel? OptionsTab => CoreBotsTabs.Select(t => t.Content).OfType<CBOptionsViewModel>().FirstOrDefault();
    public bool IsOptionsTabSelected => SelectedTab?.Content is CBOptionsViewModel;

    [ObservableProperty]
    private string _currentPlayer = string.Empty;

    public List<TabItemViewModel> CoreBotsTabs { get; }

    [RelayCommand]
    private void Save()
    {
        SaveInternal(showDialog: true);
    }

    private void SaveInternal(bool showDialog)
    {
        if (string.IsNullOrEmpty(TargetName))
        {
            if (showDialog)
            {
                _dialogService.ShowMessageBox("Login first so that we can fetch your username for the save file", "Save");
                CurrentPlayer = string.Empty;
            }
            return;
        }

        if (showDialog)
            OptionsTab?.ValidateBeforeSave();

        StringBuilder bob = new();
        foreach (TabItemViewModel tab in CoreBotsTabs)
        {
            if (tab.Content is IManageCBOptions cbo)
                cbo.Save(bob);
        }

        _readValues[TargetName] = CboProfileStore.Save(TargetName, bob.ToString());

        if (showDialog)
            _dialogService.ShowMessageBox($@"Saved to \options\CBO_Storage({TargetName}).txt", "Save Successful!");
    }

    [RelayCommand]
    private void Load()
    {
        LoadInternal(showDialog: true);
    }

    private void LoadInternal(bool showDialog)
    {
        if (string.IsNullOrEmpty(TargetName))
        {
            if (showDialog)
                _dialogService.ShowMessageBox("Login first so that we can fetch your username to load the options file.", "Load");
            CurrentPlayer = string.Empty;
            return;
        }

        CurrentPlayer = TargetName;
        if (_readValues.TryGetValue(TargetName, out Dictionary<string, string>? cached))
        {
            SetValues(cached);
            return;
        }

        Dictionary<string, string>? optionsDict = CboProfileStore.TryLoad(TargetName);
        if (optionsDict is null)
            return;

        SetValues(optionsDict);
        _readValues[TargetName] = optionsDict;
    }

    [RelayCommand]
    private void LoadCharacter()
    {
        if (!IsSelfAccount)
        {
            _dialogService.ShowMessageBox("Load character reads the character this window is logged in as. Pick this window's account in the Account box first.", "Load Character");
            return;
        }
        if (string.IsNullOrEmpty(_player.Username))
        {
            _dialogService.ShowMessageBox("Login first so that we can read your character's classes and equipment.", "Load Character");
            return;
        }

        StringBuilder current = new();
        foreach (TabItemViewModel tab in CoreBotsTabs)
        {
            if (tab.Content is IManageCBOptions cbo)
                cbo.Save(current);
        }
        Dictionary<string, string> selections = CboProfileStore.ParseLines(current.ToString().Split(Environment.NewLine));

        foreach (TabItemViewModel tab in CoreBotsTabs)
        {
            if (tab.Content is CBOClassSelectViewModel classSelect)
                classSelect.ReloadClassesCommand.Execute(null);
            else if (tab.Content is CBOClassEquipmentViewModel equipment)
                equipment.RefreshInventoryCommand.Execute(null);
            else if (tab.Content is CBOClassEnhanceViewModel classEnhance)
                classEnhance.RefreshOwnedClasses();
        }

        SetValues(selections);
    }

    private void SetValues(Dictionary<string, string> options)
    {
        foreach (TabItemViewModel tab in CoreBotsTabs)
        {
            if (tab.Content is IManageCBOptions setable)
                setable.SetValues(options);
        }
    }
}

internal interface IManageCBOptions
{
    StringBuilder Save(StringBuilder builder);

    void SetValues(Dictionary<string, string> values);
}