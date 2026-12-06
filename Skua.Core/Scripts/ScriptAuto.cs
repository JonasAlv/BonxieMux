using CommunityToolkit.Mvvm.ComponentModel;
using Skua.Core.Interfaces;
using Skua.Core.Models.Monsters;
using Skua.Core.Models.Skills;
using System.Diagnostics;

namespace Skua.Core.Scripts;

public partial class ScriptAuto : ObservableObject, IScriptAuto
{
    public ScriptAuto(
        ILogService logger,
        Lazy<IScriptPlayer> player,
        Lazy<IScriptDrop> drops,
        Lazy<IScriptSkill> skills,
        Lazy<IScriptBoost> boosts,
        Lazy<IScriptOption> options,
        Lazy<IScriptMonster> monsters,
        Lazy<IScriptKill> kill,
        Lazy<IScriptWait> wait,
        Lazy<IScriptCombat> lazyCombat,
        Lazy<IScriptMap> lazyMap)
    {
        _logger = logger;
        _lazyPlayer = player;
        _lazyDrops = drops;
        _lazySkills = skills;
        _lazyBoosts = boosts;
        _lazyOptions = options;
        _lazyMonsters = monsters;
        _lazyKill = kill;
        _lazyWait = wait;
        _lazyCombat = lazyCombat;
        _lazyMap = lazyMap;
        _lastHuntTick = Environment.TickCount;
    }

    private readonly ILogService _logger;
    private readonly Lazy<IScriptPlayer> _lazyPlayer;
    private readonly Lazy<IScriptDrop> _lazyDrops;
    private readonly Lazy<IScriptSkill> _lazySkills;
    private readonly Lazy<IScriptBoost> _lazyBoosts;
    private readonly Lazy<IScriptOption> _lazyOptions;
    private readonly Lazy<IScriptKill> _lazyKill;
    private readonly Lazy<IScriptMonster> _lazyMonsters;
    private readonly Lazy<IScriptWait> _lazyWait;
    private readonly Lazy<IScriptCombat> _lazyCombat;
    private readonly Lazy<IScriptMap> _lazyMap;
    private IScriptPlayer Player => _lazyPlayer.Value;
    private IScriptDrop Drops => _lazyDrops.Value;
    private IScriptSkill Skills => _lazySkills.Value;
    private IScriptBoost Boosts => _lazyBoosts.Value;
    private IScriptOption Options => _lazyOptions.Value;
    private IScriptKill Kill => _lazyKill.Value;
    private IScriptMonster Monsters => _lazyMonsters.Value;
    private IScriptWait Wait => _lazyWait.Value;
    private IScriptCombat Combat => _lazyCombat.Value;
    private IScriptMap Map => _lazyMap.Value;

    private bool _isRunning;
    public bool IsRunning => Volatile.Read(ref _isRunning);

    private readonly object _autoLock = new();
    private Task? _autoTask;
    private CancellationTokenSource? _ctsAuto;

    public void StartAutoAttack(string? className = null, ClassUseMode classUseMode = ClassUseMode.Base, int[]? manualMapIDs = null)
    {
        _DoActionAuto(hunt: false, className, classUseMode, manualMapIDs);
    }

    public void StartAutoHunt(string? className = null, ClassUseMode classUseMode = ClassUseMode.Base, int[]? manualMapIDs = null)
    {
        _DoActionAuto(hunt: true, className, classUseMode, manualMapIDs);
    }

