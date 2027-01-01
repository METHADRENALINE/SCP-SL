using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class PursuitMemoryTests
{
    [Fact]
    public void LosingSightDoesNotGiveTheMedicAnImmediateAllClear()
    {
        var pressure = new PursuitMemory();
        pressure.Contact(10, 0, 0);
        Assert.True(pressure.Active(13.6f));
        Assert.False(pressure.Hear(13.6f, 6.1f, true));
        Assert.True(pressure.Hear(13.6f, 4, true));
        Assert.True(pressure.Active(16));
        Assert.True(pressure.Hear(16, 10, false));
        Assert.True(pressure.Hear(18, 3, true));
        Assert.False(pressure.Active(19));
        Assert.False(pressure.Hear(19, 1, false));
    }

    [Fact]
    public void ANewSightingRefreshesTheClockAndCautiousAgentsWaitLonger()
    {
        var pressure = new PursuitMemory();
        Assert.False(pressure.Hear(30, 2, false));
        pressure.Contact(30, 0, 0);
        Assert.False(pressure.Active(34));
        pressure.Contact(34, 1, 1);
        Assert.False(pressure.Hear(37, 12, false));
        Assert.True(pressure.Active(40));
        Assert.False(pressure.Active(42));
    }
}
