using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class CryMemoryTests
{
    private sealed class Rolls(params double[] values) : Random
    {
        private int index;
        public override double NextDouble() => values[index++ % values.Length];
    }

    private static CryMemory Listener(params double[] rolls) => new(new Rolls(rolls), .5f, .5f, .5f);

    [Fact]
    public void OneContinuousCryOnlyMakesOneChoice()
    {
        var m = Listener(.4, .1, .2, .5, .99);
        Assert.False(m.Hear(0, 65.01f));
        Assert.True(m.Hear(0, 65));
        Assert.Equal(CryResponse.AvoidFace, m.Response);
        Assert.True(m.Fleeing(1));
        for (int i = 1; i < 400; i++) Assert.False(m.Hear(i * .25f, 35));
        Assert.False(m.Fleeing(100));
        Assert.True(m.Hear(101, 9));
        Assert.Equal(CryResponse.AvoidFace, m.Response);
        Assert.True(m.Fleeing(101));
        Assert.InRange(m.PitchLimit, -88, -81);
        Assert.False(m.Hear(102, 14));
        Assert.True(m.Hear(108, 40));
    }

    [Theory]
    [InlineData(.02f, .02f, .2f, nameof(CryResponse.Panic))]
    [InlineData(.02f, .02f, .9f, nameof(CryResponse.Alert))]
    [InlineData(.95f, .95f, .2f, nameof(CryResponse.AvoidFace))]
    [InlineData(.95f, .95f, .9f, nameof(CryResponse.AvoidFace))]
    public void FearAndSelfPreservationAreIndependent(float intelligence, float instinct, float boldness, string expected)
    {
        var m = new CryMemory(new Rolls(.5, .48), intelligence, instinct, boldness);
        m.Hear(0, 40);
        Assert.Equal(expected, m.Response.ToString());
        Assert.Equal(m.Response == CryResponse.AvoidFace, m.Careful);
        Assert.Equal(m.Response != CryResponse.Alert, m.Fleeing(0));
    }

    [Fact]
    public void PursuitRenewsFlightWithoutChangingTheDecision()
    {
        var m = Listener(.12, .17, .45, .6, .99);
        m.Hear(0, 7);
        for (int i = 1; i <= 32; i++) m.Hear(.25f * i, 9);
        Assert.True(m.Fleeing(8));
        Assert.True(m.Careful);
        Assert.InRange(m.PitchLimit, -88, -81);
        for (int t = 9; t < 20; t++) m.Hear(t, 35);
        Assert.False(m.Nearby(19) || m.Fleeing(19));
        Assert.InRange(m.PitchLimit, -62, -49);
    }

    [Fact]
    public void CloserSoundsAndConfirmedEncountersIncreaseCaution()
    {
        var far = Listener(.5);
        var near = Listener(.5);
        var confirmed = Listener(.1, .99, .5, .5, .47);
        far.Hear(0, 60);
        near.Hear(0, 4);
        confirmed.Hear(0, 60);
        confirmed.Confirm();
        confirmed.Hear(10, 60);
        Assert.False(far.Careful);
        Assert.True(near.Careful);
        Assert.True(confirmed.Careful);
    }

    [Fact]
    public void HearingAloneCanTeachCautionAcrossLivesButNeverAcrossRounds()
    {
        var m = Listener(.1);
        m.Hear(1, 45);
        m.Update(8);
        Assert.True(m.Remembered && m.Careful);
        Assert.False(m.Fleeing(8));
        m.ResetLife();
        m.Update(15);
        Assert.True(m.Remembered && m.Careful);
        m.ResetRound();
        m.Update(30);
        Assert.False(m.Remembered || m.Careful);
        Assert.Equal(CryResponse.None, m.Response);
    }

    [Fact]
    public void UnconfirmedAlarmsReduceTrustWithoutRevealingTheirSource()
    {
        var m = Listener(.1, .99, .5, .5, .45);
        var fresh = Listener(.45);
        fresh.Hear(10, 40);
        Assert.True(fresh.Careful);
        m.Hear(0, 40);
        Assert.True(m.Careful);
        Assert.False(m.Remembered);
        m.Hear(10, 40);
        Assert.False(m.Careful);
    }

    [Fact]
    public void WitnessingAKillOrSurvivingARageChangesTheNextDecision()
    {
        var naive = Listener(.6);
        var witness = Listener(.6);
        var survivor = Listener(.6);
        witness.WitnessKill();
        survivor.SurvivedRage();
        foreach (var m in new[] { naive, witness, survivor }) m.Hear(20, 40);
        Assert.False(naive.Careful);
        Assert.True(witness.Careful);
        Assert.True(survivor.Careful);
    }

    [Fact]
    public void NavigationPreservesCautionBeforeAndAfterInteracting()
    {
        var m = Listener(.1);
        m.Hear(0, 40);
        m.Update(8);
        Assert.True(m.Careful && m.Remembered);
        Assert.Equal(m.PitchLimit, m.LimitPitch(8, 24, false));
        Assert.Equal(-80f, m.LimitPitch(8, -80, false));
        Assert.Equal(-12f, m.LimitPitch(8.1f, -12, true));
        Assert.Equal(m.PitchLimit, m.LimitPitch(8.2f, -12, false));
        Assert.True(m.Careful);
    }

    [Fact]
    public void NearbyCriesAndFlightOverrideEvenExplicitAim()
    {
        var m = Listener(.1);
        Assert.Equal(15f, m.LimitPitch(0, 15, false));
        m.Hear(0, 60);
        Assert.True(m.Fleeing(1) && !m.Nearby(1));
        Assert.Equal(m.PitchLimit, m.LimitPitch(1, 15, true));
        m.Hear(4, 8);
        Assert.True(m.Nearby(4));
        Assert.Equal(m.PitchLimit, m.LimitPitch(4, 15, true));
        m.ResetRound();
        Assert.Equal(15f, m.LimitPitch(5, 15, false));
    }

    [Fact]
    public void RememberedRiskAllowsOccasionalGlances()
    {
        var m = new CryMemory(new Random(117), 1, 1, .5f);
        for (int i = 0; i < 20 && !m.Remembered; i++) m.Hear(i * 10, 5);
        Assert.True(m.Remembered);
        int lowered = 0;
        for (int t = 210; t < 2210; t++)
        {
            m.Update(t);
            if (m.Careful) lowered++;
        }
        Assert.InRange(lowered, 1200, 1999);
    }
}
