using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Messaging;
using System;
using System.Collections.ObjectModel;

namespace Skua.Manager.Avalonia.ViewModels;

internal interface IAccountItemHost
{
    void OnAccountSelectionChanged();
    void EditAccount(IAccountItemViewModel account);
    void RemoveAccount(IAccountItemViewModel account);
    void EditAccountTags(IAccountItemViewModel account);
    void StartAccount(IAccountItemViewModel account, bool withScript);
    void AddAccountToGroup(IAccountItemViewModel account);
}

public partial class AccountItemViewModel : ObservableObject, IAccountItemViewModel
{
    private readonly Func<bool>? _isAnonymised;
    private readonly IClipboardService? _clipboardService;
    private readonly IAccountItemHost? _host;

    public AccountItemViewModel(
        Func<bool>? isAnonymised = null,
        IClipboardService? clipboardService = null)
        : this(isAnonymised, clipboardService, null)
    {
    }

    internal AccountItemViewModel(
        Func<bool>? isAnonymised,
        IClipboardService? clipboardService,
        IAccountItemHost? host)
    {
        _isAnonymised = isAnonymised;
        _clipboardService = clipboardService;
        _host = host;
        Tags = new ObservableCollection<string>();
    }

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private string _username;

    [ObservableProperty]
    private string _password;

    [ObservableProperty]
    private int _accountNumber;

    public string DisplayOrUsername
    {
        get
        {
            if (_isAnonymised?.Invoke() == true)
                return $"Account {AccountNumber}";

            return string.IsNullOrWhiteSpace(DisplayName) ? Username : DisplayName;
        }
    }

    public ObservableCollection<string> Tags { get; }

    [ObservableProperty]
    private bool _isExpanded;

    private bool _useCheck;

    public bool UseCheck
    {
        get => _useCheck;
        set
        {
            if (SetProperty(ref _useCheck, value))
            {
                if (_host is not null)
                    _host.OnAccountSelectionChanged();
                else
                    WeakReferenceMessenger.Default.Send<AccountSelectedMessage>(new(_useCheck));
            }
        }
    }

    [RelayCommand]
    private void Edit()
    {
        if (_host is not null)
            _host.EditAccount(this);
        else
            WeakReferenceMessenger.Default.Send<EditAccountMessage>(new(this));
    }

    [RelayCommand]
    private void Remove()
    {
        if (_host is not null)
            _host.RemoveAccount(this);
        else
            WeakReferenceMessenger.Default.Send<RemoveAccountMessage>(new(this));
    }

    [RelayCommand]
    private void AddTags()
    {
        if (_host is not null)
            _host.EditAccountTags(this);
        else
            WeakReferenceMessenger.Default.Send<AddTagsMessage>(new(this));
    }

    [RelayCommand]
    private void Start()
    {
        if (_host is not null)
            _host.StartAccount(this, false);
        else
            WeakReferenceMessenger.Default.Send<StartAccountMessage>(new(this, false));
    }

    [RelayCommand]
    private void StartWithScript()
    {
        if (_host is not null)
            _host.StartAccount(this, true);
        else
            WeakReferenceMessenger.Default.Send<StartAccountMessage>(new(this, true));
    }

    [RelayCommand]
    private void ToggleSelection()
    {
        UseCheck = !UseCheck;
    }

    [RelayCommand]
    private void AddToGroup()
    {
        if (_host is not null)
            _host.AddAccountToGroup(this);
        else
            WeakReferenceMessenger.Default.Send<AddAccountToGroupMessage>(new(this));
    }

    partial void OnDisplayNameChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayOrUsername));
    }

    partial void OnUsernameChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayOrUsername));
    }

    partial void OnAccountNumberChanged(int value)
    {
        OnPropertyChanged(nameof(DisplayOrUsername));
    }

    public void RefreshDisplayName()
    {
        OnPropertyChanged(nameof(DisplayOrUsername));
    }

    [RelayCommand]
    private void CopyUsername()
    {
        if (!string.IsNullOrEmpty(Username))
            _clipboardService?.SetText(Username);
    }
}
