#if SCP_7019_AUTO_SPAWN
using Methadrenaline.Server.Core;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class VulpesWaveTests
{
    private sealed class Soldier
    {
        internal bool Captain;
    }

    private readonly VulpesWavePolicy<Soldier> wave = new(p => p.Captain, () => true);

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(32)]
    [InlineData(128)]
    public void ExactlyOneCaptainInTheFirstSuccessfulWave(int count)
    {
        var players = Enumerable.Range(0, count).Select(_ => new Soldier()).ToArray();
        wave.Prepare(players);
        Assert.False(wave.TryAssign(new Soldier(), out _));
        foreach (var player in players)
            Assert.True(wave.TryAssign(player, out player.Captain));
        var commander = Assert.Single(players, p => p.Captain);
        Assert.Same(commander, wave.Finish(() => 0));
        wave.Prepare(players);
        Assert.False(wave.TryAssign(players[0], out _));
        Assert.Null(wave.Finish(() => throw new InvalidOperationException()));
    }

    [Fact]
    public void CanceledWaveAndRejectedRoleDoNotWasteTheCaptainSlot()
    {
        var skipped = new Soldier();
        var first = new Soldier();
        var second = new Soldier();
        wave.Prepare([skipped]);
        wave.Prepare([]);
        Assert.False(wave.TryAssign(skipped, out _));
        Assert.Null(wave.Finish(() => throw new InvalidOperationException()));
        wave.Prepare([first, second]);
        Assert.True(wave.TryAssign(first, out bool proposed) && proposed);
        Assert.True(wave.TryAssign(second, out second.Captain));
        Assert.Same(second, wave.Finish(() => 49));
    }

    [Fact]
    public void LivingStatueAllowsExactlyHalfTheRollsAndNeitherOutcomeCanReroll()
    {
        int selected = 0;
        for (int roll = 0; roll < 100; roll++)
        {
            wave.Reset();
            var player = new Soldier();
            wave.Prepare([player]);
            Assert.True(wave.TryAssign(player, out player.Captain));
            Assert.True(player.Captain);
            if (wave.Finish(() => roll) == player) selected++;
            wave.Prepare([player]);
            Assert.False(wave.TryAssign(player, out _));
        }
        Assert.Equal(50, selected);
    }

    [Fact]
    public void StatueMustBeAliveWhenTheFirstWaveArrives()
    {
        bool alive = true;
        var policy = new VulpesWavePolicy<Soldier>(p => p.Captain, () => alive);
        var player = new Soldier();
        policy.Prepare([player]);
        Assert.True(policy.TryAssign(player, out player.Captain));
        alive = false;
        Assert.Null(policy.Finish(() => throw new InvalidOperationException()));
        Assert.True(player.Captain);

        alive = true;
        policy.Prepare([player]);
        Assert.False(policy.TryAssign(player, out _));
        Assert.Null(policy.Finish(() => throw new InvalidOperationException()));

        policy.Reset();
        policy.Prepare([player]);
        Assert.True(policy.TryAssign(player, out player.Captain));
        Assert.Same(player, policy.Finish(() => 0));
    }
}
#endif
