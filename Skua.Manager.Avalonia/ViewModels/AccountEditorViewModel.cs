using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Skua.Core.Interfaces.ViewModels;
using Skua.Manager.Avalonia.Services.Accounts;
using Skua.Shared.Avalonia.Controls.Icons;
using System.Collections.Generic;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class AccountEditorViewModel : ObservableObject
{
    public AccountEditorViewModel(IAccountItemViewModel account)
    {
        Account = account;
        _username = account.Username ?? string.Empty;
        _displayName = account.DisplayName ?? string.Empty;
        string pass = account.Password ?? string.Empty;
        if (Skua.Core.Utils.CryptoUtils.IsEncrypted(pass))
            pass = Skua.Core.Utils.CryptoUtils.Decrypt(pass);
        _password = pass;
        _tags = account.Tags != null ? string.Join(", ", account.Tags) : string.Empty;
    }

    public IAccountItemViewModel Account { get; }

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private string _tags = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordChar))]
    [NotifyPropertyChangedFor(nameof(PasswordToggleIcon))]
    private bool _showPassword;

    public char PasswordChar => ShowPassword ? '\0' : '*';
    public CodiconKind PasswordToggleIcon => ShowPassword ? CodiconKind.EyeClosed : CodiconKind.Eye;

    [RelayCommand]
    private void ToggleShowPassword() => ShowPassword = !ShowPassword;

    public List<string> ParsedTags => AccountStore.ParseTags(Tags);
}
