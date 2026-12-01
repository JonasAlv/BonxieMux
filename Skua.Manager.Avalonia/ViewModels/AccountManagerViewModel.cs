using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Interfaces.ViewModels;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Core.Models.Servers;
using Skua.Core.Utils;
using Skua.Manager.Avalonia.Services.Accounts;
using Skua.Manager.Avalonia.Services.Processes;
using Skua.Manager.Avalonia.Services.Scripts;
using Skua.Manager.Avalonia.Services.Servers;
using Skua.Shared.Avalonia.ViewModels;
using Skua.Shared.Avalonia.ViewModels.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Avalonia.Threading;

namespace Skua.Manager.Avalonia.ViewModels;

public sealed partial class AccountManagerViewModel : BotControlViewModelBase
{
    public AccountManagerViewModel(
        ISettingsService settingsService,
        IDialogService dialogService,
        IFileDialogService fileService,
        IAccountStore accountStore,
        IServerCatalogService serverCatalog,
        IScriptConfigLauncher scriptConfigLauncher,
        IClientProcessService clientProcessService)
        : base("Accounts")
    {
        IMessengerExtensions.Register<AccountManagerViewModel, RemoveAccountMessage>(Messenger, this, (r, m) => r._RemoveAccount(m.Account));
        IMessengerExtensions.Register<AccountManagerViewModel, AccountSelectedMessage>(Messenger, this, AccountSelected);
        IMessengerExtensions.Register<AccountManagerViewModel, StartAccountMessage>(Messenger, this, (r, m) => r._StartAccount(m.Account, m.WithScript));
        IMessengerExtensions.Register<AccountManagerViewModel, RemoveGroupMessage>(Messenger, this, (r, m) => r._RemoveGroup(m.Group));
        IMessengerExtensions.Register<AccountManagerViewModel, RenameGroupMessage>(Messenger, this, (r, m) => r._RenameGroup(m.Group));
        IMessengerExtensions.Register<AccountManagerViewModel, RemoveAccountFromGroupMessage>(Messenger, this, (r, m) => r._RemoveAccountFromGroup(m.Group, m.Account));
        IMessengerExtensions.Register<AccountManagerViewModel, ReplaceAccountInGroupMessage>(Messenger, this, (r, m) => r._ReplaceAccountInGroup(m.Group, m.CurrentAccount, m.ReplacementAccount));
        IMessengerExtensions.Register<AccountManagerViewModel, RefreshAccountDisplayNamesMessage>(Messenger, this, (r, _) => r.RefreshAccountDisplayNames());
        IMessengerExtensions.Register<AccountManagerViewModel, StartGroupMessage>(Messenger, this, (r, m) => r._StartGroup(m.Group, m.WithScript, m.NewWindow));
        IMessengerExtensions.Register<AccountManagerViewModel, EditAccountMessage>(Messenger, this, (r, m) => r.EditAccountPrompt(m.Account));
        IMessengerExtensions.Register<AccountManagerViewModel, AddAccountToGroupMessage>(Messenger, this, (r, m) => r.AddAccountToGroupPrompt(m.Account));
        IMessengerExtensions.Register<AccountManagerViewModel, AddTagsMessage>(Messenger, this, (r, m) => r.EditAccountTagsPrompt(m.Account));
        StrongReferenceMessenger.Default.Register<AccountManagerViewModel, LoadScriptMessage, int>(this,
            (int)MessageChannels.ScriptStatus, (r, m) => r.HandleLoadScript(m));

        _settingsService = settingsService;
        _dialogService = dialogService;
        _fileService = fileService;
        _accountStore = accountStore;
        _serverCatalog = serverCatalog;
        _scriptConfigLauncher = scriptConfigLauncher;
        _clientProcessService = clientProcessService;

        ServerList = new();
        _ = LoadServersAsync();
        Accounts = new();
        _GetSavedAccounts();
        _GetSavedGroups();
        RefreshTagFilters();
        _scriptPath = _settingsService.Get("AutoStartScriptPath", string.Empty);
        _startWithScript = _settingsService.Get("AutoStartScript", false);
        _showTags = _settingsService.Get("ShowAccountTags", true);
        _showGridView = _settingsService.Get("ShowGridView", false);
        _startInGridView = _settingsService.Get("StartInGridView", false);
        _launchDelaySeconds = Math.Clamp(_settingsService.Get("LaunchDelaySeconds", 1), 0, 60);
        _accountStore.ExternalSettingsChanged += ScheduleReload;
    }

