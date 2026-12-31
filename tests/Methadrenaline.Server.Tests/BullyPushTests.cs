using Methadrenaline.Server.Core;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class BullyPushTests
{
    [Theory]
    [InlineData(.02f, true, true)]
    [InlineData(.15f, true, false)]
    [InlineData(-.15f, true, false)]
    [InlineData(0, false, false)]
    public void MovingCabinCannotLeaveThePassengerBehind(float deltaY, bool inside, bool accepted) =>
        Assert.Equal(accepted, BullyPush.InCabin(deltaY, .06f, inside));

    [Theory]
    [InlineData(.01f, .06f, true)]
    [InlineData(.62f, .18f, true)]
    [InlineData(2f, .06f, false)]
    [InlineData(.01f, 1.2f, false)]
    public void OnlyTheCurrentContactCanPush(float gap, float step, bool accepted) =>
        Assert.Equal(accepted, BullyPush.InReach(gap * gap, step * step, .4f, 3f * .02f));

    [Fact]
    public void RidersStillTouchingCannotBeSentToThePreviousLanding()
    {
        float x = 214.62f - 62.28f, y = -96.14f - 295.69f, z = 123.61f + 31.78f;
        Assert.False(BullyPush.InReach(.01f * .01f, x * x + y * y + z * z, .4f, 3f * .02f));
    }
}
