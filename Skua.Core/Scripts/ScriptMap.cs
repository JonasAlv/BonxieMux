using Newtonsoft.Json;
using Skua.Core.Flash;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Items;
using Skua.Core.Models.Players;
using Skua.Core.Utils;
using System.Diagnostics;

namespace Skua.Core.Scripts;

public partial class ScriptMap : IScriptMap
{
    public ScriptMap(
        Lazy<IFlashUtil> flash,
        Lazy<IScriptPlayer> player,
        Lazy<IScriptOption> options,
        Lazy<IScriptSend> send,
        Lazy<IScriptWait> wait,
        Lazy<IScriptManager> manager,
        IDialogService dialogService)
    {
        _lazyFlash = flash;
        _lazyPlayer = player;
        _lazyOptions = options;
        _lazySend = send;
        _lazyWait = wait;
        _lazyManager = manager;
        _dialogService = dialogService;
        LoadSavedMapItems();
    }

    private Dictionary<string, List<MapItem>> _savedMapItems = new();

    private readonly Lazy<IFlashUtil> _lazyFlash;
    private readonly Lazy<IScriptPlayer> _lazyPlayer;
    private readonly Lazy<IScriptOption> _lazyOptions;
    private readonly Lazy<IScriptWait> _lazyWait;
    private readonly Lazy<IScriptManager> _lazyManager;
    private readonly IDialogService _dialogService;
    private readonly Lazy<IScriptSend> _lazySend;

    private IFlashUtil Flash => _lazyFlash.Value;
    private IScriptPlayer Player => _lazyPlayer.Value;
    private IScriptOption Options => _lazyOptions.Value;
    private IScriptWait Wait => _lazyWait.Value;
    private IScriptManager Manager => _lazyManager.Value;
    private IScriptSend Send => _lazySend.Value;

