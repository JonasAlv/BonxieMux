using Newtonsoft.Json;
using Skua.Core.Models.Converters;
using Skua.Core.Models.GitHub;
using Skua.Core.Models.Items;
using Skua.Core.Models.Quests;
using Skua.Core.Models.Servers;
using Skua.Core.Models.Shops;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Skua.Tests;

public sealed class CoreModelsTests
{
    [Theory]
    [InlineData("../evil.cs")]
    [InlineData("sub/../../evil.cs")]
    [InlineData("/etc/passwd")]
    public void ScriptInfoLocalFileRejectsPathTraversal(string badPath)
    {
        var info = new ScriptInfo { FilePath = badPath };
        Assert.Throws<InvalidDataException>(() => _ = info.LocalFile);
        Assert.Throws<InvalidDataException>(() => _ = info.ManagerLocalFile);
    }

    [Fact]
    public void ModelEqualityAndHashCodeAreConsistent()
    {
        var q1 = new QuestData { ID = 42, Name = "A" };
        var q2 = new QuestData { ID = 42, Name = "B" };
        Assert.Equal(q1, q2);
        Assert.Equal(q1.GetHashCode(), q2.GetHashCode());

        var s1 = new Server { Name = "Twilly", IP = "1.1.1.1" };
        var s2 = new Server { Name = "Twilly", IP = "2.2.2.2" };
        Assert.Equal(s1, s2);
        Assert.Equal(s1.GetHashCode(), s2.GetHashCode());

        var sh1 = new ShopInfo(10, "ShopA", new List<ShopItem>());
        var sh2 = new ShopInfo(10, "ShopB", new List<ShopItem>());
        Assert.Equal(sh1, sh2);
        Assert.Equal(sh1.GetHashCode(), sh2.GetHashCode());

        var baseItem = new ItemBase { ID = 7 };
        var invItem = new InventoryItem { ID = 7, CharItemID = 99 };
        Assert.False(baseItem.Equals(invItem));
        Assert.False(invItem.Equals(baseItem));
    }

    [Fact]
    public void ConvertersHandleNullAndNonStringPrimitives()
    {
        List<int>? list = JsonConvert.DeserializeObject<List<int>>("null", new DictionaryListConverter<string, int>());
        Assert.NotNull(list);
        Assert.Empty(list!);

        List<ItemBase>? rewards = JsonConvert.DeserializeObject<List<ItemBase>>("null", new QuestRewardConverter());
        Assert.NotNull(rewards);
        Assert.Empty(rewards!);

        string? trimmed = JsonConvert.DeserializeObject<string>("123", new TrimConverter());
        Assert.Equal("123", trimmed);
    }

    [Fact]
    public void WholeNumberConverterHandlesFloatStringsAndNullStrings()
    {
        var conv = new WholeNumberConverter();
        Assert.Equal(123, JsonConvert.DeserializeObject<int>("\"123.0\"", conv));
        Assert.Equal(456L, JsonConvert.DeserializeObject<long>("456.0", conv));
        Assert.Null(JsonConvert.DeserializeObject<int?>("\"null\"", conv));
        Assert.Equal(0, JsonConvert.DeserializeObject<int>("\"null\"", conv));
    }

    [Fact]
    public void DictionaryListAndQuestRewardConvertersHandleArraysAndRoundTrip()
    {
        var dictConv = new DictionaryListConverter<int, int>();
        Assert.Empty(JsonConvert.DeserializeObject<List<int>>("[]", dictConv)!);
        string dictJson = JsonConvert.SerializeObject(new List<int> { 10, 20 }, dictConv);
        Assert.Equal([10, 20], JsonConvert.DeserializeObject<List<int>>(dictJson, dictConv));

        var rewardConv = new QuestRewardConverter();
        Assert.Empty(JsonConvert.DeserializeObject<List<ItemBase>>("[]", rewardConv)!);
        string rewardJson = JsonConvert.SerializeObject(new List<ItemBase> { new() { ID = 7, Name = "Gold" } }, rewardConv);
        List<ItemBase>? roundTripped = JsonConvert.DeserializeObject<List<ItemBase>>(rewardJson, rewardConv);
        Assert.Single(roundTripped!);
        Assert.Equal(7, roundTripped![0].ID);
    }
}
