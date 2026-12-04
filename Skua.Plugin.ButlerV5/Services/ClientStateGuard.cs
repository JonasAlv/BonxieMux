using Skua.Core.Interfaces;

namespace ButlerV5;

/// <summary>
/// Snapshots and restores the client's AntiLag and Butler QoL toggles (InfiniteRange,
/// SkipCutscenes) so releasing a follower restores the user's pre-follow settings.
/// </summary>
internal sealed class ClientStateGuard
{
    private readonly IScriptInterface _bot;
    private bool _antiLagApplied;
    private bool _antiLagPrior;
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
            _antiLagPrior = _bot.Options.AntiLag;
            _antiLagApplied = true;
            DebugLog.Log("Follower", $"AntiLag ON (source={source})");
        }
        if (!_bot.Options.AntiLag)
            _bot.Options.AntiLag = true;
    }

    public void RevertAntiLag()
    {
        if (!_antiLagApplied)
            return;
        _antiLagApplied = false;
        if (_bot.Options.AntiLag != _antiLagPrior)
            _bot.Options.AntiLag = _antiLagPrior;
        _antiLagPrior = false;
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
}
