using Skua.Backend.Ipc;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Skua.Tests;

public sealed class BackendTests
{
    [Fact]
    public async Task HostIpcServer_UnlinksStaleSocketAndReceivesMessage()
    {
        string pipePath = Path.Combine(Path.GetTempPath(), $"skua-host-ipc-test-{Guid.NewGuid():N}.pipe");
        File.WriteAllText(pipePath, "stale-socket-placeholder");

        TaskCompletionSource<string> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using HostIpcServer server = new(pipePath, msg => received.TrySetResult(msg));
        try
        {
            server.Start();

            Exception? lastError = null;
            bool connected = false;
            for (int attempt = 0; attempt < 25; attempt++)
            {
                try
                {
                    await using NamedPipeClientStream client = new(".", pipePath, PipeDirection.Out);
                    await client.ConnectAsync(200);
                    await using StreamWriter writer = new(client) { AutoFlush = true };
                    await writer.WriteLineAsync("PING_OK");
                    connected = true;
                    break;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    await Task.Delay(40);
                }
            }

            Assert.True(connected, $"Failed to connect to HostIpcServer: {lastError?.Message}");
            string message = await received.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("PING_OK", message);
        }
        finally
        {
            server.Dispose();
            try { if (File.Exists(pipePath)) File.Delete(pipePath); } catch { }
        }
    }

    [Fact]
    public async Task HostIpcServer_ConcurrentClients_DeliversAllMessagesWithoutGap()
    {
        string pipePath = Path.Combine(Path.GetTempPath(), $"skua-host-ipc-burst-{Guid.NewGuid():N}.pipe");
        const int clientCount = 12;
        ConcurrentBag<string> received = new();
        TaskCompletionSource<bool> allReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using HostIpcServer server = new(pipePath, msg =>
        {
            received.Add(msg);
            if (received.Count >= clientCount)
                allReceived.TrySetResult(true);
        });

        try
        {
            server.Start();

            // Wait until the listener socket is bound before firing the concurrent burst.
            for (int i = 0; i < 40 && !File.Exists(pipePath); i++)
                await Task.Delay(25);

            Task[] senders = Enumerable.Range(0, clientCount).Select(async i =>
            {
                await using NamedPipeClientStream client = new(".", pipePath, PipeDirection.Out);
                await client.ConnectAsync(2000);
                await using StreamWriter writer = new(client) { AutoFlush = true };
                await writer.WriteLineAsync($"MSG_{i}");
            }).ToArray();

            await Task.WhenAll(senders);
            await allReceived.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(clientCount, received.Distinct().Count());
        }
        finally
        {
            server.Dispose();
            try { if (File.Exists(pipePath)) File.Delete(pipePath); } catch { }
        }
    }
}
