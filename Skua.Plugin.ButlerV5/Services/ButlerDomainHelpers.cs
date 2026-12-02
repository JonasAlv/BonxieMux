using System;
using System.Collections.Generic;
using System.Linq;

namespace ButlerV5;

internal enum ServerWarningKind
{
    None,
    LockedZone,
    RoomFull,
    GotoOff
}

/// <summary>
/// Shared domain evaluators for account availability, map-room parsing, and server warning matching.
/// </summary>
internal static class ButlerDomainHelpers
{
    public static bool IsAccountUnavailable(
        SyncData account,
        string ownUsername,
        string myServer,
        IReadOnlyCollection<string> currentFollowers)
    {
        bool alreadyManual =
            account.Following.Equals(ownUsername, StringComparison.OrdinalIgnoreCase) &&
            !currentFollowers.Any(f => f.Equals(account.Username, StringComparison.OrdinalIgnoreCase));
        bool isMaster = account.Followers.Count > 0;
        bool differentServer =
            !string.IsNullOrEmpty(account.Server) && !string.IsNullOrEmpty(myServer) &&
            !account.Server.Equals(myServer, StringComparison.OrdinalIgnoreCase);
        bool followingAnother =
            !string.IsNullOrEmpty(account.Following) &&
            !account.Following.Equals(ownUsername, StringComparison.OrdinalIgnoreCase);

        return account.ScriptOn || alreadyManual || isMaster || differentServer || account.Parking || followingAnother;
    }

    public static string? GetSummonBlockReason(
        SyncData account,
        bool pluginOff,
        string? followingWho,
        bool amFollowing,
        bool followingMe,
        bool followingOther,
        bool differentServer)
    {
        if (pluginOff) return "ButlerV5 is disabled.";
        if (!string.IsNullOrEmpty(followingWho)) return $"You're following {followingWho}; stop before summoning anyone.";
        if (amFollowing) return $"You're following {account.Username}; stop first.";
        if (followingMe) return $"{account.Username} is already following you manually.";
        if (followingOther) return $"{account.Username} is already following {account.Following}.";
        if (differentServer) return $"{account.Username} is on {account.Server}; cross-server summoning is unavailable.";
        if (account.ScriptOn) return $"{account.Username} is running a script.";
        if (account.Followers.Count > 0) return $"{account.Username} has summoned butlers of their own.";
        if (account.Parking) return $"{account.Username} is parking; wait until it settles.";
        return null;
    }

    public static string? ExtractRoomNumber(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            return null;

        int dash = fullName.LastIndexOf('-');
        if (dash <= 0 || dash >= fullName.Length - 1)
            return null;

        string room = fullName[(dash + 1)..].Trim();
        return room.Length > 0 && room.All(char.IsDigit) ? room : null;
    }

    public static string FormatMapRoom(string? mapName, string? fullName)
    {
        string name = mapName?.Trim().ToLowerInvariant() ?? "";
        if (string.IsNullOrEmpty(name))
            return "";

        string? room = ExtractRoomNumber(fullName);
        return room != null ? $"{name}-{room}" : name;
    }

    public static ServerWarningKind MatchServerWarning(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return ServerWarningKind.None;

        if (text.Contains("a Locked zone.", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("is not available.", StringComparison.OrdinalIgnoreCase))
            return ServerWarningKind.LockedZone;
        if (text.Contains("is full", StringComparison.OrdinalIgnoreCase))
            return ServerWarningKind.RoomFull;
        if (text.Contains("ignoring goto", StringComparison.OrdinalIgnoreCase))
            return ServerWarningKind.GotoOff;

        return ServerWarningKind.None;
    }
}
