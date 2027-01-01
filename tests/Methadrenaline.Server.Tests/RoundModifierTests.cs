using Methadrenaline.Server.Core;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class RoundModifierTests
{
    [Fact]
    public void ShelleyCarriersUseSixtyPercentOfNormalHeight()
        => Assert.Equal(.6f, RoundModifierPolicy.Scale);

    [Fact]
    public void OnlyBaseGameAndBlackoutRollOncePerRound()
    {
        Assert.Equal(new[] { CommunityRoundMode.Plain, CommunityRoundMode.Blackout },
            Enum.GetValues<CommunityRoundMode>().Where(m => RoundModifierPolicy.Enabled(m)));
        Assert.False(RoundModifierPolicy.Enabled(null));
        var rolls = Enumerable.Range(0, 100);
        Assert.DoesNotContain(rolls, r => RoundModifierPolicy.AssignAgent(6, r));
        Assert.Equal(50, rolls.Count(r => RoundModifierPolicy.AssignAgent(7, r)));
        Assert.Equal(50, rolls.Count(r => RoundModifierPolicy.AssignAgent(30, r)));
        Assert.Equal(30, rolls.Count(RoundModifierPolicy.Infect));
    }

    [Fact]
    public void KillsResetTheWholeSixMinutesButNeverInterruptFilling()
    {
        var time = new AgentClock(25);
        Assert.Contains("#FFFF00>06:00", time.Hud(25));
        Assert.Contains("#FF8000>03:00", time.Hud(205));
        Assert.Contains("00:01", time.Hud(384.99));
        Assert.True(time.RegisterKill(384));
        Assert.Contains("#FFFF00>06:00", time.Hud(384));
        Assert.False(time.Expired(743.99));
        Assert.False(time.RegisterKill(744));
        Assert.True(time.Expired(744));
        Assert.Contains("#FF0000>00:00", time.Hud(749));
    }

    [Fact]
    public void UnownedBraceletUsesTheExistingSequenceWithoutCaptorNotices()
    {
        var ledger = new BraceletLedger();
        var life = new BraceletLife(91, 3);
        Assert.True(ledger.Bind(life, default, "agent"));
        Assert.True(ledger.TryGet(life, out var binding));
        Assert.True(binding.BeginSequence(360));
        Assert.Equal(0, binding.ObserveDistance(100, 361));
        Assert.False(ledger.Release(life));
        Assert.Equal(BraceletPhase.Filling, binding.Phase(362.99));
        Assert.Equal(BraceletPhase.Detonating, binding.Phase(363));
        Assert.Equal(BraceletPhase.Due, binding.Phase(367));
        Assert.True(ledger.Complete(life, 367, out _));
        Assert.Empty(ledger.Notices);
        Assert.Empty(ledger.Active);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31.3)]
    [InlineData(120)]
    public void VirusSneezesOnlyAfterOneSymptomaticMinute(double delay)
    {
        var infection = new VirusClock(10 + delay);
        Assert.False(infection.Activate(9.999 + delay));
        Assert.False(infection.Sneeze(10 + delay));
        Assert.True(infection.Activate(10 + delay));
        Assert.False(infection.Activate(11 + delay));
        Assert.False(infection.Sneeze(69.99 + delay));
        Assert.True(infection.Sneeze(70 + delay));
        Assert.False(infection.Sneeze(70 + delay));
        Assert.True(infection.Sneeze(130 + delay));
        Assert.True(infection.Sneeze(400 + delay));
        Assert.False(infection.Sneeze(400 + delay));
        Assert.InRange(RoundModifierPolicy.VoiceRatio, 1.01f, HiderVoicePitch.Ratio - .01f);
    }
}
