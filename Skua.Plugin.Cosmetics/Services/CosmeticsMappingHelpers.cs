using Skua.Plugin.Cosmetics.Models;
using System;
using System.Collections.Generic;

namespace Skua.Plugin.Cosmetics.Services;

/// <summary>
/// Pure helper functions for gender-specific SWF path rewriting and slot enumeration.
/// </summary>
internal static class CosmeticsMappingHelpers
{
    public static (string File, string Link) RewriteGenderPaths(string file, string link, char targetGender)
    {
        if (targetGender == 'M')
        {
            file = file.Replace("/F/", "/M/").Replace("/f/", "/m/");
            if (link.StartsWith("f", StringComparison.OrdinalIgnoreCase))
                link = "m" + link[1..];
            return (file, link);
        }

        file = file.Replace("/M/", "/F/").Replace("/m/", "/f/");
        if (link.StartsWith("m", StringComparison.OrdinalIgnoreCase) && !link.StartsWith("mc", StringComparison.OrdinalIgnoreCase))
            link = "f" + link[1..];
        return (file, link);
    }

    public static IEnumerable<CosmeticItem> EnumerateNonNullSlots(CosmeticSet set)
    {
        if (set.Armor != null) yield return set.Armor;
        if (set.Helm != null) yield return set.Helm;
        if (set.Cape != null) yield return set.Cape;
        if (set.Weapon != null) yield return set.Weapon;
        if (set.Pet != null) yield return set.Pet;
        if (set.Misc != null) yield return set.Misc;
    }
}
