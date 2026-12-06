using CommunityToolkit.Mvvm.ComponentModel;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using System.Buffers;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Skua.Core.GameProxy;

public partial class CaptureProxy : ObservableRecipient, ICaptureProxy
{
    // Generous local safety limit, not a server protocol limit.
    private const int MaxDecompressedPacketBytes = 16 * 1024 * 1024;
    private static readonly byte[] _singleZeroByte = [0];
    private static readonly byte[] _base64Lut = CreateBase64Lut();

    private readonly IDiagnosticsService _diagnostics;
    private CancellationTokenSource? _captureProxyCTS;
    private readonly object _lifecycleLock = new();

    private static byte[] CreateBase64Lut()
    {
        // Game4000 maps unknown Base64 characters (< 256) to zero.
        byte[] lut = new byte[256];
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        for (int i = 0; i < alphabet.Length; i++)
            lut[alphabet[i]] = (byte)i;
        return lut;
    }

    private sealed class ProxySession
    {
        private readonly object _tasksLock = new();
        private readonly List<Task> _streamTasks = new();

        public long OutboundBytes;
        public long InboundBytes;
        public long OutboundPackets;
        public long InboundPackets;
        public long InterceptorInvocations;
        public long InterceptorElapsedTicks;
        public long ForwardingDrops;
        public long ForwardingExceptions;
        public long ActiveStreams;

        public void TrackStreamTask(Task task)
        {
            lock (_tasksLock)
            {
                _streamTasks.RemoveAll(static t => t.IsCompleted);
                _streamTasks.Add(task);
            }
        }

        public void WaitForStreams(TimeSpan timeout)
        {
            Task[] pending;
            lock (_tasksLock)
            {
                pending = _streamTasks.Where(static t => !t.IsCompleted).ToArray();
            }

            if (pending.Length == 0)
                return;

            try
            {
                Task.WhenAll(pending).Wait(timeout);
            }
            catch
            {
                // Stream tasks handle their own exceptions; ignore aggregate wait errors on shutdown.
            }
        }
    }

    /// <summary>
    /// The default port for the capture proxy to run on.
    /// </summary>
    public const int DefaultPort = 5588;

    public IPEndPoint? Destination { get; set; }
    public List<IInterceptor> Interceptors { get; } = new();

    private Thread? _thread;
    private TcpListener? _listener;
    private TcpClient? _forwarder;
    private TcpClient? _client;
    private int _listenPort = DefaultPort;

    public CaptureProxy(IDiagnosticsService diagnostics)
    {
        _diagnostics = diagnostics;
    }

    [ObservableProperty]
    [NotifyPropertyChangedRecipients]
    private bool _running;

    public void Start()
    {
        lock (_lifecycleLock)
        {
            if (Running || Destination is null)
                return;

            IPEndPoint destination = Destination;
            ProxySession session = new();
            _listenPort = destination.Port;
            CancellationTokenSource captureProxyCTS = new();
            _captureProxyCTS = captureProxyCTS;
            TcpListener listener = new(IPAddress.Loopback, _listenPort);
            _listener = listener;

            try
            {
                listener.Start();
            }
            catch
            {
                try { listener.Stop(); } catch { }
                _listener = null;
                captureProxyCTS.Dispose();
                _captureProxyCTS = null;
                return;
            }

            Running = true;
            CancellationToken token = captureProxyCTS.Token;
            _thread = new(() =>
            {
                try
                {
                    _Listen(listener, destination, session, token);
                }
                finally
                {
                    lock (_lifecycleLock)
                    {
                        try { _forwarder?.Close(); } catch { }
                        try { _forwarder?.Dispose(); } catch { }
                        _forwarder = null;
                        try { _client?.Close(); } catch { }
                        try { _client?.Dispose(); } catch { }
                        _client = null;
                        _captureProxyCTS?.Dispose();
                        _captureProxyCTS = null;
                        _listener = null;
                        _thread = null;
                        Running = false;
                    }
                    session.WaitForStreams(TimeSpan.FromSeconds(2));
                    RecordDiagnosticsSummary(session);
                }
            })
            { Name = "Capture Proxy" };
            _thread.Start();
        }
    }

