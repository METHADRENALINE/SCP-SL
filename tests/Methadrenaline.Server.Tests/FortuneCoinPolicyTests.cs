using Methadrenaline.Server.Core;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class FortuneCoinPolicyTests
{
    [Theory]
    [InlineData(0f, true)]
    [InlineData(400f, true)]
    [InlineData(483.99f, true)]
    [InlineData(484f, true)]
    [InlineData(484.01f, false)]
    [InlineData(1600f, false)]
    public void AudioStopsAtTwentyTwoMetres(float squaredDistance, bool audible) =>
        Assert.Equal(audible, FortuneCoinPolicy.InEarshot(squaredDistance));

    [Fact]
    public void KeepsTheSameReachableCardEvenWhenAnotherIsCloser() =>
        Assert.Equal("card", FortuneCoinPolicy.ChooseRecommendation("card",
            () => throw new System.InvalidOperationException("The selected target still works."), _ => false));

    [Theory]
    [InlineData(null, "pass", false, "pass")]
    [InlineData("card", "pass", false, "pass")]
    [InlineData("card", "pass", true, "card")]
    [InlineData("card", null, false, "card")]
    public void ReplansForMissingLootOrEscapesDangerWhenAnAlternativeIsSafe(
        string? current, string? alternative, bool alternativeThreatened, string expected) =>
        Assert.Equal(expected, FortuneCoinPolicy.ChooseRecommendation(current, () => alternative,
            target => target == "card" || alternativeThreatened));
}
