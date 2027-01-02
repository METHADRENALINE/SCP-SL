using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class JumpArcTests
{
    [Theory]
    [InlineData(4.6f, 4.9f)]
    [InlineData(5.4f, 4.9f)]
    [InlineData(6f, 5.6f)]
    public void TheRailMakesTheContainmentPlatformReachable(float speed, float impulse)
    {
        var jump = new JumpArc(speed, impulse, 19.6f, .22f);
        const float feet = .072f + .06f;
        const float rail = .89f;
        const float platform = 1.454f;
        Assert.True(jump.CanUsePlatformRoute());
        Assert.False(jump.Reach(platform - feet, 1.94f, out _));
        Assert.True(jump.Reach(rail - feet, .52f, out _));
        Assert.True(jump.Reach(platform - rail, 1.47f, out _));
        Assert.False(jump.Reach(platform - rail, 3.25f, out _));
    }

    [Fact]
    public void OnlyEnragedShyCanClearThePlatformInOneJump()
    {
        var calm = new JumpArc(3.9f, 3.7f, 19.6f, .22f);
        var rage = new JumpArc(8f, 7.7f, 19.6f, .22f);
        Assert.True(rage.CanUsePlatformRoute());
        Assert.False(calm.CanUsePlatformRoute());
        Assert.False(calm.Reach(.758f, .52f, out _));
        Assert.False(calm.Reach(1.454f, 3.5f, out _));
        Assert.True(rage.Reach(1.454f, 3.5f, out float time));
        Assert.Equal(1.454f, rage.Height(time), 4);
        Assert.True(rage.Travel(time) > 3.5f);
        Assert.False(rage.Reach(1.454f, 4.2f, out _));
    }

    [Theory]
    [InlineData(0, 4.9, 19.6, .1, 1)]
    [InlineData(4.6, 0, 19.6, .1, 1)]
    [InlineData(4.6, 4.9, 0, .1, 1)]
    [InlineData(4.6, 4.9, 19.6, -.9, 1)]
    [InlineData(4.6, 4.9, 19.6, .4, 0)]
    public void RejectsUnsupportedJumps(float speed, float impulse, float gravity, float rise, float gap)
    {
        Assert.False(new JumpArc(speed, impulse, gravity, .22f).Reach(rise, gap, out _));
    }

    [Fact]
    public void ReachingTheRailAloneIsNotEnoughToStart()
    {
        var slowed = new JumpArc(3f, 4.9f, 19.6f, .22f);
        Assert.True(slowed.Reach(.758f, .52f, out _));
        Assert.False(slowed.CanUsePlatformRoute());
    }

    [Theory]
    [InlineData(1.8f, .36f, 0f, .9f)]
    [InlineData(1.08f, .216f, 0f, .54f)]
    [InlineData(1.2f, .36f, -.3f, .9f)]
    public void FootSupportTracksSizeAndCrouching(float height, float radius, float center, float expected)
    {
        Assert.Equal(expected, JumpArc.FootOffset(height, radius, center), 4);
        Assert.False(JumpArc.Embedded(-.06f, .06f, height * .5f));
        Assert.False(JumpArc.Embedded(.04f, .06f, height * .5f));
        Assert.True(JumpArc.Embedded(.3f, .06f, height * .5f));
        Assert.False(JumpArc.Embedded(.65f, .06f, height * .5f));
    }

    [Theory]
    [InlineData(.02f, 4.6f)]
    [InlineData(.02f, 8f)]
    [InlineData(.0333f, 5.4f)]
    public void LandingDoesNotOscillateAtTheEdge(float dt, float speed)
    {
        float gap = .48f;
        for (int i = 0; i < 15 && !JumpArc.AtLanding(System.Math.Abs(gap), speed, dt); i++)
            gap -= speed * dt * System.Math.Sign(gap);
        Assert.True(JumpArc.AtLanding(System.Math.Abs(gap), speed, dt));
        Assert.InRange(gap, -.1f, .1f);
    }

    [Theory]
    [InlineData(.39f, -3.32f, .581f)]
    [InlineData(.38f, -3.35f, .313f)]
    [InlineData(-.7f, -2.6f, 0f)]
    public void ShyKeepsMovingAcrossThePitWhenRageStarts(float x, float start, float transition)
    {
        var arc = new JumpArc(3.9f, 3.7f, 19.6f, .22f);
        const float feet = 1.514f;
        Assert.True(PlatformExit.OnDeck(x, feet, start));
        foreach (float dt in new[] { 1f / 30f, .02f, 1f / 60f })
        {
            float z = start;
            float time = 0f;
            while (z < PlatformExit.Takeoff && time < 1f)
            {
                z += PlatformExit.LimitStep(z, 4.2f * dt, PlatformExit.Back, PlatformExit.Front);
                time += dt;
            }
            Assert.True(PlatformExit.CanLand(arc, z, feet, .906f, -.002f, .36f, .06f, dt, out float flight));
            Assert.InRange(flight, .59f, .66f);
            for (float air = dt; air <= flight; air += dt)
            {
                float height = feet + arc.Height(air);
                float speed = time + air < transition ? 4.2f : 3.9f;
                Assert.False(PlatformExit.Finished(false, true, air, height));
                if (!JumpArc.AtLanding(System.Math.Abs(PlatformExit.Landing - z), speed, dt))
                    z += System.Math.Sign(PlatformExit.Landing - z) * speed * dt;
                if (height <= .906f) Assert.True(z - .36f > -1.418f);
            }
            Assert.InRange(z, -.71f, -.49f);
            Assert.True(PlatformExit.Finished(true, true, flight, .06f));
        }
    }

    [Theory]
    [InlineData(3.9f, 3.7f)]
    [InlineData(4.2f, 3.7f)]
    [InlineData(8f, 7.7f)]
    [InlineData(4.6f, 4.9f)]
    [InlineData(5.4f, 4.9f)]
    [InlineData(6.4f, 5.6f)]
    [InlineData(7.3f, 5f)]
    public void DescentClearsTheRailForDifferentRolesAndScales(float speed, float impulse)
    {
        var arc = new JumpArc(speed, impulse, 19.6f, .22f);
        foreach (float radius in new[] { .36f, .216f })
        {
            Assert.True(PlatformExit.CanLand(arc, PlatformExit.Takeoff, 1.454f, .906f, -.002f,
                radius, .06f, 1f / 30f, out float flight));
            Assert.Equal(-1.456f, arc.Height(flight), 3);
        }
    }

    [Fact]
    public void TheRecordedDiagonalCanStrandShyButTheStraightDropWorks()
    {
        var arc = new JumpArc(3.9f, 3.7f, 19.6f, .22f);
        float diagonal = (float)System.Math.Sqrt(1.98f * 1.98f + 2.19f * 2.19f);
        Assert.False(arc.ClearRail(1.454f, .554f, 1.8f, diagonal, .02f, out _));
        Assert.False(PlatformExit.CanLand(arc, -3.35f, 1.514f, .9f, 0f, .36f, .06f, .02f, out _));
        Assert.True(PlatformExit.CanLand(arc, -2.74f, 1.514f, .9f, 0f, .36f, .06f, .02f, out _));
    }

    [Theory]
    [InlineData(0, 3.7f, .9f, 0f)]
    [InlineData(3.9f, 0, .9f, 0f)]
    [InlineData(3.9f, 3.7f, .9f, -12f)]
    [InlineData(3.9f, 3.7f, .9f, .89f)]
    [InlineData(3.9f, 3.7f, 1.48f, 0f)]
    [InlineData(2.5f, 3.7f, .9f, 0f)]
    public void NoBlindDropWhenTheJumpOrLandingIsUnsafe(float speed, float impulse, float rail, float floor)
    {
        var arc = new JumpArc(speed, impulse, 19.6f, .22f);
        Assert.False(PlatformExit.CanLand(arc, PlatformExit.Front, 1.514f, rail, floor, .36f, .06f, .02f, out _));
    }

    [Fact]
    public void RailAndLipContactsAreNotLandings()
    {
        Assert.True(PlatformExit.OnRail(-1.47f, 1.84f - .9f, -1.32f));
        Assert.True(PlatformExit.OnRail(-1.49f, 1.82f - .9f, -1.28f));
        Assert.False(PlatformExit.Finished(true, true, .4f, 1.5f));
        Assert.False(PlatformExit.Finished(true, true, .61f, .94f));
        Assert.True(PlatformExit.Finished(true, true, .73f, .13f));
        Assert.True(PlatformExit.Finished(true, false, .17f, 1.5f));
        Assert.True(PlatformExit.Finished(false, true, 1.51f, .94f));
    }

    [Fact]
    public void ABlockedJumpCannotWalkOverTheEdgeOrPreventBackingUp()
    {
        Assert.Equal(.025f, PlatformExit.LimitStep(-2.7f, .26f, PlatformExit.Back, PlatformExit.Front), 4);
        Assert.Equal(0f, PlatformExit.LimitStep(-2.6f, .21f, PlatformExit.Back, PlatformExit.Front));
        Assert.Equal(-.2f, PlatformExit.LimitStep(-2.6f, -.2f, PlatformExit.Back, PlatformExit.Front));
        Assert.Equal(0f, PlatformExit.LimitStep(PlatformExit.Left, -.2f, PlatformExit.Left, PlatformExit.Right));
    }

    [Fact]
    public void QuietShyCannotCollapseHisCapsule()
    {
        Assert.False(JumpArc.CanCrouch(3.64f, 0f));
        Assert.False(JumpArc.CanCrouch(0f, 1f));
        Assert.True(JumpArc.CanCrouch(2.4f, .65f));
    }
}
