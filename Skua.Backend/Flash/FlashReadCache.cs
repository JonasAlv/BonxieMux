using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace Skua.Backend.Flash;

internal readonly record struct FlashReadCacheKey(string Function, string Arg0, string Arg1);

/// <summary>
/// Epoch-invalidated, two-tier TTL cache for pure Flash read queries.
/// </summary>
internal sealed class FlashReadCache
{
    private static readonly long ShortReadCacheTtlTicks = (long)(Stopwatch.Frequency * 0.025);
    private static readonly long StaticReadCacheTtlTicks = (long)(Stopwatch.Frequency * 0.250);

    private static readonly HashSet<string> ShortReadCacheFunctions = new(StringComparer.Ordinal)
    {
        "isNull",
        "isTrue",
        "isLoggedIn",
        "getGameObject",
        "getGameObjectKey",
        "getTargetMonster",
        "availableMonsters",
        "getMonsters",
        "getSubjectAuras",
        "GetAuraSnapshots",
        "GetAuraRuleStacks",
        "HasAnyActiveAura",
        "getAvatar",
        "hasInventoryCategories",
        "inventoryBagUsedSlots",
        "inventoryMiscSlots",
        "inventoryMiscUsedSlots"
    };

    private static readonly HashSet<string> StaticReadCacheFunctions = new(StringComparer.Ordinal)
    {
        "getGameObjectS",
        "gender"
    };

    private static readonly string[] VolatileReadPathMarkers =
    [
        "mcConnDetail",
        "mcLogin",
        "ui.mcPopup",
        "world.mapLoadInProgress",
        "artLoaded",
        "isKicked"
    ];

    private readonly record struct CachedReadValue(long Epoch, long ExpiresTimestamp, string? RawResult);

    private readonly ConcurrentDictionary<FlashReadCacheKey, CachedReadValue> _entries = new();
    private long _epoch;

    public long CurrentEpoch => Volatile.Read(ref _epoch);

    public void Invalidate() => Interlocked.Increment(ref _epoch);

    public void Clear()
    {
        Invalidate();
        _entries.Clear();
    }

    public static bool TryGetKey(string function, object[] args, out FlashReadCacheKey key, out long ttlTicks)
    {
        ttlTicks = 0;
        if (StaticReadCacheFunctions.Contains(function))
            ttlTicks = StaticReadCacheTtlTicks;
        else if (ShortReadCacheFunctions.Contains(function))
            ttlTicks = ShortReadCacheTtlTicks;
        else
        {
            key = default;
            return false;
        }

        if (args.Length > 2)
        {
            key = default;
            return false;
        }

        string arg0 = string.Empty;
        string arg1 = string.Empty;
        if (args.Length >= 1)
        {
            if (!TryFormatCacheArg(args[0], out arg0))
            {
                key = default;
                return false;
            }
            for (int i = 0; i < VolatileReadPathMarkers.Length; i++)
            {
                if (arg0.Contains(VolatileReadPathMarkers[i], StringComparison.Ordinal))
                {
                    key = default;
                    return false;
                }
            }
        }
        if (args.Length == 2 && !TryFormatCacheArg(args[1], out arg1))
        {
            key = default;
            return false;
        }

        key = new FlashReadCacheKey(function, arg0, arg1);
        return true;
    }

    public bool TryGet(FlashReadCacheKey key, long nowTimestamp, out string? rawResult)
    {
        long curEpoch = Volatile.Read(ref _epoch);
        if (_entries.TryGetValue(key, out CachedReadValue cached) &&
            cached.Epoch == curEpoch &&
            nowTimestamp < cached.ExpiresTimestamp)
        {
            rawResult = cached.RawResult;
            return true;
        }

        rawResult = null;
        return false;
    }

    public void StoreIfEpochMatches(FlashReadCacheKey key, long callEpoch, long ttlTicks, string? rawResult)
    {
        if (Volatile.Read(ref _epoch) != callEpoch)
            return;

        if (_entries.Count > 256)
            _entries.Clear();

        _entries[key] = new CachedReadValue(callEpoch, Stopwatch.GetTimestamp() + ttlTicks, rawResult);
    }

    private static bool TryFormatCacheArg(object? arg, out string formatted)
    {
        switch (arg)
        {
            case string s:
                formatted = s;
                return true;
            case int i:
                formatted = i.ToString(CultureInfo.InvariantCulture);
                return true;
            case bool b:
                formatted = b ? "1" : "0";
                return true;
            default:
                formatted = string.Empty;
                return false;
        }
    }
}
