using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class DoorTransitTests
{
    [Theory]
    [InlineData(2.4f, 1.4f, 1.6f, true)]
    [InlineData(.3f, 1.4f, 1.6f, false)]
    [InlineData(.3f, 3.2f, 1.6f, true)]
    public void PursuitAfterCombatDoesNotInheritAnOldDoorTimeout(float elapsed, float best, float gap, bool reset) =>
        Assert.Equal(reset, TransitRules.NewApproach(elapsed, best, gap));

    [Theory]
    [InlineData(1.16f, .75f, .97f, true)]
    [InlineData(0f, 1.45f, .97f, false)]
    [InlineData(.3f, .15f, -3.5f, false)]
    [InlineData(.3f, .15f, 5.5f, false)]
    public void WaitingByTheLiftIsLocalToItsFloor(float x, float z, float height, bool wait) =>
        Assert.Equal(wait, TransitRules.HoldAtLanding(x * x + z * z, height));

    [Theory]
    [InlineData(true, false, 1.85f, true)]
    [InlineData(true, true, 2.45f, true)]
    [InlineData(false, false, .2f, false)]
    [InlineData(false, true, 1.85f, false)]
    [InlineData(false, true, .45f, true)]
    public void SteppingAsideDoesNotCancelAnIncomingCabin(bool arriving, bool reachable, float distance, bool wait) =>
        Assert.Equal(wait, TransitRules.WaitForArrival(arriving, reachable, distance * distance));

    [Theory]
    [InlineData(true, true, true, 1f, true)]
    [InlineData(true, true, true, .96f, true)]
    [InlineData(true, true, false, 1f, false)]
    [InlineData(true, true, true, .8f, false)]
    [InlineData(true, false, true, 1f, false)]
    [InlineData(false, true, true, 1f, false)]
    public void BoardingNeedsAnOpenDoorAndAStationaryCabinAtThisFloor(bool ready, bool here,
        bool opening, float aperture, bool safe) =>
        Assert.Equal(safe, TransitRules.CanBoard(ready, here, opening, aperture));

    [Theory]
    [InlineData(-1.35f, .8f, -.72f)]
    [InlineData(-.31f, -.95f, -.31f)]
    [InlineData(-.65f, .12f, 1.7f)]
    [InlineData(.19f, -.04f, 1.7f)]
    [InlineData(1.18f, .01f, 1.7f)]
    public void CrossAtTheCenterBeforeHeadingToABerth(float depth, float side, float target)
    {
        var approach = new ThresholdApproach();
        Assert.Equal((target, 0f), approach.Aim(depth, side, 1.7f, -1, 0));
    }

    [Fact]
    public void SlideClearOfAJambWithoutTurningBackOrChangingLaneEveryTick()
    {
        var approach = new ThresholdApproach();
        approach.Aim(-.28f, .27f, 1.15f, 1f, 0);
        Assert.Equal((1.15f, 0f), approach.Aim(-.28f, .27f, 1.15f, 1f, .43f));
        var step = approach.Aim(-.28f, .27f, 1.15f, 1f, .61f);
        Assert.True(step.Lane < 0);
        Assert.Equal(-.28f, step.Depth);
        Assert.Equal((1.15f, step.Lane), approach.Aim(-.28f, -.09f, 1.15f, 1f, .81f));
        Assert.Equal((1.15f, step.Lane), approach.Aim(.03f, -.16f, 1.15f, 1f, 1.26f));
        Assert.False(approach.Blocked);
    }

    [Fact]
    public void LateralOscillationDoesNotCountAsForwardProgress()
    {
        var approach = new ThresholdApproach();
        for (int tick = 0; tick <= 30; tick++)
            approach.Aim(-.2f, tick % 2 == 0 ? .19f : -.19f, 1.7f, 1, tick * .1f);
        Assert.True(approach.Blocked);
        approach.Aim(.09f, -.19f, 1.7f, 1, 3.2f);
        Assert.False(approach.Blocked);
    }

    [Fact]
    public void DisplacementToAnUnrelatedRoomCancelsTheOldCrossing()
    {
        Assert.True(TransitRules.LeftApproach(false, 40f));
        Assert.False(TransitRules.LeftApproach(false, 3f));
        Assert.False(TransitRules.LeftApproach(true, 40f));
    }

    [Theory]
    [InlineData(-1.17f, 0f, true)]
    [InlineData(-1.25f, .2f, true)]
    [InlineData(-1.25f, .8f, false)]
    [InlineData(-2.2f, .1f, false)]
    [InlineData(1.3f, .01f, false)]
    public void PhasingStartsFromTheApproachWithoutAimingThroughTheFrame(float depth, float sideSquared, bool inside) =>
        Assert.Equal(inside, TransitRules.InPhaseLane(depth, sideSquared));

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
    [InlineData(.83f, true, 3.9f, true)]
    [InlineData(.83f, true, 4.1f, false)]
    [InlineData(.74f, true, 0f, false)]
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
        var cycle = new AirlockCycle();
        cycle.Reserve(1, 9f);
        cycle.Reserve(1, 8.5f);
        Assert.True(cycle.Wait(1, 8.9f, 0f));
        Assert.True(cycle.Wait(1, 9.2f, .18f));
        Assert.False(cycle.Wait(1, 9.3f, 0));
    }

    [Fact]
    public void HallwayDoorsDoNotLockTheAirlockOrWaitForItsInsidePair()
    {
        var cycle = new AirlockCycle();
        cycle.Reserve(1, 53.46f + 2.45f);
        cycle.Reserve(2, 54.58f + 2.45f);
        Assert.True(cycle.Wait(1, 55.8f, 0));
        Assert.False(cycle.Wait(2, 55.8f, 0));
        Assert.False(cycle.Wait(1, 56.0f, 0));
        cycle.Reserve(1, 59.09f + 2.45f);
        Assert.False(cycle.Wait(2, 59.84f, 0));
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
