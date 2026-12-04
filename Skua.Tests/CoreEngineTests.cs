using Skua.Core.Plugins;
using Skua.Core.Threading;
using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace Skua.Tests;

public sealed class CoreEngineTests
{
    [Fact]
    public async Task GameStateChannelConcurrentPublishAndDisposeDoesNotThrow()
    {
        for (int i = 0; i < 200; i++)
        {
            using var channel = new GameStateChannel(_ => { });
            channel.Start();

            using var barrier = new System.Threading.ManualResetEventSlim(false);
            Task pubTask = Task.Run(async () =>
            {
                barrier.Wait();
                for (int j = 0; j < 20; j++)
                {
                    channel.Publish(new GameStateChange { Category = GameStateCategories.MapChanged });
                    await channel.PublishAsync(new GameStateChange { Category = GameStateCategories.CombatStart });
                }
            });

            Task stopTask = Task.Run(async () =>
            {
                barrier.Wait();
                await channel.StopAsync();
                channel.Dispose();
            });

            barrier.Set();
            await Task.WhenAll(pubTask, stopTask);
        }
    }

    [Fact]
    public void SyncBuiltInPluginsUpdatesByHashPrunesRemovedBuiltInsAndPreservesUserPlugins()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"skua-plugin-sync-{Guid.NewGuid():N}");
        string localDir = Path.Combine(tempRoot, "builtin");
        string userDir = Path.Combine(tempRoot, "user");
        string optionsDir = Path.Combine(userDir, "options");
        Directory.CreateDirectory(localDir);
        Directory.CreateDirectory(optionsDir);

        try
        {
            string localButler = Path.Combine(localDir, "ButlerV5.dll");
            string localPerf = Path.Combine(localDir, "Skua.Plugin.PerfRecorder.dll");
            string userThirdParty = Path.Combine(userDir, "CustomUserPlugin.dll");
            string userCfg = Path.Combine(optionsDir, "CustomUserPlugin.cfg");

            File.WriteAllText(localButler, "butler-v1");
            File.WriteAllText(localPerf, "perf-v1");
            File.WriteAllText(userThirdParty, "user-plugin");
            File.WriteAllText(userCfg, "setting=1");

            // Release 1 sync: copies both built-ins and records manifest
            PluginManager.SyncBuiltInPlugins(localDir, userDir);
            Assert.Equal("butler-v1", File.ReadAllText(Path.Combine(userDir, "ButlerV5.dll")));
            Assert.True(File.Exists(Path.Combine(userDir, "Skua.Plugin.PerfRecorder.dll")));

            // Release 2: update ButlerV5 content with an OLDER mtime, and remove PerfRecorder
            File.WriteAllText(localButler, "butler-v2-updated");
            File.SetLastWriteTimeUtc(localButler, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(Path.Combine(userDir, "ButlerV5.dll"), new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc));
            File.Delete(localPerf);

            PluginManager.SyncBuiltInPlugins(localDir, userDir);

            Assert.Equal("butler-v2-updated", File.ReadAllText(Path.Combine(userDir, "ButlerV5.dll")));
            Assert.False(File.Exists(Path.Combine(userDir, "Skua.Plugin.PerfRecorder.dll")));
            Assert.Equal("user-plugin", File.ReadAllText(userThirdParty));
            Assert.Equal("setting=1", File.ReadAllText(userCfg));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
