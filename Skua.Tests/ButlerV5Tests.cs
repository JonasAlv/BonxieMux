using ButlerV5;
using System;
using System.IO;
using System.Threading;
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

    [Fact]
    public void WriteAtomicText_WritesContentWithoutTempLeftovers()
    {
        string root = Path.Combine(Path.GetTempPath(), $"skua-butler-atomic-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            string target = Path.Combine(root, "questclone_test.txt");
            SyncFile.WriteAtomicText(target, "strQuests1=abc\n");
            Assert.Equal("strQuests1=abc\n", File.ReadAllText(target));
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SyncWatcher_DoubleDisposeAndRapidEvents_DoesNotThrow()
    {
        string root = Path.Combine(Path.GetTempPath(), $"skua-butler-watch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            SyncWatcher watcher = new(root, "*_butlerv5", 10);
            File.WriteAllText(Path.Combine(root, "alice_butlerv5"), "ping");
            Thread.Sleep(5);
            watcher.Dispose();
            watcher.Dispose();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
