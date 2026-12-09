using Avalonia.Controls;
using Skua.App.Avalonia.ViewModels.CoreBotsOptions;

namespace Skua.App.Avalonia.Views;

public partial class CBOClassEnhanceView : UserControl
{
    public CBOClassEnhanceView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Refresh();
        DataContextChanged += (_, _) => Refresh();
    }

    private void Refresh()
    {
        if (DataContext is CBOClassEnhanceViewModel vm)
            vm.RefreshOwnedClasses();
    }
}
