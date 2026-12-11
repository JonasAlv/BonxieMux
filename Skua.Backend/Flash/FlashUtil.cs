using CommunityToolkit.Mvvm.Messaging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skua.Core.Flash;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Core.Utils;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Dynamic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using STJ = System.Text.Json;

namespace Skua.Backend.Flash;

public class FlashUtil : IFlashUtil, IRestartableGamePlayer
{
    /// <summary>
    /// Optional UI-thread dispatcher hook wired by the presentation layer so FlashCall events
    /// preserve UI-thread affinity without coupling Skua.Backend to any UI framework.
    /// </summary>
    public static Action<Action> UiPost { get; set; } = static action => action();
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    private sealed class PendingCall
    {
        public readonly ManualResetEventSlim Ready = new(false);
        public bool HasResult;
        public string? RawResult;
        public int Refs = 2;

        public void Reset()
        {
            Ready.Reset();
            HasResult = false;
            RawResult = null;
            Refs = 2;
        }
    }

    private readonly IMessenger _messenger;
    private readonly Lazy<IScriptManager> _lazyManager;
    private readonly ILogService? _logger;
    private readonly ConcurrentDictionary<int, PendingCall> _pending = new();
    private readonly ConcurrentBag<PendingCall> _pendingPool = new();
    private readonly FlashReadCache _readCache = new();
    private readonly ArrayBufferWriter<byte> _sendBuffer = new(512);
    private readonly object _sendLock = new();
    private readonly object _playerLock = new();
    private Socket? _unixListener;
    private string? _unixSocketPath;
    private Process? _player;
    private int _acceptedPlayerPid;
    private NetworkStream? _bridgeStream;
    private byte[]? _lastVisiblePayloadBytes;
    private byte[]? _lastMutedPayloadBytes;
    private byte[]? _lastResizePayloadBytes;
    private byte[]? _pendingFreeMemoryPayloadBytes;
    private volatile bool _deferHiddenUntilLoaded;
    private readonly Dictionary<string, byte[]> _lastMugetsuSettings = new(StringComparer.Ordinal);
    private int _nextId;
    private readonly BridgeStats _stats = new();

    private const int SOL_SOCKET = 1;
    private const int SO_PEERCRED = 17;

    [StructLayout(LayoutKind.Sequential)]
    private struct LinuxUcred
    {
        public int Pid;
        public uint Uid;
        public uint Gid;
    }

