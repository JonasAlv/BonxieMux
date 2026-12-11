using Avalonia;
using Avalonia.Controls;

namespace Skua.Shared.Avalonia.Controls.Primitives;

/// <summary>
/// Form field wrapper pairing a micro muted label with an arbitrary input control.
/// </summary>
public partial class LabeledField : ContentControl
{
    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<LabeledField, string>(nameof(Label), string.Empty);

    public string Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public LabeledField()
    {
        InitializeComponent();
    }
}
