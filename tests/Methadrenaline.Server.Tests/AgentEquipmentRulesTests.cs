using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class AgentEquipmentRulesTests
{
    [Theory]
    [InlineData(9f, .8f, .9f, .2f, true)]
    [InlineData(4f, .8f, .9f, .2f, false)]
    [InlineData(9f, .2f, .9f, .2f, false)]
    [InlineData(9f, .8f, .3f, .2f, false)]
    [InlineData(9f, .8f, .9f, .9f, false)]
    public void LongChargeDependsOnStandoffReserveHealthAndPreference(float distance, float energy,
        float health, float preference, bool charge) =>
        Assert.Equal(charge, AgentEquipmentRules.ChargeMicro(distance, energy, health, .8f, preference));

    [Fact]
    public void EmptyWeaponsNeedAmmoEvenWhenFavored()
    {
        float score = AgentEquipmentRules.GunScore(18f, false, false, true, true, true, true, true, 10f);
        Assert.Equal(0f, score);
        Assert.True(AgentEquipmentRules.GunScore(10f, false, true, false, false, false, false, false, 0f) > 0);
    }

    [Fact]
    public void RangeAndPerksCanChangeThePreferredGun()
    {
        static float Score(bool close, bool shotgun, bool perk = false) =>
            AgentEquipmentRules.GunScore(11f, true, false, false, false, perk, close, shotgun, 0f);
        Assert.True(Score(true, true) > Score(true, false));
        Assert.True(Score(false, true) < Score(false, false));
        Assert.True(Score(false, true, true) > Score(false, false));
        Assert.True(Score(false, true) > AgentEquipmentRules.GunScore(14f, false, true, false, true, false, false, false, 0f));
    }

    [Theory]
    [InlineData(-2f, .01f, true, true)]
    [InlineData(2f, .02f, false, false)]
    [InlineData(4f, 4f, false, true)]
    [InlineData(11f, .01f, true, false)]
    [InlineData(11f, .01f, false, true)]
    [InlineData(23f, .01f, true, true)]
    public void AvoidsShootingThroughTeammates(float projection, float lateralSquared, bool piercing, bool safe) =>
        Assert.Equal(safe, AgentEquipmentRules.SafeLine(10f, projection, lateralSquared, .8f, piercing));

    [Fact]
    public void ShooterCautionMattersAtTheEdgeOfTheLine()
    {
        Assert.True(AgentEquipmentRules.SafeLine(10f, 6f, .26f, 0f, false));
        Assert.False(AgentEquipmentRules.SafeLine(10f, 6f, .26f, 1f, false));
    }

    [Fact]
    public void MicroHidWindingUpDoesNotFlickerAtTheRangeBoundary()
    {
        float start = AgentEquipmentRules.MicroRange(.5f, .9f, false);
        Assert.True(AgentEquipmentRules.MicroRange(.5f, .9f, true) > start);
        Assert.True(AgentEquipmentRules.MicroRange(.5f, .25f, false) < start);
    }

    [Fact]
    public void GrenadesDependOnTrainingRiskAndOpponent()
    {
        float ordinary = AgentEquipmentRules.GrenadeChance(.5f, .9f, false, false, false);
        Assert.True(ordinary > AgentEquipmentRules.GrenadeChance(.5f, .9f, true, false, false));
        Assert.True(ordinary < AgentEquipmentRules.GrenadeChance(.5f, .9f, false, true, false));
        Assert.True(ordinary < AgentEquipmentRules.GrenadeChance(.5f, .9f, false, false, true));
        Assert.InRange(AgentEquipmentRules.GrenadeChance(1f, 1f, false, true, true), .01f, .99f);
    }
}
