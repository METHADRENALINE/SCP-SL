using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class ShyAmbushTests
{
    [Fact]
    public void AnApproachingSoundCanChangeTheDecisionButDoesNotGuaranteeIt()
    {
        var silent = new ShyAmbush();
        var alerted = new ShyAmbush();
        Assert.False(silent.Choose(1, false, false, false, .6f, .8f, .3f, .4f));
        Assert.True(alerted.Choose(1, true, false, false, .6f, .8f, .3f, .4f));
        Assert.False(silent.Choose(1.2f, true, true, true, 1, 1, 0, 0));
        Assert.False(silent.Choose(20, true, true, true, 1, 1, 0, .96f));
    }

    [Fact]
    public void ShortStopsAndLongAmbushesAreBothPossible()
    {
        var brief = new ShyAmbush();
        var patient = new ShyAmbush();
        Assert.InRange(brief.Hold(100, 0, .5f, .19f, false), .8f, 3f);
        Assert.InRange(patient.Hold(100, 102, .8f, .94f, true), 50f, 70f);
        Assert.False(brief.Wait(104, 0, .5f));
        Assert.True(patient.Wait(145, 0, .8f));
        Assert.False(patient.Wait(175, 0, .8f));
    }

    [Fact]
    public void ANewCueExtendsTheWatchWithinAFiniteWindow()
    {
        var watch = new ShyAmbush();
        watch.Hold(100, 103, .5f, .3f, true);
        Assert.True(watch.Wait(101, 105, .6f));
        Assert.True(watch.Wait(108, 105, .6f));
        for (int t = 109; t < 165; t++)
            Assert.True(watch.Wait(t, t + 3f, .6f));
        Assert.False(watch.Wait(165, 168, .6f));
    }

    [Fact]
    public void AnEmptyWaitAndASuccessfulAmbushLeadToDifferentChoices()
    {
        var empty = new ShyAmbush();
        var contact = new ShyAmbush();
        empty.Hold(10, 0, .5f, .1f, false);
        contact.Hold(10, 0, .5f, .1f, false);
        empty.Leave(12, false, true);
        contact.Leave(11, true, false);
        Assert.False(contact.Holding);
        Assert.False(contact.Ready(13));
        Assert.False(empty.Choose(24, false, false, true, .5f, .5f, .5f, .34f));
        Assert.True(contact.Choose(24, false, false, true, .5f, .5f, .5f, .34f));
    }

    [Fact]
    public void LackOfTrafficPreventsLongIdleStops()
    {
        var watch = new ShyAmbush();
        Assert.InRange(watch.Hold(10, 0, 1, .99f, false), 0f, 10f);
    }
}
