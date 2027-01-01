using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class PreyTrackingTests
{
    [Fact]
    public void PersistenceVariesButUnconfirmedContactAlwaysExpires()
    {
        float brief = PerceptionRules.ChaseDuration(.22f, 0, .28f, 0);
        float persistent = PerceptionRules.ChaseDuration(.9f, 1, .95f, 1);
        Assert.InRange(brief, 6f, 8f);
        Assert.InRange(persistent, 12f, 14f);
        Assert.True(PerceptionRules.ChaseDuration(.6f, 1f, .5f, .5f) >
                    PerceptionRules.ChaseDuration(.6f, 0f, .5f, .5f));
    }

    [Fact]
    public void ComparableChallengerRarelyWinsWhileAnImmediateOpportunityDoes()
    {
        int switched = 0;
        for (int i = 0; i < 1000; i++)
        {
            float weight = PerceptionRules.QuarryWeight(.6f, .5f, .5f, i / 1000f);
            if (PerceptionRules.PreferChallenger(36, 64, .2f, weight)) switched++;
            Assert.True(PerceptionRules.PreferChallenger(4, 64, .2f, weight));
            Assert.False(PerceptionRules.PreferChallenger(81, 64, .2f, weight));
        }
        Assert.InRange(switched, 10, 45);
    }

    [Fact]
    public void OldEvidenceYieldsToSight()
    {
        float weight = PerceptionRules.QuarryWeight(.7f, .8f, .25f, .8f);
        Assert.False(PerceptionRules.PreferChallenger(25, 16, .3f, weight));
        Assert.True(PerceptionRules.PreferChallenger(25, 16, 2f, weight));
        Assert.True(PerceptionRules.PreferChallenger(400, 16, 3f, weight));
    }

    [Theory]
    [InlineData(.3f, 9f, 1f, true)]
    [InlineData(.3f, 49f, 0f, false)]
    [InlineData(1.2f, 49f, 1f, true)]
    [InlineData(1.2f, 49f, -5f, false)]
    [InlineData(1.2f, 121f, 0f, false)]
    [InlineData(3f, 9f, 0f, false)]
    public void SoundMustMatchRecentMotion(float age, float square, float height, bool matches) =>
        Assert.Equal(matches, PerceptionRules.MatchesTrail(age, square, height, .5f));
}
