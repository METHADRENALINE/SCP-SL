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
}
