using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class PursuitMemoryTests
{
    [Theory]
    [InlineData(.5f, 0f)]
    [InlineData(1.2f, .5f)]
    [InlineData(1.6f, 1f)]
    [InlineData(3f, 1f)]
    public void RageSlowsOnlyAtMeleeDistance(float gap, float expected) =>
        Assert.Equal(expected, RagePursuit.Approach(gap), 4);

    [Theory]
    [InlineData(.01f)]
    [InlineData(.02f)]
    [InlineData(.04f)]
    public void RunningTargetDoesNotMakeRageAlternateBetweenStoppingAndSprinting(float tick)
    {
        float gap = 3.9f;
        for (float t = 0; t < 4f; t += tick)
        {
            float input = RagePursuit.Approach(gap);
            Assert.InRange(input, .74f, 1f);
            gap += (6f - 8f * input) * tick;
        }
        Assert.InRange(gap, 1.39f, 1.41f);
    }

    [Fact]
    public void SmallDistanceChangesDoNotSwitchMarksButCloserTargetsCanTakePriority()
    {
        float current = RagePursuit.MarkCost(25f, true, true);
        Assert.True(current < RagePursuit.MarkCost(24f, true, false));
        Assert.True(current > RagePursuit.MarkCost(9f, true, false));
        Assert.True(RagePursuit.MarkCost(25f, false, true) > RagePursuit.MarkCost(25f, true, false));
    }

    [Fact]
    public void LosingSightDoesNotGiveTheMedicAnImmediateAllClear()
    {
        var pressure = new PursuitMemory();
        pressure.Contact(10, 0, 0);
        Assert.True(pressure.Active(13.6f));
        Assert.False(pressure.Hear(13.6f, 6.1f, true));
        Assert.True(pressure.Hear(13.6f, 4, true));
        Assert.True(pressure.Active(16));
        Assert.True(pressure.Hear(16, 10, false));
        Assert.True(pressure.Hear(18, 3, true));
        Assert.False(pressure.Active(19));
        Assert.False(pressure.Hear(19, 1, false));
    }

    [Fact]
    public void ANewSightingRefreshesTheClockAndCautiousAgentsWaitLonger()
    {
        var pressure = new PursuitMemory();
        Assert.False(pressure.Hear(30, 2, false));
        pressure.Contact(30, 0, 0);
        Assert.False(pressure.Active(34));
        pressure.Contact(34, 1, 1);
        Assert.False(pressure.Hear(37, 12, false));
        Assert.True(pressure.Active(40));
        Assert.False(pressure.Active(42));
    }
}
