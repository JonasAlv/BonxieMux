using Avalonia.Controls;
using Avalonia.Interactivity;
using Skua.App.Avalonia.ViewModels.Runtime;

namespace Skua.App.Avalonia.Views;

public partial class RuntimeHelpersView : UserControl
{
    public RuntimeHelpersView()
    {
        InitializeComponent();
    }

    private void RemoveSelectedDrops_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RuntimeHelpersViewModel vm)
            DropList.ExecuteWithSelected(vm.ToPickupDropsViewModel.RemoveDropsCommand);
    }

    private void RemoveSelectedQuests_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is RuntimeHelpersViewModel vm)
            QuestRegList.ExecuteWithSelected(vm.RegisteredQuestsViewModel.RemoveQuestsCommand);
    }
}
