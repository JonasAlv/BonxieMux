using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using System;

namespace Skua.Manager.Avalonia.UserControls;

public class SelectedAccountsContextMenu : ContextMenu
{
    public SelectedAccountsContextMenu()
    {
        MenuItem startSelected = CreateBoundMenuItem("Start Selected", "StartAccountsCommand");
        MenuItem startWithScript = CreateBoundMenuItem("Start Selected With Script", "StartSelectedAccountsWithScriptCommand");
        MenuItem addTags = CreateBoundMenuItem("Add Tags to Selected", "AddTagsToSelectedPromptCommand");
        MenuItem addToGroup = CreateBoundMenuItem("Add Selected to Group", "AddSelectedToGroupPromptCommand");
        MenuItem selectAll = CreateBoundMenuItem("Select All", "SelectAllCommand");
        MenuItem deselectAll = CreateBoundMenuItem("Deselect All", "DeselectAllCommand");

        Items.Add(startSelected);
        Items.Add(startWithScript);
        Items.Add(new Separator());
        Items.Add(selectAll);
        Items.Add(deselectAll);
        Items.Add(new Separator());
        Items.Add(addTags);
        Items.Add(addToGroup);
        Items.Add(new Separator());
        Items.Add(CreateBoundMenuItem("Remove Selected", "RemoveAccountsCommand"));
    }

    private static MenuItem CreateBoundMenuItem(string header, string commandPath)
    {
        MenuItem item = new() { Header = header };
        item.Bind(MenuItem.CommandProperty, new Binding(commandPath));
        return item;
    }
}
