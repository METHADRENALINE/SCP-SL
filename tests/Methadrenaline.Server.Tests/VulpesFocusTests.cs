#if SCP_7019
using Methadrenaline.Server.Core;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class VulpesFocusTests
{
    [Theory]
    [InlineData(0, 0, 10, 0)]
    [InlineData(0, -.7f, 10, 0)]
    [InlineData(0, .7f, 10, 0)]
    [InlineData(1, 0, 10, 1)]
    [InlineData(-1, 0, 10, 1)]
    [InlineData(0, 2, 10, 1.28f)]
    [InlineData(0, 0, -3, 3)]
    public void CheckEntireBodyAgainstForwardRay(float x, float y, float z, float clearance)
    {
        Assert.Equal(clearance, VulpesFocus.Clearance(x, y, z, 0, 0, 1, .72f), 4);
    }

    [Fact]
    public void VerticalFireNeedsALateralDodge()
    {
        Assert.Equal(0f, VulpesFocus.Clearance(0, 3, 0, 0, 1, 0, .72f), 4);
        Assert.Equal(.8f, VulpesFocus.Clearance(.8f, -3, 0, 0, -1, 0, .72f), 4);
    }

    [Fact]
    public void TrackingFireUsesNewAimOnEveryShot()
    {
        for (int i = 0; i < 32; i++)
        {
            int sign = (i & 1) == 0 ? 1 : -1;
            Assert.Equal(0f, VulpesFocus.Clearance(3 * sign, 0, 4, .6f * sign, 0, .8f, .72f), 4);
            Assert.True(VulpesFocus.Clearance(3 * sign, 0, 4, -.6f * sign, 0, .8f, .72f) > 1);
        }
    }
}
#endif
