using System;
using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class LanternRulesTests
{
    [Fact]
    public void LampIsForContainmentAndBreakingPursuit()
    {
        Assert.Equal(0f, LanternRules.Chance(1, 1, 1, false, false));
        float pursuer = LanternRules.Chance(.7f, .5f, .5f, false, true);
        float scp = LanternRules.Chance(.7f, .5f, .5f, true, false);
        Assert.InRange(pursuer, .5f, .95f);
        Assert.InRange(scp, .5f, .95f);
        Assert.True(scp < LanternRules.Chance(.7f, .5f, .5f, true, true));
        Assert.True(scp > LanternRules.Chance(.1f, .5f, .5f, true, false));
        Assert.InRange(LanternRules.Chance(1, 1, 1, true, true), .9f, .99f);
    }

    [Fact]
    public void ARunnerMustStillBeBehindTheDoorAtImpact()
    {
        Assert.False(LanternRules.CanContain(-1f, -3f, .7f));
        Assert.False(LanternRules.CanContain(.3f, 0f, .7f));
        Assert.False(LanternRules.CanContain(3f, 5f, .7f));
        Assert.True(LanternRules.CanContain(7f, 5f, .7f));
        Assert.True(LanternRules.CanContain(3f, -5f, .7f));
    }

    [Theory]
    [InlineData(4f, -.9f)]
    [InlineData(6f, -1.6f)]
    [InlineData(10f, -1.6f)]
    [InlineData(14f, -2.2f)]
    [InlineData(16f, -.8f)]
    public void FullThrowReachesFloorWithTheNativeUpwardsFactor(float distance, float height)
    {
        Assert.True(LanternRules.TryPitch(distance, height, 17f, .1f, 9.81f, out float pitch));
        double bias = .1 * (1 - Math.Abs(Math.Sin(pitch)));
        double time = distance / (17 * (Math.Cos(pitch) - Math.Sin(pitch) * bias));
        double impact = 17 * (Math.Sin(pitch) + Math.Cos(pitch) * bias) * time - 4.905 * time * time;
        Assert.InRange(Math.Abs(impact - height), 0, .021);
    }

    [Fact]
    public void UnreachableOrWeakShotsAreRejected()
    {
        Assert.False(LanternRules.TryPitch(5, -1, 8, .1f, 9.81f, out _));
        Assert.False(LanternRules.TryPitch(45, -1, 17, .1f, 9.81f, out _));
    }
}
