using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class PerkPreferenceTests
{
    private sealed class Rolls(params double[] values) : Random
    {
        private int index;
        public override double NextDouble() => values[index++];
    }

    [Fact]
    public void SelectivePlayersRefuseEvenUsefulLowTiersAndPreferGoldToPurple()
    {
        var picker = new PerkPreference(new Rolls(.1, .2, .2, .2, .2), .5f, .5f);
        foreach (var tier in new[] { PerkTier.Common, PerkTier.Uncommon, PerkTier.Rare })
            Assert.Equal(0f, picker.Score(1, tier, 5, false, true));
        float score = 0;
        foreach (var tier in new[] { PerkTier.Epic, PerkTier.Legendary, PerkTier.Mythic, PerkTier.Secret })
        {
            float value = picker.Score((ushort)tier, tier, 5, false, false);
            Assert.True(value > score);
            score = value;
        }
    }

    [Fact]
    public void ReturningToTheSamePerkDoesNotRerollInterest()
    {
        var picker = new PerkPreference(new Rolls(.8, .55, .1), .5f, .5f);
        for (int i = 0; i < 80; i++)
            Assert.Equal(0f, picker.Score(21, PerkTier.Common, 5, false, false));
        Assert.True(picker.Score(22, PerkTier.Common, 5, false, false) > 0);
        Assert.True(picker.Score(21, PerkTier.Common, 5, false, true) > 0);
    }

    [Fact]
    public void PlayersReserveTheirLastSlotAndCanExpandAFullPerkInventory()
    {
        var picker = new PerkPreference(new Rolls(.7, .35, .9), .5f, .5f);
        Assert.True(picker.Score(1, PerkTier.Common, 2, false, false) > 0);
        Assert.Equal(0f, picker.Score(1, PerkTier.Common, 1, false, false));
        Assert.Equal(0f, picker.Score(2, PerkTier.Legendary, 0, false, true));
        Assert.True(picker.Score(3, PerkTier.Legendary, 0, true, true) > 0);
    }

    [Fact]
    public void ExpandingTheLastSlotBeatsTakingAnotherUsefulPerk()
    {
        var picker = new PerkPreference(new Rolls(.8, .25, .25), .5f, .6f);
        float expand = picker.Score(1, PerkTier.Epic, 1, true, true);
        float current = picker.Score(2, PerkTier.Legendary, 1, false, true);
        Assert.True(expand > current);
        Assert.True(picker.Score(1, PerkTier.Epic, 4, true, false) < current);
    }

    [Fact]
    public void IntelligenceIncreasesInterestInUsefulCombinationsAtTheSameRoll()
    {
        float Score(float intelligence) => new PerkPreference(new Rolls(.8, .64), intelligence, .5f)
            .Score(19, PerkTier.Common, 3, false, true);
        Assert.Equal(0f, Score(.1f));
        Assert.True(Score(.9f) > 0);
    }

    [Fact]
    public void IntelligenceAffectsSelectivityWithoutForcingIt()
    {
        float Score(double roll, float intelligence) =>
            new PerkPreference(new Rolls(roll, 0), intelligence, .5f).Score(1, PerkTier.Rare, 3, false, false);
        Assert.True(Score(.3, 0) > 0);
        Assert.Equal(0f, Score(.3, 1));
        Assert.True(Score(.8, 1) > 0);
        Assert.Equal(0f, Score(.1, 0));
    }
}
