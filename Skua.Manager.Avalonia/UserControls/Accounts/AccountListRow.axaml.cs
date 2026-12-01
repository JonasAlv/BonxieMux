using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Skua.Manager.Avalonia.UserControls;

public partial class AccountListRow : UserControl
{
    public AccountListRow()
    {
        InitializeComponent();
    }

    private void Border_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || sender is not Border border)
            return;

        if (AccountItemInteractionHelper.TryToggleSelection(sender, e.Source, border))
            e.Handled = true;
    }

    private async void CopyUsername_Click(object? sender, RoutedEventArgs e)
        => await AccountItemInteractionHelper.CopyUsernameAsync(this, DataContext);
}
