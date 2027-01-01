using Methadrenaline.Npcs;
using Xunit;
using Response = Methadrenaline.Npcs.Suspicion.Response;

namespace Methadrenaline.Server.Tests;

public sealed class SuspicionTests
{
    private readonly Suspicion memory = new(7);

    private Response Action(float now, bool armed = true, bool arrest = false) =>
        memory.Decide(now, .65f, .55f, .44f, armed, arrest);

    [Fact]
    public void RepeatedRumoursAndThreatsNeverJustifyForce()
    {
        for (int i = 1; i < 80; i++)
        {
            memory.Hint(i, .4f);
            memory.Aimed(i);
        }
        Assert.Equal(Response.Cover, Action(80, false, true));
        Assert.False(memory.CanAccuse(80));
        Assert.Equal(Response.None, Action(180));
    }

    [Fact]
    public void AimRequiresSustainedObservationAndHasCooldown()
    {
        Assert.False(memory.Aimed(1));
        Assert.False(memory.Aimed(4));
        Assert.True(memory.Aimed(4.6f));
        Assert.False(memory.Aimed(5.2f));
        Assert.Equal(Response.Watch, Action(5.2f));
    }

    [Fact]
    public void AStrayReportCannotTurnOneBulletIntoAnExecutionOrArrest()
    {
        memory.Hint(1, .49f);
        memory.Assault(3, 2, 1, true, false, false, true, singleReply: true);
        Assert.Equal(Response.Cover, Action(2, false, true));
        Assert.False(memory.CanAccuse(2));
        memory.Assault(3, 2.2f, 2, true, false, false, true, singleReply: true);
        Assert.Equal(Response.Engage, Action(2.2f));
        Assert.True(memory.CanAccuse(2.2f));
    }

    [Fact]
    public void SingleWitnessedBulletIsNotGroundsForDetention()
    {
        memory.Assault(3, 1, 1, false, false, false, false, singleReply: true);
        Assert.Equal(Response.Cover, Action(1, false, true));
    }

    [Fact]
    public void DirectVictimCanDefendBeforeWitnessIsCertain()
    {
        var victim = new Suspicion(7);
        victim.Assault(3, 5, 1, true, false, false, true);
        memory.Assault(3, 5, 1, false, false, false, true);
        Assert.Equal(Response.Engage, victim.Decide(5, .05f, .86f, .98f, true, false));
        Assert.Equal(Response.Cover, Action(5));
        Assert.Equal(Response.Withdraw, memory.Decide(5, .2f, .8f, .6f, true, false));
        Assert.False(memory.Confirmed);
        Assert.False(victim.Confirmed);
        Assert.Equal(Response.None, victim.Decide(120, .05f, .86f, .98f, true, false));
    }

    [Fact]
    public void SeeingTheFirstShotExcusesTheResponseOnlyForThatConfrontation()
    {
        memory.Assault(3, 5, 1, false, false, false, true);
        Assert.True(memory.Provoked(3, 8));
        Assert.False(memory.Provoked(2, 8));
        Assert.False(memory.Provoked(3, 18));
    }

    [Fact]
    public void WitnessUnderstandsInterventionAgainstARepeatedAttacker()
    {
        memory.Assault(3, 5, 1, false, false, false, true);
        Assert.False(memory.Provoked(8, 5));
        memory.Assault(3, 6, 2, false, false, false, true);
        Assert.True(memory.Provoked(8, 7));
        Assert.False(memory.Provoked(8, 18));
    }

    [Fact]
    public void CrossfireEvenWhenLethalRemainsUncertain()
    {
        for (int i = 0; i < 10; i++) memory.Assault(3, 1, i, false, true, i == 9, false);
        Assert.False(memory.Confirmed);
        Assert.False(memory.CanAccuse(1));
        Assert.Equal(Response.Cover, Action(1, false, true));
        Assert.Equal(Response.None, Action(140));
    }

    [Fact]
    public void ShotgunPelletsCountOnceAndDeathUpgradesTheSameShot()
    {
        Assert.True(memory.Assault(3, 1, 100, false, false, false, true));
        for (int i = 0; i < 12; i++)
            Assert.False(memory.Assault(3, 1, 100, false, false, false, true));
        Assert.False(memory.Confirmed);
        Assert.True(memory.Assault(3, 1, 100, false, false, true, true));
        Assert.False(memory.Assault(3, 1, 100, false, false, true, true));
        Assert.False(memory.Confirmed);
        Assert.Equal(.82f, memory.Score(1), 3);
        Assert.True(memory.Assault(4, 25, 502, false, false, true, true));
        Assert.True(memory.Confirmed);
        Assert.Equal(Response.Engage, Action(1800, false, true));
    }

    [Fact]
    public void DeliberateBurstPersistsButDistantAccidentsDoNotAccumulate()
    {
        var sporadic = new Suspicion(7);
        for (int i = 1; i <= 3; i++)
        {
            memory.Assault(3, i, i, false, false, false, true);
            sporadic.Assault(3, i * 120, i, false, false, false, true);
        }
        Assert.Equal(Response.Engage, Action(2000));
        Assert.True(memory.Confirmed);
        Assert.False(sporadic.Confirmed);
        Assert.Equal(Response.None, sporadic.Decide(2000, .6f, .5f, .5f, true, false));
    }

    [Fact]
    public void KillingAnUnarmedAllyIsRememberedAndSurrenderCanChangeTheResponse()
    {
        memory.Assault(3, 5, 1, false, false, true, false);
        Assert.True(memory.Confirmed);
        Assert.Equal(Response.Engage, Action(1700, true, true));
        Assert.Equal(Response.Detain, Action(1800, false, true));
        Assert.Equal(Response.Engage, Action(1900, true, true));
        Assert.Equal(Response.None, new Suspicion(8).Decide(1900, 1, 1, 0, true, true));
    }
}
