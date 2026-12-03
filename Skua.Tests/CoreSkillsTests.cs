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
}
