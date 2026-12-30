using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class PerceptionRulesTests
{
    [Theory]
    [InlineData(true, false, false, 0f, true)]
    [InlineData(false, true, false, 0f, true)]
    [InlineData(false, false, true, 0f, true)]
    [InlineData(false, false, false, .65f, true)]
    [InlineData(false, false, false, 0f, false)]
    public void TrackingStopsAtTheStartOfDescentAndOnlyResumesOnReturn(bool stalking, bool sinking,
        bool hidden, float depth, bool lost) =>
        Assert.Equal(lost, PerceptionRules.Hidden106(stalking, sinking, hidden, depth));

    [Theory]
    [InlineData(9f, 1, .75f, true, true, false, false, true)]
    [InlineData(9.01f, 1, .75f, true, true, false, false, false)]
    [InlineData(4f, 1, .75f, true, false, true, false, true)]
    [InlineData(4f, 1, .75f, true, false, false, true, true)]
    [InlineData(2f, 1, .75f, true, false, false, false, false)]
    [InlineData(1f, 1, -.9f, true, true, false, false, false)]
    [InlineData(1f, 3, 1f, true, true, true, true, false)]
    [InlineData(5f, .8f, 1f, false, true, true, true, false)]
    public void ThresholdNeedsAnActualView(float distanceSquared, float height, float facing, bool visible,
        bool open, bool glass, bool signed, bool known)
    {
        Assert.Equal(known, PerceptionRules.RecognizesRoom(distanceSquared, height, facing, visible, open, glass, signed));
    }

    [Fact]
    public void ADeadEndCanBeWorthSearchingWithoutSeeingAnyLoot()
    {
        float unknown = PerceptionRules.RoomInterest(true, 0, .6f, .85f, .8f, false);
        float useful = PerceptionRules.RoomInterest(true, .76f, .6f, .85f, .8f, false);
        float empty = PerceptionRules.RoomInterest(true, .76f, .6f, .85f, .8f, true);
        Assert.True(unknown < 0 && useful > 0 && empty < 0);
    }

    [Fact]
    public void DifferentCharactersDisagreeAboutTheSameOffice()
    {
        float curious = PerceptionRules.RoomInterest(true, .41f, .94f, .78f, .15f, false);
        float uninterested = PerceptionRules.RoomInterest(true, .41f, .29f, .78f, .8f, false);
        Assert.True(curious > 0 && uninterested < 0);
    }

    [Fact]
    public void VisibleWeaponAimAndPriorRetaliationIncreaseCaution()
    {
        float unarmed = PerceptionRules.ReprisalRisk(false, false, .6f, .7f, false);
        float armed = PerceptionRules.ReprisalRisk(true, false, .6f, .7f, false);
        float aiming = PerceptionRules.ReprisalRisk(true, true, .6f, .7f, false);
        float learned = PerceptionRules.ReprisalRisk(true, true, .6f, .7f, true);
        Assert.True(unarmed < armed && armed < aiming && aiming < learned && learned < 1f);
    }

    [Fact]
    public void ACallButtonDoesNotIdentifyTheRider()
    {
        float never = float.PositiveInfinity;
        float light = PerceptionRules.Pursuit(never, never, 0, .8f);
        float hunch = PerceptionRules.Pursuit(5, never, 0, .8f);
        float crying = PerceptionRules.Pursuit(7, 0, 2, .8f);
        Assert.InRange(light, 0f, .1f);
        Assert.True(hunch > light && hunch < crying && crying < 1f);
        Assert.Equal(0f, PerceptionRules.Pursuit(40, 25, 30, .8f));
    }

    [Fact]
    public void SoundsDoNotGiveCoordinatesEvenAtCloseRange()
    {
        float clear = PerceptionRules.BearingError(15, .9f, false);
        float wall = PerceptionRules.BearingError(15, .9f, true);
        Assert.True(PerceptionRules.BearingError(0, 1, false) > 0);
        Assert.True(clear < wall && wall < PerceptionRules.BearingError(30, .9f, true));
    }

    [Theory]
    [InlineData(0, false, .6f, 1f, false)]
    [InlineData(1, false, .6f, -.1f, false)]
    [InlineData(1, false, .6f, .1f, true)]
    [InlineData(1, true, .9f, 1f, false)]
    [InlineData(2, true, .9f, 1f, true)]
    [InlineData(2, true, .3f, 1f, false)]
    public void NearMissesNeverStartReprisals(int hits, bool threat, float boldness, float sinceReaction, bool answer) =>
        Assert.Equal(answer, PerceptionRules.AnswerHit(hits, threat, boldness, sinceReaction));
}
