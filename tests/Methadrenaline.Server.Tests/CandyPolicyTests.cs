using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class CandyPolicyTests
{
    [Theory]
    [InlineData(.149f, .8, 3)]
    [InlineData(.149f, .99, 2)]
    [InlineData(.15f, 0, 2)]
    [InlineData(1f, 0, 2)]
    public void TheThirdCandyIsAChoiceForLowIntelligenceOnly(float intelligence, double roll, int expected)
    {
        Assert.Equal(expected, CandyPolicy.Target(2, intelligence, .6f, .5f, roll));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    public void DifferentBowlLimitsDoNotTriggerAnExtraAttempt(int safeLimit, int expected)
    {
        Assert.Equal(expected, CandyPolicy.Target(safeLimit, .1f, .9f, .1f, 0));
    }

    [Fact]
    public void CrowdAndCuriosityAffectDetours()
    {
        Assert.False(CandyPolicy.Interested(0, .8f, .9f, false, 0));
        Assert.False(CandyPolicy.Interested(2, .5f, .3f, false, .74));
        Assert.True(CandyPolicy.Interested(2, .5f, .9f, false, .74));
        Assert.False(CandyPolicy.Interested(2, .5f, .9f, true, .74));
    }
}