    public void Stop()
    {
        StopAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask StopAsync()
    {
        Task? task;
        lock (_autoLock)
        {
            _ctsAuto?.Cancel();
            task = _autoTask;
        }

        if (task != null)
            await task.ConfigureAwait(false);
    }

    private void _DoActionAuto(bool hunt, string? className = null, ClassUseMode classUseMode = ClassUseMode.Base, int[]? manualMapIDs = null)
    {
        lock (_autoLock)
        {
            if (_autoTask is { IsCompleted: false })
                return;

            CancellationTokenSource cts = new();
            _ctsAuto = cts;
            _isRunning = true;
            _autoTask = Task.Run(async () =>
            {
                bool started = false;
                try
                {
                    cts.Token.ThrowIfCancellationRequested();
                    if (!Player.LoggedIn)
                        return;

                    started = true;
                    CheckDropsandBoosts();
                    Options.InfiniteRange = true;
                    if (className is not null)
                        Skills.StartAdvanced(className, true, classUseMode);
                    else
                        Skills.StartAdvanced(Player.CurrentClass?.Name ?? "Generic", true);

                    if (hunt)
                        await _Hunt(cts.Token, manualMapIDs);
                    else
                        await _Attack(cts.Token, manualMapIDs);
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"ScriptAuto error: {ex.Message}");
                }
                finally
                {
                    try
                    {
                        if (started)
                        {
                            Drops.Stop();
                            Skills.Stop();
                            Boosts.Stop();
                            Options.InfiniteRange = false;
                        }
                    }
                    finally
                    {
                        lock (_autoLock)
                        {
                            _ctsAuto = null;
                            cts.Dispose();
                            _isRunning = false;
                        }
                        OnPropertyChanged(nameof(IsRunning));
                    }
                }
            });
        }
        OnPropertyChanged(nameof(IsRunning));
    }

    private string _target = "";
    private int _targetMapID = -1;
    private int[]? _priorityMapIDs = null;

    private async Task _Attack(CancellationToken token, int[]? manualMapIDs = null)
    {
        Trace.WriteLine("Auto attack started.");
        Player.SetSpawnPoint();

        _priorityMapIDs = manualMapIDs;

        if (manualMapIDs?.Length > 0)
        {
            // Use manually specified MapIDs with priority
            _target = $"MapIDs:[{string.Join(", ", manualMapIDs)}]";
            _targetMapID = -1; // Will be determined by priority logic
        }
        else if (Player.HasTarget && !Combat.StopAttacking)
        {
            _target = Player.Target?.Name ?? "*";
            _targetMapID = Player.Target?.MapID ?? -1;
        }
        else
        {
            _target = "*";
            _targetMapID = -1;
        }

        _logger.ScriptLog($"[Auto Attack] Attacking {_target}");

        // Fast path flag for wildcard mode (no manual IDs, no specific target, target is "*")
        bool fastWildcard = (_priorityMapIDs is null || _priorityMapIDs.Length == 0) && _targetMapID <= 0 && (string.IsNullOrEmpty(_target) || _target == "*");

        while (!token.IsCancellationRequested)
        {
            if (_priorityMapIDs?.Length > 0)
            {
                // Sequential priority targeting - always prefer earlier indices if alive
                int? currentTarget = null;

                // Find the highest priority (lowest index) alive monster
                for (int i = 0; i < _priorityMapIDs.Length; i++)
                {
                    Monster? monster = Monsters.MapMonsters.FirstOrDefault(m => m.MapID == _priorityMapIDs[i]);
                    bool alive = monster != null && monster.Alive;

                    if (alive)
                    {
                        currentTarget = _priorityMapIDs[i];
                        break;
                    }
                }

                if (currentTarget.HasValue)
                {
                    Combat.Attack(currentTarget.Value);
                    await Task.Delay(200, token).ConfigureAwait(false);
                    // Immediately re-evaluate priorities (no extra delay)
                    continue;
                }
                // No valid target found right now, short yield
                await Task.Delay(50, token).ConfigureAwait(false);
            }
            else if (_targetMapID > 0)
            {
                // Attack specific monster by MapID only
                if (Monsters.Exists(_targetMapID))
                {
                    if (Combat.Attack(_targetMapID))
                        Kill.Monster(_targetMapID, token);
                }
                await Task.Delay(Options.ActionDelay, token).ConfigureAwait(false);
            }
            else if (_target is not "*" and not "")
            {
                // Target is a player (like yourself)
                Combat.AttackPlayer(_target);
                await Task.Delay(Options.ActionDelay, token).ConfigureAwait(false);
            }
            else
            {
                if (fastWildcard)
                {
                    bool engaged = false;
                    // Fast wildcard: only alive monsters, break after first successful engage
                    foreach (Monster monster in Monsters.MapMonsters)
                    {
                        if (token.IsCancellationRequested)
                            return;
                        if (!monster.Alive)
                            continue;
                        if (!Combat.Attack(monster.MapID))
                            continue;
                        Kill.Monster(monster.MapID, token);
                        engaged = true;
                        break;
                    }
                    if (!engaged)
                        await Task.Delay(Math.Max(50, Options.ActionDelay), token).ConfigureAwait(false);
                    continue;
                }

                // Generic wildcard fallback
                List<Monster> monsters = Monsters.CurrentMonsters;
                foreach (Monster monster in monsters)
                {
                    if (token.IsCancellationRequested)
                        return;

                    if (!Combat.Attack(monster.MapID))
                        continue;

                    Kill.Monster(monster.MapID, token);
                }
            }
        }
        Trace.WriteLine("Auto attack stopped.");
    }

