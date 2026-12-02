using Skua.Core.Interfaces;

namespace ButlerV5;

/// <summary>
/// Snapshots and restores the client's AntiLag and Butler QoL toggles (InfiniteRange,
/// SkipCutscenes) so releasing a follower restores the user's pre-follow settings.
/// </summary>
internal sealed class ClientStateGuard
{
    private readonly record struct AntiLagSnapshot(
        bool LagKiller, bool FreezeMonsterPosition, bool DisableMonsterAnimation,
        bool DisableDamageStrobe, bool DisableSelfAnimation, bool DisableWeaponAnimation,
        bool DisableSkillAnimation, bool DisableAuraAnimations, bool MonstersHidden, string CrowdMode);

    private readonly IScriptInterface _bot;
    private bool _antiLagApplied;
    private AntiLagSnapshot? _antiLagPrior;
    private bool _butlerOptsApplied;
    private (bool InfiniteRange, bool SkipCutscenes)? _butlerOptsPrior;

    public ClientStateGuard(IScriptInterface bot)
    {
        _bot = bot;
    }

    public void ApplyAntiLag(bool want, FollowSource source)
    {
        if (!want)
            return;

        if (!_antiLagApplied)
        {
            _antiLagPrior = CaptureAntiLagState();
            _antiLagApplied = true;
            DebugLog.Log("Follower", $"AntiLag ON (source={source})");
        }
        SetAntiLag(true);
    }

    public void RevertAntiLag()
    {
        if (!_antiLagApplied)
            return;
        _antiLagApplied = false;
        RestoreAntiLag(_antiLagPrior);
        _antiLagPrior = null;
        DebugLog.Log("Follower", "AntiLag OFF (restored pre-follow settings)");
    }

    public void ApplyButlerOptions()
    {
        try
        {
            if (!_butlerOptsApplied)
            {
                _butlerOptsPrior = (_bot.Options.InfiniteRange, _bot.Options.SkipCutscenes);
                _butlerOptsApplied = true;
                DebugLog.Log("Follower",
                    $"butler options ON (was infiniteRange={_butlerOptsPrior.Value.InfiniteRange} " +
                    $"skipCutscenes={_butlerOptsPrior.Value.SkipCutscenes})");
            }
            SetInfiniteRange(true);
            SetSkipCutscenes(true);
        }
        catch (Exception ex)
        {
            DebugLog.Log("Follower", $"butler options apply failed: {ex.Message}");
        }
    }

    public void RevertButlerOptions()
    {
        if (!_butlerOptsApplied)
            return;
        _butlerOptsApplied = false;
        try
        {
            if (_butlerOptsPrior is { } prior)
            {
                SetInfiniteRange(prior.InfiniteRange);
                SetSkipCutscenes(prior.SkipCutscenes);
                DebugLog.Log("Follower", "butler options OFF (restored pre-follow settings)");
            }
        }
        catch (Exception ex)
        {
            DebugLog.Log("Follower", $"butler options restore failed: {ex.Message}");
        }
        _butlerOptsPrior = null;
    }

    // Both Skua properties are toggles on the Flash side; only assign when the value differs.
    private void SetInfiniteRange(bool on)
    {
        if (_bot.Options.InfiniteRange != on)
            _bot.Options.InfiniteRange = on;
    }

    private void SetSkipCutscenes(bool on)
    {
        if (_bot.Options.SkipCutscenes != on)
            _bot.Options.SkipCutscenes = on;
    }

    private AntiLagSnapshot? CaptureAntiLagState()
    {
        try
        {
            return new AntiLagSnapshot(
                _bot.Options.LagKiller,
                _bot.Lite.FreezeMonsterPosition,
                _bot.Lite.DisableMonsterAnimation,
                _bot.Lite.DisableDamageStrobe,
                _bot.Lite.DisableSelfAnimation,
                _bot.Lite.DisableWeaponAnimation,
                _bot.Lite.DisableSkillAnimation,
                _bot.Lite.DisableAuraAnimations,
                _bot.Flash.GetGameObject<bool>("ui.monsterIcon.redX.visible"),
                _bot.Flash.GetGameObject<string>("litePreference.data.sCrowd") ?? "off");
        }
        catch (Exception ex)
        {
            DebugLog.Log("Follower", $"AntiLag capture failed: {ex.Message}");
            return null;
        }
    }

    private void RestoreAntiLag(AntiLagSnapshot? snapshot)
    {
        if (snapshot is not { } s)
        {
            SetAntiLag(false);
            return;
        }

        try
        {
            _bot.Options.LagKiller = s.LagKiller;
            _bot.Lite.FreezeMonsterPosition = s.FreezeMonsterPosition;
            _bot.Lite.DisableMonsterAnimation = s.DisableMonsterAnimation;
            _bot.Lite.DisableDamageStrobe = s.DisableDamageStrobe;
            _bot.Lite.DisableSelfAnimation = s.DisableSelfAnimation;
            _bot.Lite.DisableWeaponAnimation = s.DisableWeaponAnimation;
            _bot.Lite.DisableSkillAnimation = s.DisableSkillAnimation;
            _bot.Lite.DisableAuraAnimations = s.DisableAuraAnimations;

            string restoreCrowd = !string.IsNullOrEmpty(s.CrowdMode) ? s.CrowdMode : "off";
            _bot.Flash.SetGameObject("litePreference.data.sCrowd", restoreCrowd);
            _bot.Flash.SetGameObject("world.rootClass.crowdOn", restoreCrowd == "on");
            _bot.Flash.CallGameFunction("world.rootClass.applyPlayerCache");

            bool hidden = _bot.Flash.GetGameObject<bool>("ui.monsterIcon.redX.visible");
            if (hidden != s.MonstersHidden)
                _bot.Flash.CallGameFunction("world.toggleMonsters");
        }
        catch (Exception ex)
        {
            DebugLog.Log("Follower", $"AntiLag restore failed: {ex.Message}");
        }
    }

    private void SetAntiLag(bool on)
    {
        try
        {
            _bot.Options.LagKiller = on;
            _bot.Lite.FreezeMonsterPosition = on;
            _bot.Lite.DisableMonsterAnimation = on;
            _bot.Lite.DisableDamageStrobe = on;
            _bot.Lite.DisableSelfAnimation = on;
            _bot.Lite.DisableWeaponAnimation = on;
            _bot.Lite.DisableSkillAnimation = on;
            _bot.Lite.DisableAuraAnimations = on;

            _bot.Flash.SetGameObject("litePreference.data.sCrowd", on ? "on" : "off");
            _bot.Flash.SetGameObject("world.rootClass.crowdOn", on);
            _bot.Flash.CallGameFunction("world.rootClass.applyPlayerCache");

            bool hidden = _bot.Flash.GetGameObject<bool>("ui.monsterIcon.redX.visible");
            if (hidden != on)
                _bot.Flash.CallGameFunction("world.toggleMonsters");
        }
        catch (Exception ex)
        {
            DebugLog.Log("Follower", $"AntiLag set {on} failed: {ex.Message}");
        }
    }
}
