using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class DoorTransitTests
{
    [Theory]
    [InlineData(4f, 8f, true)]
    [InlineData(4f, 2f, false)]
    [InlineData(4f, -10f, false)]
    [InlineData(100f, 110f, false)]
    [InlineData(.01f, .4f, false)]
    public void DistinguishesTheFarSideOfANearbyDoor(float distanceSquared, float projection, bool reverse) =>
        Assert.Equal(reverse, TransitRules.BackThroughDoor(distanceSquared, projection));

    [Theory]
    [InlineData(1.02f, true, 3.9f, true)]
    [InlineData(.96f, true, .1f, true)]
    [InlineData(.68f, true, 0f, false)]
    [InlineData(1.02f, true, 4.7f, false)]
    [InlineData(1.02f, false, 0f, false)]
    [InlineData(1.65f, true, 4.7f, true)]
    public void ClearShortLandingsOnlyAfterCommittedMovement(float depth, bool crossing, float remaining, bool clear)
    {
        Assert.Equal(clear, TransitRules.ClearedDoor(depth, crossing, remaining));
    }

    [Fact]
    public void RepeatedReversalsWidenTheSearchUntilTheRouteCoolsOff()
    {
        var history = new DoorTransitPolicy<object>();
        var door = new object();
        history.Record(door, 1);
        Assert.Equal(0f, TransitRules.SearchExtension(history.RepeatCost(door, 2)));
        history.Record(door, 7);
        Assert.InRange(TransitRules.SearchExtension(history.RepeatCost(door, 8)), 1f, 7f);
        Assert.Equal(0f, TransitRules.SearchExtension(history.RepeatCost(new object(), 8)));
        Assert.Equal(0f, TransitRules.SearchExtension(history.RepeatCost(door, 51)));
    }

    [Theory]
    [InlineData(132, true, 1, 1, true)]
    [InlineData(120, true, 0, 0, false)]
    [InlineData(75, true, 0, 0, true)]
    [InlineData(60, true, 0, 0, true)]
    [InlineData(20, false, 1, 1, false)]
    [InlineData(double.PositiveInfinity, true, 1, 1, false)]
    public void BudgetTimeToReachAndCallTheLift(double remaining, bool aware, float caution, float intelligence, bool leave)
    {
        Assert.Equal(leave, TransitRules.LeaveLight(remaining, aware, caution, intelligence));
    }

    [Theory]
    [InlineData(-.92f, .05f, .7f, true)]
    [InlineData(.15f, .1f, 1f, true)]
    [InlineData(-.4f, .1f, -.8f, false)]
    [InlineData(-.8f, .5f, 0f, false)]
    [InlineData(-2f, .5f, 1f, false)]
    [InlineData(-.4f, 2.8f, 1f, false)]
    public void KeepSurveyStepsOutsideLift(float depth, float sideSquared, float forward, bool crossing)
    {
        Assert.Equal(crossing, TransitRules.DriftingIntoLift(depth, sideSquared, forward));
    }

    [Theory]
    [InlineData(2.9f, .3f, 1f, true)]
    [InlineData(.3f, 2.8f, 1f, true)]
    [InlineData(-.15f, .1f, 1f, false)]
    [InlineData(2.9f, 9f, 1f, false)]
    [InlineData(2.9f, .3f, -3f, false)]
    [InlineData(5.1f, .1f, 1f, false)]
    public void CellExitBelongsToThisCellOnly(float depth, float sideSquared, float height, bool inside)
    {
        Assert.Equal(inside, TransitRules.InsideCell(depth, sideSquared, height));
    }

    [Fact]
    public void PursuitUsesTheNearestOpeningBetweenTheObserverAndTheTarget()
    {
        Assert.True(TransitRules.OnSightline(6, 21, .3f, -1));
        Assert.False(TransitRules.OnSightline(14, 6, .3f, -1));
        Assert.False(TransitRules.OnSightline(-1, 21, .3f, -1));
        Assert.False(TransitRules.OnSightline(6, 21, 4, -1));
        Assert.False(TransitRules.OnSightline(6, 21, .3f, 4));
    }

    [Fact]
    public void FleeingAnAmbushDelaysTheReturnEvenIfTheRoomStillContainsLoot()
    {
        float eager = TransitRules.RetreatDelay(0, 1, 0, 0);
        float wary = TransitRules.RetreatDelay(1, 0, 0, 0);
        Assert.True(eager >= 5 && wary > eager);
        Assert.True(TransitRules.RetreatDelay(1, 0, 14, 0) > wary);
        Assert.InRange(TransitRules.RetreatDelay(1, 0, 300, 1), wary, 31f);
    }

    [Fact]
    public void RepeatingTheSameEntryIsDiscouragedWithoutBlockingTheOnlyExit()
    {
        var history = new DoorTransitPolicy<object>();
        var into914 = new object();
        var outOf914 = new object();
        history.Record(into914, 10);
        float first = history.RepeatCost(into914, 12);
        Assert.True(first > 0);
        Assert.Equal(0f, history.RepeatCost(outOf914, 12));
        history.Record(outOf914, 15);
        history.Record(into914, 18);
        float repeated = history.RepeatCost(into914, 19);
        Assert.True(float.IsFinite(repeated) && repeated > first);
        Assert.Equal(0f, history.RepeatCost(into914, 60));
        history.Reset();
        Assert.Equal(0f, history.RepeatCost(into914, 19));
    }

    [Fact]
    public void OccupiedAirlockFinishesItsCycleBeforeAnotherUse()
    {
        Assert.True(TransitRules.WaitAtAirlock(8.9f, 9f, 0f));
        Assert.True(TransitRules.WaitAtAirlock(9.2f, 9f, .18f));
        Assert.False(TransitRules.WaitAtAirlock(9.3f, 9f, 0));
    }

    [Theory]
    [InlineData(-.7f, false, .9f, false, false)]
    [InlineData(-.7f, true, .5f, false, false)]
    [InlineData(-.7f, true, .9f, false, true)]
    [InlineData(.75f, false, 0f, false, true)]
    [InlineData(-.7f, false, 0f, true, true)]
    public void ClosingLeavesAreNeverChasedFromTheWrongSide(float depth, bool opened, float aperture,
        bool bypass, bool expected) =>
        Assert.Equal(expected, TransitRules.ContinueCrossing(depth, opened, aperture, bypass));

    [Fact]
    public void ElevatorRetreatRequiresEvidenceAndDependsOnThePassenger()
    {
        Assert.Equal(0f, TransitRules.ReturnChance(.98f, .2f, .2f, false));
        float cautious = TransitRules.ReturnChance(.98f, .2f, .7f, false);
        float bold = TransitRules.ReturnChance(.2f, .9f, .7f, false);
        Assert.True(cautious > bold && bold > 0f);
        Assert.InRange(TransitRules.ReturnChance(.98f, .2f, .7f, true), cautious, .99f);
    }

    [Theory]
    [InlineData(.8f, false, false)]
    [InlineData(6f, false, true)]
    [InlineData(.8f, true, true)]
    public void FollowerJudgesItsOwnTeslaWindow(float gap, bool crowded, bool missesFirst)
    {
        var crossing = new TeslaCrossing();
        bool Wait(float now) => crossing.Wait(now, true, .9f, 1f, 1.05f, .22f, gap, crowded);
        Assert.True(Wait(0));
        Assert.True(Wait(.5f));
        Assert.True(Wait(1f));
        Assert.Equal(missesFirst, Wait(1.35f));
        if (!missesFirst) return;
        Assert.True(Wait(1.8f));
        Assert.True(Wait(2.3f));
        Assert.True(Wait(2.8f));
        Assert.False(Wait(3.2f));
    }

    [Fact]
    public void LosingSightOfTheTeslaDiscardsTheOldTimingEstimate()
    {
        var crossing = new TeslaCrossing();
        Assert.True(crossing.Wait(0, true, .9f, 1f, .7f, .2f, 0, false));
        Assert.True(crossing.Wait(1.4f, true, .9f, 1f, .7f, .2f, 0, false));
        Assert.False(crossing.Wait(2.7f, false, .9f, 1f, .7f, .2f, 0, false));
    }

    [Fact]
    public void RepeatedBurstsDoNotLeaveFollowersWaitingIndefinitely()
    {
        var rolls = new Random(4571);
        for (int i = 0; i < 500; i++)
        {
            var crossing = new TeslaCrossing();
            float windup = .65f + .5f * rolls.NextSingle();
            float cooldown = .45f + .75f * rolls.NextSingle();
            float margin = .08f + .27f * rolls.NextSingle();
            float time = 0;
            while (time < 6f && crossing.Wait(time, true, windup, cooldown, 1.15f, margin, 7f, true))
                time += .12f + .095f * rolls.NextSingle();
            Assert.InRange(time, windup + cooldown + windup, 5.99f);
        }
    }
}
