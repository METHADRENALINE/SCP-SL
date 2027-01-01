using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class FieldTacticsTests
{
    [Theory]
    [InlineData(0, 75, 75)]
    [InlineData(45, 75, 30)]
    [InlineData(60, 75, 0)]
    [InlineData(60, 100, 40)]
    [InlineData(80, 100, 0)]
    [InlineData(5, 0, 0)]
    public void ReservePizzaAtEightyPercentOfActualCapacity(float ahp, float maximum, float room)
    {
        Assert.Equal(room, FieldTactics.PizzaRoom(ahp, maximum));
        Assert.True(FieldTactics.PizzaChance(15, .55f, .9f, false) >
            FieldTactics.PizzaChance(15, .55f, .1f, false));
    }

    [Fact]
    public void TreatmentDoesNotInventAPathWhileAlreadySafeAndStationary()
    {
        Assert.False(FieldTactics.MoveWhileHealing(false, false, .6f, .8f, 0));
        Assert.True(FieldTactics.MoveWhileHealing(true, false, .6f, .8f, .45));
        Assert.True(FieldTactics.MoveWhileHealing(false, true, .95f, .4f, .58));
        Assert.False(FieldTactics.MoveWhileHealing(false, true, .1f, .4f, .58));
        Assert.False(FieldTactics.MoveWhileHealing(true, true, 1, 1, .99));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1.09, true)]
    [InlineData(1.11, false)]
    [InlineData(2.99, false)]
    [InlineData(3, true)]
    [InlineData(306.72, true)]
    [InlineData(307.95, false)]
    public void VisorPositionsStayFrozenBetweenPulses(double second, bool tracking) =>
        Assert.Equal(tracking, FieldTactics.MarkerTracking(second));

    [Fact]
    public void WindupNeedsTimeAndAReachableFloor()
    {
        Assert.False(FieldTactics.NearMarker(8f, 0f));
        Assert.False(FieldTactics.NearMarker(16f, -4f));
        Assert.False(FieldTactics.NearMarker(18f * 18f, 1f));
        Assert.True(FieldTactics.NearMarker(15.8f * 15.8f, 1.25f));
        float unknown = FieldTactics.ChargeChance(.7f, false, 36f, 43f);
        float suspected = FieldTactics.ChargeChance(.7f, false, 4f, 43f);
        float heard = FieldTactics.ChargeChance(.7f, true, 4f, .5f);
        Assert.InRange(unknown, .01f, suspected - .01f);
        Assert.InRange(suspected, unknown + .01f, heard - .01f);
    }

    [Fact]
    public void PizzaBuildsTemporaryHealthInQuietIntervalsUpToTheActualCap()
    {
        float full = FieldTactics.PizzaChance(15, .8f, .9f, false);
        Assert.Equal(0f, FieldTactics.PizzaChance(0f, 1, 1, true));
        Assert.Equal(0f, FieldTactics.PizzaChance(-5f, 1, 1, true));
        Assert.InRange(FieldTactics.PizzaChance(7f, .8f, .9f, false), .01f, full - .01f);
        Assert.InRange(FieldTactics.PizzaChance(30f, .8f, .9f, true), full + .01f, 1f);
        Assert.True(FieldTactics.PizzaChance(75f, .1f, .3f, false) < full);
    }

    [Fact]
    public void TacticalReloadDependsOnSafetyAndMagazineSize()
    {
        Assert.True(FieldTactics.ShouldReload(42, 55, .4f, true, .92f));
        Assert.False(FieldTactics.ShouldReload(42, 55, .4f, false, .92f));
        Assert.False(FieldTactics.ShouldReload(42, 55, .4f, true, .16f));
        Assert.False(FieldTactics.ShouldReload(13, 16, .6f, true, 1f));
        Assert.True(FieldTactics.ShouldReload(3, 30, .65f, false, .3f));
        Assert.False(FieldTactics.ShouldReload(0, 0, 1f, true, 1f));
    }

    [Fact]
    public void RefinerNeedsTimeToCrossTheThresholdAndDropTheItem()
    {
        Assert.True(AgentFacilityDecision.TimeToEnter(4f, 3f, 10f, .22f));
        Assert.False(AgentFacilityDecision.TimeToEnter(8f, 3f, 10f, .3f));
        Assert.False(AgentFacilityDecision.TimeToEnter(2f, 3f, 3.1f, .18f));
        Assert.False(AgentFacilityDecision.TimeToEnter(1f, .4f, 9f, .25f));
    }
}
