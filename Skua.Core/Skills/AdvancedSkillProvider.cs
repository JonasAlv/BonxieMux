using System.Globalization;
using Skua.Core.Interfaces;
using Skua.Core.Models.Monsters;
using Skua.Core.Models.Skills;

namespace Skua.Core.Skills;

public class AdvancedSkillProvider : ISkillProvider
{
    private readonly IScriptPlayer _player;
    private readonly IScriptSelfAuras _self;
    private readonly IScriptTargetAuras _target;
    private readonly IScriptCombat _combat;
    private readonly IFlashUtil _flash;
    private readonly AdvancedSkillCommand _currentCommand;

    public AdvancedSkillProvider(IScriptPlayer player, IScriptSelfAuras self, IScriptTargetAuras target, IScriptCombat combat, IFlashUtil flash)
    {
        _player = player;
        _self = self;
        _target = target;
        _combat = combat;
        _flash = flash;
        _currentCommand = new AdvancedSkillCommand(flash);
    }

    private readonly UseRule[] _none = new[] { new UseRule(SkillRule.None) };

    public bool ResetOnTarget { get; set; } = false;
    private string? _lastTargetKey;
    public int SkillCount => _currentCommand.SkillCount;

    public (int, int) GetNextSkill()
    {
        return _currentCommand.GetNextSkill();
    }

    public void Load(string skills)
    {
        _currentCommand.Skills.Clear();
        _currentCommand.UseRules.Clear();
        _currentCommand.MatchAny.Clear();
        _currentCommand.Reset();
        _lastTargetKey = null;

        int index = 0;
        foreach (string command in skills.ToLower().Split('|'))
        {
            string trimmed = command.Trim();
            if (trimmed.Length > 0 && int.TryParse(trimmed.AsSpan(0, 1), out int skill))
            {
                _currentCommand.Skills.Add(index, skill);
                _currentCommand.UseRules.Add(trimmed.Length <= 1 ? _none : ParseUseRule(trimmed[1..]));
                _currentCommand.MatchAny.Add(trimmed.Length > 1 && SkillRuleText.HasOr(trimmed[1..]));
                ++index;
            }
        }
    }

    private UseRule[] ParseUseRule(string useRule)
    {
        ParsedSkillStep parsed = SkillRuleParser.Parse(useRule);
        if (parsed.Rules.Count == 0 && !parsed.ShouldSkip)
            return new[] { new UseRule(SkillRule.None) };

        List<UseRule> rules = new();
        List<AuraCheck> multiAuraChecks = new();

        foreach (ParsedSkillRule r in parsed.Rules)
        {
            switch (r.Kind)
            {
                case ParsedRuleKind.Wait:
                    rules.Add(new UseRule(SkillRule.Wait, true, (int)r.Value, parsed.ShouldSkip));
                    break;
                case ParsedRuleKind.PartyHealth:
                    rules.Add(new UseRule(SkillRule.PartyHealth, r.IsGreater, (int)r.Value, parsed.ShouldSkip, r.IsPercentage));
                    break;
                case ParsedRuleKind.Health:
                    rules.Add(new UseRule(SkillRule.Health, r.IsGreater, (int)r.Value, parsed.ShouldSkip, r.IsPercentage));
                    break;
                case ParsedRuleKind.Mana:
                    rules.Add(new UseRule(SkillRule.Mana, r.IsGreater, (int)r.Value, parsed.ShouldSkip, r.IsPercentage));
                    break;
                case ParsedRuleKind.Aura when !string.IsNullOrEmpty(r.AuraName):
                    rules.Add(new UseRule(SkillRule.Aura, parsed.ShouldSkip, r.AuraName, r.AuraTarget, r.IsGreater, r.Value));
                    break;
                case ParsedRuleKind.MultiAura when !string.IsNullOrEmpty(r.AuraName):
                    multiAuraChecks.Add(new AuraCheck
                    {
                        AuraName = r.AuraName,
                        StackCount = r.Value,
                        Greater = r.IsGreater,
                        AuraTarget = r.AuraTarget
                    });
                    break;
            }
        }

        if (multiAuraChecks.Count > 0)
            rules.Add(new UseRule(SkillRule.MultiAura, parsed.ShouldSkip, multiAuraChecks, parsed.MultiAuraOperator));

        // A step with nothing but the skip flag ("3S") keeps it: use the skill if it can be used now, else move on.
        return rules.Count == 0 ? new[] { new UseRule(SkillRule.None) { ShouldSkip = parsed.ShouldSkip } } : rules.ToArray();
    }

    public void Save(string file)
    {
    }

    public bool OnTargetReset()
    {
        if (!ResetOnTarget)
            return false;

        string? currentTargetKey = _player.HasTarget ? GetCurrentTargetKey() : null;

        if (currentTargetKey == null)
        {
            if (_lastTargetKey != null)
            {
                _lastTargetKey = null;
                _currentCommand.Reset();
                return true;
            }

            return false;
        }

        if (_lastTargetKey == null)
        {
            _lastTargetKey = currentTargetKey;
            return false;
        }

        if (!string.Equals(_lastTargetKey, currentTargetKey, StringComparison.Ordinal))
        {
            _lastTargetKey = currentTargetKey;
            _currentCommand.Reset();
            return true;
        }

        return false;
    }

    private string? GetCurrentTargetKey()
    {
        Monster? target = _player.Target;

        if (target == null)
            return null;

        return $"{target.MapID}:{target.ID}:{target.Cell}:{target.Name}";
    }

    public bool? ShouldUseSkill(int skillIndex, bool canUse)
    {
        return _currentCommand.ShouldUse(_player, _self, _target, skillIndex, canUse);
    }

    public void Stop()
    {
        _combat.CancelAutoAttack();
        _combat.CancelTarget();
        _lastTargetKey = null;
        _currentCommand.Reset();
    }

    public void OnPlayerDeath()
    {
        _lastTargetKey = null;
        _currentCommand.Reset();
    }
}