using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces;
using Skua.Shared.Avalonia.ViewModels;
using System.Threading.Tasks;

namespace Skua.App.Avalonia.ViewModels.Runtime;

public partial class RuntimeHelpersViewModel : BotControlViewModelBase
{
    public RuntimeHelpersViewModel(
        ToPickupDropsViewModel toPickupDropsViewModel,
        RegisteredQuestsViewModel registeredQuestsViewModel,
        IScriptBoost boosts)
        : base("Runtime", 955, 596, canResize: true)
    {
        ToPickupDropsViewModel = toPickupDropsViewModel;
        RegisteredQuestsViewModel = registeredQuestsViewModel;
        Boosts = boosts;
    }

    protected override void OnActivated()
    {
        RegisteredQuestsViewModel.IsActive = true;
        ToPickupDropsViewModel.IsActive = true;
    }

    protected override void OnDeactivated()
    {
        RegisteredQuestsViewModel.IsActive = false;
        ToPickupDropsViewModel.IsActive = false;
    }

    public ToPickupDropsViewModel ToPickupDropsViewModel { get; }
    public RegisteredQuestsViewModel RegisteredQuestsViewModel { get; }
    public IScriptBoost Boosts { get; }

    [RelayCommand]
    private async Task ToggleBoosts()
    {
        if (!Boosts.Enabled)
        {
            Boosts.Start();
            return;
        }
        await Boosts.StopAsync();
    }

    [RelayCommand]
    private Task SearchInventoryBoosts() => Task.Run(() => Boosts.SetAllBoostsIDs(false));

    [RelayCommand]
    private Task SearchBankBoosts() => Task.Run(() => Boosts.SetAllBoostsIDs(true));
}
