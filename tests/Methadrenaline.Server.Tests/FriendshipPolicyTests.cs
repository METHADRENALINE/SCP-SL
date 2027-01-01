using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class FriendshipPolicyTests
{
    [Fact]
    public void TheMostSociableCiviliansStillRarelyTeamUp()
    {
        float willing = FriendshipPolicy.Openness(1f, 1f, false);
        float hostile = FriendshipPolicy.Openness(1f, 1f, true);
        Assert.InRange(willing, .01f, .04f);
        Assert.InRange(hostile, .001f, willing * .5f);
        Assert.True(FriendshipPolicy.Openness(0f, 0f, true) > 0);
    }

    [Fact]
    public void RescueDependsOnConfidenceHealthAndJudgment()
    {
        float bold = FriendshipPolicy.RescueChance(1f, 1f, 1f);
        Assert.InRange(bold, .8f, .99f);
        Assert.True(FriendshipPolicy.RescueChance(1f, 1f, .2f) < bold);
        Assert.True(FriendshipPolicy.RescueChance(0f, 1f, 1f) < bold);
        Assert.True(FriendshipPolicy.RescueChance(1f, 0f, 1f) < bold);
    }

    [Fact]
    public void PartnersKeepPersonalSpaceAndOnlyBrieflyFollowTheLastSighting()
    {
        Assert.False(FriendshipPolicy.CatchUp(2f, 0f, 1f, 0f));
        Assert.True(FriendshipPolicy.CatchUp(6f, 0f, 1f, 1f));
        Assert.True(FriendshipPolicy.CatchUp(3f, 2f, 1f, 1f));
        Assert.False(FriendshipPolicy.CatchUp(3f, 2f, 0f, 1f));
        Assert.False(FriendshipPolicy.CatchUp(1f, 1f, 1f, 1f));
        Assert.False(FriendshipPolicy.CatchUp(6f, 4f, 1f, 1f));
    }
}
