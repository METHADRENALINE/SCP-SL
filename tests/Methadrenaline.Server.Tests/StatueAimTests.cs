using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class StatueAimTests
{
    [Theory]
    [InlineData(.98f, 64, false)]
    [InlineData(.98f, 3, true)]
    [InlineData(.999f, 144, true)]
    [InlineData(-1f, 1, false)]
    public void BlinkWaitsForTheTurnToFinish(float alignment, float distanceSquared, bool ok) =>
        Assert.Equal(ok, StatueAim.LinedUp(alignment, distanceSquared));

    [Fact]
    public void BreakneckExtendsTravelButNeverSnaps()
    {
        Assert.Equal(8f, StatueAim.BlinkLimit(8f, false));
        Assert.Equal(14.4f, StatueAim.BlinkLimit(8f, true), 4);
        Assert.False(StatueAim.CanSnapOnLanding(true, 0, 0));
    }

    [Theory]
    [InlineData(1.66f, 2.19f, true)]
    [InlineData(1.67f, 0f, false)]
    [InlineData(.5f, 2.2f, false)]
    [InlineData(.5f, -2.2f, false)]
    public void ATargetOutsideTheCurrentReticleIsNeverSubmitted(float squared, float height, bool expected) =>
        Assert.Equal(expected, StatueAim.CanSnapOnLanding(false, squared, height));

    [Fact]
    public void LongBlinksAndImprecisePlayersMissMoreOftenButStillUsuallyConnect()
    {
        float careful = StatueAim.LapseChance(.55f, 1, .17f, 8);
        float hurried = StatueAim.LapseChance(2.8f, 0, .4f, 8);
        Assert.InRange(careful, .02f, .05f);
        Assert.InRange(hurried, .08f, .11f);
        Assert.True(careful < hurried);
        Assert.True(StatueAim.LapseChance(2.8f, 0, .4f, 1) < hurried);
        foreach (float scatter in new[] { -.8f, .8f })
        {
            float miss = StatueAim.LandingOffset(2.8f, 8, hurried, .01f, scatter);
            float hit = StatueAim.LandingOffset(2.8f, 8, hurried, .95f, scatter);
            Assert.False(StatueAim.CanSnapOnLanding(false, miss * miss, 1));
            Assert.True(StatueAim.CanSnapOnLanding(false, hit * hit, 1));
            Assert.Equal(Math.Sign(scatter), Math.Sign(miss));
        }
    }

    [Theory]
    [InlineData(8, 6, .16f, true)]
    [InlineData(8, -1, 0, false)]
    [InlineData(8, 6, .36f, false)]
    [InlineData(3, 5, 0, false)]
    [InlineData(1, .1f, 0, false)]
    public void RouteBlinkMustAdvanceAlongTheCurrentSegment(float length, float progress, float deviationSquared, bool ok) =>
        Assert.Equal(ok, StatueAim.AlongRoute(length, progress, deviationSquared));
}
