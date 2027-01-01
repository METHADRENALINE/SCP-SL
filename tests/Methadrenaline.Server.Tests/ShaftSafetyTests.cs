using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class ShaftSafetyTests
{
    [Theory]
    [InlineData(.27f, 1.53f)]
    [InlineData(-1.35f, 1.57f)]
    [InlineData(-.05f, .9f)]
    [InlineData(-.44f, 1.48f)]
    public void LowerServerLandingInterceptsObservedCrushPositions(float x, float z)
    {
        float dx = 0, dz = z - 2.45f;
        Assert.True(ShaftSafety.Clip(x, 2.45f, 2.15f, ref dx, ref dz));
        Assert.Equal(0f, dz);
    }

    [Fact]
    public void RunningAlongTheEdgeAndLeavingAreAllowed()
    {
        float dx = 1.3f, dz = -.45f;
        Assert.True(ShaftSafety.Clip(-1f, 2.3f, 2.15f, ref dx, ref dz));
        Assert.Equal(1.3f, dx);
        Assert.Equal(0f, dz);
        Assert.False(ShaftSafety.Clip(-1f, 2.3f, 2.15f, ref dx, ref dz));
        dz = .4f;
        Assert.False(ShaftSafety.Clip(-1f, 1.45f, 2.15f, ref dx, ref dz));
        Assert.Equal(.4f, dz);
    }

    [Theory]
    [InlineData(0f, 3f, 0f, -7f)]
    [InlineData(2.4f, .3f, -1.6f, .1f)]
    [InlineData(-2.2f, -.3f, 1.6f, .1f)]
    [InlineData(-2.3f, -2.3f, .9f, .9f)]
    public void LeapStrafeAndRecoilCannotCrossTheShaft(float x, float z, float dx, float dz)
    {
        Assert.True(ShaftSafety.Clip(x, z, 2.15f, ref dx, ref dz));
        Assert.False(ShaftSafety.Contains(x + dx, z + dz, 2.15f));
    }

    [Theory]
    [InlineData(false, 1f)]
    [InlineData(false, -1f)]
    [InlineData(true, 1f)]
    [InlineData(true, -1f)]
    public void SiloShaftsProtectBothSidesWithoutClosingTheGap(bool reverse, float stride)
    {
        float dx = .6f, dz = stride;
        for (int i = 0; i < 2; i++)
        {
            bool first = (i == 0) != reverse;
            float outward = first ? -1f : 1f;
            float z = (60f - (first ? 57.39f : 62.55f)) * outward;
            float local = dz * outward;
            ShaftSafety.Clip(0f, z, 2.15f, ref dx, ref local);
            dz = local * outward;
        }
        Assert.Equal(0f, dz);
        Assert.Equal(.6f, dx);
    }

    [Fact]
    public void AJumpAtTheLandingIsStillGuardedButOtherFloorsAreNot()
    {
        Assert.True(ShaftSafety.AtLanding(-.5f));
        Assert.True(ShaftSafety.AtLanding(2.6f));
        Assert.False(ShaftSafety.AtLanding(4.5f));
        Assert.False(ShaftSafety.AtLanding(-3.54f));
    }

    [Fact]
    public void CuriosityAffectsLookingUpWithoutChangingAccess()
    {
        Assert.False(ShaftSafety.Glance(.1f, .13f));
        Assert.True(ShaftSafety.Glance(.9f, .13f));
        Assert.False(ShaftSafety.Glance(.9f, .6f));
    }
}
