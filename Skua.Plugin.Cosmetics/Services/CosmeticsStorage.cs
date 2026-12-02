using Newtonsoft.Json;
using Skua.Core.Models;
using Skua.Plugin.Cosmetics.Models;

namespace Skua.Plugin.Cosmetics.Services;

/// <summary>
/// Atomic JSON persistence for the cosmetics catalog, favorites, and saved sets.
/// </summary>
internal sealed class CosmeticsStorage
{
    public string StorageDir { get; }
    public string CatalogFile { get; }
    public string FavoritesFile { get; }
    public string SetsFile { get; }

    public CosmeticsStorage(string? storageDir = null)
    {
        StorageDir = storageDir ?? Path.Combine(ClientFileSources.SkuaOptionsDIR, "Cosmetics");
        Directory.CreateDirectory(StorageDir);
        CatalogFile = Path.Combine(StorageDir, "CosmeticsCatalog.json");
        FavoritesFile = Path.Combine(StorageDir, "FavoritedItems.json");
        SetsFile = Path.Combine(StorageDir, "SavedSets.json");
    }

    public List<CosmeticItem>? LoadFavorites()
    {
        if (!File.Exists(FavoritesFile))
            return null;

        return JsonConvert.DeserializeObject<List<CosmeticItem>>(File.ReadAllText(FavoritesFile));
    }

    public List<CosmeticSet>? LoadSets()
    {
        if (!File.Exists(SetsFile))
            return null;

        return JsonConvert.DeserializeObject<List<CosmeticSet>>(File.ReadAllText(SetsFile));
    }

    public void SaveFavorites(IReadOnlyCollection<CosmeticItem> favorites) =>
        WriteAtomically(FavoritesFile, tempPath =>
            File.WriteAllText(tempPath, JsonConvert.SerializeObject(favorites, Formatting.Indented)));

    public void SaveSets(IReadOnlyCollection<CosmeticSet> sets) =>
        WriteAtomically(SetsFile, tempPath =>
            File.WriteAllText(tempPath, JsonConvert.SerializeObject(sets, Formatting.Indented)));

    public void SaveCatalog(IReadOnlyCollection<CosmeticItem> items) =>
        WriteAtomically(CatalogFile, tempPath =>
        {
            var serializer = JsonSerializer.CreateDefault();
            using FileStream fileStream = File.Create(tempPath);
            using StreamWriter writer = new(fileStream);
            using JsonTextWriter jsonWriter = new(writer);
            serializer.Serialize(jsonWriter, items);
        });

    private static void WriteAtomically(string targetPath, Action<string> writeTemp)
    {
        string directory = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            writeTemp(tempPath);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }
}
