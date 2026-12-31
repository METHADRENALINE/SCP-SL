using System;
using System.Collections.Generic;
using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class SurfacePatrolTests
{
    [Fact]
    public void GateBShortcutIsOnlyForTheDropTowardsTheLowerRoad()
    {
        var balcony = new TrailPoint(63.7f, -4.31f, -32);
        var bunker = new TrailPoint(29.95f, -8.12f, -33.7f);
        Assert.True(SurfacePatrol.GateBDrop(balcony, bunker, true, false));
        Assert.False(SurfacePatrol.GateBDrop(balcony, bunker, false, false));
        Assert.False(SurfacePatrol.GateBDrop(balcony, bunker, true, true));
        Assert.False(SurfacePatrol.GateBDrop(bunker, balcony, true, false));
        Assert.False(SurfacePatrol.GateBDrop(balcony, new TrailPoint(105, -8, -39), true, false));
        Assert.False(SurfacePatrol.GateBDrop(balcony, new TrailPoint(20, .95f, -30), true, false));
        Assert.Equal(1, SurfacePatrol.RampDirection(bunker, balcony));
    }

    [Fact]
    public void JumpNeedsEnoughSpeedAndASuitableLanding()
    {
        Assert.True(SurfacePatrol.LandingReachable(4.04f, 5f, 5.4f, 4.9f, 19.62f, out float time, out float impact));
        Assert.InRange(time, .9f, 1.05f);
        Assert.InRange(impact, 13f, 14f);
        Assert.False(SurfacePatrol.LandingReachable(4.04f, 5f, 3f, 4.9f, 19.62f, out _, out _));
        Assert.False(SurfacePatrol.LandingReachable(4.04f, 5f, 6f, 0, 19.62f, out _, out _));
        Assert.False(SurfacePatrol.LandingReachable(4.04f, 5f, 6f, 4.9f, 0, out _, out _));
        Assert.False(SurfacePatrol.LandingReachable(5f, 5f, 6f, 4.9f, 19.62f, out _, out _));
    }

    [Theory]
    [InlineData(-8f, .95f, 0f)]
    [InlineData(125f, -4.5f, -44f)]
    public void IsolatedPatrolChecksBothGatesAndBothRoadLevels(float x, float y, float z)
    {
        var firstChoices = new HashSet<int>();
        for (int seed = 0; seed < 48; seed++)
        {
            var patrol = new SurfacePatrol();
            var random = new Random(seed);
            var visited = new HashSet<int>();
            var position = new TrailPoint(x, y, z);
            float now = 1450f;
            for (int i = 0; i < 30; i++)
            {
                int target = patrol.Choose(position, now, seed / 48f, 1f - seed / 48f, random);
                Assert.InRange(target, 0, SurfacePatrol.Landmarks.Length - 1);
                if (i == 0) firstChoices.Add(target);
                visited.Add(target);
                var destination = SurfacePatrol.Landmarks[target];
                float distance = SurfacePatrol.Distance(position, destination);
                Assert.True(patrol.Continue(distance, now));
                Assert.Equal(target, patrol.Choose(position, now + 1f, 1f, 0, random));
                now += distance / 4f;
                Assert.False(patrol.Continue(1.5f, now));
                position = destination;
                now += 4f;
            }
            Assert.Equal(SurfacePatrol.Landmarks.Length, visited.Count);
        }
        Assert.True(firstChoices.Count > 1);
    }

    [Fact]
    public void StalledPatrolTriesOtherPlacesAndCanReturnToTheBlockedOne()
    {
        var patrol = new SurfacePatrol();
        var random = new Random(11);
        var position = new TrailPoint(45f, -8.4f, -40f);
        int blocked = patrol.Choose(position, 100, .5f, .5f, random);
        for (int i = 0; i < 13; i++) Assert.True(patrol.Continue(41f, 100 + i));
        Assert.False(patrol.Continue(41f, 113));
        for (int i = 1; i < SurfacePatrol.Landmarks.Length; i++)
        {
            int other = patrol.Choose(position, 114, .5f, .5f, random);
            Assert.NotEqual(-1, other);
            Assert.NotEqual(blocked, other);
            patrol.Block(114);
        }
        Assert.Equal(-1, patrol.Choose(position, 115, .5f, .5f, random));
        Assert.Equal(blocked, patrol.Choose(position, 143, .5f, .5f, random));
        patrol.Reset();
        Assert.Equal(-1, patrol.Active);
        Assert.NotEqual(-1, patrol.Choose(position, 1, .5f, .5f, random));
    }

    [Fact]
    public void FootstepsAllowOneInvestigationThenPatrolResumesDespiteFurtherNoise()
    {
        var patrol = new SurfacePatrol();
        Assert.True(patrol.InvestigateSteps(10, 14, .8f));
        Assert.True(patrol.InvestigateSteps(11, 14, .8f));
        Assert.False(patrol.InvestigateSteps(14, 17, .8f));
        Assert.True(patrol.InvestigateSteps(19, 23, .8f));
    }

    [Fact]
    public void WalkingAwayFromGateBOnTheLowerRoadIsProgressTowardTheRamp()
    {
        var low = new TrailPoint(65.9f, -8.4f, -38.1f);
        var nearRamp = new TrailPoint(93.9f, -6.9f, -39f);
        var top = new TrailPoint(87.3f, -4.3f, -36.6f);
        var gate = new TrailPoint(65, -4.3f, -36f);
        Assert.Equal(1, SurfacePatrol.RampDirection(low, gate));
        Assert.Equal(-1, SurfacePatrol.RampDirection(gate, low));
        Assert.Equal(0, SurfacePatrol.RampDirection(top, gate));
        Assert.Equal(0, SurfacePatrol.RampDirection(gate, new TrailPoint(125f, -11f, 22f)));
        Assert.Equal(0, SurfacePatrol.RampDirection(nearRamp, low));
        Assert.True(low.Distance(gate) < nearRamp.Distance(gate));
        Assert.True(SurfacePatrol.Distance(low, gate) > SurfacePatrol.Distance(nearRamp, gate));
        Assert.True(SurfacePatrol.Distance(nearRamp, gate) > SurfacePatrol.Distance(top, gate));
    }
}
