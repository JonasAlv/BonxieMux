using Avalonia.Controls;

namespace Skua.Shared.Avalonia.Controls.Theming;

public partial class AccentEditorPanel : UserControl
{
    static AccentEditorPanel()
    {
        ColorSpectrumFix.Initialize();
    }

    public AccentEditorPanel()
    {
        InitializeComponent();
    }
}
