using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class BeamResponseTests
{
    [Fact]
    public void VisibleWindupMattersDuringCalmingDocileAndDistress()
    {
        var response = new BeamResponse();
        response.Notice(992.5f, .18f, .76f, .6f, .6f, .8f);
        Assert.False(response.Update(992.56f, true, true, 8f, null));
        Assert.True(response.Update(992.75f, true, true, 8f, null));
        Assert.True(response.Update(995f, true, true, 11f, null));
        Assert.True(response.Update(999.4f, true, true, 16f, null));
        Assert.False(response.Update(1000f, false, true, 17f, null));
        Assert.False(response.Active);
    }

    [Fact]
    public void ReturningToAttackOnlyMakesSenseWhileEnraged()
    {
        var response = new BeamResponse();
        response.Notice(0f, .15f, .24f, .8f, .9f, .4f);
        Assert.True(response.Update(.25f, true, true, 10f, null));
        Assert.True(response.Update(.6f, true, true, 12f, 4f));
        Assert.False(response.Update(3f, true, true, 14f, 1.6f));
        Assert.True(response.Update(4.7f, true, true, 7f, null));
        Assert.False(response.Update(5.5f, false, false, 9f, null));
        Assert.False(response.Active);
    }

    [Fact]
    public void RetreatEndsWithTheBeamBeforeRageExpires()
    {
        var response = new BeamResponse();
        response.Notice(878.8f, .18f, .42f, .86f, .8f, .6f);
        Assert.False(response.Update(878.85f, true, true, 1.3f, 20f));
        Assert.True(response.Update(879.1f, true, true, 1.3f, 19.7f));
        Assert.True(response.Update(882f, true, true, 19.7f, 16.8f));
        Assert.True(response.Update(883f, true, true, 22.2f, 15.8f));
        Assert.False(response.Update(883.6f, false, true, 18f, 15.2f));
        Assert.False(response.Active);
        Assert.False(response.Withdrawing);
    }

    [Fact]
    public void NoTrackingAfterLosingBothSightAndSound()
    {
        var response = new BeamResponse();
        response.Notice(1f, .12f, .2f, .9f, .5f, .2f);
        Assert.True(response.Update(1.4f, true, true, 9f, 15f));
        Assert.True(response.Update(1.8f, false, false, 14f, 14.6f));
        Assert.False(response.Update(2.2f, true, false, 15f, 14.2f));
        Assert.False(response.Active);
    }

    [Fact]
    public void KeepsTimeForTheReturnAndDoesNotReroll()
    {
        var response = new BeamResponse();
        response.Notice(12f, .12f, .1f, .8f, .7f, .7f);
        Assert.True(response.Update(12.3f, true, true, 6f, 3f));
        Assert.False(response.Update(13f, true, true, 15f, 2.3f));
        Assert.False(response.Update(13.4f, true, true, 7f, 1.9f));
        Assert.True(response.Active);
    }

    [Fact]
    public void DispositionChangesTheSameEncounter()
    {
        var cautious = new BeamResponse();
        var bold = new BeamResponse();
        cautious.Notice(0, .1f, .6f, .8f, .9f, .2f);
        bold.Notice(0, .1f, .6f, .3f, .1f, .95f);
        Assert.True(cautious.Update(.2f, true, true, 6f, 12f));
        Assert.False(bold.Update(.2f, true, true, 6f, 12f));
        Assert.True(BeamResponse.PrepareChance(.8f, .85f, .25f, .9f, true) >
            BeamResponse.PrepareChance(.4f, .2f, .9f, .3f, false));
    }

    [Theory]
    [InlineData(true, false, false, 7f, true, true)]
    [InlineData(true, false, false, 8f, true, false)]
    [InlineData(true, false, true, 7f, true, false)]
    [InlineData(false, true, false, 7f, true, false)]
    [InlineData(true, true, false, 7f, true, false)]
    [InlineData(true, false, false, 7f, false, false)]
    public void OnlyHoldSpinWithoutFiring(bool secondary, bool firing, bool careful, float now, bool loaded, bool expected) =>
        Assert.Equal(expected, BeamResponse.KeepCharge(secondary, firing, careful, 8f, now, loaded));
}