    [DllImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern uint geteuid();

    [DllImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int getsockopt(int sockfd, int level, int optname, out LinuxUcred optval, ref uint optlen);

    public FlashUtil(IMessenger messenger, Lazy<IScriptManager> manager, ILogService? logger = null)
    {
        _messenger = messenger;
        _lazyManager = manager;
        _logger = logger;
    }

    public event FlashCallHandler? FlashCall;

    public string? WaylandDisplay { get; set; }
    public bool IsPlayerRunning => _player is { HasExited: false };
    public bool IsBridgeClosed => _bridgeClosed;

    private volatile bool _bridgeClosed;

    public static void PreloadSwf()
    {
    }

    public void RestartGamePlayer()
    {
        _deferHiddenUntilLoaded = true;
        InitializeFlash();
    }

    public bool CanRestartClient => false;

    public void RestartClient(bool runScript)
    {
    }

    private static string SwfPath
    {
        get
        {
            string localSwf = Path.Combine(AppContext.BaseDirectory, "skua.swf");
            if (File.Exists(localSwf))
                return localSwf;
            return Path.Combine(ClientFileSources.SkuaDIR, "skua.swf");
        }
    }

    private static string PlayerPath
    {
        get
        {
            string? envBin = Environment.GetEnvironmentVariable("MUGETSU_BIN");
            if (!string.IsNullOrWhiteSpace(envBin) && File.Exists(envBin))
                return envBin;

            const string playerExe = "Mugetsu";
            bool needsV2 = !System.Runtime.Intrinsics.X86.Avx2.IsSupported;

            string playerV2Subdir = Path.Combine(AppContext.BaseDirectory, "player-x86-64-v2", playerExe);
            if (needsV2 && File.Exists(playerV2Subdir))
                return playerV2Subdir;

            string playerSubdir = Path.Combine(AppContext.BaseDirectory, "player", playerExe);
            if (File.Exists(playerSubdir))
                return playerSubdir;

            DirectoryInfo? dir = new(AppContext.BaseDirectory);
            while (dir is not null)
            {
                string playerRoot = Path.Combine(dir.FullName, "player");
                if (Directory.Exists(playerRoot))
                {
                    string? devPath = Directory
                        .EnumerateFiles(playerRoot, "Mugetsu", SearchOption.AllDirectories)
                        .FirstOrDefault(path => string.Equals(Path.GetFileName(path), playerExe, StringComparison.Ordinal));
                    if (devPath is not null)
                        return devPath;
                }
                dir = dir.Parent;
            }

            return playerSubdir;
        }
    }

    public void InitializeFlash()
    {
        if (!File.Exists(SwfPath))
            throw new FileNotFoundException($"Missing skua.swf ({SwfPath}). Build the AS3 client first so the game content can load.");
        if (!File.Exists(PlayerPath))
            throw new FileNotFoundException($"Missing the game player ({PlayerPath}). Rebuild BonxieMux so it downloads the player.");

        if (_unixListener is null)
        {
            Directory.CreateDirectory(ClientFileSources.TabsDIR);
            _unixSocketPath = Path.Combine(ClientFileSources.TabsDIR, $"bridge_{Environment.ProcessId}.sock");
            try
            {
                if (File.Exists(_unixSocketPath))
                    File.Delete(_unixSocketPath);
            }
            catch { }
            Socket unixSocket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            unixSocket.Bind(new UnixDomainSocketEndPoint(_unixSocketPath));
            try { File.SetUnixFileMode(_unixSocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            unixSocket.Listen(4);
            _unixListener = unixSocket;
            _ = Task.Run(AcceptUnixLoopAsync);
        }

        StopPlayer();
        _bridgeClosed = false;
        ProcessStartInfo start = new(PlayerPath)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("--skua-bridge");
        start.ArgumentList.Add($"unix://{_unixSocketPath}");
        start.ArgumentList.Add("--gamemode");
        start.ArgumentList.Add("off");
        string? wlDisplay = !string.IsNullOrWhiteSpace(WaylandDisplay)
            ? WaylandDisplay
            : Environment.GetEnvironmentVariable("BONXIE_WL_DISPLAY");
        if (!string.IsNullOrWhiteSpace(wlDisplay))
        {
            start.Environment["WAYLAND_DISPLAY"] = wlDisplay;
            start.Environment["SKUA_EMBEDDED"] = "1";
            start.Environment.Remove("DISPLAY");
        }
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RUFFLE_INTERP_BUDGET")))
        {
            start.Environment["RUFFLE_INTERP_BUDGET"] = "850";
        }
        string? envGraphics = Environment.GetEnvironmentVariable("MUGETSU_GRAPHICS") ??
                              Environment.GetEnvironmentVariable("SKUA_GRAPHICS");
        if (!string.IsNullOrWhiteSpace(envGraphics))
        {
            start.ArgumentList.Add("-g");
            start.ArgumentList.Add(envGraphics.Trim().ToLowerInvariant());
        }
        string? extraArgs = Environment.GetEnvironmentVariable("MUGETSU_ARGS");
        if (!string.IsNullOrWhiteSpace(extraArgs))
        {
            foreach (string arg in extraArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                start.ArgumentList.Add(arg);
        }
        start.ArgumentList.Add(SwfPath);
        Process proc = new() { StartInfo = start };
        lock (_playerLock)
        {
            if (!proc.Start())
                throw new InvalidOperationException("Failed to start game player.");
            _player = proc;
            _acceptedPlayerPid = 0;
        }
        StartMugetsuLogReader(proc);
    }

    private void StopPlayer()
    {
        Process? oldPlayer;
        lock (_playerLock)
        {
            oldPlayer = _player;
            _player = null;
            _acceptedPlayerPid = 0;
        }

        lock (_sendLock)
        {
            Interlocked.Exchange(ref _bridgeStream, null)?.Dispose();
        }

        try
        {
            if (oldPlayer is { HasExited: false })
            {
                oldPlayer.Kill(entireProcessTree: true);
                oldPlayer.WaitForExit(2000);
            }
        }
        catch { }
        oldPlayer?.Dispose();
    }

    private async Task AcceptUnixLoopAsync()
    {
        while (_unixListener is { } listener)
        {
            Socket client;
            try
            {
                client = await listener.AcceptAsync().ConfigureAwait(false);
            }
            catch
            {
                return;
            }
            _ = Task.Run(() => RunBridgeUnixAsync(client));
        }
    }

    private bool TryAuthorizeUnixBridgeClient(Socket client)
    {
        int expectedPid;
        lock (_playerLock)
        {
            if (_player is not { HasExited: false } activePlayer || _acceptedPlayerPid == activePlayer.Id)
                return false;
            expectedPid = activePlayer.Id;
        }

        uint len = (uint)Marshal.SizeOf<LinuxUcred>();
        if (getsockopt((int)client.Handle, SOL_SOCKET, SO_PEERCRED, out LinuxUcred cred, ref len) != 0)
            return false;

        if (cred.Uid != geteuid() || cred.Pid != expectedPid)
            return false;

        lock (_playerLock)
        {
            if (_player is not { HasExited: false } currentPlayer ||
                currentPlayer.Id != expectedPid ||
                _acceptedPlayerPid != 0)
            {
                return false;
            }

            _acceptedPlayerPid = expectedPid;
            return true;
        }
    }

    private async Task RunBridgeUnixAsync(Socket client)
    {
        using (client)
        {
            if (!TryAuthorizeUnixBridgeClient(client))
            {
                Trace.WriteLine("Rejected unauthorized AF_UNIX connection to Flash bridge.");
                return;
            }

            using NetworkStream stream = new(client, ownsSocket: false);
            await RunBridgeStreamAsync(stream).ConfigureAwait(false);
        }
    }

    private async Task RunBridgeStreamAsync(NetworkStream stream)
    {
        lock (_sendLock)
        {
            Interlocked.Exchange(ref _bridgeStream, null)?.Dispose();
            FailPending();
            Interlocked.Exchange(ref _bridgeStream, stream);
            try
            {
                if (_lastResizePayloadBytes != null)
                    stream.Write(_lastResizePayloadBytes);
                if (_lastVisiblePayloadBytes != null && !_deferHiddenUntilLoaded)
                    stream.Write(_lastVisiblePayloadBytes);
                if (_lastMutedPayloadBytes != null)
                    stream.Write(_lastMutedPayloadBytes);
                foreach (byte[] settingBytes in _lastMugetsuSettings.Values)
                    stream.Write(settingBytes);
                if (_pendingFreeMemoryPayloadBytes != null)
                {
                    stream.Write(_pendingFreeMemoryPayloadBytes);
                    _pendingFreeMemoryPayloadBytes = null;
                }
            }
            catch { }
        }

        try
        {
            byte[] buffer = new byte[8192];
            int filled = 0;
            while (true)
            {
                int searchStart = 0;
                while (true)
                {
                    int rel = Array.IndexOf(buffer, (byte)'\n', searchStart, filled - searchStart);
                    if (rel < 0)
                        break;

                    int lineEnd = (rel > searchStart && buffer[rel - 1] == (byte)'\r') ? rel - 1 : rel;
                    int lineLen = lineEnd - searchStart;
                    if (lineLen > 0)
                    {
                        using STJ.JsonDocument doc = STJ.JsonDocument.Parse(buffer.AsMemory(searchStart, lineLen));
                        Receive(doc.RootElement, lineLen);
                    }
                    searchStart = rel + 1;
                }

                if (searchStart > 0)
                {
                    int remaining = filled - searchStart;
                    if (remaining > 0)
                        Buffer.BlockCopy(buffer, searchStart, buffer, 0, remaining);
                    filled = remaining;
                }

                if (filled == buffer.Length)
                    Array.Resize(ref buffer, buffer.Length * 2);

                int bytesRead = await stream.ReadAsync(buffer.AsMemory(filled, buffer.Length - filled)).ConfigureAwait(false);
                if (bytesRead == 0)
                    break;
                filled += bytesRead;
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or STJ.JsonException)
        {
            Trace.WriteLine($"Game player bridge closed: {ex.Message}");
        }
        finally
        {
            if (Interlocked.CompareExchange(ref _bridgeStream, null, stream) == stream)
            {
                _bridgeClosed = true;
                FailPending();
            }
        }
    }

    private void Receive(STJ.JsonElement msg, int chars)
    {
        if (msg.TryGetProperty("id", out STJ.JsonElement idProp) && idProp.TryGetInt32(out int id))
        {
            if (_pending.TryRemove(id, out PendingCall? pending))
            {
                pending.RawResult = ExtractRawResult(msg);
                pending.HasResult = true;
                pending.Ready.Set();
                ReleasePendingCall(pending);
            }
            return;
        }

        if (!msg.TryGetProperty("ev", out STJ.JsonElement evProp))
            return;

        InvalidateReadCache();
        string function = evProp.GetString()!;
        if (function == "loaded" && _deferHiddenUntilLoaded)
        {
            _deferHiddenUntilLoaded = false;
            lock (_sendLock)
            {
                if (_lastVisiblePayloadBytes != null && _bridgeStream is { } stream)
                {
                    try { stream.Write(_lastVisiblePayloadBytes); } catch { }
                }
            }
        }
        _stats.RecordEvent(function, chars);
        object[] args = msg.TryGetProperty("args", out STJ.JsonElement argsProp) && argsProp.ValueKind == STJ.JsonValueKind.Array
            ? ConvertArgsArray(argsProp)
            : [];
        UiPost(() =>
        {
            FlashCallHandler? subscribers = FlashCall;
            if (subscribers is null)
                return;

            foreach (FlashCallHandler handler in subscribers.GetInvocationList().Cast<FlashCallHandler>())
            {
                try
                {
                    handler(function, args);
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"Flash call handler for '{function}' failed: {ex}");
                }
            }
        });
    }

    private static string? ExtractRawResult(STJ.JsonElement msg)
    {
        if (!msg.TryGetProperty("r", out STJ.JsonElement rProp))
            return null;

        return rProp.ValueKind switch
        {
            STJ.JsonValueKind.Null or STJ.JsonValueKind.Undefined => null,
            STJ.JsonValueKind.True => "true",
            STJ.JsonValueKind.False => "false",
            STJ.JsonValueKind.String => rProp.GetString(),
            _ => rProp.GetRawText()
        };
    }

    private static object[] ConvertArgsArray(STJ.JsonElement arr)
    {
        int count = arr.GetArrayLength();
        if (count == 0)
            return [];

        object[] result = new object[count];
        int i = 0;
        foreach (STJ.JsonElement item in arr.EnumerateArray())
            result[i++] = FromJsonElement(item);
        return result;
    }

    public void SendInput(object payload)
    {
        try
        {
            byte[] utf8 = STJ.JsonSerializer.SerializeToUtf8Bytes(payload);
            byte[] lineBytes = new byte[utf8.Length + 1];
            Buffer.BlockCopy(utf8, 0, lineBytes, 0, utf8.Length);
            lineBytes[utf8.Length] = (byte)'\n';

            string? input = null;
            string? settingName = null;
            using (STJ.JsonDocument doc = STJ.JsonDocument.Parse(utf8))
            {
                if (doc.RootElement.ValueKind == STJ.JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("input", out STJ.JsonElement inpEl) && inpEl.ValueKind == STJ.JsonValueKind.String)
                        input = inpEl.GetString();
                    if (input == "mugetsu_setting" && doc.RootElement.TryGetProperty("name", out STJ.JsonElement nameEl) && nameEl.ValueKind == STJ.JsonValueKind.String)
                        settingName = nameEl.GetString();
                }
            }

            lock (_sendLock)
            {
                if (input == "visible")
                    _lastVisiblePayloadBytes = lineBytes;
                else if (input == "muted")
                    _lastMutedPayloadBytes = lineBytes;
                else if (input == "resize")
                    _lastResizePayloadBytes = lineBytes;
                else if (input == "mugetsu_setting" && !string.IsNullOrEmpty(settingName))
                    _lastMugetsuSettings[settingName] = lineBytes;
                else if (input == "free_memory" && _bridgeStream is null)
                    _pendingFreeMemoryPayloadBytes = lineBytes;

                if (input == "visible" && _deferHiddenUntilLoaded)
                    return;

                if (_bridgeStream is { } stream)
                    stream.Write(lineBytes);
            }
        }
        catch { }
    }

    private void InvalidateReadCache() => _readCache.Invalidate();

    private void FailPending()
    {
        _readCache.Clear();
        foreach (int id in _pending.Keys)
        {
            if (_pending.TryRemove(id, out PendingCall? pending))
            {
                pending.HasResult = false;
                pending.RawResult = null;
                pending.Ready.Set();
                ReleasePendingCall(pending);
            }
        }
    }

    public string Call(string function, params object[] args)
    {
        return Call<string>(function, args);
    }

    public T Call<T>(string function, params object[] args)
    {
        try
        {
            object? o = Call(function, typeof(T), args);
            return o is T value ? value : GetDefaultValue<T>();
        }
        catch
        {
            return GetDefaultValue<T>();
        }
    }

    private static T GetDefaultValue<T>()
    {
        object? defaultValue = DefaultProvider.GetDefault<T>(typeof(T));
        return defaultValue is T typed ? typed : default!;
    }

    public bool TryCall<T>(string function, TimeSpan timeout, CancellationToken cancellationToken, out T? result, params object[] args)
    {
        if (TryCallInternal(function, typeof(T), timeout, cancellationToken, throwOnTimeout: false, out object? raw, args))
        {
            result = raw is T value ? value : GetDefaultValue<T>();
            return true;
        }

        result = GetDefaultValue<T>();
        return false;
    }

    public object Call(string function, Type type, params object[] args)
    {
        if (_lazyManager.Value.ShouldExit && Thread.CurrentThread.Name == "Script Thread")
            _lazyManager.Value.ScriptCts?.Token.ThrowIfCancellationRequested();

        try
        {
            TryCallInternal(function, type, CallTimeout, CancellationToken.None, throwOnTimeout: true, out object? value, args);
            return value!;
        }
        catch (Exception e)
        {
            if (function != "isKicked")
            {
                object[] safeArgs = string.Equals(function, "login", StringComparison.OrdinalIgnoreCase)
                    ? args.Select((a, idx) => idx > 0 ? (object)"***" : a).ToArray()
                    : args;
                _messenger.Send<FlashErrorMessage>(new(e, function, safeArgs));
            }
            return default!;
        }
    }

    private PendingCall RentPendingCall()
    {
        if (_pendingPool.TryTake(out PendingCall? pending))
        {
            pending.Reset();
            return pending;
        }
        return new PendingCall();
    }

    private void ReleasePendingCall(PendingCall pending)
    {
        if (Interlocked.Decrement(ref pending.Refs) == 0)
            ReturnPendingCall(pending);
    }

    private void ReturnPendingCall(PendingCall pending)
    {
        if (_pendingPool.Count < 16)
            _pendingPool.Add(pending);
        else
            pending.Ready.Dispose();
    }

    private bool TryCallInternal(
        string function,
        Type type,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        bool throwOnTimeout,
        out object? value,
        params object[] args)
    {
        value = default;
        if (cancellationToken.IsCancellationRequested || _bridgeStream is null)
            return false;

        long startTimestamp = Stopwatch.GetTimestamp();
        bool cacheable = FlashReadCache.TryGetKey(function, args, out FlashReadCacheKey cacheKey, out long cacheTtlTicks);
        if (cacheable)
        {
            if (_readCache.TryGet(cacheKey, startTimestamp, out string? cachedRaw))
            {
                if (_stats.Enabled)
                {
                    string statKey = function.StartsWith("getGameObject", StringComparison.Ordinal) && args.Length > 0 && args[0] is string path
                        ? $"{function} {path}"
                        : function;
                    _stats.RecordCall(statKey, startTimestamp, cachedRaw?.Length ?? 0);
                }

                try
                {
                    value = cachedRaw is null ? default : Convert.ChangeType(cachedRaw, type, CultureInfo.InvariantCulture);
                    return true;
                }
                catch when (!throwOnTimeout)
                {
                    value = default;
                    return false;
                }
            }
        }
        else
        {
            InvalidateReadCache();
        }

        long callEpoch = cacheable ? _readCache.CurrentEpoch : 0;
        int id = Interlocked.Increment(ref _nextId);
        PendingCall pending = RentPendingCall();
        _pending[id] = pending;
        bool hasResult = false;
        string? result = null;
        try
        {
            lock (_sendLock)
            {
                if (_bridgeStream is not { } stream)
                    return false;

                _sendBuffer.Clear();
                using (STJ.Utf8JsonWriter writer = new(_sendBuffer))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("id", id);
                    writer.WriteString("name", function);
                    writer.WritePropertyName("args");
                    writer.WriteStartArray();
                    for (int i = 0; i < args.Length; i++)
                        WriteJsArg(writer, args[i]);
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }
                Span<byte> nl = _sendBuffer.GetSpan(1);
                nl[0] = (byte)'\n';
                _sendBuffer.Advance(1);
                try
                {
                    stream.Write(_sendBuffer.WrittenSpan);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    if (throwOnTimeout)
                        throw new TimeoutException("The game player bridge disconnected before the call could be sent.", ex);
                    return false;
                }
            }

            bool completed;
            try
            {
                completed = pending.Ready.Wait((int)Math.Max(1, timeout.TotalMilliseconds), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            if (!completed)
            {
                if (throwOnTimeout)
                    throw new TimeoutException($"No answer from the game player within {timeout.TotalSeconds}s.");
                return false;
            }

            hasResult = pending.HasResult;
            result = pending.RawResult;
        }
        finally
        {
            if (_pending.TryRemove(id, out _))
                ReleasePendingCall(pending);
            ReleasePendingCall(pending);
        }

        if (!hasResult)
            return false;

        if (!cacheable)
        {
            InvalidateReadCache();
        }
        else
        {
            _readCache.StoreIfEpochMatches(cacheKey, callEpoch, cacheTtlTicks, result);
        }

        if (_stats.Enabled)
        {
            string key = function.StartsWith("getGameObject", StringComparison.Ordinal) && args.Length > 0 && args[0] is string path
                ? $"{function} {path}"
                : function;
            _stats.RecordCall(key, startTimestamp, result?.Length ?? 0);
        }
        try
        {
            value = result is null ? default : Convert.ChangeType(result, type, CultureInfo.InvariantCulture);
            return true;
        }
        catch when (!throwOnTimeout)
        {
            value = default;
            return false;
        }
    }

    private static void WriteJsArg(STJ.Utf8JsonWriter writer, object? o)
    {
        switch (o)
        {
            case null:
                writer.WriteNullValue();
                break;
            case bool b:
                writer.WriteBooleanValue(b);
                break;
            case int i:
                writer.WriteNumberValue(i);
                break;
            case long l:
                writer.WriteNumberValue(l);
                break;
            case double d:
                writer.WriteNumberValue(d);
                break;
            case float f:
                writer.WriteNumberValue(f);
                break;
            case string s:
                writer.WriteStringValue(s);
                break;
            case IDictionary<string, object?> dict:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, object?> kvp in dict)
                {
                    writer.WritePropertyName(kvp.Key);
                    WriteJsArg(writer, kvp.Value);
                }
                writer.WriteEndObject();
                break;
            case Array a:
                writer.WriteStartArray();
                for (int i = 0; i < a.Length; i++)
                    WriteJsArg(writer, a.GetValue(i));
                writer.WriteEndArray();
                break;
            default:
                writer.WriteStringValue(o.ToString());
                break;
        }
    }

    private static object FromJsonElement(STJ.JsonElement t)
    {
        switch (t.ValueKind)
        {
            case STJ.JsonValueKind.Number:
                return t.TryGetInt32(out int i) ? i : (float)t.GetDouble();

            case STJ.JsonValueKind.True:
                return true;

            case STJ.JsonValueKind.False:
                return false;

            case STJ.JsonValueKind.Null:
            case STJ.JsonValueKind.Undefined:
                return null!;

            case STJ.JsonValueKind.Array:
                return ConvertArgsArray(t);

            case STJ.JsonValueKind.Object:
                IDictionary<string, object> d = new ExpandoObject();
                foreach (STJ.JsonProperty p in t.EnumerateObject())
                    d[p.Name] = FromJsonElement(p.Value);
                return d;

            default:
                return t.GetString()!;
        }
    }

    public object FromFlashXml(XElement el)
    {
        switch (el.Name.ToString())
        {
            case "number":
                return int.TryParse(el.Value, out int i) ? i : float.TryParse(el.Value, out float f) ? f : 0;

            case "true":
                return true;

            case "false":
                return false;

            case "null":
                return null!;

            case "array":
                return el.Elements().Select(e => FromFlashXml(e)).ToArray();

            case "object":
                dynamic d = new ExpandoObject();
                el.Elements().ForEach(e => d[e.Attribute("id")!.Value] = FromFlashXml(e.Elements().First()));
                return d;

            default:
                return el.Value;
        }
    }

    public IFlashObject<T> CreateFlashObject<T>(string path)
    {
        return new FlashObject<T>(Call<int>("lnkCreate", path), this);
    }

    private void StartMugetsuLogReader(Process proc)
    {
        _ = Task.Run(() => PumpMugetsuStreamAsync(proc.StandardOutput, Console.Out));
        _ = Task.Run(() => PumpMugetsuStreamAsync(proc.StandardError, Console.Error));
    }

    private async Task PumpMugetsuStreamAsync(StreamReader reader, TextWriter echo)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                try { echo.WriteLine(line); } catch { }
                _logger?.MugetsuLog(line);
            }
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        catch (IOException) { }
    }

    public void Dispose()
    {
        StopPlayer();
        _bridgeClosed = false;
        try { _unixListener?.Dispose(); } catch { }
        _unixListener = null;
        if (!string.IsNullOrEmpty(_unixSocketPath))
        {
            try
            {
                if (File.Exists(_unixSocketPath))
                    File.Delete(_unixSocketPath);
            }
            catch { }
            _unixSocketPath = null;
        }
        Interlocked.Exchange(ref _bridgeStream, null)?.Dispose();
        FailPending();
        while (_pendingPool.TryTake(out PendingCall? pooled))
            pooled.Ready.Dispose();
        _stats.Dispose();
    }
}
