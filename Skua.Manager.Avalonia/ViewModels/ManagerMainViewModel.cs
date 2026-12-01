using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Core.Utils;
using Skua.Shared.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class ManagerMainViewModel : ObservableRecipient
{
    public ManagerMainViewModel(IEnumerable<TabItemViewModel> tabs, ManagerStatusBarViewModel statusBar)
    {
        Tabs = new(tabs);
        _selectedTab = Tabs[0];
        StatusBar = statusBar;
        StatusBar.SetTabSelector(SelectTabOfType);
        _title = $"BonxieMux Manager V{ClientFileSources.DisplayVersion}";
    }

    public ManagerStatusBarViewModel StatusBar { get; }

    [ObservableProperty]
    private string _title = "BonxieMux Manager";

    [RelayCommand]
    private void ShowManager()
    {
        StrongReferenceMessenger.Default.Send<ShowMainWindowMessage>();
    }

    [RelayCommand]
    private void CheckUpdate()
    {
        StrongReferenceMessenger.Default.Send<CheckClientUpdateMessage>();
    }

    [RelayCommand]
    private void UpdateScripts()
    {
        StrongReferenceMessenger.Default.Send<UpdateScriptsMessage>(new(false));
    }

    [RelayCommand]
    private void ResetScripts()
    {
        StrongReferenceMessenger.Default.Send<UpdateScriptsMessage>(new(true));
    }

    public void SelectTabOfType(Type contentType)
    {
        TabItemViewModel? tab = Tabs.FirstOrDefault(t => contentType.IsInstanceOfType(t.Content));
        if (tab != null)
            SelectedTab = tab;
    }

    public RangedObservableCollection<TabItemViewModel> Tabs { get; set; }

    private TabItemViewModel _selectedTab;

    public TabItemViewModel SelectedTab
    {
        get => _selectedTab;
        set
        {
            ObservableObject lastTab = _selectedTab.Content;
            if (SetProperty(ref _selectedTab, value))
            {
                if (lastTab is ObservableRecipient previous)
                    previous.IsActive = false;
                if (_selectedTab.Content is ObservableRecipient current)
                    current.IsActive = true;
            }
        }
    }
}
