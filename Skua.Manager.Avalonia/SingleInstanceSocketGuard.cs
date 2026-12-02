using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Messaging;
using Skua.Core.Models;
using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia;

internal static class SingleInstanceSocketGuard
{
    private static FileStream? _lockStream;
    private static Socket? _listenerSocket;
    private static string? _socketPath;

    public static bool TryAcquireOrNotifyExisting()
    {
        string socketPath = Path.Combine(ClientFileSources.TabsDIR, "manager.sock");
        string lockPath = Path.Combine(ClientFileSources.TabsDIR, "manager.lock");

        try
        {
            using Socket client = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            client.Connect(new UnixDomainSocketEndPoint(socketPath));
            client.Send(Encoding.UTF8.GetBytes("SHOW\n"));
            client.Close();
            return false;
        }
        catch
        {
            try { if (File.Exists(socketPath)) File.Delete(socketPath); } catch { }
        }

        try
        {
            _lockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            ClientFileSources.RestrictFilePermissions(lockPath);
        }
        catch
        {
            return false;
        }

        try
        {
            Socket listenerSocket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            _listenerSocket = listenerSocket;
            _socketPath = socketPath;
            listenerSocket.Bind(new UnixDomainSocketEndPoint(socketPath));
            ClientFileSources.RestrictFilePermissions(socketPath);
            listenerSocket.Listen(5);

            Task.Run(async () =>
            {
                byte[] buffer = new byte[64];
                while (true)
                {
                    try
                    {
                        using Socket handler = await listenerSocket.AcceptAsync();
                        int read = await handler.ReceiveAsync(buffer, SocketFlags.None);
                        if (read > 0)
                        {
                            Dispatcher.UIThread.Post(() =>
                            {
                                StrongReferenceMessenger.Default.Send(new ShowMainWindowMessage());
                            });
                        }
                    }
                    catch
                    {
                        break;
                    }
                }
            });

            AppDomain.CurrentDomain.ProcessExit += (_, _) => Release();
        }
        catch
        {
        }

        return true;
    }

    public static void Release()
    {
        try { _listenerSocket?.Dispose(); } catch { }
        _listenerSocket = null;
        try
        {
            if (!string.IsNullOrEmpty(_socketPath) && File.Exists(_socketPath))
                File.Delete(_socketPath);
        }
        catch { }
        try { _lockStream?.Dispose(); } catch { }
        _lockStream = null;
    }
}
