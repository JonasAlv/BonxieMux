using CommunityToolkit.Mvvm.Messaging;
using Skua.Core.Interfaces;
using Skua.Core.Models.Auras;
using Skua.Core.Models.Monsters;
using System.Text.RegularExpressions;

namespace Skua.Core.Scripts.Helpers;

/// <summary>
/// Helper for managing ultra boss mechanics
/// </summary>
public class UltraBossHelper : IUltraBossHelper, IDisposable
{
    private readonly Lazy<IScriptCombat> _lazyCombat;
    private int _disposed;
    public UltraBossHelper(
        IMessenger messenger,
        Lazy<IScriptPlayer> player,
        Lazy<IScriptCombat> combat)
    {
        _lazyCombat = combat;
    }

    private IScriptCombat Combat => _lazyCombat.Value;

    public bool IsCounterAttackEnabled { get; private set; }
    public bool IsCounterAttackActive { get; private set; }


    public void EnableCounterAttack()
    {
        if (IsCounterAttackEnabled)
            return;

        IsCounterAttackEnabled = true;
        Combat.EnableCounterHandler = true;
    }

    public void DisableCounterAttack()
    {
        if (!IsCounterAttackEnabled)
            return;

        IsCounterAttackEnabled = false;
        IsCounterAttackActive = false;
        Combat.EnableCounterHandler = false;
    }

    public void SetAttacksStopped(bool shouldStop)
    {
        Combat.StopAttacking = shouldStop;
        if (shouldStop)
        {
            return;
        }

        IsCounterAttackActive = false;
    }

    public (bool hasPositive, bool hasNegative, bool hasReversed) AnalyzeChargeMechanics(
        IScriptSelfAuras auras,
        string positiveChargeName,
        string negativeChargeName,
        string? reversedSuffix = null)
    {
        bool positiveCharge = auras.HasActiveAura(positiveChargeName);
        bool negativeCharge = auras.HasActiveAura(negativeChargeName);
        bool hasReversed = false;

        if (!string.IsNullOrEmpty(reversedSuffix))
        {
            hasReversed = auras.HasAnyActiveAura(
                positiveChargeName + reversedSuffix,
                negativeChargeName + reversedSuffix);
        }

        return (positiveCharge, negativeCharge, hasReversed);
    }

    public bool CheckAuraThreshold(IScriptSelfAuras auras, string auraName, int threshold, string comparison = ">=")
    {
        float value = auras.GetAuraValue(auraName);
        return comparison switch
        {
            "<" => value < threshold,
            ">" => value > threshold,
            "<=" => value <= threshold,
            ">=" => value >= threshold,
            "==" => value == threshold,
            "!=" => value != threshold,
            _ => throw new ArgumentException($"Invalid comparison operator: {comparison}")
        };
    }

    public List<Aura> GetAurasMatchingPattern(List<Aura> auras, string namePattern)
    {
        if (namePattern.Contains('*'))
        {
            Regex regex = new(
                "^" + Regex.Escape(namePattern).Replace("\\*", ".*") + "$",
                RegexOptions.IgnoreCase,
                TimeSpan.FromMilliseconds(100));
            return auras.Where(a => a.Name is not null && regex.IsMatch(a.Name)).ToList();
        }
        else
        {
            return auras.Where(a => string.Equals(a.Name, namePattern, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    public bool ShouldUseSkill(IScriptSelfAuras selfAuras, Dictionary<string, Func<float, bool>> conditions)
    {
        return conditions.All(condition =>
        {
            float auraValue = selfAuras.GetAuraValue(condition.Key);
            return condition.Value(auraValue);
        });
    }

    public bool ShouldUseSkill(IScriptTargetAuras targetAuras, Dictionary<string, Func<float, bool>> conditions)
    {
        return conditions.All(condition =>
        {
            float auraValue = targetAuras.GetAuraValue(condition.Key);
            return condition.Value(auraValue);
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        DisableCounterAttack();
        GC.SuppressFinalize(this);
    }
}