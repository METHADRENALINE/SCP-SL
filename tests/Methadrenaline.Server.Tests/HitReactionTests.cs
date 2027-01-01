using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class HitReactionTests
{
    [Theory]
    [InlineData(.17f)]
    [InlineData(.4f)]
    public void EvenTheSlowestProfileCanCheckBehindBeforeTheResponseExpires(float reaction)
    {
        HitReaction hit = default;
        Assert.False(hit.Active(0));
        hit.Start(2f, reaction, true, true, 1f, .5f, .6f, .5f);
        Assert.False(hit.Active(2f));
        Assert.True(hit.Active(hit.ReactAt));
        Assert.True(hit.Active(hit.ReactAt + 180f / HitReaction.TurnSpeed(reaction) + .215f));
        Assert.False(hit.Active(hit.Until));
    }

    [Fact]
    public void BurstCannotPostponeOrRerollTheResponse()
    {
        HitReaction hit = default;
        Assert.True(hit.Start(10f, .4f, true, true, .3f, .9f, .3f, .5f));
        float ready = hit.ReactAt;
        float end = hit.Until;
        for (float now = 10.02f; now < end; now += .08f)
            Assert.False(hit.Start(now, .4f, true, true, 1f, .1f, .9f, .5f));
        Assert.Equal(ready, hit.ReactAt);
        Assert.Equal(end, hit.Until);
        Assert.True(hit.Retreat);
        Assert.True(hit.Start(end, .2f, true, true, 1f, .1f, .9f, .5f));
        Assert.False(hit.Retreat);
    }

    [Theory]
    [InlineData(false, false, .1f, 1f, .3f, .01f, false)]
    [InlineData(true, false, 1f, .1f, .9f, .99f, true)]
    [InlineData(true, true, 1f, .1f, .9f, .25f, false)]
    [InlineData(true, true, 1f, 1f, .3f, .25f, true)]
    [InlineData(true, true, .1f, .1f, .9f, .25f, true)]
    [InlineData(true, true, .1f, .1f, .9f, .9f, false)]
    public void FlightDependsOnAbilityToFightInjuryAndTemperament(bool human, bool armed, float hp,
        float caution, float boldness, float roll, bool retreat)
    {
        HitReaction hit = default;
        hit.Start(0, .3f, human, armed, hp, caution, boldness, roll);
        Assert.Equal(retreat, hit.Retreat);
    }

    [Fact]
    public void DirectionIsOnlyAnApproximateSector()
    {
        Assert.Equal(HitReaction.Bearing(158f, .5f, .7f), HitReaction.Bearing(178f, .5f, .7f));
        Assert.InRange(HitReaction.Bearing(180f, 0, -1), 165f, 179f);
        Assert.InRange(HitReaction.Bearing(-180f, 1, 1), -179f, -173f);
    }
}
