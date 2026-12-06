using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Messaging;
using Skua.Manager.Avalonia.ViewModels;
using System;

namespace Skua.Manager.Avalonia.UserControls;

public partial class AccountManagerUserControl : UserControl
{
    private readonly AccountManagerViewModel _viewModel;
    private bool _isPasswordVisible;

    public AccountManagerUserControl()
    {
        InitializeComponent();
        _viewModel = Ioc.Default.GetRequiredService<AccountManagerViewModel>();
        DataContext = _viewModel;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void ServerList_DropDownOpened(object? sender, EventArgs e) => _ = _viewModel.RefreshServerPingsAsync();

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (!StrongReferenceMessenger.Default.IsRegistered<ClearPasswordBoxMessage>(this))
            StrongReferenceMessenger.Default.Register<AccountManagerUserControl, ClearPasswordBoxMessage>(this, ClearPasswordBox);
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        StrongReferenceMessenger.Default.UnregisterAll(this);
    }

    private void ClearPasswordBox(AccountManagerUserControl recipient, ClearPasswordBoxMessage message)
    {
        recipient.PswBox.Clear();
        recipient._isPasswordVisible = false;
        recipient.PswBox.PasswordChar = '*';
        recipient.PswVisibilityIcon.Kind = Skua.Shared.Avalonia.Controls.Icons.CodiconKind.Eye;
    }

    private void PasswordBox_PasswordChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is TextBox tb)
            _viewModel.PasswordInput = tb.Text ?? string.Empty;
    }

    private void TogglePasswordVisibility_Click(object? sender, RoutedEventArgs e)
    {
        _isPasswordVisible = !_isPasswordVisible;
        PswBox.PasswordChar = _isPasswordVisible ? '\0' : '*';
        PswVisibilityIcon.Kind = _isPasswordVisible ? Skua.Shared.Avalonia.Controls.Icons.CodiconKind.EyeClosed : Skua.Shared.Avalonia.Controls.Icons.CodiconKind.Eye;
    }

    private void ShowAddAccountButton_Click(object? sender, RoutedEventArgs e)
    {
        ShowAddAccountButton.IsVisible = false;
        AddAccountForm.IsVisible = true;
    }

    private void HideAddAccountButton_Click(object? sender, RoutedEventArgs e)
    {
        ShowAddAccountButton.IsVisible = true;
        AddAccountForm.IsVisible = false;
        PswBox.Clear();
        _isPasswordVisible = false;
        PswBox.PasswordChar = '*';
        PswVisibilityIcon.Kind = Skua.Shared.Avalonia.Controls.Icons.CodiconKind.Eye;
    }
}
