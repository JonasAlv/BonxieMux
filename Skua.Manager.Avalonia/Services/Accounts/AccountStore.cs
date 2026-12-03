using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Accounts;

/// <summary>
/// Deep repository owning account &amp; group persistence in <see cref="ISettingsService"/>,
/// credential decryption, tag parsing, and debounced <c>Skua.settings.json</c> file watching
/// with self-save suppression.
/// </summary>
public sealed class AccountStore : IAccountStore
{
    private readonly ISettingsService _settingsService;
    private readonly string _settingsDir;
    private readonly object _debounceLock = new();
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _debounceCts;
    private int _internalSaveCounter;
    private bool _disposed;

    public event Action? ExternalSettingsChanged;

    public bool AnonymiseAccounts => _settingsService.Get("AnonymiseAccounts", false);

    public AccountStore(ISettingsService settingsService, string? settingsDir = null)
    {
        _settingsService = settingsService;
        _settingsDir = string.IsNullOrEmpty(settingsDir) ? ClientFileSources.SkuaDIR : settingsDir;
        SetupWatcher();
    }

    public static List<string> ParseTags(string? rawTags)
    {
        if (string.IsNullOrWhiteSpace(rawTags))
            return new List<string>();

        return rawTags.Split(',')
            .Select(t => t.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void ReloadSettings() => _settingsService.ReloadSettings();

    public void RunInternalSettingsChange(Action action)
    {
        Interlocked.Increment(ref _internalSaveCounter);
        try
        {
            action();
        }
        finally
        {
            Task.Delay(600).ContinueWith(_ => Interlocked.Decrement(ref _internalSaveCounter), TaskScheduler.Default);
        }
    }

    public IReadOnlyList<AccountRecord> LoadAccounts()
    {
        Dictionary<string, AccountData>? accs = _settingsService.Get<Dictionary<string, AccountData>>("ManagedAccounts");
        if (accs is null || accs.Count == 0)
            return Array.Empty<AccountRecord>();

        List<AccountRecord> result = new(accs.Count);
        foreach (KeyValuePair<string, AccountData> kvp in accs)
        {
            string password = kvp.Value.Password ?? string.Empty;
            if (CryptoUtils.IsEncrypted(password) && !CryptoUtils.TryDecrypt(password, out password))
                System.Diagnostics.Trace.WriteLine($"[AccountStore] Failed to decrypt password for '{kvp.Key}'.");

            result.Add(new AccountRecord(
                kvp.Key,
                password,
                kvp.Value.DisplayName ?? string.Empty,
                kvp.Value.UseCheck,
                kvp.Value.Tags?.ToList() ?? new List<string>()));
        }

        return result;
    }

    public void SaveAccounts(IEnumerable<AccountRecord> accounts)
    {
        RunInternalSettingsChange(() => SaveAccountsCore(accounts));
    }

    public IReadOnlyList<AccountGroupRecord> LoadGroups()
    {
        try
        {
            List<GroupData>? groupsData = _settingsService.Get<List<GroupData>>("AccountGroups");
            if (groupsData is null || groupsData.Count == 0)
                return Array.Empty<AccountGroupRecord>();

            List<AccountGroupRecord> result = new(groupsData.Count);
            foreach (GroupData groupData in groupsData)
            {
                if (string.IsNullOrWhiteSpace(groupData.Name))
                    continue;

                List<string> members = (groupData.Accounts ?? new List<string>())
                    .Where(u => !string.IsNullOrWhiteSpace(u))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                result.Add(new AccountGroupRecord(groupData.Name, members));
            }

            return result;
        }
        catch
        {
            return Array.Empty<AccountGroupRecord>();
        }
    }

    public void SaveGroups(IEnumerable<AccountGroupRecord> groups, IEnumerable<AccountRecord>? accounts = null)
    {
        RunInternalSettingsChange(() =>
        {
            List<GroupData> groupsData = groups.Select(g => new GroupData
            {
                Name = g.Name,
                Accounts = g.AccountUsernames.ToList()
            }).ToList();

            _settingsService.Set("AccountGroups", groupsData);
            if (accounts is not null)
                SaveAccountsCore(accounts);
        });
    }

    public AccountRecord? FindAccount(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return null;

        return LoadAccounts().FirstOrDefault(a => a.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<AccountRecord> GetGroupAccounts(string groupName)
    {
        if (string.IsNullOrWhiteSpace(groupName))
            return Array.Empty<AccountRecord>();

        AccountGroupRecord? group = LoadGroups()
            .FirstOrDefault(g => g.Name.Equals(groupName, StringComparison.OrdinalIgnoreCase));
        if (group is null || group.AccountUsernames.Count == 0)
            return Array.Empty<AccountRecord>();

        Dictionary<string, AccountRecord> byUser = LoadAccounts()
            .ToDictionary(a => a.Username, StringComparer.OrdinalIgnoreCase);

        List<AccountRecord> resolved = new(group.AccountUsernames.Count);
        foreach (string username in group.AccountUsernames)
        {
            if (byUser.TryGetValue(username, out AccountRecord? acc))
                resolved.Add(acc);
        }

        return resolved;
    }

    private void SaveAccountsCore(IEnumerable<AccountRecord> accounts)
    {
        Dictionary<string, AccountData> accs = new(StringComparer.OrdinalIgnoreCase);
        foreach (AccountRecord account in accounts)
        {
            accs[account.Username] = new AccountData
            {
                DisplayName = account.DisplayName,
                Password = account.Password,
                Tags = account.Tags.ToList(),
                UseCheck = account.UseCheck
            };
        }

        _settingsService.Set("ManagedAccounts", accs);
    }

    private void SetupWatcher()
    {
        try
        {
            if (!Directory.Exists(_settingsDir))
                return;

            _watcher = new FileSystemWatcher(_settingsDir)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                EnableRaisingEvents = true
            };

            void OnFileChanged(string? fileName)
            {
                if (string.IsNullOrEmpty(fileName) ||
                    !fileName.Equals("Skua.settings.json", StringComparison.OrdinalIgnoreCase) ||
                    Volatile.Read(ref _internalSaveCounter) > 0)
                    return;

                ScheduleExternalReload();
            }

            _watcher.Changed += (_, e) => OnFileChanged(e.Name);
            _watcher.Created += (_, e) => OnFileChanged(e.Name);
            _watcher.Renamed += (_, e) => OnFileChanged(e.Name);
        }
        catch { }
    }

    private void ScheduleExternalReload()
    {
        lock (_debounceLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            CancellationToken token = _debounceCts.Token;

            Task.Delay(250, token).ContinueWith(t =>
            {
                if (t.IsCanceled || Volatile.Read(ref _internalSaveCounter) > 0)
                    return;

                ExternalSettingsChanged?.Invoke();
            }, TaskScheduler.Default);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _watcher?.Dispose();
        lock (_debounceLock)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
        }
    }
}
