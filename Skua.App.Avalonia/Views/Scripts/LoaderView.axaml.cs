using Avalonia.Controls;
using Skua.App.Avalonia.ViewModels;
using System.Collections.Generic;
using System.Linq;

namespace Skua.App.Avalonia.Views;

public partial class LoaderView : UserControl
{
    public LoaderView()
    {
        InitializeComponent();
    }

    private void QuestList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        int count = QuestList.SelectedItems?.Count ?? 0;
        SelectedCountText.Text = count == 0 ? "None selected" : $"{count} selected";
    }

    private void LoadSelected_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is LoaderViewModel vm)
            QuestList.ExecuteWithSelected(vm.LoadQuestsCommand);
    }

    private void CopyNames_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is LoaderViewModel vm)
            QuestList.ExecuteWithSelected(vm.CopyQuestsNamesCommand);
    }

    private void CopyIds_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is LoaderViewModel vm)
            QuestList.ExecuteWithSelected(vm.CopyQuestsIDsCommand);
    }

    private void CopyNamesAndIds_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is LoaderViewModel vm)
            QuestList.ExecuteWithSelected(vm.CopyQuestsNamesAndIDsCommand);
    }

    private void UpdateAll_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is LoaderViewModel vm)
            vm.UpdateQuestsCommand.Execute(true);
    }

    private void UpdateMissing_Click(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is LoaderViewModel vm)
            vm.UpdateQuestsCommand.Execute(false);
    }
}
