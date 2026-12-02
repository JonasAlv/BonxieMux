using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Messaging;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.ViewModels;

internal interface IGroupItemHost
{
    void RemoveGroup(IGroupItemViewModel group);
    void RenameGroup(IGroupItemViewModel group);
    Task StartGroupAsync(IGroupItemViewModel group, bool withScript, bool newWindow = false);
}

public partial class GroupItemViewModel : ObservableObject, IGroupItemViewModel
{
    private readonly IGroupItemHost? _host;

    public GroupItemViewModel(string name)
        : this(name, null)
    {
    }

    internal GroupItemViewModel(string name, IGroupItemHost? host)
    {
        Name = name;
        _host = host;
        Accounts = new ObservableCollection<IAccountItemViewModel>();
    }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private bool _isExpanded;

    public ObservableCollection<IAccountItemViewModel> Accounts { get; }

    [RelayCommand]
    private void Remove()
    {
        if (_host is not null)
            _host.RemoveGroup(this);
        else
            WeakReferenceMessenger.Default.Send<RemoveGroupMessage>(new(this));
    }

    [RelayCommand]
    private void Start() => StartGroup(false, false);

    [RelayCommand]
    private void StartWithScript() => StartGroup(true, false);

    [RelayCommand]
    private void StartInNewWindow() => StartGroup(false, true);

    [RelayCommand]
    private void StartWithScriptInNewWindow() => StartGroup(true, true);

    private void StartGroup(bool withScript, bool newWindow)
    {
        if (_host is not null)
        {
            _ = RunStartGroupAsync(_host, this, withScript, newWindow);
            return;
        }

        WeakReferenceMessenger.Default.Send<StartGroupMessage>(new(this, withScript, newWindow));
    }

    private static async Task RunStartGroupAsync(IGroupItemHost host, IGroupItemViewModel group, bool withScript, bool newWindow)
    {
        try
        {
            await host.StartGroupAsync(group, withScript, newWindow);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[GroupItemViewModel] StartGroupAsync failed: {ex}");
        }
    }

    [RelayCommand]
    private void Rename()
    {
        if (_host is not null)
            _host.RenameGroup(this);
        else
            WeakReferenceMessenger.Default.Send<RenameGroupMessage>(new(this));
    }
}
