using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class DetentionPolicyTests
{
    [Fact]
    public void ConsecutiveCuffsRespectTheNativeCooldown()
    {
        Assert.InRange(DetentionPolicy.CuffInterval, .8f, 1f);
        Assert.True(DetentionPolicy.CanAdd(1, 2f, 1f, false, .6f, .7f));
        Assert.True(DetentionPolicy.CanAdd(4, 2f, 1f, false, .6f, .7f));
    }

    [Fact]
    public void GuardsDoNotAbandonTheGroupForAStray()
    {
        Assert.False(DetentionPolicy.CanAdd(2, 17f, 1f, false, 1f, 0f));
        Assert.False(DetentionPolicy.CanAdd(1, 2f, .2f, false, .6f, .7f));
        Assert.False(DetentionPolicy.CanAdd(1, 2f, 1f, true, .6f, .7f));
    }

    [Fact]
    public void CaptivesSpreadWhenThreatenedWithoutEnteringWarningRange()
    {
        var cautious = DetentionPolicy.FollowGap(1f, .1f, false);
        Assert.True(cautious > DetentionPolicy.FollowGap(0, .8f, false));
        Assert.InRange(DetentionPolicy.FollowGap(1f, 0, true), cautious, 7.6f);
    }

    [Fact]
    public void GuardsWaitAtChokesAndLeaveBeforeTheGroupStartsToOscillate()
    {
        Assert.False(DetentionPolicy.Regroup(8f, false, false, 0));
        Assert.True(DetentionPolicy.Regroup(8f, true, false, 0));
        Assert.True(DetentionPolicy.Regroup(6f, true, true, 0));
        Assert.False(DetentionPolicy.Regroup(5f, true, true, 0));
        Assert.False(DetentionPolicy.Regroup(8f, true, false, 3f));
    }

    [Fact]
    public void EmergencyBoardingIsShorterThanWaitingForTheWholeGroup()
    {
        float emergency = DetentionPolicy.BoardingTime(1f, 1f, true);
        Assert.True(emergency < DetentionPolicy.BoardingTime(0f, 0f, false));
        Assert.InRange(DetentionPolicy.BoardingTime(1f, 1f, false), 3f, 4.5f);
    }
}
