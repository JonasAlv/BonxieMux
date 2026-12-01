using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Messaging;
using Skua.Manager.Avalonia.ViewModels;

namespace Skua.Manager.Avalonia.UserControls;

public partial class GroupAccountRow : UserControl
{
    public GroupAccountRow()
    {
        InitializeComponent();
    }

    private void RemoveButton_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not IAccountItemViewModel account)
            return;

        IGroupItemViewModel? group = ResolveGroup();
        if (group is null)
            return;

        WeakReferenceMessenger.Default.Send(new RemoveAccountFromGroupMessage(group, account));
    }

    private void ReplaceButton_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not IAccountItemViewModel account)
            return;

        IGroupItemViewModel? group = ResolveGroup();
        AccountManagerViewModel? manager = ResolveManager();
        if (group is null || manager is null)
            return;

        manager.ReplaceAccountInGroupPrompt(group, account);
    }

    private IGroupItemViewModel? ResolveGroup()
    {
        global::Avalonia.StyledElement? current = this;
        while (current is not null)
        {
            if (current is ItemsControl itemsControl && itemsControl.DataContext is IGroupItemViewModel group)
                return group;
            current = current.Parent;
        }

        return null;
    }

    private AccountManagerViewModel? ResolveManager()
    {
        global::Avalonia.StyledElement? current = this;
        while (current is not null)
        {
            if (current is AccountManagerUserControl managerControl && managerControl.DataContext is AccountManagerViewModel manager)
                return manager;
            current = current.Parent;
        }

        return null;
    }
}
