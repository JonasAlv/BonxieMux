using Avalonia.Controls;
using Skua.App.Avalonia.ViewModels.Grabber;
using System.Collections.Generic;
using System.Linq;

namespace Skua.App.Avalonia.Views;

public partial class GrabberListView : UserControl
{
    public GrabberListView()
    {
        InitializeComponent();
    }

    private void GrabbedItemsList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        int count = GrabbedItemsList.SelectedItems?.Count ?? 0;
        SelectedCountText.Text = count == 0 ? string.Empty : $"{count} selected";
    }

    private void UnselectAll_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        GrabbedItemsList.SelectedItems?.Clear();
    }

    private void GrabberTaskButton_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { DataContext: GrabberTaskViewModel taskVm })
            GrabbedItemsList.ExecuteWithSelected(taskVm.GrabberTaskCommand);
    }

    private void CopyButton_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not GrabberListViewModel vm)
            return;

        vm.Copy(GrabbedItemsList.GetSelectedObjects());
    }

    private void ExportButton_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not GrabberListViewModel vm)
            return;

        vm.ExportToFile(GrabbedItemsList.GetSelectedObjects());
    }
}
