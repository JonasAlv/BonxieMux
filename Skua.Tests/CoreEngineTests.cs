using Skua.Core.Threading;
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
}
