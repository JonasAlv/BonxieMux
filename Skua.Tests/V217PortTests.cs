using ButlerV5;
using Skua.Core.Scripts;
using Skua.Core.Services;
using Skua.Core.Utils;
using Skua.Shared.Avalonia.Services;
using Xunit;

namespace Skua.Tests;

public class V217PortTests
{
    [Theory]
    [InlineData("battleon-1234", "1234")]
    [InlineData("house-999999", "999999")]
    [InlineData("battleon", "")]
    [InlineData("my-map-name", "")]
    [InlineData(null, "")]
    public void RoomName_NumberOf_ExtractsTrailingDigitsOnly(string? areaName, string expected)
    {
        Assert.Equal(expected, RoomName.NumberOf(areaName));
    }

    [Fact]
    public void ScriptServers_KeepPreferredServer_RespectsConnectedAndUnconnectedLimits()
    {
        // Connected: keeps preferred for up to 2 failures (< 2)
        Assert.True(ScriptServers.KeepPreferredServer(0, 5, connected: true));
        Assert.True(ScriptServers.KeepPreferredServer(1, 5, connected: true));
        Assert.False(ScriptServers.KeepPreferredServer(2, 5, connected: true));

        // Unconnected: keeps preferred for up to Clamp(reloginTries - 1, 2, 4)
        Assert.True(ScriptServers.KeepPreferredServer(3, 5, connected: false));
        Assert.False(ScriptServers.KeepPreferredServer(4, 5, connected: false));
    }

    [Fact]
    public void ScriptServers_IsLoginWaitAllowed_RespectsConnectAndWorldLoadLimits()
    {
        Assert.True(ScriptServers.IsLoginWaitAllowed(TimeSpan.FromSeconds(10), isConnected: false, loginTimeoutMs: 5000));
        Assert.False(ScriptServers.IsLoginWaitAllowed(TimeSpan.FromSeconds(16), isConnected: false, loginTimeoutMs: 60000));

        Assert.True(ScriptServers.IsLoginWaitAllowed(TimeSpan.FromSeconds(30), isConnected: true, loginTimeoutMs: 5000));
        Assert.True(ScriptServers.IsLoginWaitAllowed(TimeSpan.FromSeconds(50), isConnected: true, loginTimeoutMs: 60000));
        Assert.False(ScriptServers.IsLoginWaitAllowed(TimeSpan.FromSeconds(61), isConnected: true, loginTimeoutMs: 60000));
    }

    [Fact]
    public void PlayerValues_LiveOrCharacter_PrefersPositiveLive()
    {
        Assert.Equal(2500, PlayerValues.LiveOrCharacter(2500, 1000));
        Assert.Equal(1000, PlayerValues.LiveOrCharacter(0, 1000));
        Assert.Equal(0, PlayerValues.LiveOrCharacter(0, -5));
    }

    [Theory]
    [InlineData("Profile_123", true)]
    [InlineData("Queue_Farm_1", true)]
    [InlineData("", false)]
    [InlineData("../escape", false)]
    [InlineData("sub/dir", false)]
    public void ScriptOptionProfiles_IsValidStorage_RejectsTraversal(string storage, bool expected)
    {
        Assert.Equal(expected, ScriptOptionProfiles.IsValidStorage(storage));
    }

    [Fact]
    public async Task ScriptLogExport_RoundTrip_WritesAndCollectsLogs()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"skua-log-export-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        int? token = null;
        try
        {
            string exportDir = ScriptLogExport.CreateExportFolder(tempRoot);
            int t = ScriptLogExport.CreateRequest(exportDir);
            token = t;

            bool wrote = ScriptLogExport.WriteLog(t, 1, "/tmp/TestBot.cs", () => ["line 1", "line 2"]);
            Assert.True(wrote);

            var result = await ScriptLogExport.WaitAsync(
                exportDir,
                [new ScriptLogExport.Target(1, () => true)],
                TimeSpan.FromSeconds(2));

            Assert.True(result.IsComplete);
            Assert.Equal(1, result.Saved);
            Assert.Equal(1, result.Total);

            string logFile = Path.Combine(exportDir, "TestBot-P1.txt");
            Assert.True(File.Exists(logFile));
            Assert.Equal(["line 1", "line 2"], File.ReadAllLines(logFile));
        }
        finally
        {
            if (token is int active)
                ScriptLogExport.DeleteRequest(active);
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