    public void Stop()
    {
        Thread? listenerThread;
        lock (_lifecycleLock)
        {
            _captureProxyCTS?.Cancel();
            try { _listener?.Stop(); } catch { }

            // TcpClient.Connected is only a snapshot; always close sockets to interrupt pending reads/writes.
            try { _forwarder?.Close(); } catch { }
            try { _forwarder?.Dispose(); } catch { }
            try { _client?.Close(); } catch { }
            try { _client?.Dispose(); } catch { }

            listenerThread = _thread;
        }

        if (listenerThread is not null && listenerThread != Thread.CurrentThread)
            listenerThread.Join(TimeSpan.FromSeconds(2));
    }

    private void _Listen(TcpListener listener, IPEndPoint destination, ProxySession session, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient? localClient = null;
            TcpClient? localForwarder = null;
            try
            {
                localClient = listener.AcceptTcpClient();
                localClient.NoDelay = true;
                localForwarder = new TcpClient
                {
                    NoDelay = true
                };
                localForwarder.ConnectAsync(destination).WaitAsync(token).GetAwaiter().GetResult();

                lock (_lifecycleLock)
                {
                    if (token.IsCancellationRequested)
                    {
                        localClient.Close();
                        localClient.Dispose();
                        localForwarder.Close();
                        localForwarder.Dispose();
                        break;
                    }

                    try { _forwarder?.Close(); } catch { }
                    try { _forwarder?.Dispose(); } catch { }
                    try { _client?.Close(); } catch { }
                    try { _client?.Dispose(); } catch { }

                    _client = localClient;
                    _forwarder = localForwarder;
                }
                TcpClient client = localClient;
                TcpClient forwarder = localForwarder;

                Interlocked.Add(ref session.ActiveStreams, 2);
                session.TrackStreamTask(Task.Run(() => _DataInterceptor(client, forwarder, true, session, token)));
                session.TrackStreamTask(Task.Run(() => _DataInterceptor(forwarder, client, false, session, token)));
            }
            catch
            {
                localClient?.Close();
                localClient?.Dispose();
                localForwarder?.Close();
                localForwarder?.Dispose();
                if (token.IsCancellationRequested || !listener.Server.IsBound)
                    break;
                Thread.Sleep(50);
            }
        }