    private readonly ISettingsService _settingsService;
    private readonly IDialogService _dialogService;
    private readonly IFileDialogService _fileService;
    private readonly IAccountStore _accountStore;
    private readonly IServerCatalogService _serverCatalog;
    private readonly IScriptConfigLauncher _scriptConfigLauncher;
    private readonly IClientProcessService _clientProcessService;

    public RangedObservableCollection<IAccountItemViewModel> Accounts { get; }
    public RangedObservableCollection<IAccountItemViewModel> FilteredAccounts { get; } = new();
    public RangedObservableCollection<IGroupItemViewModel> Groups { get; } = new();

    [ObservableProperty]
    private int _selectedAccountQuant;

    [ObservableProperty]
    private string _usernameInput;

    [ObservableProperty]
    private string _displayNameInput;

    public string PasswordInput { private get; set; }

    [ObservableProperty]
    private bool _showTags = true;

    partial void OnShowTagsChanged(bool value)
    {
        PerformInternalSettingsChange(() => _settingsService.Set("ShowAccountTags", value));
    }

    [ObservableProperty]
    private bool _showGridView;

    partial void OnShowGridViewChanged(bool value)
    {
        PerformInternalSettingsChange(() => _settingsService.Set("ShowGridView", value));
    }

    [ObservableProperty]
    private bool _startInGridView;

    partial void OnStartInGridViewChanged(bool value) => PerformInternalSettingsChange(() => _settingsService.Set("StartInGridView", value));

    [ObservableProperty]
    private int _launchDelaySeconds = 1;

    partial void OnLaunchDelaySecondsChanged(int value)
    {
        int clamped = Math.Clamp(value, 0, 60);
        if (clamped != value) { LaunchDelaySeconds = clamped; return; }
        PerformInternalSettingsChange(() => _settingsService.Set("LaunchDelaySeconds", value));
    }

    private CancellationTokenSource? _launchCancellation;

    [RelayCommand]
    private void CancelLaunch() => _launchCancellation?.Cancel();

    [ObservableProperty]
    private int _columns = 3;

    public IReadOnlyList<int> ColumnOptions { get; } = [2, 3, 4, 5, 6];

    partial void OnColumnsChanged(int value)
    {
        if (value < 2)
            Columns = 2;
        else if (value > 6)
            Columns = 6;
    }

    [ObservableProperty]
    private bool _isFilterPopupOpen;

    private string _tagFilter = string.Empty;
    public string TagFilter
    {
        get => _tagFilter;
        set
        {
            if (SetProperty(ref _tagFilter, value))
                ApplyTagFilter();
        }
    }

    private string _tagSearchText = string.Empty;
    public string TagSearchText
    {
        get => _tagSearchText;
        set
        {
            if (SetProperty(ref _tagSearchText, value))
                _UpdateFilteredTags();
        }
    }

