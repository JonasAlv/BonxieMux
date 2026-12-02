using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Messaging;
using System;
using System.Collections.ObjectModel;

namespace Skua.Manager.Avalonia.ViewModels;

public partial class AccountItemViewModel : ObservableObject, IAccountItemViewModel
{
    private readonly Func<bool>? _isAnonymised;
    private readonly IClipboardService? _clipboardService;

    public AccountItemViewModel(Func<bool>? isAnonymised = null, IClipboardService? clipboardService = null)
    {
        _isAnonymised = isAnonymised;
        _clipboardService = clipboardService;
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
                WeakReferenceMessenger.Default.Send<AccountSelectedMessage>(new(_useCheck));
        }
    }

    [RelayCommand]
    private void Edit()
    {
        WeakReferenceMessenger.Default.Send<EditAccountMessage>(new(this));
    }

    [RelayCommand]
    private void Remove()
    {
        WeakReferenceMessenger.Default.Send<RemoveAccountMessage>(new(this));
    }

    [RelayCommand]
    private void AddTags()
    {
        WeakReferenceMessenger.Default.Send<AddTagsMessage>(new(this));
    }

    [RelayCommand]
    private void Start()
    {
        WeakReferenceMessenger.Default.Send<StartAccountMessage>(new(this, false));
    }

    [RelayCommand]
    private void StartWithScript()
    {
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