        try { listener.Stop(); } catch { }
    }
    private async Task _DataInterceptor(TcpClient target, TcpClient destination, bool outbound, ProxySession session, CancellationToken token)
    {
        byte[] messageBuffer = new byte[4096];
        ArrayBufferWriter<byte> packetBuffer = new(4096);
        NetworkStream? targetStream = null;
        NetworkStream? destStream = null;

        try
        {
            // Socket shutdown can race task startup; acquire streams inside the guarded block
            // so every started interceptor reaches the cleanup path and decrements ActiveStreams.
            targetStream = target.GetStream();
            destStream = destination.GetStream();

            while (!token.IsCancellationRequested && target.Connected && destination.Connected)
            {
                int read = await targetStream.ReadAsync(messageBuffer, token).ConfigureAwait(false);

                if (read == 0)
                    break;

                int offset = 0;
                while (offset < read && !token.IsCancellationRequested)
                {
                    ReadOnlySpan<byte> remaining = messageBuffer.AsSpan(offset, read - offset);
                    int zeroIdx = remaining.IndexOf((byte)0);
                    if (zeroIdx < 0)
                    {
                        if (packetBuffer.WrittenCount + remaining.Length > MaxDecompressedPacketBytes)
                            throw new InvalidDataException($"Packet frame exceeded {MaxDecompressedPacketBytes} bytes without terminator.");
                        packetBuffer.Write(remaining);
                        break;
                    }

                    if (zeroIdx == 0 && packetBuffer.WrittenCount == 0)
                    {
                        await destStream.WriteAsync(_singleZeroByte, token).ConfigureAwait(false);
                        offset++;
                        continue;
                    }

                    if (zeroIdx > 0)
                    {
                        if (packetBuffer.WrittenCount + zeroIdx > MaxDecompressedPacketBytes)
                            throw new InvalidDataException($"Packet frame exceeded {MaxDecompressedPacketBytes} bytes without terminator.");
                        packetBuffer.Write(remaining.Slice(0, zeroIdx));
                    }
                    offset += zeroIdx + 1;

                    ReadOnlySpan<byte> packetSpan = packetBuffer.WrittenSpan;
                    int rawLength = packetSpan.Length;
                    string content = Encoding.UTF8.GetString(packetSpan);
                    bool compressed = !outbound && TryUnpack(content, out content);
                    MessageInfo message = new(content);
                    if (outbound)
                    {
                        Interlocked.Increment(ref session.OutboundPackets);
                        Interlocked.Add(ref session.OutboundBytes, rawLength);
                    }
                    else
                    {
                        Interlocked.Increment(ref session.InboundPackets);
                        Interlocked.Add(ref session.InboundBytes, rawLength);
                    }

                    IInterceptor[] currentInterceptors;
                    lock (Interceptors)
                    {
                        if (Interceptors.Count == 0)
                        {
                            currentInterceptors = Array.Empty<IInterceptor>();
                        }
                        else
                        {
                            currentInterceptors = Interceptors.ToArray();
                            Array.Sort(currentInterceptors, static (a, b) => a.Priority.CompareTo(b.Priority));
                        }
                    }

                    if (currentInterceptors.Length > 0)
                    {
                        long interceptorStart = Stopwatch.GetTimestamp();
                        foreach (IInterceptor interceptor in currentInterceptors)
                        {
                            try
                            {
                                interceptor.Intercept(message, outbound);
                            }
                            catch
                            {
                                Interlocked.Increment(ref session.ForwardingExceptions);
                            }
                            Interlocked.Increment(ref session.InterceptorInvocations);
                        }
                        Interlocked.Add(ref session.InterceptorElapsedTicks, Stopwatch.GetTimestamp() - interceptorStart);
                    }

                    if (token.IsCancellationRequested || !target.Connected || !destination.Connected)
                    {
                        packetBuffer.ResetWrittenCount();
                        break;
                    }

                    if (message.Send)
                    {
                        byte[]? rentedWriteBuffer = null;
                        int writeLength;
                        if (message.Content == content)
                        {
                            writeLength = rawLength + 1;
                            rentedWriteBuffer = ArrayPool<byte>.Shared.Rent(writeLength);
                            packetBuffer.WrittenSpan.CopyTo(rentedWriteBuffer);
                            rentedWriteBuffer[rawLength] = 0;
                        }
                        else if (compressed)
                        {
                            byte[] packed = Pack(message.Content);
                            writeLength = packed.Length + 1;
                            rentedWriteBuffer = ArrayPool<byte>.Shared.Rent(writeLength);
                            packed.CopyTo(rentedWriteBuffer.AsSpan());
                            rentedWriteBuffer[packed.Length] = 0;
                        }
                        else
                        {
                            int maxByteCount = Encoding.UTF8.GetMaxByteCount(message.Content.Length);
                            rentedWriteBuffer = ArrayPool<byte>.Shared.Rent(maxByteCount + 1);
                            int encodedLen = Encoding.UTF8.GetBytes(message.Content, rentedWriteBuffer);
                            rentedWriteBuffer[encodedLen] = 0;
                            writeLength = encodedLen + 1;
                        }

                        packetBuffer.ResetWrittenCount();
                        try
                        {
                            await destStream.WriteAsync(rentedWriteBuffer.AsMemory(0, writeLength), token).ConfigureAwait(false);
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(rentedWriteBuffer);
                        }
                    }
                    else
                    {
                        packetBuffer.ResetWrittenCount();
                        Interlocked.Increment(ref session.ForwardingDrops);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            /* Cancelled */
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException)
        {
            /* Connection closed. */
        }
        catch (Exception)
        {
            Interlocked.Increment(ref session.ForwardingExceptions);
        }
        finally
        {
            Interlocked.Decrement(ref session.ActiveStreams);
            targetStream?.Dispose();
            destStream?.Dispose();
            try { target.Close(); } catch { }
            try { destination.Close(); } catch { }
        }
    }

    private void RecordDiagnosticsSummary(ProxySession session)
    {
        _diagnostics.RecordEvent("Proxy", "OutboundBytes", Interlocked.Read(ref session.OutboundBytes), "bytes");
        _diagnostics.RecordEvent("Proxy", "InboundBytes", Interlocked.Read(ref session.InboundBytes), "bytes");
        _diagnostics.RecordEvent("Proxy", "OutboundPackets", Interlocked.Read(ref session.OutboundPackets), "packets");
        _diagnostics.RecordEvent("Proxy", "InboundPackets", Interlocked.Read(ref session.InboundPackets), "packets");
        _diagnostics.RecordEvent("Proxy", "InterceptorInvocations", Interlocked.Read(ref session.InterceptorInvocations), "calls");
        long elapsedTicks = Interlocked.Read(ref session.InterceptorElapsedTicks);
        double elapsedMilliseconds = elapsedTicks * 1000d / Stopwatch.Frequency;
        _diagnostics.RecordEvent("Proxy", "InterceptorTime", elapsedMilliseconds, "ms");
        _diagnostics.RecordEvent("Proxy", "ForwardingDrops", Interlocked.Read(ref session.ForwardingDrops), "messages");
        _diagnostics.RecordEvent("Proxy", "ForwardingExceptions", Interlocked.Read(ref session.ForwardingExceptions), "exceptions");
        _diagnostics.RecordEvent("Proxy", "ActiveStreams", Interlocked.Read(ref session.ActiveStreams), "streams");
    }

    internal static bool TryUnpack(string message, out string content)
    {
        content = message;
        if (!message.StartsWith('Z'))
            return false;

        byte[]? compressed = null;
        byte[]? buffer = null;
        try
        {
            int end = message.Length;
            while (end > 1 && message[end - 1] == '=')
                end--;

            int decodedCapacity = (end - 1) * 3 / 4;
            if (decodedCapacity < 8)
                return false;

            compressed = ArrayPool<byte>.Shared.Rent(decodedCapacity);
            int bits = 0, bitCount = 0, count = 0;
            for (int i = 1; i < end; i++)
            {
                char ch = message[i];
                if (ch > 255)
                    throw new InvalidDataException("Invalid compressed packet character.");
                bits = bits << 6 | _base64Lut[ch];
                bitCount += 6;
                if (bitCount >= 8)
                {
                    bitCount -= 8;
                    compressed[count++] = (byte)(bits >> bitCount);
                }
            }

            using MemoryStream input = new(compressed, 0, count);
            using ZLibStream zlib = new(input, CompressionMode.Decompress);
            using MemoryStream output = new();
            buffer = ArrayPool<byte>.Shared.Rent(8192);
            int read;
            while ((read = zlib.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (read > MaxDecompressedPacketBytes - output.Length)
                    throw new PacketTooLargeException();
                output.Write(buffer, 0, read);
            }
            content = Encoding.UTF8.GetString(output.GetBuffer().AsSpan(0, (int)output.Length));
            return true;
        }
        catch (Exception e) when ((e is InvalidDataException or IOException) && e is not PacketTooLargeException)
        {
            // Leave malformed envelopes intact for the game to handle.
            return false;
        }
        finally
        {
            if (compressed != null)
                ArrayPool<byte>.Shared.Return(compressed);
            if (buffer != null)
                ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // Propagates to the interceptor's IOException handler so oversized packets are not forwarded.
    private sealed class PacketTooLargeException : IOException { }

    internal static byte[] Pack(string content)
    {
        using MemoryStream output = new();
        using (ZLibStream zlib = new(output, CompressionMode.Compress, leaveOpen: true))
            zlib.Write(Encoding.UTF8.GetBytes(content));
        return Encoding.ASCII.GetBytes("Z" + Convert.ToBase64String(output.ToArray()));
    }
}