using Avalonia.Controls;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

namespace Skua.App.Avalonia.Views;

internal static class ListBoxSelectionExtensions
{
    public static List<object> GetSelectedObjects(this ListBox listBox) =>
        listBox.SelectedItems is null
            ? new List<object>()
            : listBox.SelectedItems.Cast<object>().ToList();

    public static void ExecuteWithSelected(this ListBox listBox, ICommand command)
    {
        List<object> selected = listBox.GetSelectedObjects();
        if (command.CanExecute(selected))
            command.Execute(selected);
    }
}
