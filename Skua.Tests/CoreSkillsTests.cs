using Skua.Core.Interfaces;
using Skua.Core.Models.Skills;
using Skua.Core.Skills;
using System.Collections.Generic;
using Xunit;

namespace Skua.Tests;

public sealed class CoreSkillsTests
{
    [Fact]
    public void AdvancedSkillsParserHandlesMultiAuraSpaceBeforeOrAndUnquotedDigits()
    {
        List<AdvancedSkillJson> parsed = AdvancedSkillsParser.ParseSkillString("1 MA<\"A\" 1 : MA<\"B\" 2 | 2 A<Aura2 3 S");
        Assert.Equal(2, parsed.Count);
        Assert.True(parsed[0].MultiAura);
        Assert.Equal("OR", parsed[0].MultiAuraOperator);
        Assert.Equal(2, parsed[0].Rules!.Count);

        Assert.True(parsed[1].SkipOnMatch);
        SkillRuleJson aura = Assert.Single(parsed[1].Rules!);
        Assert.Equal("Aura2", aura.AuraName);
        Assert.Equal(3f, aura.Value);
    }

    [Fact]
    public void MasterSkillProviderPreInitOnTargetResetAndStopDoNotThrow()
    {
        var provider = new MasterSkillProvider();
        Assert.False(provider.OnTargetReset());
        provider.Stop();
    }

    [Fact]
    public void ClassRoutineCacheDoesNotRouteTimelessDarkCasterToChronomancer()
    {
        IClassRoutine routine = ClassRoutineCache.GetRoutine("Timeless Dark Caster");
        Assert.NotEqual("ChronomancerRoutine", routine.GetType().Name);
    }

    [Fact]
    public void SkillRuleParserPreservesFollowingRuleWhenAuraTargetOmitted()
    {
        ParsedSkillStep step = SkillRuleParser.Parse("A<\"Buff\" 0 H<50%");
        Assert.Equal(2, step.Rules.Count);
        Assert.Equal(ParsedRuleKind.Aura, step.Rules[0].Kind);
        Assert.Equal("self", step.Rules[0].AuraTarget);
        Assert.Equal(ParsedRuleKind.Health, step.Rules[1].Kind);
        Assert.Equal(50f, step.Rules[1].Value);
    }

    [Fact]
    public void SkillRuleParserAndAdvancedSkillsParserDoNotSetShouldSkipOnAuraEndingInS()
    {
        ParsedSkillStep step = SkillRuleParser.Parse("A<Chaos");
        Assert.False(step.ShouldSkip);
        SkillRuleJson aura = Assert.Single(AdvancedSkillsParser.ParseSkillString("1 A<Chaos")[0].Rules!);
        Assert.Equal("Chaos", aura.AuraName);
        Assert.False(AdvancedSkillsParser.ParseSkillString("1 A<Chaos")[0].SkipOnMatch);

        Assert.True(SkillRuleParser.Parse("A<Chaos S").ShouldSkip);
        Assert.True(AdvancedSkillsParser.ParseSkillString("1 A<Chaos S")[0].SkipOnMatch);
    }

    [Fact]
    public void ClassRoutineCacheGetRoutineIsCaseInsensitive()
    {
        IClassRoutine mixed = ClassRoutineCache.GetRoutine("Void Highlord");
        IClassRoutine lower = ClassRoutineCache.GetRoutine("void highlord");
        Assert.Equal(lower.GetType(), mixed.GetType());
        Assert.Equal("VoidHighlordRoutine", mixed.GetType().Name);
    }

    [Fact]
    public void MasterSkillProviderInitUsesInjectedPlayerWithoutStaticInstance()
    {
        var provider = new MasterSkillProvider();
        provider.Init(
            CoreEngineTests.NoopProxy<IScriptPlayer>.Create(),
            CoreEngineTests.NoopProxy<IScriptSelfAuras>.Create(),
            CoreEngineTests.NoopProxy<IScriptTargetAuras>.Create(),
            CoreEngineTests.NoopProxy<IScriptCombat>.Create(),
            CoreEngineTests.NoopProxy<IFlashUtil>.Create());
        Assert.False(provider.OnTargetReset());
    }
}
