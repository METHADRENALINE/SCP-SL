using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class DepartureMemoryTests
{
    private readonly DepartureMemory<object> memory = new();
    private readonly object subject = new(), gate = new(), first = new(), second = new();

    private void Leave(object partner, float now)
    {
        memory.Depart(subject, partner, gate, now);
        memory.Depart(partner, subject, gate, now);
    }

    private bool Trip(object partner, float now)
    {
        Leave(partner, now);
        Assert.False(memory.Observe(subject, gate, true, now + 7f));
        Assert.False(memory.Observe(subject, null, true, now + 7.6f));
        return memory.Observe(subject, null, true, now + 8.2f);
    }

    [Fact]
    public void TwoDifferentMissingAlliesRaiseOneConcern()
    {
        Assert.False(Trip(first, 1));
        Assert.True(Trip(second, 30));
        Assert.False(memory.Observe(subject, gate, true, 39));
        Assert.False(Trip(new object(), 43));
    }

    [Fact]
    public void APartnerSeenAgainClearsThePattern()
    {
        Assert.False(Trip(first, 1));
        memory.Observe(first, gate, true, 14f);
        Assert.False(Trip(second, 25f));
    }

    [Fact]
    public void SeeingTheReturnDownTheHallStillRequiresTheSameDoorway()
    {
        Assert.False(Trip(first, 1));
        Leave(second, 20f);
        Assert.False(memory.Observe(subject, null, true, 30f));
        Assert.False(memory.Observe(subject, gate, true, 30.6f));
        Assert.True(memory.Observe(subject, null, true, 31.7f));
    }

    [Fact]
    public void ABriefBlindSpotOrADifferentDoorIsNotAReturn()
    {
        Leave(first, 1f);
        Assert.False(memory.Observe(subject, gate, true, 2f));
        Assert.False(memory.Observe(subject, gate, true, 3.2f));
        Assert.False(memory.Observe(subject, new object(), true, 9f));
        Assert.False(memory.Observe(subject, null, true, 10.2f));
        Assert.False(Trip(second, 20f));
    }

    [Fact]
    public void ACompanionFollowingBehindOrLostSightStopsTheInference()
    {
        Leave(first, 1f);
        Assert.False(memory.Observe(subject, gate, true, 12f));
        Assert.False(memory.Observe(subject, null, false, 12.6f));
        Assert.False(memory.Observe(subject, null, true, 13.3f));
        Leave(first, 17f);
        Assert.False(memory.Observe(subject, gate, true, 25f));
        Assert.False(memory.Observe(subject, null, true, 29f));
        Assert.False(Trip(second, 40f));
    }

    [Fact]
    public void SameCompanionOldSightingsAndNewLivesDoNotStack()
    {
        Assert.False(Trip(first, 1));
        Assert.False(Trip(first, 20));
        Assert.False(Trip(second, 220));
        memory.Forget(subject);
        Assert.False(Trip(first, 240));
        memory.Clear();
        Assert.False(Trip(second, 260));
    }
}
