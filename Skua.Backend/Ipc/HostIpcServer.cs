using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Backend.Ipc;

/// <summary>
/// Owns the named-pipe IPC listener loop for a host window,
/// forwarding each received line to the host's message dispatcher.
/// </summary>
public sealed class HostIpcServer : IDisposable
{
    private readonly string _pipeName;
    private readonly Action<string> _onMessage;
    private readonly CancellationTokenSource _cts = new();
    private int _started;
    private int _disposed;

    public HostIpcServer(string pipeName, Action<string> onMessage)
    {
        _pipeName = pipeName;
        _onMessage = onMessage;
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            return;

        Task.Run(async () =>
        {
            DeleteRootedPipeFile();
            try
            {
                while (!_cts.Token.IsCancellationRequested)
                {
                    NamedPipeServerStream? pipeServer = null;
                    try
                    {
                        pipeServer = new NamedPipeServerStream(
                            _pipeName,
                            PipeDirection.In,
                            NamedPipeServerStream.MaxAllowedServerInstances,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous);

                        using (CancellationTokenRegistration reg = _cts.Token.Register(() =>
                        {
                            try { pipeServer.Dispose(); } catch { }
                        }))
                        {
                            await pipeServer.WaitForConnectionAsync(_cts.Token);
                        }

                        // Hand off connected stream to a background reader so the accept loop immediately
                        // keeps a listening instance alive and avoids socket teardown gaps between clients.
                        NamedPipeServerStream connected = pipeServer;
                        pipeServer = null;
                        _ = Task.Run(() => ReadClientAsync(connected, _cts.Token));
                    }
                    catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
                    {
                        try { pipeServer?.Dispose(); } catch { }
                        break;
                    }
                    catch
                    {
                        try { pipeServer?.Dispose(); } catch { }
                        if (_cts.Token.IsCancellationRequested)
                            break;
                        try { await Task.Delay(100, _cts.Token); } catch { break; }
                    }
                }
            }
            finally
            {
                DeleteRootedPipeFile();
            }
        });
    }

    private async Task ReadClientAsync(NamedPipeServerStream pipeServer, CancellationToken token)
    {
        try
        {
            using (pipeServer)
            using (CancellationTokenRegistration reg = token.Register(() =>
            {
                try { pipeServer.Dispose(); } catch { }
            }))
            using (StreamReader sr = new(pipeServer))
            {
                while (!token.IsCancellationRequested)
                {
                    string? line = await sr.ReadLineAsync(token);
                    if (line is null)
                        break;
                    if (!string.IsNullOrWhiteSpace(line))
                        _onMessage(line);
                }
            }
        }
        catch
        {
        }
    }

    private void DeleteRootedPipeFile()
    {
        if (!Path.IsPathRooted(_pipeName))
            return;

        try
        {
            if (File.Exists(_pipeName))
                File.Delete(_pipeName);
        }
        catch { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        try { _cts.Cancel(); } catch { }
        _cts.Dispose();
    }
}