    private long _lastHuntTick;

    private async Task _Hunt(CancellationToken token, int[]? manualMapIDs = null)
    {
        Trace.WriteLine("Auto hunt started.");

        _priorityMapIDs = manualMapIDs;

        if (manualMapIDs?.Length > 0)
        {
            // Use manually specified MapIDs with priority
            _target = $"MapIDs:[{string.Join(", ", manualMapIDs)}]";
            _targetMapID = -1; // Will be determined by priority logic
        }
        else if (Player.HasTarget && !Combat.StopAttacking)
        {
            _target = Player.Target?.Name ?? "*";
            _targetMapID = -1;
        }
        else if (!Combat.StopAttacking)
        {
            string[] names = Monsters.CurrentMonsters.Select(m => m.Name).Distinct().ToArray();
            _target = names.Length > 0 ? string.Join('|', names) : "*";
            _targetMapID = -1;
        }
        else
        {
            _target = "*";
            _targetMapID = -1;
        }

        _logger.ScriptLog($"[Auto Hunt] Hunting for {_target}");

        if (_priorityMapIDs?.Length > 0)
        {
            // Hunt with priority MapIDs
            while (!token.IsCancellationRequested)
            {
                // Sequential priority targeting - always prefer earlier indices if alive
                int? currentTarget = null;

                // Find the highest priority (lowest index) alive monster
                for (int i = 0; i < _priorityMapIDs.Length; i++)
                {
                    Monster? monster = Monsters.MapMonsters.FirstOrDefault(m => m.MapID == _priorityMapIDs[i]);
                    bool alive = monster != null && monster.Alive;

                    if (alive)
                    {
                        currentTarget = _priorityMapIDs[i];
                        break;
                    }
                }

                if (currentTarget.HasValue)
                {
                    Monster? monster = Monsters.MapMonsters.FirstOrDefault(m => m.MapID == currentTarget.Value);
                    if (monster != null)
                    {
                        if (Player.Cell != monster.Cell && !token.IsCancellationRequested)
                        {
                            long elapsed = Environment.TickCount64 - _lastHuntTick;
                            if (elapsed < Options.HuntDelay)
                                await Task.Delay((int)(Options.HuntDelay - elapsed), token).ConfigureAwait(false);
                            Map.Jump(monster.Cell, "Left");
                            _lastHuntTick = Environment.TickCount64;
                        }
                    }

                    if (Monsters.Exists(currentTarget.Value) && !token.IsCancellationRequested)
                    {
                        Monster? targetMonster = Monsters.MapMonsters.FirstOrDefault(m => m.MapID == currentTarget.Value);
                        while (targetMonster?.HP > 0 && !token.IsCancellationRequested)
                        {
                            Combat.Attack(currentTarget.Value);
                            await Task.Delay(Options.ActionDelay, token).ConfigureAwait(false);
                            targetMonster = Monsters.MapMonsters.FirstOrDefault(m => m.MapID == currentTarget.Value);
                        }
                    }
                    await Task.Delay(200, token).ConfigureAwait(false);
                }
                else
                {
                    // No priority targets available, wait a bit
                    await Task.Delay(500, token).ConfigureAwait(false);
                }
            }
        }
        else if (_targetMapID > 0)
        {
            while (!token.IsCancellationRequested)
            {
                List<string> cells = Monsters.GetLivingMonsterDataLeafCells(_targetMapID);

                if (cells.Count == 0)
                {
                    await Task.Delay(200, token).ConfigureAwait(false);
                    continue;
                }

                foreach (string cell in cells)
                {
                    if (token.IsCancellationRequested)
                        break;

                    if (Player.Cell != cell && !token.IsCancellationRequested)
                    {
                        long elapsed = Environment.TickCount64 - _lastHuntTick;
                        if (elapsed < Options.HuntDelay)
                            await Task.Delay((int)(Options.HuntDelay - elapsed), token).ConfigureAwait(false);
                        Map.Jump(cell, "Left");
                        _lastHuntTick = Environment.TickCount64;
                    }

                    if (Monsters.Exists(_targetMapID) && !token.IsCancellationRequested)
                    {
                        Monster? targetMonster = Monsters.MapMonsters.FirstOrDefault(m => m.MapID == _targetMapID);
                        while (targetMonster?.HP > 0 && !token.IsCancellationRequested)
                        {
                            Combat.Attack(_targetMapID);
                            await Task.Delay(Options.ActionDelay, token).ConfigureAwait(false);
                            targetMonster = Monsters.MapMonsters.FirstOrDefault(m => m.MapID == _targetMapID);
                        }
                    }

                    await Task.Delay(200, token).ConfigureAwait(false);
                }
            }
        }
        else if (!string.IsNullOrEmpty(_target) && _target != "*")
        {
            while (!token.IsCancellationRequested)
            {
                List<string> cells = Monsters.GetLivingMonsterDataLeafCells(_target);

                if (cells.Count == 0)
                {
                    await Task.Delay(200, token).ConfigureAwait(false);
                    continue;
                }

                foreach (string cell in cells)
                {
                    if (token.IsCancellationRequested)
                        break;

                    if (Player.Cell != cell && !token.IsCancellationRequested)
                    {
                        long elapsed = Environment.TickCount64 - _lastHuntTick;
                        if (elapsed < Options.HuntDelay)
                            await Task.Delay((int)(Options.HuntDelay - elapsed), token).ConfigureAwait(false);
                        Map.Jump(cell, "Left");
                        _lastHuntTick = Environment.TickCount64;
                    }

                    if (Monsters.Exists(_target) && !token.IsCancellationRequested)
                    {
                        Monster? targetMonster = Monsters.CurrentMonsters.FirstOrDefault(m => m.Name == _target);
                        while (targetMonster?.HP > 0 && !token.IsCancellationRequested)
                        {
                            Combat.Attack(_target);
                            await Task.Delay(Options.ActionDelay, token).ConfigureAwait(false);
                            targetMonster = Monsters.CurrentMonsters.FirstOrDefault(m => m.Name == _target);
                        }
                    }

                    await Task.Delay(200, token).ConfigureAwait(false);
                }
            }
        }
        else
        {
            string[] names = _target.Split('|');
            while (!token.IsCancellationRequested)
            {
                List<string> cells = names.SelectMany(n => Monsters.GetLivingMonsterDataLeafCells(n)).Distinct().ToList();
                if (cells.Count == 0)
                {
                    await Task.Delay(200, token).ConfigureAwait(false);
                    continue;
                }

                for (int i = cells.Count - 1; i >= 0 && !token.IsCancellationRequested; i--)
                {
                    if (Player.Cell != cells[i])
                    {
                        long elapsed = Environment.TickCount64 - _lastHuntTick;
                        if (elapsed < Options.HuntDelay)
                            await Task.Delay((int)(Options.HuntDelay - elapsed), token).ConfigureAwait(false);
                        Map.Jump(cells[i], "Left");
                        _lastHuntTick = Environment.TickCount64;
                    }

                    foreach (string mon in names)
                    {
                        if (token.IsCancellationRequested)
                            break;

                        if (Monsters.Exists(mon))
                        {
                            if (!Combat.Attack(mon))
                                continue;

                            await Task.Delay(Options.ActionDelay, token).ConfigureAwait(false);
                            Kill.Monster(mon, token);
                            break;
                        }
                    }
                }
            }
        }
        Trace.WriteLine("Auto hunt stopped.");
    }

    private void CheckDropsandBoosts()
    {
        if (Drops.ToPickupIDs.Any() || Drops.ToPickup.Any())
            Drops.Start();

        if (Boosts.UsingBoosts)
            Boosts.Start();
    }
}