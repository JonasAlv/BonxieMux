using Newtonsoft.Json.Linq;
using Skua.Plugin.Cosmetics.Models;
using Skua.Plugin.Cosmetics.Services;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Skua.Tests;

public sealed class CosmeticsTests
{
    [Fact]
    public void CosmeticsStorage_SavesAndLoadsFavoritesAndSetsAtomically()
    {
        string root = Path.Combine(Path.GetTempPath(), $"skua-cosmetics-test-{Guid.NewGuid():N}");
        try
        {
            CosmeticsStorage storage = new(root);
            List<CosmeticItem> favs = [new CosmeticItem { ID = 101, Name = "Void Highlord", Path = "classes/VHL.swf", Link = "VHL" }];
            List<CosmeticSet> sets = [new CosmeticSet { Name = "Main Look", Armor = favs[0] }];

            storage.SaveFavorites(favs);
            storage.SaveSets(sets);

            Assert.Empty(Directory.GetFiles(root, "*.tmp"));

            List<CosmeticItem>? loadedFavs = storage.LoadFavorites();
            List<CosmeticSet>? loadedSets = storage.LoadSets();

            Assert.NotNull(loadedFavs);
            Assert.Single(loadedFavs);
            Assert.Equal("Void Highlord", loadedFavs[0].Name);

            Assert.NotNull(loadedSets);
            Assert.Single(loadedSets);
            Assert.Equal("Main Look", loadedSets[0].Name);
            Assert.Equal(101, loadedSets[0].Armor?.ID);
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CosmeticsService_ApplyEquippedSlotsFromJson_PrefersCostumeAndPreservesExistingWhenNoOverwrite()
    {
        JObject eqp = JObject.Parse("""
        {
          "co": { "sFile": "items/armor_costume.swf", "sLink": "CostumeArmor", "sName": "Costume Armor" },
          "ar": { "sFile": "classes/base_class.swf", "sLink": "BaseClass", "sName": "Base Class" },
          "weapon": { "sFile": "items/sword.swf", "sLink": "Sword", "sName": "Cool Sword" }
        }
        """);

        CosmeticSet target = new() { Name = "Test" };
        CosmeticsService.ApplyEquippedSlotsFromJson(eqp, target, overwrite: true);
        Assert.Equal("CostumeArmor", target.Armor?.Link);
        Assert.Equal("Sword", target.Weapon?.Link);

        CosmeticItem existingHelm = new() { Name = "Existing Helm", Link = "KeepMe" };
        CosmeticSet preserve = new() { Name = "Preserve", Helm = existingHelm };
        JObject eqpWithHelm = JObject.Parse("""
        {
          "he": { "sFile": "items/new_helm.swf", "sLink": "NewHelm", "sName": "New Helm" }
        }
        """);

        CosmeticsService.ApplyEquippedSlotsFromJson(eqpWithHelm, preserve, overwrite: false);
        Assert.Equal("KeepMe", preserve.Helm?.Link);
    }
}