    private readonly object _cacheLock = new();
    public string LastMap { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public string FileName => string.IsNullOrEmpty(FilePath) ? string.Empty : FilePath.Split(new char[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
    public string FlaName => string.IsNullOrEmpty(FileName) ? string.Empty : Path.GetFileNameWithoutExtension(FileName).Replace("-", "_") + "_fla";

    public string FullName
    {
        get
        {
            if (!Loaded)
                return string.Empty;

            try
            {
                string? raw = Flash.GetGameObject("ui.mcInterface.areaList.title.t1.text")?.Replace("\"", string.Empty).Trim();
                if (!string.IsNullOrEmpty(raw) && raw != "null")
                {
                    string area = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries).Last().Trim();
                    if (area.StartsWith("Area:", StringComparison.OrdinalIgnoreCase))
                        area = area["Area:".Length..].Trim();

                    if (!string.IsNullOrEmpty(area) && !area.Equals("null", StringComparison.OrdinalIgnoreCase))
                        return area;
                }
            }
            catch { }

            return !string.IsNullOrEmpty(Name) ? Name : string.Empty;
        }
    }

    [ObjectBinding("world.strMapName", RequireNotNull = "world", Default = "string.Empty")]
    private string _name = string.Empty;

    [ObjectBinding("world.mapLoadInProgress", Default = "false")]
    private bool _loading;

    [ObjectBinding("world.curRoom")]
    private int _roomID;

    /// <summary>
    /// Gets the numeric room number from the server-assigned current area name.
    /// Returns 0 when the area name is unavailable or does not end in a numeric room suffix.
    /// </summary>
    public int RoomNumber
    {
        get
        {
            string? areaName = Flash.GetGameObject("world.strAreaName")?.Trim('"');
            if (string.IsNullOrWhiteSpace(areaName))
                return 0;

            int separatorIndex = areaName.LastIndexOf('-');
            if (separatorIndex < 0 || separatorIndex == areaName.Length - 1)
                return 0;

            return int.TryParse(areaName[(separatorIndex + 1)..], out int roomNumber) ? roomNumber : 0;
        }
    }

    [ObjectBinding("world.areaUsers.length")]
    private int _playerCount;

    [ObjectBinding("world.areaUsers", Default = "new()")]
    private List<string> _playerNames = new();

    [ObjectBinding("world.uoTree", Default = "new()")]
    private readonly Dictionary<string, PlayerInfo> _playersDictionary = new();

    public List<PlayerInfo> Players => _playersDictionary.Values.ToList();
    public List<PlayerInfo> CellPlayers => Players.FindAll(p => p.Cell == Player.Cell);

    public bool Loaded => !Loading
                          && Flash.IsNull("mcConnDetail.stage");

    [ObjectBinding("world.map.currentScene.labels", Select = "name", Default = "new()")]
    private List<string> _cells;

    [MethodCallBinding("jumpCorrectRoom", RunMethodPost = true)]
    private void _jump(string cell, string pad, bool autoCorrect = true, bool clientOnly = false)
    {
        Thread.Sleep(Options.ActionDelay);
        Wait.ForCellChange(cell);
    }

    public void Join(string map, string cell = "Enter", string pad = "Spawn", bool ignoreCheck = false, bool autoCorrect = true)
    {
        _Join(map, cell, pad, ignoreCheck, autoCorrect);
    }

    private void _Join(string map, string cell = "Enter", string pad = "Spawn", bool ignoreCheck = false, bool autoCorrect = true)
    {
        string mapName = map.Split('-')[0];
        LastMap = mapName;
        if (!Player.Playing || !Player.Loaded || (!ignoreCheck && Name == map))
            return;
        int i = 0;
        bool hasExplicitRoom = map.Contains('-');
        while ((hasExplicitRoom || Name != mapName) && !Manager.ShouldExit && i++ < Options.JoinMapTries)
        {
            if ((Options.PrivateRooms && !hasExplicitRoom) || map.Contains("-1e9"))
                map = $"{mapName}{(Options.PrivateNumber != -1 ? Options.PrivateNumber : "-100000")}";
            Wait.ForActionCooldown(GameActions.Transfer);
            JoinPacket(map, cell, pad);
            if (!Wait.ForMapLoad(map, 20) && !Manager.ShouldExit)
            {
                Jump(Player.Cell, Player.Pad, autoCorrect);
            }
            else
            {
                if (!string.Equals(Player.Cell, cell, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(Player.Pad, pad, StringComparison.OrdinalIgnoreCase))
                {
                    Jump(cell, pad, autoCorrect);
                }
                if (hasExplicitRoom)
                    break;
            }
            Thread.Sleep(Options.ActionDelay);
        }
    }

    public void JoinPacket(string map, string cell = "Enter", string pad = "Spawn")
    {
        Send.Packet($"%xt%zm%cmd%{RoomID}%tfer%{Player.Username}%{map}%{cell}%{pad}%");
    }

    public PlayerInfo? GetPlayer(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return null;
        string lowerUsername = username.ToLower();

        if (_playersDictionary.TryGetValue(lowerUsername, out PlayerInfo? cachedPlayer))
            return cachedPlayer;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            PlayerInfo? player = Flash.GetGameObject<PlayerInfo>($"world.uoTree[\"{lowerUsername}\"]");
            if (player != null)
                return player;

            if (attempt < 2)
                Thread.Sleep(50);
        }

        return null;
    }

    [MethodCallBinding("world.reloadCurrentMap", GameFunction = true)]
    private void _reload()
    { }

    [MethodCallBinding("world.getMapItem", RunMethodPre = true, GameFunction = true)]
    private void _getMapItem(int id)
    {
        Wait.ForActionCooldown(Skua.Core.Models.GameActions.GetMapItem);
        Thread.Sleep(Options.ActionDelay);
    }

    private Dictionary<string, List<MapItem>> LoadSavedMapItems()
    {
        if (!File.Exists(_savedCacheFilePath))
            return _savedMapItems;

        try
        {
            _savedMapItems = JsonConvert.DeserializeObject<Dictionary<string, List<MapItem>>>(File.ReadAllText(_savedCacheFilePath))
                ?? new Dictionary<string, List<MapItem>>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged cache must not prevent the client from starting or map features from working.
            _savedMapItems = new();
        }

        return _savedMapItems;
    }

    private readonly string _cachePath = Path.Combine(ClientFileSources.SkuaDIR, "cache");
    private readonly string _savedCacheFilePath = Path.Combine(ClientFileSources.SkuaDIR, "cache", "0SavedMaps.json");

    public List<MapItem>? FindMapItems(bool forceRefresh = false)
    {
        if (string.IsNullOrEmpty(FilePath))
            return null;

        if (!Directory.Exists(_cachePath))
            Directory.CreateDirectory(_cachePath);

        if (!Directory.Exists(Path.Combine(AppContext.BaseDirectory, "FFDec")))
        {
            _dialogService.ShowMessageBox("FFDec folder not found.", "FFDec");
            return null;
        }

        // Return cached data if available and not forcing refresh
        if (!forceRefresh)
        {
            lock (_cacheLock)
            {
                if (_savedMapItems.TryGetValue(FileName, out List<MapItem>? cached))
                    return cached;
            }
        }

        List<string> files = new(Directory.GetFiles(_cachePath));
        Stopwatch sw = Stopwatch.StartNew();

        // Always decompile when forcing refresh, even if SWF exists
        return files.Count > 0 && files.Contains(Path.Combine(_cachePath, FileName))
            ? !DecompileSWF(FileName) ? null : ParseMapSWFData()
            : !DownloadMapSWF(FileName) ? null : !DecompileSWF(FileName) ? null : ParseMapSWFData();
        void SaveMapItemInfo(List<MapItem> info)
        {
            lock (_cacheLock)
            {
                _savedMapItems[FileName] = info;
                File.WriteAllText(_savedCacheFilePath, JsonConvert.SerializeObject(_savedMapItems, Formatting.Indented));
            }
        }

        List<MapItem>? ParseMapSWFData()
        {
            sw.Restart();
            List<MapItem> items = new();
            List<string> MainTimelineText;

            try
            {
                string scriptsPath = Path.Combine(_cachePath, "tmp", "scripts");
                string flaDirectory = Directory.Exists(Path.Combine(scriptsPath, FlaName)) ? Path.Combine(scriptsPath, FlaName) : Path.Combine(scriptsPath, "town_fla");

                if (!Directory.Exists(flaDirectory))
                    return null;
                string mainTimelinePath = Path.Combine(flaDirectory, "MainTimeline.as");

                if (!File.Exists(mainTimelinePath))
                    return null;

                MainTimelineText = File.ReadAllLines(mainTimelinePath).ToList();
                string[] files = Directory.GetFiles(scriptsPath, "*APOP*", SearchOption.TopDirectoryOnly);

                IEnumerable<Tuple<string, int>> mapItemLines = MainTimelineText.Select((l, i) => new Tuple<string, int>(l, i)).Where(l => l.Item1.Contains("mapItem", StringComparison.OrdinalIgnoreCase) || l.Item1.Contains("itemdrop", StringComparison.OrdinalIgnoreCase));
                foreach ((string mapItemLine, int index) in mapItemLines)
                {
                    string questID = string.Empty;
                    string mapItem = string.Empty;
                    switch (mapItemLine.Contains("getmapitem"))
                    {
                        case true:
                            string? matchLine = MainTimelineText.Skip(Math.Max(0, index - 5)).Take(10).FirstOrDefault(l => l.Contains("isquestinprogress"));
                            if (!string.IsNullOrEmpty(matchLine))
                            {
                                string[] parts = matchLine.ToLower().Split("isquestinprogress");
                                if (parts.Length > 1)
                                    questID = parts[1].Split(')')[0].RemoveLetters() ?? "";
                            }

                            mapItem = mapItemLine.RemoveLetters();
                            break;

                        case false:
                            string? varLine = MainTimelineText.Skip(Math.Max(0, index - 5)).Take(10).FirstOrDefault(l => l.Contains("questnum") || (l.Contains("intquest") && !l.Contains("intquestval")));
                            if (!string.IsNullOrEmpty(varLine))
                            {
                                string[] qParts = varLine.Split('=', 2);
                                if (qParts.Length > 1)
                                    questID = qParts[1].RemoveLetters() ?? "";
                            }

                            string[] mParts = mapItemLine.Split('=', 2);
                            if (mParts.Length > 1)
                                mapItem = mParts[1].RemoveLetters();
                            break;
                    }
                    if (int.TryParse(mapItem, out int mapItemId) && int.TryParse(questID, out int questIdVal))
                        AddMapItem(mapItemId, questIdVal, FilePath, LastMap);
                }

                List<string> linesToParse = new();
                foreach (string t in files)
                {
                    bool take = false;
                    foreach (string line in File.ReadLines(t).Reverse())
                    {
                        switch (take)
                        {
                            case false when !line.Contains("getmapitem"):
                                continue;
                            case true when line.Contains("isquestinprogress"):
                                linesToParse.Add(line.Trim().ToLower());
                                take = false;
                                continue;
                        }

                        if (line.Contains("getmapitem"))
                        {
                            linesToParse.Add(line.Trim().ToLower());
                            take = true;
                            continue;
                        }
                    }
                }

                if (linesToParse.Count > 0)
                {
                    foreach ((string mapItem, string questId) in linesToParse.PairUp())
                    {
                        if (string.IsNullOrEmpty(mapItem) || string.IsNullOrEmpty(questId))
                            continue;
                        string[] qParts = questId.Split("isquestinprogress");
                        if (qParts.Length > 1
                            && int.TryParse(mapItem.RemoveLetters(), out int mapItemId)
                            && int.TryParse(qParts[1].Split(')')[0].RemoveLetters(), out int questIdVal))
                        {
                            AddMapItem(mapItemId, questIdVal, FilePath, LastMap);
                        }
                    }
                }

                void AddMapItem(int mapItem, int questid, string mapFilePath, string mapName)
                {
                    if (!items.Contains(i => i.ID == mapItem))
                        items.Add(new MapItem(mapItem, questid, mapFilePath, mapName));
                }
            }
            catch (Exception ex)
            {
                switch (ex)
                {
                    case FileNotFoundException:
                    case DirectoryNotFoundException:
                        _dialogService.ShowMessageBox("Could not find one or more files to read.", "Get Map Item");
                        break;
                    case PathTooLongException:
                        _dialogService.ShowMessageBox($"The path for the file is too long.\r\n{_cachePath}\\tmp\\scripts\\*_fla\\MainTimeline.as", "Get Map Item");
                        break;
                    case UnauthorizedAccessException:
                        _dialogService.ShowMessageBox("The program don't have permission to access the file", "Get Map Item");
                        break;
                    default:
                        _dialogService.ShowMessageBox($"An error occurred.\r\nMessage: {ex.Message}\r\nStackTrace:{ex.StackTrace}", "Get Map Item");
                        break;
                }
            }
            finally
            {
                string tmpDir = Path.Combine(_cachePath, "tmp");
                if (Directory.Exists(tmpDir))
                {
                    try { Directory.Delete(tmpDir, true); } catch { }
                }
            }
            if (items.Count > 0)
            {
                items = items.OrderBy(i => i.ID).ToList();
                SaveMapItemInfo(items);
            }
            Trace.WriteLine($"Parsing took {sw.Elapsed:s\\.ff}s");
            return items;
        }

        bool DownloadMapSWF(string fileName)
        {
            sw.Restart();
            try
            {
                Task.Run(async () =>
                {
                    byte[] fileBytes = await HttpClients.GetAQContent.GetByteArrayAsync($"https://game.aq.com/game/gamefiles/maps/{FilePath}").ConfigureAwait(false);
                    await File.WriteAllBytesAsync(Path.Combine(_cachePath, fileName), fileBytes).ConfigureAwait(false);
                }).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"DownloadMapSWF failed for \"{fileName}\": {ex.Message}");
                return false;
            }
            Trace.WriteLine($"Download of \"{fileName}\" took {sw.Elapsed:s\\.ff}s");
            return File.Exists(Path.Combine(_cachePath, fileName));
        }

        bool DecompileSWF(string fileName)
        {
            sw.Restart();
            fileName = fileName.EndsWith(".swf") ? fileName : fileName + ".swf";
            string tmpDir = Path.Combine(_cachePath, "tmp");
            string swfFile = Path.Combine(_cachePath, fileName);
            string ffdecDir = Path.Combine(AppContext.BaseDirectory, "FFDec");
            ProcessStartInfo psi = new()
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
                FileName = Path.Combine(ffdecDir, "ffdec.sh"),
                WorkingDirectory = ffdecDir
            };
            psi.ArgumentList.Add("-export");
            psi.ArgumentList.Add("script");
            psi.ArgumentList.Add(tmpDir);
            psi.ArgumentList.Add(swfFile);

            using Process decompile = new() { StartInfo = psi };
            decompile.Start();
            string error = decompile.StandardError.ReadToEnd();
            decompile.WaitForExit();
            if (!string.IsNullOrEmpty(error))
            {
                string errorMsg = $"Error while decompiling the SWF: {error}";
                Trace.WriteLine(errorMsg);
                _dialogService.ShowMessageBox(errorMsg, "SWF Decompile Error");
            }
            else
                Trace.WriteLine($"Decompilation of \"{fileName}\" took {sw.Elapsed:s\\.ff}s");
            return Directory.Exists(tmpDir);
        }
    }

    public void ClearMapItemsCache(string? specificMap = null)
    {
        lock (_cacheLock)
        {
            if (specificMap is not null)
            {
                if (_savedMapItems.Remove(specificMap))
                    File.WriteAllText(_savedCacheFilePath, JsonConvert.SerializeObject(_savedMapItems, Formatting.Indented));
            }
            else
            {
                _savedMapItems.Clear();
                if (File.Exists(_savedCacheFilePath))
                    File.Delete(_savedCacheFilePath);
            }
        }
    }
}
