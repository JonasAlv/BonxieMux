using Skua.Backend.Ipc;
using System;
using System.IO;
using System.IO.Pipes;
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
}
