using System.Text.Json;
using Skua.Core.Models;
using Skua.Core.Models.Items;
using Skua.Core.Models.Quests;

namespace Skua.Plugin.Omniscope.Services;

internal sealed class SavedMapShopIndexEntry
{
    public string MapName { get; set; } = string.Empty;
    public string MapFilePath { get; set; } = string.Empty;
    public int[] ShopIds { get; set; } = [];
}

internal sealed record LoadedSavedMapsResult(
    bool Found,
    int MapCount,
    MapItem[] MapItems,
    List<GameDataRecord> Records);

/// <summary>
/// Persistence and indexing helper for Omniscope's saved map items (<c>0SavedMaps.json</c>)
/// and scanned map shops (<c>0SavedMapShops.json</c>).
/// </summary>
internal static class OmniscopeMapIndexService
{
    private static readonly JsonSerializerOptions s_readOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonSerializerOptions s_writeOptions = new() { WriteIndented = true };

    public static string GetSavedMapsPath(string? cacheDir = null)
    {
        string target = Path.Combine(cacheDir ?? Path.Combine(ClientFileSources.SkuaPluginsDIR, "omniscope"), "0SavedMaps.json");
        if (cacheDir == null)
            MigrateLegacyCacheFile("0SavedMaps.json", target);
        return target;
    }

    public static string GetMapShopIndexCachePath(string? cacheDir = null)
    {
        string target = Path.Combine(cacheDir ?? Path.Combine(ClientFileSources.SkuaPluginsDIR, "omniscope"), "0SavedMapShops.json");
        if (cacheDir == null)
            MigrateLegacyCacheFile("0SavedMapShops.json", target);
        return target;
    }

    private static void MigrateLegacyCacheFile(string fileName, string targetPath)
    {
        if (File.Exists(targetPath))
            return;

        string legacyPath = Path.Combine(ClientFileSources.SkuaDIR, "cache", fileName);
        if (!File.Exists(legacyPath))
            return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            File.Copy(legacyPath, targetPath);
        }
        catch { }
    }

    public static async Task<LoadedSavedMapsResult> LoadSavedMapsAsync(
        IReadOnlyDictionary<int, QuestData>? questsById,
        Func<GameDataRecord, int> getRecordId,
        string? cacheDir = null,
        CancellationToken cancellationToken = default)
    {
        string cachePath = GetSavedMapsPath(cacheDir);
        if (!File.Exists(cachePath))
            return new LoadedSavedMapsResult(false, 0, [], []);

        string json = await File.ReadAllTextAsync(cachePath, cancellationToken).ConfigureAwait(false);
        Dictionary<string, List<MapItem>>? savedMaps = JsonSerializer.Deserialize<Dictionary<string, List<MapItem>>>(
            json,
            s_readOptions);

        KeyValuePair<string, List<MapItem>>[] mapEntries = savedMaps?
            .Where(static pair => !string.IsNullOrWhiteSpace(pair.Key) && pair.Value is not null)
            .OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];

        List<GameDataRecord> mapRecords = new();
        foreach (KeyValuePair<string, List<MapItem>> mapEntry in mapEntries)
        {
            foreach (MapItem mapItem in mapEntry.Value)
            {
                string questName = questsById is not null &&
                    questsById.TryGetValue(mapItem.QuestID, out QuestData? questData) &&
                    questData is not null
                    ? questData.Name
                    : $"Quest ID {mapItem.QuestID}";
                mapRecords.Add(OmniscopeCatalogService.CreateMapItemRecord(mapItem, questName, mapEntry.Key));
            }
        }

        List<GameDataRecord> deduped = mapRecords
            .GroupBy(record => $"{record.Metadata}|{getRecordId(record)}")
            .Select(static group => group.First())
            .ToList();

        MapItem[] items = mapEntries.SelectMany(static pair => pair.Value).ToArray();
        return new LoadedSavedMapsResult(true, mapEntries.Length, items, deduped);
    }

    public static async Task<List<GameDataRecord>> LoadMapShopIndexCacheAsync(
        string? cacheDir = null,
        CancellationToken cancellationToken = default)
    {
        List<GameDataRecord> records = new();
        string cachePath = GetMapShopIndexCachePath(cacheDir);
        if (!File.Exists(cachePath))
            return records;

        try
        {
            string json = await File.ReadAllTextAsync(cachePath, cancellationToken).ConfigureAwait(false);
            List<SavedMapShopIndexEntry>? entries = JsonSerializer.Deserialize<List<SavedMapShopIndexEntry>>(
                json,
                s_readOptions);

            foreach (SavedMapShopIndexEntry entry in entries ?? [])
            {
                string mapName = OmniscopeCatalogService.GetMapScriptName(entry.MapName);
                if (string.IsNullOrWhiteSpace(mapName) || entry.ShopIds is null)
                    continue;

                foreach (int shopId in entry.ShopIds.Where(static id => id > 1).Distinct())
                    records.Add(OmniscopeCatalogService.CreateMapShopRecord(shopId, mapName, entry.MapFilePath));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Trace.WriteLine($"OMNISCOPE saved map shop index could not be read: {ex.Message}");
        }

        return records;
    }

    public static async Task SaveMapShopIndexCacheAsync(
        IEnumerable<GameDataRecord> records,
        string? cacheDir = null,
        CancellationToken cancellationToken = default)
    {
        string cachePath = GetMapShopIndexCachePath(cacheDir);
        List<SavedMapShopIndexEntry> entries = records
            .Where(static record => !string.IsNullOrWhiteSpace(record.SourceMapName) && record.SourceShopId is > 1)
            .GroupBy(static record => record.SourceMapName!, StringComparer.OrdinalIgnoreCase)
            .Select(static group => new SavedMapShopIndexEntry
            {
                MapName = group.Key,
                MapFilePath = group.Select(static record => record.Metadata).FirstOrDefault(static path => !string.IsNullOrWhiteSpace(path)) ?? string.Empty,
                ShopIds = group.Select(static record => record.SourceShopId!.Value).Distinct().Order().ToArray()
            })
            .OrderBy(static entry => entry.MapName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string directory = Path.GetDirectoryName(cachePath)!;
        Directory.CreateDirectory(directory);
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(cachePath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            string json = JsonSerializer.Serialize(entries, s_writeOptions);
            await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, cachePath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }
}
