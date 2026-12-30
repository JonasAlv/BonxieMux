using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Newtonsoft.Json;
using Skua.Core.Flash;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models.Servers;
using Skua.Core.Utils;
using System.Diagnostics;

namespace Skua.Core.Scripts;

public partial class ScriptServers : ObservableRecipient, IScriptServers
{
    public ScriptServers(
        Lazy<IFlashUtil> flash,
        Lazy<IScriptPlayer> player,
        Lazy<IScriptWait> wait,
        Lazy<IScriptOption> options,
        Lazy<IScriptBotStats> stats,
        Lazy<IScriptManager> manager,
        Lazy<ILogService> logger)
    {
        _lazyFlash = flash;
        _lazyPlayer = player;
        _lazyWait = wait;
        _lazyOptions = options;
        _lazyStats = stats;
        _lazyManager = manager;
        _lazyLogger = logger;
    }

    private readonly Lazy<IFlashUtil> _lazyFlash;
    private readonly Lazy<IScriptPlayer> _lazyPlayer;
    private readonly Lazy<IScriptWait> _lazyWait;
    private readonly Lazy<IScriptOption> _lazyOptions;
    private readonly Lazy<IScriptBotStats> _lazyStats;
    private readonly Lazy<IScriptManager> _lazyManager;
    private readonly Lazy<ILogService> _lazyLogger;

    private IFlashUtil Flash => _lazyFlash.Value;
    private IScriptPlayer Player => _lazyPlayer.Value;
    private IScriptWait Wait => _lazyWait.Value;
    private IScriptOption Options => _lazyOptions.Value;
    private IScriptBotStats Stats => _lazyStats.Value;
    private IScriptManager Manager => _lazyManager.Value;
    private ILogService Logger => _lazyLogger.Value;

    private readonly object _loginInfoLock = new();
    private bool _loginInfoSetted = false;
    private volatile bool _accountLockoutDetected;
    private string _username = string.Empty;
    private string _password = string.Empty;

    public string LastIP { get; set; } = string.Empty;

    public string? CurrentLoginServer { get; set; }

    private static readonly TimeSpan StalledServerCooldown = TimeSpan.FromMinutes(3);
    private readonly Dictionary<string, DateTime> _stalledServers = new(StringComparer.OrdinalIgnoreCase);

    public void MarkServerStalled(string? serverName)
    {
        if (string.IsNullOrWhiteSpace(serverName))
            return;
        lock (_stalledServers)
            _stalledServers[serverName] = DateTime.UtcNow;
        ReloginLog($"Avoiding {serverName} for {StalledServerCooldown.TotalMinutes:0} minutes (login got stuck there).");
    }

    private List<string> RecentlyStalledServers()
    {
        lock (_stalledServers)
        {
            DateTime cutoff = DateTime.UtcNow - StalledServerCooldown;
            foreach (string old in _stalledServers.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList())
                _stalledServers.Remove(old);
            return _stalledServers.Keys.ToList();
        }
    }

