using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using System.Collections.Generic;
using System.Linq;

namespace Skua.App.Avalonia.ViewModels.MainMenu;

public partial class MainMenuItemViewModel : ObservableObject, IMainMenuItemViewModel
{
    private IWindowService? _windowService;

    public MainMenuItemViewModel(string header, IEnumerable<IMainMenuItemViewModel> subItems, IWindowService? windowService = null)
    {
        Header = header;
        SubItems = subItems.ToList();
        _windowService = windowService;
        Command = new RelayCommand(OpenManagedWindow);
    }

    public MainMenuItemViewModel(string header, IWindowService? windowService = null)
    {
        Header = header;
        _windowService = windowService;
        Command = new RelayCommand(OpenManagedWindow);
    }

    public MainMenuItemViewModel(string header, IRelayCommand command)
    {
        Header = header;
        Command = command;
    }

    internal void AttachWindowService(IWindowService windowService)
    {
        _windowService ??= windowService;
        if (SubItems is null)
            return;

        foreach (IMainMenuItemViewModel sub in SubItems)
        {
            if (sub is MainMenuItemViewModel concrete)
                concrete.AttachWindowService(windowService);
        }
    }

    [ObservableProperty]
    private string _header = "Default Title";

    [ObservableProperty]
    private List<IMainMenuItemViewModel>? _subItems = null;

    public IRelayCommand Command { get; }

    private void OpenManagedWindow()
    {
        _windowService?.ShowManagedWindow(Header);
    }
}