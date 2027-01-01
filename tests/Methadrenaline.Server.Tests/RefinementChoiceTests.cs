using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class RefinementChoiceTests
{
    [Theory]
    [InlineData(true, false, false, true, false, false, true)]
    [InlineData(true, false, true, true, true, false, false)]
    [InlineData(true, true, false, false, true, false, true)]
    [InlineData(false, false, false, true, false, false, false)]
    [InlineData(false, true, false, true, false, false, true)]
    [InlineData(false, true, false, false, true, false, true)]
    [InlineData(false, false, true, true, true, false, true)]
    [InlineData(false, false, true, true, true, true, false)]
    public void EscortNeedsBothDoorsWhileOthersFollowTheirAccessGoal(bool escort, bool wantsGate, bool wantsO5,
        bool checkpoint, bool gate, bool o5, bool expected)
    {
        Assert.Equal(expected, RefinementChoice.NeedsClearance(escort, wantsGate, wantsO5, checkpoint, gate, o5));
    }

    [Fact]
    public void EscortKeepsTheirLastWeaponAndOnlyDetoursForAccess()
    {
        Assert.Equal(0f, RefinementChoice.GearChance(false, true, true, true, 1f, 1f, 0f));
        Assert.True(RefinementChoice.GearChance(true, true, true, true, 1f, 1f, 0f) > 0f);
        Assert.True(RefinementChoice.MayDetour(false, false, true, true));
        Assert.False(RefinementChoice.MayDetour(false, true, true, false));
        Assert.True(RefinementChoice.MayDetour(true, false, false, false));
    }

    [Fact]
    public void GearInterestRewardsExperienceAndSparesButDoesNotGuaranteeAnUpgrade()
    {
        float novice = RefinementChoice.GearChance(false, true, false, false, .6f, .1f, .8f);
        float skilled = RefinementChoice.GearChance(false, true, false, false, .6f, .9f, .8f);
        float spare = RefinementChoice.GearChance(true, true, false, false, .6f, .9f, .8f);
        Assert.True(novice > 0f && novice < skilled && skilled < spare && spare < 1f);
    }
}
