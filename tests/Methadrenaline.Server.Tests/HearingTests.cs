using Methadrenaline.Npcs;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class HearingTests
{
    private sealed class Rolls(double roll) : Random
    {
        public override double NextDouble() => roll;
    }

    [Theory]
    [InlineData(.01, CryResponse.AvoidFace)]
    [InlineData(.70, CryResponse.Panic)]
    public void ConfirmedTerminationEndsFearBeforeItsTimersExpire(double roll, object response)
    {
        var m = new CryMemory(new Rolls(roll), .35f, .40f, 0f);
        m.HeardCount(3);
        m.Hear(2f, 6f);
        Assert.Equal(response, m.Response);
        Assert.True(m.Fleeing(2.1f));
        m.HeardTermination(false);
        Assert.True(m.Fleeing(2.1f));
        m.HeardTermination(true);
        Assert.Equal(CryResponse.None, m.Response);
        Assert.False(m.Nearby(2.1f));
        Assert.False(m.Fleeing(2.1f));
        Assert.False(m.Remembered);
        Assert.False(m.Careful);
        Assert.Equal(0f, m.LimitPitch(2.1f, 0f, false));
        m.Update(25f);
        Assert.False(m.Careful);
    }

    [Fact]
    public void ACountAloneCannotDisproveTheCryButAMimicCannotUndoTheDeathAnnouncement()
    {
        var m = new CryMemory(new Rolls(.01), .9f, .9f, .9f);
        m.HeardCount(0);
        Assert.True(m.Hear(10, 4));
        m.HeardTermination(true);
        m.ResetLife();
        m.HeardCount(1);
        Assert.False(m.Hear(120, 4));
        Assert.False(m.Careful);
        m.SawShy(121);
        Assert.True(m.Hear(121, 4));
        m.HeardTermination(true);
        m.ResetRound();
        Assert.True(m.Hear(1, 4));
    }

    [Fact]
    public void ADeathAnnouncementCancelsAnActiveHuntAndItsBearing()
    {
        var m = new CryMemory(new Rolls(.01), .5f, .5f, .5f);
        m.HeardCount(1);
        m.SawShy(1);
        m.BeginHunt(1f, true, true);
        Assert.True(m.BeginHunt(40f, true, true));
        m.HeardTermination(true);
        Assert.False(m.Hunting);
        Assert.False(m.Hear(41f, 1f));
        Assert.Equal(CryResponse.None, m.Response);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(5, 4, 6)]
    [InlineData(12, 9.6f, 14.4f)]
    [InlineData(30, 24, 36)]
    [InlineData(65, 59, 71)]
    public void SensitivityScalesQuietCuesAndCapsLongRangeVariation(float radius, float low, float high)
    {
        Assert.Equal(low, HearingRules.Range(radius, -1), 4);
        Assert.Equal(radius, HearingRules.Range(radius, 0));
        Assert.Equal(high, HearingRules.Range(radius, 1), 4);
    }

    [Fact]
    public void CryAndRunningDogHaveTheSameNominalReach()
    {
        Assert.Equal(30f, CryMemory.Radius);
        Assert.Equal(CryMemory.Radius, HearingRules.DogRange);
        var m = new CryMemory(new Rolls(.01), .9f, .9f, .9f);
        Assert.False(m.Hear(2f, 31f));
        Assert.False(m.Hear(2f, 25f, HearingRules.Range(CryMemory.Radius, -1)));
        Assert.True(m.Hear(2f, 35f, HearingRules.Range(CryMemory.Radius, 1)));
    }

    [Fact]
    public void RecognizingStepsDependsOnExperienceAndAcoustics()
    {
        foreach (Footfall sound in Enum.GetValues<Footfall>())
        {
            if (sound == Footfall.Unknown) continue;
            float baseline = HearingRules.Recognition(sound, .5f, 0, .3f, false);
            Assert.True(HearingRules.Recognition(sound, .5f, .15f, .3f, false) > baseline);
            Assert.True(HearingRules.Recognition(sound, .25f, 0, .3f, false) < baseline);
            Assert.True(HearingRules.Recognition(sound, .5f, 0, .8f, false) < baseline);
            Assert.True(HearingRules.Recognition(sound, .5f, 0, .3f, true) < baseline);
        }
        Assert.Equal(0f, HearingRules.Recognition(Footfall.Unknown, .9f, .2f, .2f, false));
    }

    [Fact]
    public void ContactBreaksStealthEvenWithACommittedCautiousListener()
    {
        var dog = new DogCaution();
        Assert.True(dog.Consider(10, false, 1, 1, .2f, .6f, 5));
        Assert.True(dog.Consider(11, true, 0, 0, .9f, .99f, 5));
        dog.Alarm(12);
        Assert.False(dog.Quiet(12));
        Assert.False(dog.Consider(13, false, 1, 1, .2f, .01f, 5));
        Assert.True(dog.Consider(16, false, 1, 1, .2f, .01f, 5));
        Assert.False(dog.Quiet(22));
    }

    [Fact]
    public void BoldArmedListenerCanDeclineStealthWithoutRerollingEveryFootstep()
    {
        var dog = new DogCaution();
        Assert.False(dog.Consider(10, true, 0, .3f, .9f, .6f, 5));
        Assert.False(dog.Consider(11, false, 1, 1, .2f, .01f, 5));
        Assert.True(dog.Consider(16, false, 1, 1, .2f, .6f, 5));
    }

    [Fact]
    public void SameFootstepsCanPromptDifferentTactics()
    {
        static SoundResponse React(Footfall sound, bool armed, bool allied = false) =>
            HearingRules.Respond(sound, armed, allied, 7f, .6f, .5f, .4f, .5f);
        Assert.Equal(SoundResponse.Listen, React(Footfall.Human, false));
        Assert.Equal(SoundResponse.Ignore, React(Footfall.Chaos, false, true));
        Assert.Equal(SoundResponse.Retreat, React(Footfall.Chaos, false));
        foreach (var sound in new[] { Footfall.Doctor, Footfall.OldMan, Footfall.Statue })
        {
            Assert.Equal(SoundResponse.Ready, React(sound, true));
            Assert.Equal(SoundResponse.Retreat, React(sound, false));
        }
    }

    [Theory]
    [InlineData(true, 0, 0)]
    [InlineData(false, 10, 0)]
    [InlineData(false, 15, 0)]
    [InlineData(false, 5, 15)]
    [InlineData(false, 0, 30)]
    public void QuietMotionDoesNotLeakALocation(bool sneaking, int silentWalk, float expected) =>
        Assert.Equal(expected, HearingRules.StepRadius(30f, sneaking, silentWalk));

    [Fact]
    public void FootstepsAcrossACheckpointCanBeNoticedWithoutBeingCertain()
    {
        static float Steps(float distance, bool muffled, float curiosity) =>
            HearingRules.Notice(distance, 30f, muffled, false, true, curiosity, .6f, .5f);

        float chance = Steps(12, true, .65f);
        Assert.InRange(chance, .4f, .95f);
        Assert.True(chance < Steps(12, false, .65f));
        Assert.True(chance > Steps(12, true, .1f));
        Assert.True(chance > Steps(26, true, .65f));
        Assert.Equal(0f, Steps(30, false, 1f));
        Assert.Equal(0f, HearingRules.Notice(1, 0, false, false, true, 1, 1, 1));
    }

    [Fact]
    public void LoudnessAndTheDecisionToFollowAreSeparate()
    {
        float quiet = HearingRules.Notice(8, 24, true, false, false, .6f, .7f, .8f);
        float loud = HearingRules.Notice(8, 24, true, true, false, .6f, .7f, .8f);
        Assert.True(loud > quiet);
        float chase = HearingRules.Investigate(true, true, 8, .7f, .8f, .6f);
        Assert.True(chase > HearingRules.Investigate(false, true, 8, .7f, .8f, .6f));
        Assert.True(chase > HearingRules.Investigate(true, true, 8, .1f, .2f, .6f));
        Assert.True(chase > HearingRules.Investigate(true, true, 42, .7f, .8f, .6f));
        Assert.True(chase < 1f);
    }
}
