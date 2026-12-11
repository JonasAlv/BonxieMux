using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using System.Collections;

namespace Skua.Shared.Avalonia.Controls.Primitives;

/// <summary>
/// Shared account-switcher bar with optional label, ComboBox, and right-aligned action slot.
/// </summary>
public partial class AccountSelectorBar : UserControl
{
    public static readonly StyledProperty<IEnumerable?> AccountsProperty =
        AvaloniaProperty.Register<AccountSelectorBar, IEnumerable?>(nameof(Accounts));

    public static readonly StyledProperty<object?> SelectedAccountProperty =
        AvaloniaProperty.Register<AccountSelectorBar, object?>(nameof(SelectedAccount), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<AccountSelectorBar, string>(nameof(Label), "Account");

    public static readonly StyledProperty<bool> ShowLabelProperty =
        AvaloniaProperty.Register<AccountSelectorBar, bool>(nameof(ShowLabel), true);

    public static readonly StyledProperty<string?> SelectorToolTipProperty =
        AvaloniaProperty.Register<AccountSelectorBar, string?>(nameof(SelectorToolTip), "Switch between open account tabs");

    public static readonly StyledProperty<object?> RightContentProperty =
        AvaloniaProperty.Register<AccountSelectorBar, object?>(nameof(RightContent));

    public IEnumerable? Accounts
    {
        get => GetValue(AccountsProperty);
        set => SetValue(AccountsProperty, value);
    }

    public object? SelectedAccount
    {
        get => GetValue(SelectedAccountProperty);
        set => SetValue(SelectedAccountProperty, value);
    }

    public string Label
    {
        get => GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public bool ShowLabel
    {
        get => GetValue(ShowLabelProperty);
        set => SetValue(ShowLabelProperty, value);
    }

    public string? SelectorToolTip
    {
        get => GetValue(SelectorToolTipProperty);
        set => SetValue(SelectorToolTipProperty, value);
    }

    public object? RightContent
    {
        get => GetValue(RightContentProperty);
        set => SetValue(RightContentProperty, value);
    }

    public AccountSelectorBar()
    {
        InitializeComponent();
    }
}
