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

    [Theory]
    [InlineData("MTFUNIT EPSILON 11 DESIGNATED HOTEL 1 HASENTERED ALLREMAINING AWAITINGRECONTAINMENT 1 SCPSUBJECT", 1)]
    [InlineData("NINETAILEDFOXBACKUPUNIT HASENTERED AWAITINGRECONTAINMENT 2 SCPSUBJECTS", 2)]
    [InlineData("XMAS_EPSILON11 ROMEO 1 XMAS_HASENTERED 11 XMAS_SCPSUBJECTS", 11)]
    [InlineData("XMAS_EPSILON11 ROMEO 7 XMAS_HASENTERED 1 XMAS_SCPSUBJECTS", 1)]
    [InlineData("NINETAILEDFOXBACKUPUNIT HASENTERED NOSCPSLEFT", 0)]
    [InlineData("AWAITINGRECONTAINMENT 1", -1)]
    [InlineData(null, -1)]
    public void ReadsTheReportedCountInsteadOfTheUnitNumber(string? message, int count) =>
        Assert.Equal(count, CryMemory.AnnouncedCount(message));

    [Theory]
    [InlineData(false, true, true, 1)]
    [InlineData(true, false, true, 1)]
    [InlineData(true, true, false, 1)]
    [InlineData(true, true, true, -1)]
    [InlineData(true, true, true, 0)]
    [InlineData(true, true, true, 2)]
    public void ARepeatedCryNeverFillsInTheMissingEvidence(bool detonated, bool onlyShy, bool seen, int count)
    {
        var m = Listener(.01);
        m.HeardCount(count);
        if (seen) m.SawShy(0);
        for (int i = 0; i < 600; i++)
        {
            m.Hear(i, 8);
            Assert.False(m.BeginHunt(i, detonated, onlyShy));
            Assert.True(m.Careful);
        }
        Assert.False(m.Hunting);
    }

    [Fact]
    public void WatchingTheSameEnemyDoesNotRestartAnIndividualDecision()
    {
        var m = Listener(.02);
        m.Hear(0, 7);
        m.HeardCount(2);
        m.SawShy(0);
        m.HeardTermination(false);
        int transitions = 0;
        int bearings = 0;
        for (int i = 1; i < 400; i++)
        {
            float now = i * .25f;
            m.SawShy(now);
            if (m.BeginHunt(now, true, true)) transitions++;
            if (m.Hear(now, 7) && m.Hunting) bearings++;
            m.Update(now);
        }
        Assert.Equal(1, transitions);
        Assert.InRange(bearings, 20, 50);
        Assert.True(m.Hunting);
        Assert.False(m.Careful || m.Fleeing(99f));
        Assert.Equal(0f, m.LimitPitch(99f, 0f, false));
        m.Update(300f);
        Assert.True(m.Hunting);
        Assert.False(m.Hear(301f, 31f));
    }

    [Fact]
    public void DelayStartsWithTheLastPieceOfEvidenceAndVariesWithCourage()
    {
        static float ReadyAt(float boldness, double roll)
        {
            var m = new CryMemory(new Rolls(roll), .6f, .7f, boldness);
            m.HeardCount(1);
            m.SawShy(0);
            Assert.False(m.BeginHunt(0, false, true));
            Assert.False(m.BeginHunt(100, true, false));
            Assert.False(m.BeginHunt(300, true, true));
            for (float now = 300.125f; now <= 331; now += .125f)
                if (m.BeginHunt(now, true, true)) return now;
            throw new InvalidOperationException();
        }
        Assert.True(ReadyAt(.9f, .98) < ReadyAt(.5f, .02));
        Assert.True(ReadyAt(.5f, .98) < ReadyAt(.1f, .02));
        Assert.True(ReadyAt(.5f, .1) < ReadyAt(.5f, .9));
    }

    [Fact]
    public void AnotherScpBreaksTheDecisionAndANewLifeCannotInheritTheCount()
    {
        var m = Listener(.02);
        m.SawShy(0);
        m.HeardCount(1);
        Assert.False(m.BeginHunt(0, true, true));
        Assert.False(m.BeginHunt(6, true, false));
        Assert.False(m.BeginHunt(20, true, true));
        Assert.True(m.BeginHunt(55, true, true));
        Assert.False(m.BeginHunt(56, true, false));
        Assert.False(m.Hunting);
        m.Hear(57, 8);
        Assert.True(m.Careful);
        m.ResetLife();
        m.SawShy(58);
        Assert.False(m.BeginHunt(58, true, true));
        Assert.False(m.BeginHunt(120, true, true));
        m.HeardCount(1);
        m.HeardTermination(true);
        m.HeardCount(1);
        Assert.False(m.BeginHunt(122, true, true));
        Assert.False(m.BeginHunt(222, true, true));
    }

    [Fact]
    public void AVisualDeathOnlyReassuresTheWitnessEvenWithoutCassie()
    {
        var witness = Listener(.01);
        var other = Listener(.01);
        foreach (var m in new[] { witness, other }) m.Hear(2f, 6f);
        witness.ConfirmDeath();
        Assert.False(witness.Fleeing(2.1f));
        Assert.False(witness.Careful);
        Assert.False(witness.Remembered);
        Assert.False(witness.Hear(10f, 4f));
        Assert.True(other.Careful);
        Assert.True(other.Fleeing(2.1f));
        Assert.True(other.CanLearnFromBody(2.1));
        other.ConfirmDeath();
        Assert.False(other.CanLearnFromBody(2.1));
        Assert.False(other.Careful);
    }

    [Fact]
    public void ABodyCannotOverrideALaterLiveSighting()
    {
        var m = Listener(.01);
        m.ConfirmDeath();
        m.SawShy(21);
        Assert.False(m.CanLearnFromBody(20));
        Assert.True(m.Hear(22, 5));
        m.ResetLife();
        Assert.False(m.CanLearnFromBody(20));
        m.WitnessKill(33);
        Assert.False(m.CanLearnFromBody(32));
        Assert.True(m.CanLearnFromBody(34));
        m.ResetRound();
        Assert.True(m.CanLearnFromBody(1));
    }

    [Fact]
    public void SeeingDeathBeforeCassieDoesNotDecrementTheAnnouncedCountTwice()
    {
        var m = Listener(.01);
        m.HeardCount(2);
        m.ConfirmDeath();
        m.HeardTermination(true);
        m.SawShy(5);
        Assert.False(m.BeginHunt(5, true, true));
        Assert.True(m.BeginHunt(45, true, true));
        m.ConfirmDeath();
        Assert.False(m.Hunting);
    }

    [Fact]
    public void OneContinuousCryOnlyMakesOneChoice()
    {
        var m = Listener(.4, .1, .2, .5, .99);
        Assert.False(m.Hear(0, 30.01f));
        Assert.True(m.Hear(0, 30));
        Assert.Equal(CryResponse.AvoidFace, m.Response);
        Assert.True(m.Fleeing(1));
        for (int i = 1; i < 400; i++) Assert.False(m.Hear(i * .25f, 17));
        Assert.False(m.Fleeing(100));
        Assert.True(m.Hear(101, 9));
        Assert.Equal(CryResponse.AvoidFace, m.Response);
        Assert.True(m.Fleeing(101));
        Assert.InRange(m.PitchLimit, -88, -81);
        Assert.False(m.Hear(102, 14));
        Assert.True(m.Hear(108, 19));
    }

    [Theory]
    [InlineData(.02f, .02f, .2f, nameof(CryResponse.Panic))]
    [InlineData(.02f, .02f, .9f, nameof(CryResponse.Alert))]
    [InlineData(.95f, .95f, .2f, nameof(CryResponse.AvoidFace))]
    [InlineData(.95f, .95f, .9f, nameof(CryResponse.AvoidFace))]
    public void FearAndSelfPreservationAreIndependent(float intelligence, float instinct, float boldness, string expected)
    {
        var m = new CryMemory(new Rolls(.5, .48), intelligence, instinct, boldness);
        m.Hear(0, 19);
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
        for (int t = 9; t < 20; t++) m.Hear(t, 17);
        Assert.False(m.Nearby(19) || m.Fleeing(19));
        Assert.InRange(m.PitchLimit, -62, -49);
    }

    [Fact]
    public void CloserSoundsAndConfirmedEncountersIncreaseCaution()
    {
        var far = Listener(.5);
        var near = Listener(.5);
        var confirmed = Listener(.1, .99, .5, .5, .47);
        far.Hear(0, 28);
        near.Hear(0, 4);
        confirmed.Hear(0, 28);
        confirmed.Confirm();
        confirmed.Hear(10, 28);
        Assert.False(far.Careful);
        Assert.True(near.Careful);
        Assert.True(confirmed.Careful);
    }

    [Fact]
    public void HearingAloneCanTeachCautionAcrossLivesButNeverAcrossRounds()
    {
        var m = Listener(.1);
        m.Hear(1, 21);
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
        fresh.Hear(10, 19);
        Assert.True(fresh.Careful);
        m.Hear(0, 19);
        Assert.True(m.Careful);
        Assert.False(m.Remembered);
        m.Hear(10, 19);
        Assert.False(m.Careful);
    }

    [Fact]
    public void WitnessingAKillOrSurvivingARageChangesTheNextDecision()
    {
        var naive = Listener(.6);
        var witness = Listener(.6);
        var survivor = Listener(.6);
        witness.WitnessKill(10);
        survivor.SurvivedRage();
        foreach (var m in new[] { naive, witness, survivor }) m.Hear(20, 19);
        Assert.False(naive.Careful);
        Assert.True(witness.Careful);
        Assert.True(survivor.Careful);
    }

    [Fact]
    public void NavigationPreservesCautionBeforeAndAfterInteracting()
    {
        var m = Listener(.1);
        m.Hear(0, 19);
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
        m.Hear(0, 28);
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
