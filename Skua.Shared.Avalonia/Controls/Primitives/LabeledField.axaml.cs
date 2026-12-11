using Avalonia;
using Avalonia.Controls;
using Avalonia.Metadata;

namespace Skua.Shared.Avalonia.Controls.Primitives;

/// <summary>
/// Form field wrapper pairing a micro muted label with an arbitrary input control.
/// </summary>
public partial class LabeledField : UserControl
{
    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<LabeledField, string>(nameof(Label), string.Empty);

    public static readonly StyledProperty<object?> FieldContentProperty =
        AvaloniaProperty.Register<LabeledField, object?>(nameof(FieldContent));

    public string Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    [Content]
    public object? FieldContent
    {
        get => GetValue(FieldContentProperty);
        set => SetValue(FieldContentProperty, value);
    }

    public LabeledField()
    {
        InitializeComponent();
    }
}
