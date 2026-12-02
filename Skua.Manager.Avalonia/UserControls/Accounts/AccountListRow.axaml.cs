using Avalonia.Controls;
using Avalonia.Input;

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
}
