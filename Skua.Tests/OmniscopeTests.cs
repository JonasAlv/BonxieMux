using Skua.Plugin.Omniscope;
using Skua.Plugin.Omniscope.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace Skua.Tests;

public sealed class OmniscopeTests
{
    [Fact]
    public async Task OmniscopeMapIndexService_SaveAndLoadMapShopIndex_RoundTripsAtomically()
    {
        string cacheDir = Path.Combine(Path.GetTempPath(), $"skua-omniscope-test-{Guid.NewGuid():N}");
        try
        {
            List<GameDataRecord> records =
            [
                OmniscopeCatalogService.CreateMapShopRecord(42, "battleon", "maps/battleon.swf"),
                OmniscopeCatalogService.CreateMapShopRecord(99, "battleon", "maps/battleon.swf"),
                OmniscopeCatalogService.CreateMapShopRecord(1, "battleon", "maps/battleon.swf")
            ];

            await OmniscopeMapIndexService.SaveMapShopIndexCacheAsync(records, cacheDir);

            Assert.Empty(Directory.GetFiles(cacheDir, "*.tmp"));

            List<GameDataRecord> loaded = await OmniscopeMapIndexService.LoadMapShopIndexCacheAsync(cacheDir);
            Assert.Equal(2, loaded.Count);
            Assert.Contains(loaded, r => r.SourceShopId == 42 && r.SourceMapName == "battleon");
            Assert.Contains(loaded, r => r.SourceShopId == 99 && r.SourceMapName == "battleon");
        }
        finally
        {
            try { if (Directory.Exists(cacheDir)) Directory.Delete(cacheDir, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("net/GameSocket.as", "class GameSocket {}", "NETWORK / API")]
    [InlineData("misc/Helper.as", "function buyItem() {}", "INVENTORY / ITEMS")]
    [InlineData("misc/Unrelated.as", "var x:int = 1;", "OTHER")]
    public void SwfSourceIndexer_ClassifySource_MatchesPathAndSource(string relativePath, string source, string expectedCategory)
    {
        Assert.Equal(expectedCategory, SwfSourceIndexer.ClassifySource(relativePath, source));
    }
}
