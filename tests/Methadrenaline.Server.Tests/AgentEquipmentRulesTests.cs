using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class AgentEquipmentRulesTests
{
    [Fact]
    public void MicroIsPopularButWoundedEscapeesMayPass()
    {
        static float Interest(bool seeks = false, bool wounded = false, bool escape = false, float caution = .8f) =>
            AgentEquipmentRules.MicroInterest(.6f, .5f, caution, seeks, wounded, escape);

        Assert.InRange(Interest(), .85f, .98f);
        Assert.True(Interest(seeks: true) > Interest());
        Assert.True(Interest(escape: true) < Interest());
        Assert.True(Interest(wounded: true) < Interest());
        Assert.True(Interest(wounded: true, escape: true, caution: .1f) > Interest(wounded: true, escape: true));
        Assert.InRange(AgentEquipmentRules.MicroInterest(1f, 1f, 0f, true, false, false), .9f, .99f);
    }

    [Fact]
    public void DisplayInterestRewardsNeedWithoutForcingAnInspection()
    {
        float armed = AgentEquipmentRules.DisplayInterest(.6f, .5f, false, false);
        Assert.True(AgentEquipmentRules.DisplayInterest(.6f, .5f, true, false) > armed);
        Assert.True(AgentEquipmentRules.DisplayInterest(.6f, .5f, false, true) < armed);
        Assert.True(AgentEquipmentRules.DisplayInterest(.6f, .8f, false, false) > armed);
        Assert.InRange(AgentEquipmentRules.DisplayInterest(1f, 1f, true, false), .8f, .99f);
    }

    [Theory]
    [InlineData(1.3f, 2f, .2f, true)]
    [InlineData(2f, 2f, .2f, false)]
    [InlineData(.3f, 10f, .2f, false)]
    [InlineData(.3f, 2f, 1.5f, false)]
    public void DisplayCourtesyEndsWhenOpenerLeavesOrAnotherItemIsSeen(float now,
        float distanceSquared, float offsetSquared, bool expected) =>
        Assert.Equal(expected, AgentEquipmentRules.InspectingDisplay(now, 2f, distanceSquared, offsetSquared));

    [Fact]
    public void SeeingARifleRackDoesNotForceADetour()
    {
        static float Interest(bool unarmed, bool lowAmmo, bool full = false, bool passing = false) =>
            AgentEquipmentRules.CabinetInterest(.5f, .6f, true, unarmed, lowAmmo, full, passing);

        Assert.True(Interest(true, false) > Interest(false, true));
        Assert.True(Interest(false, true) > Interest(false, false));
        Assert.True(Interest(false, true, full: true) < Interest(false, true));
        Assert.True(Interest(true, false, passing: true) < Interest(true, false));
        Assert.InRange(Interest(false, false, true, true), .01f, .99f);
        Assert.InRange(Interest(true, false), .01f, .99f);
        Assert.True(AgentEquipmentRules.CabinetInterest(.9f, .7f, false, false, false, false, false) >
            AgentEquipmentRules.CabinetInterest(.1f, .7f, false, false, false, false, false));
    }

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

    [Fact]
    public void ArmedFightersReserveTheBladeForIsolatedCloseTargets()
    {
        static float Chance(float meters, bool crowd = false, bool held = false) =>
            AgentEquipmentRules.BladeChance(meters, crowd, true, true, held, 1f, .6f, .4f, .8f, .7f);
        Assert.InRange(Chance(2f), .55f, .99f);
        Assert.Equal(0f, Chance(2f, crowd: true, held: true));
        Assert.Equal(0f, Chance(3.9f));
        Assert.True(Chance(3.9f, held: true) > 0f);
        Assert.Equal(0f, Chance(4.5f, held: true));
    }

    [Fact]
    public void BladePreferenceDependsOnTheRevivalSignalAmmunitionAndRisk()
    {
        static float Chance(bool ready = false, bool loaded = true, float health = 1f, float preference = .5f) =>
            AgentEquipmentRules.BladeChance(2.2f, false, ready, loaded, false, health, .55f, .7f, .6f, preference);
        Assert.True(Chance(ready: true) > Chance());
        Assert.True(Chance(loaded: false) > Chance());
        Assert.True(Chance(health: .2f) < Chance());
        Assert.True(Chance(preference: .9f) > Chance());
    }

    [Fact]
    public void ConcealmentIsMoreLikelyWhenWoundedExposedOrOutnumbered()
    {
        static float Chance(float health = .7f, bool crowd = false, bool exposed = false, float caution = .4f) =>
            AgentEquipmentRules.HatChance(health, crowd, exposed, caution, .5f);
        Assert.True(Chance(.3f) > Chance());
        Assert.True(Chance(crowd: true) > Chance());
        Assert.True(Chance(exposed: true) > Chance());
        Assert.True(Chance(caution: .9f) > Chance());
        Assert.InRange(Chance(.2f, true, true, 1f), .75f, .99f);
    }
}
