using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Messaging;
using Skua.Manager.Avalonia.ViewModels;
using Skua.Shared.Avalonia.ViewModels.Dialogs;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.UserControls;

public partial class AccountManagerUserControl : UserControl
{
    private readonly AccountManagerViewModel _viewModel;
    private readonly IDialogService _dialogService;
    private bool _isPasswordVisible;

    public AccountManagerUserControl()
    {
        InitializeComponent();
        _viewModel = Ioc.Default.GetRequiredService<AccountManagerViewModel>();
        _dialogService = Ioc.Default.GetRequiredService<IDialogService>();
        DataContext = _viewModel;

        StrongReferenceMessenger.Default.Register<AccountManagerUserControl, ClearPasswordBoxMessage>(this, ClearPasswordBox);
        WeakReferenceMessenger.Default.Register<AccountManagerUserControl, EditAccountMessage>(this, (r, m) => r.EditAccount(m.Account));
        WeakReferenceMessenger.Default.Register<AccountManagerUserControl, AddAccountToGroupMessage>(this, (r, m) => r.AddAccountToGroup(m.Account));
        WeakReferenceMessenger.Default.Register<AccountManagerUserControl, AddTagsMessage>(this, (r, m) => r.EditAccountTags(m.Account));
        AttachedToVisualTree += (s, e) => _viewModel.ReloadAccountsAndGroups();
        Unloaded += OnUnloaded;
    }

    private void ServerList_DropDownOpened(object? sender, EventArgs e) => _ = _viewModel.RefreshServerPingsAsync();

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        StrongReferenceMessenger.Default.UnregisterAll(this);
        WeakReferenceMessenger.Default.UnregisterAll(this);
        Unloaded -= OnUnloaded;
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

    private void AddGroup_Click(object? sender, RoutedEventArgs e)
    {
        InputDialogViewModel inputDialog = new((string)"Create Group", (string)"Enter group name", (string)"Group Name", (bool)false);
        bool? result = _dialogService.ShowDialog(inputDialog, "Create Group");
        if (result == true && !string.IsNullOrWhiteSpace(inputDialog.DialogTextInput))
            _viewModel.AddGroup(inputDialog.DialogTextInput.Trim());
    }

    private void BulkAddTags_Click(object? sender, RoutedEventArgs e)
    {
        AddTagsToSelectedAction();
    }

    public void AddSelectedToGroupAction()
    {
        List<IAccountItemViewModel> selected = _viewModel.Accounts.Where(a => a.UseCheck).ToList();
        if (selected.Count == 0)
        {
            _dialogService.ShowMessageBox("No accounts selected", "Add to Group");
            return;
        }

        SelectGroupDialogViewModel dialogVm = new(_viewModel.Groups);
        bool? result = _dialogService.ShowDialog(dialogVm, "Add to Group");
        if (result == true && dialogVm.SelectedGroup != null)
        {
            foreach (IAccountItemViewModel account in selected)
                _viewModel.AddAccountToGroup(account, dialogVm.SelectedGroup);
        }
    }

    private void BulkAddToGroup_Click(object? sender, RoutedEventArgs e)
    {
        AddSelectedToGroupAction();
    }

    public void AddTagsToSelectedAction()
    {
        if (!_viewModel.Accounts.Any(a => a.UseCheck))
        {
            _dialogService.ShowMessageBox("No accounts selected", "Add Tags");
            return;
        }

        InputDialogViewModel inputDialog = new("Add Tags to Selected", "Enter tags (comma-separated)", "Tags", false);
        if (_dialogService.ShowDialog(inputDialog, "Add Tags") == true)
            _viewModel.AddTagsToSelected(inputDialog.DialogTextInput);
    }

    public void EditAccountTags(IAccountItemViewModel account)
    {
        InputDialogViewModel inputDialog = new("Edit Tags", "Enter tags (comma-separated)", "Tags", false)
        {
            DialogTextInput = string.Join(", ", account.Tags)
        };
        if (_dialogService.ShowDialog(inputDialog, "Edit Tags") == true)
            _viewModel.ReplaceAccountTags(account, inputDialog.DialogTextInput);
    }

    public void EditAccount(IAccountItemViewModel account)
    {
        AccountEditorViewModel editorVm = new(account);
        if (_dialogService.ShowDialog(editorVm, $"Edit Account - {account.Username}") == true)
            _viewModel.TryUpdateAccount(account, editorVm.Username, editorVm.DisplayName, editorVm.Password, editorVm.ParsedTags);
    }

    private void AddAccountToGroup(IAccountItemViewModel account)
    {
        if (_viewModel.Accounts.Any(selectedAccount => selectedAccount.UseCheck))
        {
            AddSelectedToGroupAction();
            return;
        }

        SelectGroupDialogViewModel dialogVm = new(_viewModel.Groups);
        bool? result = _dialogService.ShowDialog(dialogVm, "Add to Group");
        if (result == true && dialogVm.SelectedGroup != null)
            _viewModel.AddAccountToGroup(account, dialogVm.SelectedGroup);
    }
}
