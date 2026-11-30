using System;
using System.Collections.Generic;

namespace Skua.Manager.Avalonia.Services.Accounts;

public sealed record AccountRecord(
    string Username,
    string Password,
    string DisplayName,
    bool UseCheck,
    IReadOnlyList<string> Tags)
{
    public string DisplayOrUsername => string.IsNullOrWhiteSpace(DisplayName) ? Username : DisplayName;
}

public sealed record AccountGroupRecord(
    string Name,
    IReadOnlyList<string> AccountUsernames);

public interface IAccountStore : IDisposable
{
    bool AnonymiseAccounts { get; }
    event Action? ExternalSettingsChanged;

    IReadOnlyList<AccountRecord> LoadAccounts();
    void SaveAccounts(IEnumerable<AccountRecord> accounts);
    IReadOnlyList<AccountGroupRecord> LoadGroups();
    void SaveGroups(IEnumerable<AccountGroupRecord> groups, IEnumerable<AccountRecord>? accounts = null);
    AccountRecord? FindAccount(string username);
    IReadOnlyList<AccountRecord> GetGroupAccounts(string groupName);
    void ReloadSettings();
    void RunInternalSettingsChange(Action action);
}
