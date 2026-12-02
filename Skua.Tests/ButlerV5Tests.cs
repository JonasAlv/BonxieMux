using ButlerV5;
using Xunit;

namespace Skua.Tests;

public sealed class ButlerV5Tests
{
    [Theory]
    [InlineData("ultradage-100000", "100000")]
    [InlineData("yulgar-1", "1")]
    [InlineData("house-42 ", "42")]
    [InlineData("ultradage", null)]
    [InlineData("map-abc", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ExtractRoomNumber_ParsesOnlyTrailingDigits(string? fullName, string? expected)
    {
        Assert.Equal(expected, ButlerDomainHelpers.ExtractRoomNumber(fullName));
    }

    [Theory]
    [InlineData("UltraDage", "ultradage-100000", "ultradage-100000")]
    [InlineData("Battleon", "battleon-abc", "battleon")]
    [InlineData("", "ultradage-1", "")]
    public void FormatMapRoom_NormalizesMapAndRoom(string map, string fullName, string expected)
    {
        Assert.Equal(expected, ButlerDomainHelpers.FormatMapRoom(map, fullName));
    }
}
