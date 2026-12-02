using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Flash;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models.Monsters;

namespace Skua.Core.Scripts;

public partial class ScriptCombat : IScriptCombat, IDisposable
{
    public ScriptCombat(
        Lazy<IFlashUtil> flash,
        Lazy<IScriptOption> options,
        Lazy<IScriptWait> wait,
        Lazy<IScriptPlayer> player,
        Lazy<IScriptMap> map)
    {
        _lazyFlash = flash;
        _lazyOptions = options;
        _lazyWait = wait;
        _lazyPlayer = player;
        _lazyMap = map;
        _messenger = StrongReferenceMessenger.Default;

        _messenger.Register<ScriptCombat, CounterAttackMessage, int>(this, (int)MessageChannels.GameEvents, CounterAttack);
        _messenger.Register<ScriptCombat, PlayerDeathMessage, int>(this, (int)MessageChannels.GameEvents, PlayerDead);
        _messenger.Register<ScriptCombat, ScriptStoppedMessage, int>(this, (int)MessageChannels.ScriptStatus, ScriptStopped);
    }

    private readonly Lazy<IFlashUtil> _lazyFlash;
    private readonly Lazy<IScriptOption> _lazyOptions;
    private readonly Lazy<IScriptWait> _lazyWait;
    private readonly Lazy<IScriptPlayer> _lazyPlayer;
    private readonly Lazy<IScriptMap> _lazyMap;
    private readonly IMessenger _messenger;

    private IFlashUtil Flash => _lazyFlash.Value;
    private IScriptOption Options => _lazyOptions.Value;
    private IScriptWait Wait => _lazyWait.Value;
    private IScriptPlayer Player => _lazyPlayer.Value;
    private IScriptMap Map => _lazyMap.Value;

    private readonly object _counterLock = new();
    private volatile bool _stopAttacking;
    public bool EnableCounterHandler { get; set; } = false;

    public bool StopAttacking
    {
        get => _stopAttacking;
        set => _stopAttacking = value;
    }

    [MethodCallBinding("world.approachTarget", GameFunction = true)]
    private void _approachTarget()
    { }

    [MethodCallBinding("untargetSelf")]
    private void _untargetSelf()
    { }

    [MethodCallBinding("world.cancelTarget", RunMethodPost = true, GameFunction = true)]
    private void _cancelTarget()
    {
    }

    [MethodCallBinding("world.cancelAutoAttack", GameFunction = true)]
    private void _cancelAutoAttack()
    { }

    public void Exit()
    {
        if (Player.State == 1)
            return;
        CancelAutoAttack();
        CancelTarget();
        Map.Jump(Player.Cell, Player.Pad);
        Thread.Sleep(300);
        Map.Jump(Player.Cell, Player.Pad);
        Wait.ForCombatExit();
    }

    public bool Attack(string name)
    {
        lock (_counterLock)
        {
            if (_stopAttacking)
            {
                CancelTarget();
                return false;
            }
        }

        return Flash.Call<bool>("attackMonsterName", name);
    }

    public bool Attack(int id)
    {
        lock (_counterLock)
        {
            if (_stopAttacking)
            {
                CancelTarget();
                return false;
            }
        }

        return Flash.Call<bool>("attackMonsterID", id);
    }

    public bool SelectMonster(string name)
    {
        return Flash.Call<bool>("selectMonsterName", name);
    }

    public bool SelectMonster(int id)
    {
        return Flash.Call<bool>("selectMonsterID", id);
    }

    public bool AttackPlayer(string name)
    {
        return Flash.Call<bool>("attackPlayer", name);
    }

    private void PlayerDead(ScriptCombat recipient, PlayerDeathMessage message)
    {
        recipient.StopAttacking = false;
    }

    private void ScriptStopped(ScriptCombat recipient, ScriptStoppedMessage message)
    {
        recipient.StopAttacking = false;
    }

    private Monster? _target;

    private void CounterAttack(ScriptCombat recipient, CounterAttackMessage message)
    {
        if (!recipient.EnableCounterHandler)
            return;

        if (message.Faded)
        {
            Monster? prevTarget;
            lock (recipient._counterLock)
            {
                recipient._stopAttacking = false;
                prevTarget = recipient._target;
                recipient._target = null;
            }
            if (prevTarget is { MapID: > 0 })
                recipient.Attack(prevTarget.MapID);
            return;
        }

        lock (recipient._counterLock)
        {
            recipient._stopAttacking = true;
            recipient._target = recipient.Player.Target;
        }
        recipient.CancelAutoAttack();
        recipient.CancelTarget();
    }

    public void Dispose()
    {
        _messenger.UnregisterAll(this);
        GC.SuppressFinalize(this);
    }
}