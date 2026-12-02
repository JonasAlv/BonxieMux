using Skua.Core.Interfaces.ViewModels;
using Skua.Manager.Avalonia.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Skua.Manager.Avalonia.Services.Accounts;

public sealed record AccountValidationResult(bool IsValid, string? ErrorTitle = null, string? ErrorMessage = null);

public static class AccountCollectionCoordinator
{
    public static AccountValidationResult ValidateNewAccount(
        string? username,
        string? password)
    {
        if (string.IsNullOrWhiteSpace(username))
            return new(false, "Missing Username", "Please enter a username.");
        if (string.IsNullOrWhiteSpace(password))
            return new(false, "Missing Password", "Please enter a password.");
        return new(true);
    }

    public static AccountValidationResult ValidateUpdatedAccount(
        IAccountItemViewModel target,
        string? newUsername,
        string? password,
        IEnumerable<IAccountItemViewModel> allAccounts)
    {
        string trimmedUser = newUsername?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedUser) || string.IsNullOrWhiteSpace(password))
            return new(false, "Invalid Account", "Username and password cannot be empty.");

        if (!string.Equals(target.Username, trimmedUser, StringComparison.OrdinalIgnoreCase) &&
            allAccounts.Any(a => !ReferenceEquals(a, target) && string.Equals(a.Username, trimmedUser, StringComparison.OrdinalIgnoreCase)))
        {
            return new(false, "Duplicate Username", $"An account named '{trimmedUser}' already exists.");
        }

        return new(true);
    }

    public static Dictionary<string, int> CountTags(IEnumerable<IAccountItemViewModel> accounts)
    {
        Dictionary<string, int> tagCounts = new(StringComparer.OrdinalIgnoreCase);
        foreach (IAccountItemViewModel account in accounts)
        {
            foreach (string tag in account.Tags)
            {
                if (!string.IsNullOrWhiteSpace(tag))
                    tagCounts[tag] = tagCounts.GetValueOrDefault(tag, 0) + 1;
            }
        }
        return tagCounts;
    }

    public static List<IAccountItemViewModel> FilterAccounts(
        IEnumerable<IAccountItemViewModel> accounts,
        IReadOnlyCollection<string> selectedTags)
    {
        if (selectedTags.Count == 0)
            return accounts.ToList();

        return accounts
            .Where(a => a.Tags.Any(t => selectedTags.Contains(t)))
            .ToList();
    }
}
