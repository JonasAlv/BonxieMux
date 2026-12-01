using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Skua.Core.Models.Items;

namespace Skua.Plugin.Omniscope.Services;

/// <summary>
/// UI-free backend service for Omniscope catalog record building and JSON export.
/// </summary>
internal static class OmniscopeCatalogService
{
    public static string NullLabel(string? value) => string.IsNullOrWhiteSpace(value) ? "Unknown" : value;

    public static async Task<string> ExportCatalogAsync(
        IReadOnlyCollection<GameDataRecord> gameData,
        IReadOnlyCollection<GameDataRecord> mapData)
    {
        string exportDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BonxieMux",
            "Omniscope",
            "Exports");
        Directory.CreateDirectory(exportDirectory);
        string exportPath = Path.Combine(exportDirectory, $"omniscope-data-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        object export = new
        {
            ExportedAt = DateTimeOffset.Now,
            GameData = gameData,
            MapData = mapData
        };
        string json = JsonSerializer.Serialize(export, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(exportPath, json).ConfigureAwait(false);
        return exportPath;
    }

    public static GameDataRecord CreateMapShopRecord(int shopId, string mapName, string mapFilePath)
    {
        string details =
            $"Map: /{mapName}{Environment.NewLine}" +
            $"Map SWF: {mapFilePath}{Environment.NewLine}" +
            $"Shop ID: {shopId}{Environment.NewLine}{Environment.NewLine}" +
            "This shop ID was extracted from ActionScript in the map SWF. Load Shop opens it without buying anything. " +
            "Generate Merge Shop runs MergeTemplateHelperV3 with this map and shop ID prefilled.";
        return new GameDataRecord
        {
            Category = "MAP SHOP",
            Name = $"Shop {shopId}",
            Summary = $"Shop ID {shopId}  /  /{mapName}",
            Metadata = mapFilePath,
            Details = details,
            SearchText = $"{details} {shopId} {mapName} {mapFilePath}",
            SourceShopId = shopId,
            SourceMapName = mapName
        };
    }

    public static string GetMapScriptName(string? mapName)
    {
        if (string.IsNullOrWhiteSpace(mapName))
            return string.Empty;

        string value = mapName.Trim().Replace('\\', '/');
        int mapsIndex = value.LastIndexOf("maps/", StringComparison.OrdinalIgnoreCase);
        if (mapsIndex >= 0)
            value = value[(mapsIndex + 5)..];

        string map = Path.GetFileNameWithoutExtension(value).Trim().ToLowerInvariant();
        return string.IsNullOrWhiteSpace(map) ? value.ToLowerInvariant() : map;
    }

    public static GameDataRecord CreateMapItemRecord(MapItem mapItem, string questName, string mapKey)
    {
        string mapName = string.IsNullOrWhiteSpace(mapItem.MapName) ? mapKey : mapItem.MapName;
        string mapFilePath = string.IsNullOrWhiteSpace(mapItem.MapFilePath) ? mapKey : mapItem.MapFilePath;
        string details =
            $"Map Item ID: {mapItem.ID}{Environment.NewLine}" +
            $"Quest ID: {mapItem.QuestID}{Environment.NewLine}" +
            $"Quest Name: {questName}{Environment.NewLine}" +
            $"Map: {mapName}{Environment.NewLine}" +
            $"Map File: {mapFilePath}{Environment.NewLine}" +
            $"{Environment.NewLine}This association was extracted from BonxieMux's saved map-SWF index.";
        return new GameDataRecord
        {
            Category = "MAP ITEM",
            Name = $"Map link #{mapItem.ID}",
            Summary = $"Quest {mapItem.QuestID}  /  {mapName}",
            Metadata = mapFilePath,
            Details = details,
            SearchText = $"{details} {mapItem.ID} {mapItem.QuestID} {questName} {mapName} {mapKey}",
            SourceMapName = GetMapScriptName(mapName),
            SourceObject = mapItem
        };
    }
}
