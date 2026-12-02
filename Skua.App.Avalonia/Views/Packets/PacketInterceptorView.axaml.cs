using Avalonia.Controls;
using Avalonia.Interactivity;
using Skua.App.Avalonia.ViewModels.Packets;
using System.Linq;

namespace Skua.App.Avalonia.Views;

public partial class PacketInterceptorView : UserControl
{
    public PacketInterceptorView()
    {
        InitializeComponent();
    }

    private void CopySelectedPackets_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PacketInterceptorViewModel vm && PacketsListBox?.SelectedItems is { Count: > 0 })
            vm.CopyPackets(PacketsListBox.SelectedItems.OfType<InterceptedPacketViewModel>());
    }

    private void CopyAllPackets_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PacketInterceptorViewModel vm && vm.FilteredPackets.Count > 0)
            vm.CopyPackets(vm.FilteredPackets);
    }

    private void UnselectAllPackets_Click(object? sender, RoutedEventArgs e)
    {
        PacketsListBox?.SelectedItems?.Clear();
    }
}
