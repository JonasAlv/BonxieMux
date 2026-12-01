using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Skua.Core.Interfaces.ViewModels;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.UserControls;

internal static class AccountItemInteractionHelper
{
    public static bool TryToggleSelection(object? sender, object? source, Border boundary)
    {
        if (sender is not Border border || border.DataContext is not IAccountItemViewModel account)
            return false;

        if (IsFromInteractiveControl(source, boundary))
            return false;

        account.ToggleSelectionCommand.Execute(null);
        return true;
    }

    public static async Task CopyUsernameAsync(Control control, object? dataContext)
    {
        if (dataContext is IAccountItemViewModel account && !string.IsNullOrEmpty(account.Username))
        {
            TopLevel? topLevel = TopLevel.GetTopLevel(control);
            if (topLevel?.Clipboard != null)
                await topLevel.Clipboard.SetTextAsync(account.Username);
        }
    }

    private static bool IsFromInteractiveControl(object? source, Border boundary)
    {
        if (source is not StyledElement sourceElement)
            return false;

        StyledElement? current = sourceElement;
        while (current is not null && !ReferenceEquals(current, boundary))
        {
            if (current is Button || current is MenuItem || current is CheckBox)
                return true;

            current = current.Parent;
        }

        return false;
    }
}
