using System;
using System.Diagnostics;
using System.IO;

namespace Skua.Core.Scripts;

/// <summary>
/// Injects custom Class Enhance CBO profile resolution into CoreAdvanced.cs in memory
/// during script compilation so script updates never overwrite the feature.
/// </summary>
internal static class ClassEnhanceInjector
{
    private const string Marker = "// BonxieMux.ClassEnhance.v1";

    private const string LibraryAnchor =
        "        if (!ForgeEnhancementLibrary())\n            AweEnhancementLibrary();";

    private const string LibraryAnchorCrLf =
        "        if (!ForgeEnhancementLibrary())\r\n            AweEnhancementLibrary();";

    private const string LibraryReplacement =
        """
                if (!ResolveEnhanceProfile(className, out type, out wSpecial, out cSpecial, out hSpecial))
                {
                    if (!ForgeEnhancementLibrary())
                        AweEnhancementLibrary();
                }
        """;

    private const string MethodsAnchor = "        bool ForgeEnhancementLibrary()";

    private const string InjectedMethods =
        """
                bool ResolveEnhanceProfile(
                    string cls,
                    out EnhancementType? resolvedType,
                    out WeaponSpecial resolvedWeapon,
                    out CapeSpecial resolvedCape,
                    out HelmSpecial resolvedHelm)
                {
                    resolvedType = null;
                    resolvedWeapon = WeaponSpecial.None;
                    resolvedCape = CapeSpecial.None;
                    resolvedHelm = HelmSpecial.None;

                    string? profileRaw = null;
                    if (Core.CBOString($"ClassEnh[{cls}]:", out string classProfile))
                        profileRaw = classProfile;
                    else if (Core.CBOString("ClassEnh[default]:", out string defaultProfile))
                        profileRaw = defaultProfile;

                    if (string.IsNullOrWhiteSpace(profileRaw))
                        return false;

                    string[] parts = profileRaw.Split('|');
                    if (parts.Length != 5)
                        return false;

                    if (!Enum.TryParse(parts[0].Trim(), ignoreCase: true, out EnhancementType parsedBase))
                        return false;

                    resolvedType = parsedBase;

                    if (Enum.TryParse(parts[1].Trim(), ignoreCase: true, out WeaponSpecial forgeWep)
                        && forgeWep != WeaponSpecial.None
                        && IsWeaponSpecialUnlocked(forgeWep))
                    {
                        resolvedWeapon = forgeWep;
                    }
                    else if (Enum.TryParse(parts[2].Trim(), ignoreCase: true, out WeaponSpecial aweWep)
                        && aweWep != WeaponSpecial.None
                        && uAwe())
                    {
                        resolvedWeapon = aweWep;
                    }

                    if (Enum.TryParse(parts[3].Trim(), ignoreCase: true, out CapeSpecial capeSpec)
                        && capeSpec != CapeSpecial.None
                        && IsCapeSpecialUnlocked(capeSpec))
                    {
                        resolvedCape = capeSpec;
                    }

                    if (Enum.TryParse(parts[4].Trim(), ignoreCase: true, out HelmSpecial helmSpec)
                        && helmSpec != HelmSpecial.None
                        && IsHelmSpecialUnlocked(helmSpec))
                    {
                        resolvedHelm = helmSpec;
                    }

                    Core.Logger($"[ClassEnhance] Profile for '{cls}': Base={resolvedType}, Weapon={resolvedWeapon}, Cape={resolvedCape}, Helm={resolvedHelm}");
                    return true;
                }

                bool IsWeaponSpecialUnlocked(WeaponSpecial spec) => spec switch
                {
                    WeaponSpecial.Forge => uForgeWeapon(),
                    WeaponSpecial.Lacerate => uLacerate(),
                    WeaponSpecial.Smite => uSmite(),
                    WeaponSpecial.Valiance => uValiance(),
                    WeaponSpecial.Arcanas_Concerto => uArcanasConcerto(),
                    WeaponSpecial.Acheron => uAcheron(),
                    WeaponSpecial.Elysium => uElysium(),
                    WeaponSpecial.Praxis => uPraxis(),
                    WeaponSpecial.Dauntless => uDauntless(),
                    WeaponSpecial.Ravenous => uRavenous(),
                    WeaponSpecial.Spiral_Carve or WeaponSpecial.Awe_Blast or WeaponSpecial.Health_Vamp or WeaponSpecial.Mana_Vamp or WeaponSpecial.Powerword_Die => uAwe(),
                    _ => false,
                };

                bool IsCapeSpecialUnlocked(CapeSpecial spec) => spec switch
                {
                    CapeSpecial.Forge => uForgeCape(),
                    CapeSpecial.Absolution => uAbsolution(),
                    CapeSpecial.Vainglory => uVainglory(),
                    CapeSpecial.Avarice => uAvarice(),
                    CapeSpecial.Penitence => uPenitence(),
                    CapeSpecial.Lament => uLament(),
                    _ => false,
                };

                bool IsHelmSpecialUnlocked(HelmSpecial spec) => spec switch
                {
                    HelmSpecial.Forge => uForgeHelm(),
                    HelmSpecial.Vim => uVim(),
                    HelmSpecial.Examen => uExamen(),
                    HelmSpecial.Anima => uAnima(),
                    HelmSpecial.Pneuma => uPneuma(),
                    HelmSpecial.Hearty => uHearty(),
                    _ => false,
                };

                bool ForgeEnhancementLibrary()
        """;

    public static string InjectIfCoreAdvanced(string filePath, string source)
    {
        if (!string.Equals(Path.GetFileName(filePath), "CoreAdvanced.cs", StringComparison.OrdinalIgnoreCase))
            return source;

        if (source.Contains(Marker, StringComparison.Ordinal))
            return source;

        string anchor = source.Contains(LibraryAnchorCrLf, StringComparison.Ordinal)
            ? LibraryAnchorCrLf
            : LibraryAnchor;

        if (!source.Contains(anchor, StringComparison.Ordinal) || !source.Contains(MethodsAnchor, StringComparison.Ordinal))
        {
            Trace.WriteLine("ClassEnhanceInjector: CoreAdvanced.cs anchors not found; skipping injection.");
            return source;
        }

        string updated = source
            .Replace(anchor, LibraryReplacement, StringComparison.Ordinal)
            .Replace(MethodsAnchor, InjectedMethods, StringComparison.Ordinal);

        return $"{Marker}{Environment.NewLine}{updated}";
    }
}