    public bool RememberLoginInfo()
    {
        lock (_loginInfoLock)
        {
            if (_loginInfoSetted)
                return true;
        }
        string? username = Player.Username;
        string? password = Player.Password;
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password)
            || username == "loginInfo.strUsername" || password == "loginInfo.strPassword")
            return false;
        SetLoginInfo(username, password);
        return true;
    }
    public string LastName { get; set; } = string.Empty;
    public bool IsIntentionalLogout { get; set; }
    public string? CachedUsername
    {
        get
        {
            lock (_loginInfoLock)
            {
                if (_loginInfoSetted && !string.IsNullOrWhiteSpace(_username))
                    return _username;
            }
            return !string.IsNullOrWhiteSpace(Player.Username) && Player.Username != "loginInfo.strUsername" ? Player.Username : null;
        }
    }

    // Flash Objects Binding

    [ObjectBinding("serialCmd.servers")]
    private List<Server> _serverList = new();

    [ObservableProperty]
    [NotifyPropertyChangedRecipients]
    private List<Server> _cachedServers = new();

    // Flash Methods Binding

    [MethodCallBinding("login", RunMethodPre = true, GameFunction = true)]
    private void _login(string username, string password)
    {
        Logger.SetAccountName(username);
        IsIntentionalLogout = false;
        UserLoggedOut = false;
    }

    public bool UserLoggedOut { get; set; }

    public void LogoutForRelogin() => LogoutCore(isInternal: true);

    private long _logoutStartedAt = long.MinValue;
    private CancellationTokenSource? _reloginStop;
    private int _logouts;

    public bool IsLogoutInProgress
    {
        get
        {
            long started = Volatile.Read(ref _logoutStartedAt);
            return started != long.MinValue && Environment.TickCount64 - started < 5000;
        }
    }

    public void Logout() => LogoutCore(isInternal: false);

    private void LogoutCore(bool isInternal)
    {
        IsIntentionalLogout = true;
        Volatile.Write(ref _logoutStartedAt, Environment.TickCount64);
        if (!isInternal)
        {
            UserLoggedOut = true;
            Interlocked.Increment(ref _logouts);
            _ = Volatile.Read(ref _reloginStop)?.CancelAsync();
        }
        try
        {
            Flash.CallGameFunction("logout");
        }
        finally
        {
            IsIntentionalLogout = true;
            Volatile.Write(ref _logoutStartedAt, Environment.TickCount64);
            if (!isInternal)
                UserLoggedOut = true;
        }
        CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger.Default.Send<Skua.Core.Messaging.LogoutRequestedMessage, int>(new(), (int)Skua.Core.Messaging.MessageChannels.GameEvents);
        DisconnectToLogin();
    }

    public void DisconnectForRelogin()
    {
        IsIntentionalLogout = false;
        DisconnectToLogin();
    }

    private void DisconnectToLogin()
    {
        try
        {
            Flash.Call("resetConnectionState");
        }
        catch { }

        try
        {
            if (IsConnected)
                Flash.CallGameFunction("sfc.disconnect");
        }
        catch { }

        try
        {
            Flash.Call("killLoginModals");
        }
        catch { }

        try
        {
            Flash.CallGameFunction("gotoAndPlay", "Login");
        }
        catch { }
    }

    private readonly SemaphoreSlim _serversGate = new(1, 1);

    private bool WaitForConnect()
    {
        IsIntentionalLogout = false;
        Wait.ForTrue(() => !Manager.ShouldExit && Player.Playing && Flash.IsWorldLoaded, Options.LoginTimeout / 100);
        return Player.Playing;
    }

    [MethodCallBinding("connectTo", RunMethodPost = true, GameFunction = true)]
    private bool _connectIP(string ip) => WaitForConnect();

    [MethodCallBinding("connectTo", RunMethodPost = true, GameFunction = true)]
    private bool _connectIP(string ip, int port) => WaitForConnect();

    [MethodCallBinding("connectToServer", RunMethodPost = true)]
    private bool _connectToServer(string server) => WaitForConnect();

    [ObjectBinding("sfc.isConnected", RequireNotNull = "sfc", Default = "false")]
    private bool _isConnected;

    public void Login()
    {
        IsIntentionalLogout = false;
        Login(Player.Username, Player.Password);
    }

    public async ValueTask<List<Server>> GetServers(bool forceUpdate = false)
    {
        List<Server> existing = CachedServers;
        if (existing.Count > 0 && !forceUpdate)
            return existing;

        await _serversGate.WaitAsync().ConfigureAwait(false);
        try
        {
            existing = CachedServers;
            if (existing.Count > 0 && !forceUpdate)
                return existing;

            string response = await ValidatedHttpExtensions.GetStringAsync(HttpClients.GetAQContent,
                "https://content.aq.com/game/api/data/servers")
                .ConfigureAwait(false);

            List<Server>? servers = JsonConvert.DeserializeObject<List<Server>>(response);
            if (servers == null || servers.Count == 0)
                return new();

            CachedServers = servers;
            return servers;
        }
        catch
        {
            return new();
        }
        finally
        {
            _serversGate.Release();
        }
    }

    public void SetLoginInfo(string username, string password)
    {
        lock (_loginInfoLock)
        {
            _username = username;
            _password = password;
            _loginInfoSetted = true;
        }
    }

    private bool TryGetCredentials(out string username, out string password)
    {
        lock (_loginInfoLock)
        {
            if (_loginInfoSetted)
            {
                username = _username;
                password = _password;
                return true;
            }
        }
        username = string.Empty;
        password = string.Empty;
        return false;
    }

    public bool Reconnect(string serverName, int loginDelay = 2000)
    {
        Login(Player.Username, Player.Password);
        Thread.Sleep(loginDelay);
        return ((IScriptServers)this).Connect(serverName);
    }

    public bool Reconnect(Server server, int loginDelay = 2000)
    {
        Login(Player.Username, Player.Password);
        Thread.Sleep(loginDelay);
        return ((IScriptServers)this).Connect(server);
    }

    private void ReloginLog(string message)
    {
        Logger.ScriptLog($"[Relogin] {message}");
    }
    private static bool IsValidReloginServerData(Server server)
    {
        return !string.IsNullOrWhiteSpace(server.Name) && !string.IsNullOrWhiteSpace(server.IP);
    }

    private static bool IsServerFull(Server server)
    {
        return server.MaxPlayers > 0 && server.PlayerCount >= server.MaxPlayers;
    }

    private bool IsNonMemberAccount()
    {
        int loginUpgradeDays = Flash.GetGameObjectStatic<int>("objLogin.iUpgDays", int.MinValue);
        if (loginUpgradeDays != int.MinValue)
            return loginUpgradeDays < 0;

        int worldUpgradeDays = Flash.GetGameObject<int>("world.myAvatar.objData.iUpgDays", int.MinValue);
        if (worldUpgradeDays != int.MinValue)
            return worldUpgradeDays < 0;

        return false;
    }

    private static bool IsServerBlacklistedForRelogin(Server server, bool isNonMemberAccount)
    {
        if (!IsValidReloginServerData(server))
            return true;
        string serverName = server.Name ?? string.Empty;
        bool memberOnly = server.Upgrade && isNonMemberAccount;
        return !server.Online
            || serverName.Contains("Test", StringComparison.OrdinalIgnoreCase)
            || IsServerFull(server)
            || memberOnly;
    }

    private string? GetBlacklistReason(Server server)
    {
        if (!IsValidReloginServerData(server))
            return "invalid";
        if (!server.Online)
            return "offline";
        if ((server.Name ?? string.Empty).Contains("Test", StringComparison.OrdinalIgnoreCase))
            return "test server";
        if (IsServerFull(server))
            return "full";
        if (server.Upgrade && IsNonMemberAccount())
            return "member-only";
        return null;
    }

    private List<Server> BuildReloginCandidates()
    {
        List<Server> candidates = new();
        bool isNonMemberAccount = IsNonMemberAccount();
        AddReloginCandidates(candidates, CachedServers, isNonMemberAccount);
        AddReloginCandidates(candidates, ServerList, isNonMemberAccount);
        return candidates;
    }

    private void RefreshServersSync()
    {
        try
        {
            if (CachedServers.Count == 0)
            {
                GetServers(true).AsTask().GetAwaiter().GetResult();
                ReloginLog($"Refreshed server list ({CachedServers.Count} servers from API).");
            }
        }
        catch
        {
            ReloginLog("Failed to refresh server list; using existing cache.");
        }
    }

    private void AddReloginCandidates(List<Server> candidates, List<Server>? source, bool isNonMemberAccount)
    {
        if (source is null)
            return;

        foreach (Server server in source.ToArray())
        {
            if (server is null || IsServerBlacklistedForRelogin(server, isNonMemberAccount))
                continue;

            if (candidates.Exists(x => string.Equals(x.Name, server.Name, StringComparison.OrdinalIgnoreCase)))
                continue;

            candidates.Add(server);
        }
    }

    private static Server? FindByName(List<Server> candidates, string? serverName, bool exactMatch, HashSet<string>? attemptedServers = null)
    {
        if (string.IsNullOrWhiteSpace(serverName))
            return null;

        if (exactMatch)
        {
            return candidates.Find(x =>
                string.Equals(x.Name, serverName, StringComparison.OrdinalIgnoreCase)
                && (attemptedServers is null || !attemptedServers.Contains(x.Name ?? string.Empty)));
        }

        return candidates.Find(x =>
            (x.Name ?? string.Empty).Contains(serverName, StringComparison.OrdinalIgnoreCase)
            && (attemptedServers is null || !attemptedServers.Contains(x.Name ?? string.Empty)));
    }

    // Not on IScriptOption, so anything that isn't the concrete ScriptOption counts as off
    private bool ReloginFallbackEnabled => Options is ScriptOption { ReloginFallback: true };

    private Server? SelectReloginServer(string? preferredName = null, HashSet<string>? attemptedServers = null)
    {
        List<Server> candidates = BuildReloginCandidates();
        if (candidates.Count == 0)
            return null;

        HashSet<string> triedServers = attemptedServers ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!ReloginFallbackEnabled)
        {
            // Without the Relogin Fallback option there is no hop to whichever server is free:
            // avoid servers that just stalled/restarted during their cooldown so the caller waits instead of hammering them.
            HashSet<string> stalled = new(RecentlyStalledServers(), StringComparer.OrdinalIgnoreCase);
            Server? preferredServer = FindByName(candidates, preferredName, true, stalled);
            if (preferredServer is null && Options.AutoReloginAny)
                preferredServer = candidates.Find(x => x.IP != LastIP && !triedServers.Contains(x.Name ?? string.Empty) && !stalled.Contains(x.Name ?? string.Empty));
            return preferredServer ?? FindByName(candidates, Options.ReloginServer, true, stalled);
        }

        // Servers where a login just got stuck count as tried, as long as some other server is left.
        HashSet<string> avoid = new(triedServers, StringComparer.OrdinalIgnoreCase);
        foreach (string stalled in RecentlyStalledServers())
            avoid.Add(stalled);
        if (!candidates.Exists(x => !avoid.Contains(x.Name ?? string.Empty)))
            avoid = triedServers;

        Server? selectedServer = FindByName(candidates, preferredName, true, avoid);
        if (selectedServer is not null)
            return selectedServer;

        if (Options.AutoReloginAny)
        {
            selectedServer = candidates.Find(x => x.IP != LastIP && !avoid.Contains(x.Name ?? string.Empty));
            if (selectedServer is not null)
                return selectedServer;
        }

        selectedServer = FindByName(candidates, Options.ReloginServer, true, avoid);
        if (selectedServer is not null)
            return selectedServer;

        selectedServer = candidates.Find(x => !avoid.Contains(x.Name ?? string.Empty));
        if (selectedServer is not null)
            return selectedServer;

        if (attemptedServers is not null)
            attemptedServers.Clear();

        selectedServer = FindByName(candidates, preferredName, true);
        if (selectedServer is not null)
            return selectedServer;

        if (Options.AutoReloginAny)
        {
            selectedServer = candidates.Find(x => x.IP != LastIP);
            if (selectedServer is not null)
                return selectedServer;
        }

        selectedServer = FindByName(candidates, Options.ReloginServer, true);
        if (selectedServer is not null)
            return selectedServer;

        return candidates[0];
    }

    private Server? SelectReloginServerByName(string serverName, bool exactMatch, HashSet<string>? attemptedServers = null)
    {
        List<Server> candidates = BuildReloginCandidates();
        Server? selectedServer = FindByName(candidates, serverName, exactMatch, attemptedServers);
        if (selectedServer is not null)
            return selectedServer;

        return SelectReloginServer(serverName, attemptedServers);
    }

    public bool Relogin(Server? server = null)
    {
        RefreshServersSync();
        Server? reloginServer = server;
        if (reloginServer is not null)
        {
            string? blacklistReason = GetBlacklistReason(reloginServer);
            if (blacklistReason is not null)
            {
                ReloginLog($"Skipping requested server {reloginServer.Name} ({blacklistReason}).");
                reloginServer = null;
            }
        }

        if (reloginServer is null)
            reloginServer = SelectReloginServer();
        if (reloginServer is null)
        {
            ReloginLog("No eligible relogin server found.");
            return false;
        }

        return ReloginIP(reloginServer.IP);
    }

    public bool ReloginIP(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip))
        {
            ReloginLog("Cannot relogin: empty server IP.");
            return false;
        }
        bool autoRelogSwitch = Options.AutoRelogin;
        Options.AutoRelogin = false;
        try
        {
            ReloginLog($"Relogging using IP {ip}.");
            StrongReferenceMessenger.Default.Send<LogoutRequestedMessage, int>(new(), (int)MessageChannels.GameEvents);

            Thread.Sleep(2000);
            StrongReferenceMessenger.Default.Send<LogoutMessage, int>((int)MessageChannels.GameEvents);
            DisconnectForRelogin();

            Stats.Relogins++;
            if (TryGetCredentials(out string user, out string pass))
                Login(user, pass);
            else
                Login(Player.Username, Player.Password);

            ReloginLog($"Waiting for server list screen before connecting to IP {ip}...");
            if (!Task.Run(() => WaitForServerListReady(CancellationToken.None)).GetAwaiter().GetResult())
            {
                ReloginLog($"Authentication timed out or froze while connecting to IP {ip}.");
                return false;
            }

            Thread.Sleep(100);
            try { Flash.Call("loadPolicyFile", ip, 5588); } catch { }
            try { Flash.Call("killLoginModals"); } catch { }
            ConnectIP(ip);
            bool connected = Player.Playing;
            ReloginLog(connected ? "Relogin by IP successful." : "Relogin by IP failed.");
            return connected;
        }
        finally
        {
            Options.AutoRelogin = autoRelogSwitch;
        }
    }

    public bool Relogin(string serverName)
    {
        if (string.IsNullOrWhiteSpace(serverName))
        {
            ReloginLog("Cannot relogin: empty server name.");
            return false;
        }
        RefreshServersSync();
        Server? requestedServer = CachedServers.ToArray().FirstOrDefault(x => (x.Name ?? string.Empty).Contains(serverName, StringComparison.OrdinalIgnoreCase))
            ?? ServerList.ToArray().FirstOrDefault(x => (x.Name ?? string.Empty).Contains(serverName, StringComparison.OrdinalIgnoreCase));
        if (requestedServer is not null)
        {
            string? blacklistReason = GetBlacklistReason(requestedServer);
            if (blacklistReason is not null)
                ReloginLog($"Server {requestedServer.Name} is excluded ({blacklistReason}), selecting fallback.");
        }

        Server? server = SelectReloginServerByName(serverName, false) ?? SelectReloginServer();
        if (server is null)
        {
            ReloginLog("No eligible relogin server found.");
            return false;
        }
        bool autoRelogSwitch = Options.AutoRelogin;
        Options.AutoRelogin = false;
        try
        {
            ReloginLog($"Relogging on server {server.Name} [{server.PlayerCount}/{server.MaxPlayers}].");
            CurrentLoginServer = server.Name;

            StrongReferenceMessenger.Default.Send<LogoutRequestedMessage, int>(new(), (int)MessageChannels.GameEvents);
            StrongReferenceMessenger.Default.Send<LogoutMessage, int>((int)MessageChannels.GameEvents);
            DisconnectForRelogin();
            Stats.Relogins++;

            if (TryGetCredentials(out string user, out string pass))
                Login(user, pass);
            else
                Login(Player.Username, Player.Password);

            ReloginLog($"Waiting for server list screen before connecting to {server.Name}...");
            if (!Task.Run(() => WaitForServerListReady(CancellationToken.None)).GetAwaiter().GetResult())
            {
                ReloginLog($"Authentication timed out or froze while connecting to {server.Name}.");
                return false;
            }

            Thread.Sleep(100);
            int port = server.Port > 0 ? server.Port : 5588;
            try { Flash.Call("loadPolicyFile", server.IP, port); } catch { }
            try { Flash.Call("killLoginModals"); } catch { }
            ConnectToServer(JsonConvert.SerializeObject(server));
            bool connected = Player.Playing;
            ReloginLog(connected ? $"Relogin successful on {server.Name}." : $"Relogin failed on {server.Name}.");
            return connected;
        }
        finally
        {
            Options.AutoRelogin = autoRelogSwitch;
        }
    }

    public bool EnsureRelogin(string serverName)
    {
        return Task.Run(() => EnsureRelogin(serverName, CancellationToken.None)).GetAwaiter().GetResult();
    }

    public string? PreferredReloginServer { get; set; }

    public async Task<bool> EnsureRelogin(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await WaitForPlayerBridgeAsync(token).ConfigureAwait(false);
        IsIntentionalLogout = false;
        await GetServers(true);
        token.ThrowIfCancellationRequested();
        // Back to the server the account was on (the stuck-server list still applies).
        Server? server = SelectReloginServer(Options.AutoReloginAny ? null : PreferredReloginServer);
        string? preferredName = server?.Name;
        if (server is null)
        {
            if (ReloginFallbackEnabled)
            {
                ReloginLog("No eligible servers available for auto relogin.");
                return false;
            }

            // Without the fallback the Relogin Server being full or offline is expected: keep trying for it
            preferredName = Options.ReloginServer;
            ReloginLog($"Relogin server {preferredName} is not eligible right now; retrying until it is or the tries run out.");
        }
        else
        {
            ReloginLog($"Auto relogin started. Preferred server: {server.Name}.");
        }

        return await EnsureLogin(preferredName, token);
    }

    public async Task<bool> EnsureRelogin(string serverName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await WaitForPlayerBridgeAsync(token).ConfigureAwait(false);
        IsIntentionalLogout = false;
        await GetServers(true);
        token.ThrowIfCancellationRequested();
        Server? server = SelectReloginServerByName(serverName, true) ?? SelectReloginServer();
        if (server is null && ReloginFallbackEnabled)
        {
            ReloginLog($"No eligible servers available for requested relogin target {serverName}.");
            return false;
        }

        // Without the fallback the requested server stays the target for every retry, eligible now or not
        string? preferredName = ReloginFallbackEnabled ? server?.Name : serverName;
        if (server is null)
            ReloginLog($"Requested relogin target {serverName} is not eligible right now; retrying until it is or the tries run out.");
        else
            ReloginLog($"Auto relogin started for target {serverName}. Preferred server: {server.Name}.");

        return await EnsureLogin(preferredName, token);
    }

    private async Task WaitForPlayerBridgeAsync(CancellationToken token)
    {
        if (Flash is not IRestartableGamePlayer rp || (rp.IsPlayerRunning && !rp.IsBridgeClosed))
            return;

        ReloginLog("Waiting for game player bridge to be restored before relogin...");
        for (int i = 0; i < 120 && (!rp.IsPlayerRunning || rp.IsBridgeClosed); i++)
            await Task.Delay(500, token).ConfigureAwait(false);
    }

    private async Task WaitReloginDelay(CancellationToken token)
    {
        if (Options.ReloginTryDelay <= 0)
            return;

        int jitter = Random.Shared.Next(400, 1000);
        await Task.Delay(Options.ReloginTryDelay + jitter, token).ConfigureAwait(false);
    }

    private bool IsServerListScreenReady()
    {
        bool loginVisible = Flash.GetGameObject<bool>("mcLogin.visible", false);
        bool serverListExists = !Flash.IsNull("mcLogin.sl.iList");
        int serverEntries = Flash.GetGameObject<int>("mcLogin.sl.iList.numChildren", 0);
        return loginVisible && serverListExists && serverEntries > 0 && ServerList.ToArray().Any(IsValidReloginServerData);
    }

    private async Task<bool> WaitForServerListReady(CancellationToken token)
    {
        // Enforce a hard watchdog limit (max 15 seconds) so client never hangs indefinitely on server list
        int timeoutMs = Math.Min(15000, Options.LoginTimeout > 0 ? Options.LoginTimeout : 15000);
        using CancellationTokenSource waitServerList = new(timeoutMs);
        try
        {
            while (!token.IsCancellationRequested && !Manager.ShouldExit && !waitServerList.IsCancellationRequested)
            {
                // Early modal check: detect error dialogs ("Account already logged in", "Invalid username", "Connection lost")
                string? modalText = Flash.Call<string>("getActiveModalMessage");
                if (!string.IsNullOrWhiteSpace(modalText) && modalText != "null")
                {
                    string trimmedModal = modalText.Trim();
                    if (trimmedModal.Contains("banned", StringComparison.OrdinalIgnoreCase) ||
                        trimmedModal.Contains("disabled", StringComparison.OrdinalIgnoreCase))
                    {
                        ReloginLog($"FATAL: Account lockout detected ('{trimmedModal}'). Halting auto re-login loop.");
                        IsIntentionalLogout = true;
                        _accountLockoutDetected = true;
                        return false;
                    }

                    ReloginLog($"Login modal warning detected: '{trimmedModal}'. Clearing dialog.");
                    try { Flash.Call("killLoginModals"); } catch { }
                    return false;
                }

                if (IsServerListScreenReady())
                {
                    try { Flash.Call("loadPolicyFiles"); } catch { }
                    return true;
                }

                await Task.Delay(250, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReloginLog($"WaitForServerListReady error: {ex.Message}");
        }
        token.ThrowIfCancellationRequested();
        if (_accountLockoutDetected)
            return false;

        bool success = false;
        try
        {
            success = IsServerListScreenReady();
        }
        catch (Exception ex)
        {
            ReloginLog($"WaitForServerListReady final check error: {ex.Message}");
        }
        if (success)
        {
            try { Flash.Call("loadPolicyFiles"); } catch { }
        }
        else if (!_accountLockoutDetected && !Player.Playing)
        {
            ReloginLog("Server list screen failed to load (authentication timeout or modal lock). Resetting login UI.");
            try
            {
                Flash.Call("killLoginModals");
                Flash.Call("resetConnectionState");
                Flash.CallGameFunction("gotoAndPlay", "Login");
            }
            catch { }
        }
        return success;
    }

    private readonly SemaphoreSlim _loginGate = new(1, 1);
    private int _loginLoops;
    private bool _entryConnected;
    private static readonly TimeSpan _connectLimit = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan _worldLoadLimit = TimeSpan.FromSeconds(45);
    private const int MaxPreferredFailures = 4;

    public bool IsReloginInProgress => Volatile.Read(ref _loginLoops) > 0;

    public static bool KeepPreferredServer(int failuresOnPreferred, int reloginTries, bool connected)
        => failuresOnPreferred < (connected ? 2 : Math.Clamp(reloginTries - 1, 2, MaxPreferredFailures));

    public static bool IsLoginWaitAllowed(TimeSpan elapsed, bool isConnected, int loginTimeoutMs)
    {
        if (!isConnected)
            return elapsed < _connectLimit;

        TimeSpan chosen = TimeSpan.FromMilliseconds(loginTimeoutMs);
        return elapsed < (chosen > _worldLoadLimit ? chosen : _worldLoadLimit);
    }

    private async Task<bool> WaitForGameEntry(CancellationToken token)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        bool wasConnected = false;
        _entryConnected = false;
        TimeSpan? lostAt = null;
        try
        {
            while (!(Player.Playing && Flash.IsWorldLoaded) && !token.IsCancellationRequested && !Manager.ShouldExit)
            {
                bool connected = IsConnected;
                if (!IsLoginWaitAllowed(elapsed.Elapsed, connected || wasConnected, Options.LoginTimeout))
                    break;

                if (connected)
                {
                    wasConnected = _entryConnected = true;
                    lostAt = null;
                }
                else if (wasConnected)
                {
                    lostAt ??= elapsed.Elapsed;
                    if (elapsed.Elapsed - lostAt > TimeSpan.FromSeconds(2))
                    {
                        ReloginLog("The server closed the connection during the login.");
                        break;
                    }
                }

                string connDetail = Flash.IsNull("mcConnDetail.stage") ? "null" : (Flash.GetGameObject("mcConnDetail.txtDetail.text", "null") ?? "null");
                if (connDetail.Contains("lost") || connDetail.Contains("banned") || connDetail.Contains("closed"))
                {
                    ReloginLog($"Connection dropped during world entry: {connDetail}");
                    break;
                }
                await Task.Delay(250, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch { }

        return Player.Playing && Flash.IsWorldLoaded;
    }

    private async Task<bool> WaitForWorldLoaded(CancellationToken token)
    {
        Stopwatch loadTime = Stopwatch.StartNew();
        try
        {
            while (Player.Playing && !Flash.IsWorldLoaded && IsLoginWaitAllowed(loadTime.Elapsed, IsConnected, Options.LoginTimeout) && !token.IsCancellationRequested)
                await Task.Delay(250, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch { }
        return Flash.IsWorldLoaded;
    }

    private async Task<bool> EnsureLogin(string? preferredName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool waited = !_loginGate.Wait(0);
        if (waited)
            await _loginGate.WaitAsync(token).ConfigureAwait(false);

        using CancellationTokenSource stopCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        Volatile.Write(ref _reloginStop, stopCts);
        CancellationToken stopToken = stopCts.Token;
        int logoutsBefore = Volatile.Read(ref _logouts);

        Interlocked.Increment(ref _loginLoops);
        try
        {
            if (Volatile.Read(ref _logouts) != logoutsBefore)
                return false;

            // A loop that queued behind another one shouldn't clear a lockout the first loop just set.
            if (!waited)
                _accountLockoutDetected = false;
            else if (_accountLockoutDetected)
                return false;

            if (Player.LoggedIn && Player.Playing)
            {
                await WaitForWorldLoaded(stopToken).ConfigureAwait(false);
                return true;
            }

            int tries = 0;
            int failuresOnPreferred = 0;
            HashSet<string> attemptedServers = new(StringComparer.OrdinalIgnoreCase);
            string? preferredServerName = preferredName;
            try
            {
                while (!stopToken.IsCancellationRequested && !Manager.ShouldExit && !_accountLockoutDetected && !Player.Playing && tries < Options.ReloginTries)
                {
                    tries++;
                    await GetServers(true);
                    stopToken.ThrowIfCancellationRequested();
                    ReloginLog($"Attempt {tries}/{Options.ReloginTries}: refreshed server list ({CachedServers.Count} servers).");

                    Server? targetServer = SelectReloginServer(preferredServerName, attemptedServers);
                    if (targetServer is null)
                    {
                        ReloginLog($"Attempt {tries}/{Options.ReloginTries}: no eligible servers available.");
                        if (tries < Options.ReloginTries)
                            await WaitReloginDelay(stopToken);
                        continue;
                    }
                    bool onPreferred = !string.IsNullOrEmpty(preferredServerName) && string.Equals(targetServer.Name, preferredServerName, StringComparison.OrdinalIgnoreCase);
                    if (!onPreferred)
                        attemptedServers.Add(targetServer.Name ?? string.Empty);
                    CurrentLoginServer = targetServer.Name;

                    ReloginLog($"Attempt {tries}/{Options.ReloginTries}: trying {targetServer.Name} [{targetServer.PlayerCount}/{targetServer.MaxPlayers}].");

                    // Teardown previous session and enforce ghost session backoff on retries
                    if (IsConnected || tries > 1)
                    {
                        DisconnectForRelogin();
                        int backoffMs = Options.SafeRelogin
                            ? Math.Max(10000 + (tries - 2) * 3000, Options.ReloginTryDelay)
                            : Math.Max(4000, Options.ReloginTryDelay);
                        ReloginLog($"Waiting {backoffMs / 1000.0:F1}s ghost session backoff before attempt {tries}...");
                        await Task.Delay(backoffMs, stopToken).ConfigureAwait(false);
                    }

                    if (TryGetCredentials(out string user, out string pass))
                        Login(user, pass);
                    else
                        Login();

                    ReloginLog($"Attempt {tries}/{Options.ReloginTries}: waiting for server list screen.");
                    if (!await WaitForServerListReady(stopToken))
                    {
                        ReloginLog($"Attempt {tries}/{Options.ReloginTries}: server list screen not ready.");
                        if (ReloginFallbackEnabled && onPreferred && !KeepPreferredServer(++failuresOnPreferred, Options.ReloginTries, connected: false))
                        {
                            attemptedServers.Add(targetServer.Name ?? string.Empty);
                            preferredServerName = null;
                        }
                        if (tries < Options.ReloginTries)
                            await WaitReloginDelay(stopToken);
                        continue;
                    }

                    stopToken.ThrowIfCancellationRequested();

                    // Pre-connection security policy & modal cleanup
                    int port = targetServer.Port > 0 ? targetServer.Port : 5588;
                    try { Flash.Call("loadPolicyFile", targetServer.IP, port); } catch { }
                    try { Flash.Call("killLoginModals"); } catch { }

                    bool clicked = Flash.Call<bool>("clickServer", targetServer.Name);
                    if (!clicked)
                    {
                        ReloginLog($"Server {targetServer.Name} button not clickable in UI, initiating direct bridge connection to {targetServer.IP}:{port}...");
                        bool connectedDirect = false;
                        try
                        {
                            Flash.Call("connectToServer", JsonConvert.SerializeObject(targetServer));
                            connectedDirect = true;
                        }
                        catch { }

                        if (!connectedDirect)
                        {
                            if (targetServer.Port > 0)
                                Flash.CallGameFunction("connectTo", targetServer.IP, targetServer.Port);
                            else
                                Flash.CallGameFunction("connectTo", targetServer.IP);
                        }
                    }

                    if (await WaitForGameEntry(stopToken))
                    {
                        ReloginLog($"Connected successfully to {targetServer.Name}. World loaded.");
                        return true;
                    }

                    ReloginLog($"Attempt {tries}/{Options.ReloginTries} failed on {targetServer.Name}. Watchdog aborting attempt.");
                    if (ReloginFallbackEnabled && onPreferred && !KeepPreferredServer(++failuresOnPreferred, Options.ReloginTries, _entryConnected))
                    {
                        attemptedServers.Add(targetServer.Name ?? string.Empty);
                        preferredServerName = null;
                    }
                    DisconnectForRelogin();

                    if (tries < Options.ReloginTries)
                        await WaitReloginDelay(stopToken);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
            {
                ReloginLog("Relogin cancelled by logout.");
                return false;
            }
            catch (Exception ex)
            {
                ReloginLog($"EnsureLogin error: {ex.Message}");
            }

            if (!Player.Playing && !_accountLockoutDetected)
                ReloginLog("Unable to reconnect within configured retries.");
            return Player.Playing;
        }
        finally
        {
            Interlocked.CompareExchange(ref _reloginStop, null, stopCts);
            Interlocked.Decrement(ref _loginLoops);
            _loginGate.Release();
        }
    }
}
