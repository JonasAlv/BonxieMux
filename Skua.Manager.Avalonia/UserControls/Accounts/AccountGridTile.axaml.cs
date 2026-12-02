using Avalonia.Controls;
using Avalonia.Input;

namespace Skua.Manager.Avalonia.UserControls;

public partial class AccountGridTile : UserControl
{
    public AccountGridTile()
    {
        InitializeComponent();
    }

    private void Border_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || sender is not Border border)
            return;

        if (AccountItemInteractionHelper.TryToggleSelection(sender, e.Source, border))
            e.Handled = true;
    }
}
