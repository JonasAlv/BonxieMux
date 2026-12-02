using Skua.Core.Interfaces;
using Skua.Core.Models;

namespace Skua.Core.Scripts;

public class ScriptAccounts : IScriptAccounts
{
    private readonly Lazy<IScriptPlayer> _lazyPlayer;
    private readonly ISettingsService _settingsService;
    private readonly object _accountsLock = new();
    private IScriptPlayer Player => _lazyPlayer.Value;

    public ScriptAccounts(Lazy<IScriptPlayer> player, ISettingsService settingsService)
    {
        _lazyPlayer = player;
        _settingsService = settingsService;
    }

    public List<string> GetTags()
    {
        string? username = Player.Username;
        return string.IsNullOrEmpty(username) ? new List<string>() : GetTags(username);
    }

    public List<string> GetTags(string username)
    {
        if (string.IsNullOrEmpty(username))
            return new List<string>();

        lock (_accountsLock)
        {
            Dictionary<string, AccountData>? accounts = GetAccountsDictionary();
            return accounts != null && accounts.TryGetValue(username, out AccountData? accountData)
                ? (accountData.Tags ?? new List<string>()).ToList()
                : new List<string>();
        }
    }

    public bool HasTag(string tag)
    {
        string? username = Player.Username;
        return !string.IsNullOrEmpty(username) && HasTag(username, tag);
    }

    public bool HasTag(string username, string tag)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(tag))
            return false;

        List<string> tags = GetTags(username);
        return tags.Contains(tag, StringComparer.OrdinalIgnoreCase);
    }

    public bool AddTag(string tag)
    {
        string? username = Player.Username;
        return !string.IsNullOrEmpty(username) && AddTag(username, tag);
    }

    public bool AddTag(string username, string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return false;

        return UpdateAccountTags(username, accountData =>
        {
            if (accountData.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                return false;
            accountData.Tags.Add(tag);
            return true;
        });
    }

    public bool RemoveTag(string tag)
    {
        string? username = Player.Username;
        return !string.IsNullOrEmpty(username) && RemoveTag(username, tag);
    }

    public bool RemoveTag(string username, string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return false;

        return UpdateAccountTags(username, accountData =>
        {
            string? existingTag = accountData.Tags.FirstOrDefault(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
            if (existingTag == null)
                return false;
            accountData.Tags.Remove(existingTag);
            return true;
        });
    }

    public void AddTags(params string[] tags)
    {
        string? username = Player.Username;
        if (string.IsNullOrEmpty(username))
            return;

        AddTags(username, tags);
    }

    public bool AddTags(string username, params string[] tags)
    {
        if (tags is null || tags.Length == 0)
            return false;

        return UpdateAccountTags(username, accountData =>
        {
            bool anyAdded = false;
            foreach (string tag in tags)
            {
                if (string.IsNullOrWhiteSpace(tag))
                    continue;
                if (!accountData.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                {
                    accountData.Tags.Add(tag);
                    anyAdded = true;
                }
            }
            return anyAdded;
        });
    }

    public void RemoveTags(params string[] tags)
    {
        string? username = Player.Username;
        if (string.IsNullOrEmpty(username))
            return;

        RemoveTags(username, tags);
    }

    public bool RemoveTags(string username, params string[] tags)
    {
        if (tags is null || tags.Length == 0)
            return false;

        return UpdateAccountTags(username, accountData =>
        {
            bool anyRemoved = false;
            foreach (string tag in tags)
            {
                if (string.IsNullOrWhiteSpace(tag))
                    continue;
                string? existingTag = accountData.Tags.FirstOrDefault(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));
                if (existingTag != null)
                {
                    accountData.Tags.Remove(existingTag);
                    anyRemoved = true;
                }
            }
            return anyRemoved;
        });
    }

    public void SetTags(params string[] tags)
    {
        string? username = Player.Username;
        if (string.IsNullOrEmpty(username))
            return;

        SetTags(username, tags);
    }

    public bool SetTags(string username, params string[] tags)
    {
        if (tags is null)
            return false;

        return UpdateAccountTags(username, accountData =>
        {
            accountData.Tags = tags.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
            return true;
        });
    }

    public void ClearTags()
    {
        string? username = Player.Username;
        if (string.IsNullOrEmpty(username))
            return;

        ClearTags(username);
    }

    public bool ClearTags(string username)
    {
        return UpdateAccountTags(username, accountData =>
        {
            accountData.Tags.Clear();
            return true;
        });
    }

    public List<ManagedAccount> GetAllAccounts()
    {
        lock (_accountsLock)
        {
            Dictionary<string, AccountData>? accounts = GetAccountsDictionary();
            return accounts == null
                ? new List<ManagedAccount>()
                : accounts.Select(kvp => new ManagedAccount(
                    kvp.Key,
                    kvp.Value.Password,
                    kvp.Value.DisplayName,
                    (kvp.Value.Tags ?? new List<string>()).ToList()
                )).ToList();
        }
    }

    private bool UpdateAccountTags(string username, Func<AccountData, bool> mutator)
    {
        if (string.IsNullOrEmpty(username))
            return false;

        lock (_accountsLock)
        {
            Dictionary<string, AccountData>? accounts = GetAccountsDictionary();
            if (accounts == null || !accounts.TryGetValue(username, out AccountData? accountData))
                return false;

            accountData.Tags ??= new List<string>();
            if (!mutator(accountData))
                return false;

            _settingsService.Set("ManagedAccounts", accounts);
            return true;
        }
    }

    private Dictionary<string, AccountData>? GetAccountsDictionary()
    {
        Dictionary<string, AccountData>? accounts = _settingsService.Get<Dictionary<string, AccountData>>("ManagedAccounts");
        if (accounts == null)
            return null;

        if (accounts.Comparer == StringComparer.OrdinalIgnoreCase)
            return accounts;

        Dictionary<string, AccountData> caseInsensitiveDict = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, AccountData> kvp in accounts)
        {
            caseInsensitiveDict[kvp.Key] = kvp.Value;
        }
        return caseInsensitiveDict;
    }
}
