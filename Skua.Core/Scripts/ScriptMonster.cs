using Skua.Core.Flash;
using Skua.Core.Interfaces;
using Skua.Core.Models.Monsters;

namespace Skua.Core.Scripts;

public partial class ScriptMonster : IScriptMonster
{
    private readonly Lazy<IFlashUtil> _lazyFlash;
    private readonly Lazy<IScriptMap> _lazyMap;
    private readonly Lazy<IScriptPlayer> _lazyPlayer;

    private IFlashUtil Flash => _lazyFlash.Value;
    private IScriptMap Map => _lazyMap.Value;
    private IScriptPlayer Player => _lazyPlayer.Value;

    public ScriptMonster(
        Lazy<IFlashUtil> flash,
        Lazy<IScriptMap> map,
        Lazy<IScriptPlayer> player)
    {
        _lazyFlash = flash;
        _lazyMap = map;
        _lazyPlayer = player;
    }

    [JsonCallBinding("getMonsters", Default = "new()")]
    private List<Monster> _mapMonsters = new();

    [JsonCallBinding("availableMonsters", Default = "new()")]
    private List<Monster> _currentAvailableMonsters = new();

    public List<Monster> CurrentMonsters
    {
        get
        {
            string cell = Player.Cell;
            return MapMonsters?.FindAll(m => m.Cell == cell) ?? new();
        }
    }

    public Dictionary<string, List<Monster>> GetCellMonsters()
    {
        List<string>? cells = Map.Cells;
        if (cells is null)
            return new();
        List<Monster> all = MapMonsters ?? new();
        Dictionary<string, List<Monster>> monsters = new();
        foreach (string cell in cells)
            monsters[cell] = all.FindAll(m => m.Cell == cell);
        return monsters;
    }
}