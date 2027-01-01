using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class ComputerSupportTests
{
    [Theory]
    [InlineData(2f, 0f, 0f, 1f, true, true)]
    [InlineData(2f, 0f, 0f, 1f, false, true)]
    [InlineData(-2f, 0f, 0f, 1f, true, false)]
    [InlineData(2f, 6f, 0f, 1f, false, false)]
    [InlineData(2f, 0f, 3f, 1f, false, false)]
    [InlineData(2f, 0f, 0f, 3f, false, false)]
    [InlineData(2f, 0f, 0f, 3f, true, true)]
    [InlineData(2f, 0f, 0f, 6f, true, false)]
    [InlineData(11f, 0f, 0f, 1f, false, false)]
    public void ReportsNeedFreshEvidenceAcrossTheDoorway(float depth, float side, float height, float age,
        bool seen, bool expected) =>
        Assert.Equal(expected, ComputerSupport.AcrossDoor(-2f, 0f, depth, side, height, age, seen));

    [Fact]
    public void ApproachFromEitherSideIsEquivalent()
    {
        Assert.True(ComputerSupport.AcrossDoor(2f, 1f, -2f, -1f, 0f, 1f, true));
        Assert.True(ComputerSupport.AcrossDoor(-2f, -1f, 2f, 1f, 0f, 1f, true));
    }

    [Fact]
    public void ConfirmedChasesOverrideTheComputersCuriosity()
    {
        Assert.True(ComputerSupport.Assist(true, 0f, 0f, 1f));
        Assert.False(ComputerSupport.Assist(false, 0f, 0f, .6f));
        Assert.True(ComputerSupport.Assist(false, 1f, 1f, .6f));
    }

    [Fact]
    public void HumanOrdersTakePriorityAndStayInsideTheirZone()
    {
        Assert.True(ComputerSupport.AcceptPing(true, true, true, 0f, 0f, 1f));
        Assert.False(ComputerSupport.AcceptPing(false, true, false, 1f, 1f, 0f));
        Assert.False(ComputerSupport.AcceptPing(true, false, true, 1f, 1f, 0f));
        Assert.True(ComputerSupport.AcceptPing(true, false, false, 1f, 1f, .9f));
        Assert.False(ComputerSupport.AcceptPing(true, false, false, 0f, 0f, .9f));
    }
}
