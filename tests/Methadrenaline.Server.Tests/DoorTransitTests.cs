using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class DoorTransitTests
{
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