    public ObservableCollection<TagFilterItem> AllTags { get; } = new();
    public ObservableCollection<TagFilterItem> FilteredTags { get; } = new();
    private HashSet<string> _selectedTagFilters = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScriptPath))]
    private string _scriptPath = string.Empty;

    public bool HasScriptPath => !string.IsNullOrWhiteSpace(ScriptPath);

    partial void OnScriptPathChanged(string value)
    {
        if (!string.IsNullOrEmpty(value))
            PerformInternalSettingsChange(() => _settingsService.Set("AutoStartScriptPath", value));
    }

    [ObservableProperty]
    private bool _startWithScript;

    partial void OnStartWithScriptChanged(bool value)
    {
        PerformInternalSettingsChange(() => _settingsService.Set("AutoStartScript", value));
    }

    [ObservableProperty]
    private Server _selectedServer;

    partial void OnSelectedServerChanged(Server value)
    {
        if (value != null)
            PerformInternalSettingsChange(() => _settingsService.Set("LastServer", value.Name));
    }

    private List<Server> _cachedServers = new();

    [ObservableProperty]
    private RangedObservableCollection<Server> _serverList;

    [RelayCommand]
    public void AddAccount()
    {
        if (string.IsNullOrWhiteSpace(UsernameInput) || string.IsNullOrWhiteSpace(PasswordInput))
        {
            _dialogService.ShowMessageBox("Username or password must not be empty", "Missing Input");
            return;
        }

        string username = UsernameInput.Trim();
        string password = PasswordInput;
        string displayName = string.IsNullOrWhiteSpace(DisplayNameInput) ? username : DisplayNameInput.Trim();

        IAccountItemViewModel? existingAccount = Accounts.FirstOrDefault(a => a.Username.Equals(username, StringComparison.OrdinalIgnoreCase));

        if (existingAccount != null)
        {
            existingAccount.Password = password;
            existingAccount.DisplayName = displayName;
        }
        else
        {
            AccountItemViewModel newAccount = new(() => _accountStore.AnonymiseAccounts)
            {
                Username = username,
                Password = password,
                DisplayName = displayName
            };
            Accounts.Add(newAccount);
            ReindexAccounts();
        }

        ApplyTagFilter();

        UsernameInput = string.Empty;
        DisplayNameInput = string.Empty;
        StrongReferenceMessenger.Default.Send<ClearPasswordBoxMessage>();

        _SaveAccounts();
    }


    [RelayCommand]
    public async Task RemoveAccounts()
    {
        List<IAccountItemViewModel> toRemove = Accounts.Where(acc => acc.UseCheck).ToList();
        if (toRemove.Count == 0)
        {
            _dialogService.ShowMessageBox("No accounts selected to remove.", "Remove Accounts");
            return;
        }

        string message = toRemove.Count == 1
            ? $"Are you sure you want to remove account '{toRemove[0].Username}'?"
            : $"Are you sure you want to remove all {toRemove.Count} selected accounts?";

        if (_dialogService.ShowMessageBox(message, "Confirm Account Removal", true) != true)
            return;

        foreach (IAccountItemViewModel acc in toRemove)
            _RemoveAccountInternal(acc);

        _SaveAccounts();
        _SaveGroups();
    }

    [RelayCommand]
    private void DeselectAll()
    {
        foreach (IAccountItemViewModel account in Accounts)
        {
            account.UseCheck = false;
        }
        SelectedAccountQuant = 0;
    }

    [RelayCommand]
    private void MoveSelectedUp()
    {
        if (SelectedAccountQuant != 1)
            return;

        IAccountItemViewModel? selectedAccount = Accounts.FirstOrDefault(account => account.UseCheck);
        if (selectedAccount is null)
            return;

        int index = Accounts.IndexOf(selectedAccount);
        if (index <= 0)
            return;

        Accounts.Move(index, index - 1);
        _SaveAccounts();
        ApplyTagFilter();
    }

    [RelayCommand]
    private void MoveSelectedDown()
    {
        if (SelectedAccountQuant != 1)
            return;

        IAccountItemViewModel? selectedAccount = Accounts.FirstOrDefault(account => account.UseCheck);
        if (selectedAccount is null)
            return;

        int index = Accounts.IndexOf(selectedAccount);
        if (index < 0 || index >= Accounts.Count - 1)
            return;

        Accounts.Move(index, index + 1);
        _SaveAccounts();
        ApplyTagFilter();
    }

    [RelayCommand]
    private void SelectAll()
    {
        foreach (IAccountItemViewModel account in Accounts)
        {
            account.UseCheck = false;
        }

        foreach (IAccountItemViewModel account in FilteredAccounts)
        {
            account.UseCheck = true;
        }
        SelectedAccountQuant = Accounts.Count(a => a.UseCheck);
    }

    private void _RemoveAccount(IAccountItemViewModel account)
    {
        string message = $"Are you sure you want to remove account '{account.Username}'?";
        if (_dialogService.ShowMessageBox(message, "Confirm Account Removal", true) != true)
            return;

        _RemoveAccountInternal(account);
        _SaveAccounts();
        _SaveGroups();
    }

    private void _RemoveAccountInternal(IAccountItemViewModel account)
    {
        if (account.UseCheck)
            SelectedAccountQuant--;

        foreach (IGroupItemViewModel group in Groups.ToList())
            group.Accounts.Remove(account);

        Accounts.Remove(account);
        FilteredAccounts.Remove(account);
        ReindexAccounts();
    }

    private void AccountSelected(AccountManagerViewModel recipient, AccountSelectedMessage message)
    {
        if (message.Add)
            recipient.SelectedAccountQuant++;
        else
            recipient.SelectedAccountQuant--;
    }


    public void RefreshTagFilters()
    {
        HashSet<string> previouslySelected = new(_selectedTagFilters, StringComparer.OrdinalIgnoreCase);

        AllTags.Clear();
        Dictionary<string, int> tagCounts = new(StringComparer.OrdinalIgnoreCase);

        foreach (IAccountItemViewModel account in Accounts)
        {
            foreach (string tag in account.Tags)
            {
                if (tagCounts.ContainsKey(tag))
                    tagCounts[tag]++;
                else
                    tagCounts[tag] = 1;
            }
        }

        foreach (KeyValuePair<string, int> kvp in tagCounts.OrderBy(x => x.Key))
        {
            TagFilterItem tagItem = new(kvp.Key, kvp.Value);

            if (previouslySelected.Contains(kvp.Key))
            {
                tagItem.IsSelected = true;
            }

            tagItem.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(TagFilterItem.IsSelected))
                {
                    _OnTagFilterSelectionChanged();
                }
            };
            AllTags.Add(tagItem);
        }

        _selectedTagFilters.RemoveWhere(tag => !tagCounts.ContainsKey(tag));

        _UpdateFilteredTags();
    }

    [RelayCommand]
    private void ClearTagFilters()
    {
        foreach (TagFilterItem tag in AllTags)
        {
            tag.IsSelected = false;
        }
        TagSearchText = string.Empty;
    }

    public void ApplyTagFilter()
    {
        List<IAccountItemViewModel> target = _selectedTagFilters.Count == 0
            ? Accounts.ToList()
            : Accounts.Where(a => a.Tags.Any(t => _selectedTagFilters.Contains(t))).ToList();

        if (FilteredAccounts.SequenceEqual(target))
            return;

        for (int i = FilteredAccounts.Count - 1; i >= 0; i--)
        {
            if (!target.Contains(FilteredAccounts[i]))
                FilteredAccounts.RemoveAt(i);
        }

        for (int i = 0; i < target.Count; i++)
        {
            if (i < FilteredAccounts.Count && ReferenceEquals(FilteredAccounts[i], target[i]))
                continue;

            int current = FilteredAccounts.IndexOf(target[i]);
            if (current >= 0)
                FilteredAccounts.Move(current, i);
            else
                FilteredAccounts.Insert(i, target[i]);
        }
    }

    private void _UpdateFilteredTags()
    {
        FilteredTags.Clear();

        IEnumerable<TagFilterItem> filtered = string.IsNullOrWhiteSpace(TagSearchText)
            ? AllTags
            : AllTags.Where(t => t.Name.Contains(TagSearchText, StringComparison.OrdinalIgnoreCase));

        foreach (TagFilterItem tag in filtered)
        {
            FilteredTags.Add(tag);
        }
    }

    private void _OnTagFilterSelectionChanged()
    {
        _selectedTagFilters.Clear();
        foreach (TagFilterItem tag in AllTags.Where(t => t.IsSelected))
        {
            _selectedTagFilters.Add(tag.Name);
        }
        ApplyTagFilter();
    }

    public void SaveAccounts() => _SaveAccounts();

    [RelayCommand]
    private void AddGroupPrompt()
    {
        Skua.Shared.Avalonia.ViewModels.Dialogs.InputDialogViewModel inputDialog = new("Create Group", "Enter group name", "Group Name", false);
        if (_dialogService.ShowDialog(inputDialog, "Create Group") == true && !string.IsNullOrWhiteSpace(inputDialog.DialogTextInput))
            AddGroup(inputDialog.DialogTextInput.Trim());
    }

    [RelayCommand]
    private void AddSelectedToGroupPrompt()
    {
        List<IAccountItemViewModel> selected = Accounts.Where(a => a.UseCheck).ToList();
        if (selected.Count == 0)
        {
            _dialogService.ShowMessageBox("No accounts selected", "Add to Group");
            return;
        }

        SelectGroupDialogViewModel dialogVm = new(Groups);
        if (_dialogService.ShowDialog(dialogVm, "Add to Group") == true && dialogVm.SelectedGroup != null)
        {
            foreach (IAccountItemViewModel account in selected)
                AddAccountToGroup(account, dialogVm.SelectedGroup);
        }
    }

    [RelayCommand]
    private void AddTagsToSelectedPrompt()
    {
        if (!Accounts.Any(a => a.UseCheck))
        {
            _dialogService.ShowMessageBox("No accounts selected", "Add Tags");
            return;
        }

        Skua.Shared.Avalonia.ViewModels.Dialogs.InputDialogViewModel inputDialog = new("Add Tags to Selected", "Enter tags (comma-separated)", "Tags", false);
        if (_dialogService.ShowDialog(inputDialog, "Add Tags") == true)
            AddTagsToSelected(inputDialog.DialogTextInput);
    }

    public void EditAccountPrompt(IAccountItemViewModel account)
    {
        AccountEditorViewModel editorVm = new(account);
        if (_dialogService.ShowDialog(editorVm, $"Edit Account - {account.Username}") == true)
            TryUpdateAccount(account, editorVm.Username, editorVm.DisplayName, editorVm.Password, editorVm.ParsedTags);
    }

    public void EditAccountTagsPrompt(IAccountItemViewModel account)
    {
        Skua.Shared.Avalonia.ViewModels.Dialogs.InputDialogViewModel inputDialog = new("Edit Tags", "Enter tags (comma-separated)", "Tags", false)
        {
            DialogTextInput = string.Join(", ", account.Tags)
        };
        if (_dialogService.ShowDialog(inputDialog, "Edit Tags") == true)
            ReplaceAccountTags(account, inputDialog.DialogTextInput);
    }

    public void AddAccountToGroupPrompt(IAccountItemViewModel account)
    {
        if (Accounts.Any(selectedAccount => selectedAccount.UseCheck))
        {
            AddSelectedToGroupPrompt();
            return;
        }

        SelectGroupDialogViewModel dialogVm = new(Groups);
        if (_dialogService.ShowDialog(dialogVm, "Add to Group") == true && dialogVm.SelectedGroup != null)
            AddAccountToGroup(account, dialogVm.SelectedGroup);
    }

    public void ReplaceAccountInGroupPrompt(IGroupItemViewModel group, IAccountItemViewModel account)
    {
        List<IAccountItemViewModel> available = Accounts
            .Where(a => !ReferenceEquals(a, account))
            .Where(a => !group.Accounts.Any(ga => string.Equals(ga.Username, a.Username, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (available.Count == 0)
        {
            _dialogService.ShowMessageBox("No available accounts to replace with.", "Replace Account");
            return;
        }

        SelectAccountDialogViewModel dialogVm = new(available)
        {
            SelectedAccount = available[0]
        };
        if (_dialogService.ShowDialog(dialogVm, "Replace Account") == true && dialogVm.SelectedAccount is not null)
            _ReplaceAccountInGroup(group, account, dialogVm.SelectedAccount);
    }

    public bool TryUpdateAccount(IAccountItemViewModel account, string newUsername, string displayName, string password, IEnumerable<string> tags)
    {
        string trimmedUser = newUsername.Trim();
        if (string.IsNullOrWhiteSpace(trimmedUser) || string.IsNullOrWhiteSpace(password))
        {
            _dialogService.ShowMessageBox("Username and password must not be empty.", "Invalid Input");
            return false;
        }

        if (!string.Equals(account.Username, trimmedUser, StringComparison.OrdinalIgnoreCase) &&
            Accounts.Any(a => !ReferenceEquals(a, account) && string.Equals(a.Username, trimmedUser, StringComparison.OrdinalIgnoreCase)))
        {
            _dialogService.ShowMessageBox($"An account with username '{trimmedUser}' already exists.", "Duplicate Username");
            return false;
        }

        account.Username = trimmedUser;
        account.DisplayName = string.IsNullOrWhiteSpace(displayName) ? string.Empty : displayName.Trim();
        account.Password = password;

        account.Tags.Clear();
        foreach (string tag in tags)
            account.Tags.Add(tag);

        account.RefreshDisplayName();
        SaveAccounts();
        RefreshTagFilters();
        ApplyTagFilter();
        return true;
    }

    public void ReplaceAccountTags(IAccountItemViewModel account, string rawTags)
    {
        List<string> tags = AccountStore.ParseTags(rawTags);
        account.Tags.Clear();
        foreach (string tag in tags)
            account.Tags.Add(tag);

        SaveAccounts();
        RefreshTagFilters();
        ApplyTagFilter();
    }

    public void AddTagsToSelected(string rawTags)
    {
        List<string> tags = AccountStore.ParseTags(rawTags);
        foreach (IAccountItemViewModel account in Accounts.Where(a => a.UseCheck))
        {
            foreach (string tag in tags)
            {
                if (!account.Tags.Contains(tag))
                    account.Tags.Add(tag);
            }
        }

        SaveAccounts();
        RefreshTagFilters();
        ApplyTagFilter();
    }

    [RelayCommand]
    public void SaveSetup()
    {
        PerformInternalSettingsChange(() =>
        {
            _SaveAccountsInternal();
            _settingsService.Set("AutoStartScriptPath", ScriptPath);
            _settingsService.Set("AutoStartScript", StartWithScript);
        });
        _dialogService.ShowMessageBox("Manager setup and account selection successfully saved.", "Setup Saved");
    }

    private volatile bool _isLaunching = false;
    private volatile bool _pendingReload = false;

    private void PerformInternalSettingsChange(Action action)
        => _accountStore.RunInternalSettingsChange(action);

    public void ScheduleReload()
    {
        if (_isLaunching)
        {
            _pendingReload = true;
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (_isLaunching)
            {
                _pendingReload = true;
                return;
            }
            ReloadAccountsAndGroups();
        }, DispatcherPriority.Background);
    }

    [RelayCommand]
    public void ReloadAccounts()
    {
        ReloadAccountsAndGroups();
    }

    public void ReloadAccountsAndGroups()
    {
        try
        {
            _accountStore.ReloadSettings();
            _GetSavedAccounts();
            _GetSavedGroups();
            RefreshTagFilters();
            ApplyTagFilter();
        }
        catch { }
    }

    private IEnumerable<AccountRecord> BuildAccountRecords() => Accounts.Select(a => new AccountRecord(
        a.Username,
        a.Password,
        a.DisplayName ?? string.Empty,
        a.UseCheck,
        a.Tags.ToList()));

    private void _SaveAccounts() => _accountStore.SaveAccounts(BuildAccountRecords());

    private void _SaveAccountsInternal() => _accountStore.SaveAccounts(BuildAccountRecords());

    private void _GetSavedAccounts()
    {
        IReadOnlyList<AccountRecord> accs = _accountStore.LoadAccounts();
        if (accs.Count == 0 && Accounts.Count == 0)
            return;

        HashSet<string> loadedUsers = accs.Select(a => a.Username).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> currentlyChecked = Accounts.Where(a => a.UseCheck).Select(a => a.Username).ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (int i = Accounts.Count - 1; i >= 0; i--)
        {
            if (!loadedUsers.Contains(Accounts[i].Username))
                Accounts.RemoveAt(i);
        }

        foreach (AccountRecord record in accs)
        {
            IAccountItemViewModel? existing = Accounts.FirstOrDefault(a => a.Username.Equals(record.Username, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.DisplayName = record.DisplayName;
                existing.Password = record.Password;

                if (!existing.Tags.SequenceEqual(record.Tags))
                {
                    existing.Tags.Clear();
                    foreach (string tag in record.Tags)
                        existing.Tags.Add(tag);
                }
            }
            else
            {
                AccountItemViewModel accountVm = new(() => _accountStore.AnonymiseAccounts)
                {
                    Username = record.Username,
                    DisplayName = record.DisplayName,
                    Password = record.Password,
                    UseCheck = record.UseCheck || currentlyChecked.Contains(record.Username)
                };
                foreach (string tag in record.Tags)
                    accountVm.Tags.Add(tag);
                Accounts.Add(accountVm);
            }
        }

        ReindexAccounts();
        ApplyTagFilter();
        SelectedAccountQuant = Accounts.Count(a => a.UseCheck);
    }

    private async Task LoadServersAsync()
    {
        IReadOnlyList<Server> servers = await _serverCatalog.LoadServersAsync();
        if (servers.Count == 0)
            return;

        _cachedServers = servers.ToList();
        ServerList.ReplaceRange(_cachedServers);

        string lastServer = _settingsService.Get<string>("LastServer");
        Server? serverToSelect = !string.IsNullOrEmpty(lastServer)
            ? ServerList.FirstOrDefault(s => s.Name == lastServer)
            : null;
        SelectedServer = serverToSelect ?? ServerList[0];
    }

    public Task RefreshServerPingsAsync(bool force = false)
        => _isLaunching ? Task.CompletedTask : _serverCatalog.RefreshPingsAsync(force);

    [RelayCommand]
    public Task EditScriptOptions() => _scriptConfigLauncher.ConfigureScriptAsync(ScriptPath);

    [RelayCommand]
    public void ChangeScriptPath()
    {
        string initialDir = !string.IsNullOrWhiteSpace(ScriptPath) && File.Exists(ScriptPath)
            ? Path.GetDirectoryName(ScriptPath) ?? ClientFileSources.SkuaScriptsDIR
            : ClientFileSources.SkuaScriptsDIR;
        string? folderPath = _fileService.OpenFile(initialDir, "Skua Scripts (*.cs)|*.cs|All Files (*.*)|*.*");

        if (!string.IsNullOrEmpty(folderPath))
            ScriptPath = folderPath;
    }

    [RelayCommand]
    public void OpenScriptsFolder() => _scriptConfigLauncher.OpenScriptsFolder();

    [RelayCommand]
    public void OpenGetScripts() => _scriptConfigLauncher.OpenScriptRepo();

    private void HandleLoadScript(LoadScriptMessage message)
    {
        if (string.IsNullOrEmpty(message.Path))
            return;

        var armyQueue = Ioc.Default.GetService<ArmyQueueViewModel>();
        if (armyQueue != null && armyQueue.HasPendingScriptTarget)
            return;

        ScriptPath = message.Path;

        _dialogService.ShowMessageBox($"Script loaded: {Path.GetFileName(message.Path)}", "Script Loaded");
    }

    private void ReindexAccounts()
    {
        for (int i = 0; i < Accounts.Count; i++)
        {
            Accounts[i].AccountNumber = i + 1;
        }
    }

    private void RefreshAccountDisplayNames()
    {
        foreach (IAccountItemViewModel account in Accounts)
        {
            account.RefreshDisplayName();
        }
    }
}
