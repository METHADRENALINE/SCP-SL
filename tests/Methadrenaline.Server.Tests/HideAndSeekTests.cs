using Methadrenaline.Server.Core;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class HideAndSeekTests
{
    [Fact]
    public void VerticalClimbCorrectionRequiresPersistentDriftOnTheSameWaypoint()
    {
        var sync = new HideClimbSync();
        Assert.False(sync.ShouldCorrect(1f, 0f, .8f, true));
        Assert.False(sync.ShouldCorrect(1.2f, 0f, .8f, true));
        Assert.False(sync.ShouldCorrect(1.3f, 0f, .8f, false));
        Assert.False(sync.ShouldCorrect(1.4f, 0f, .8f, true));
        Assert.True(sync.ShouldCorrect(1.8f, 0f, .8f, true));
        Assert.False(sync.ShouldCorrect(1.9f, 0f, .8f, true));
        Assert.False(sync.ShouldCorrect(2.4f, 0f, .8f, true));
        Assert.False(sync.ShouldCorrect(2.8f, 1f, .8f, true));
        Assert.False(sync.ShouldCorrect(2.9f, 0f, .1f, true));
        Assert.False(sync.ShouldCorrect(3f, 0f, -.8f, true));
        sync.Reset();
        Assert.False(sync.ShouldCorrect(3.5f, 0f, -.8f, true));
        Assert.True(sync.ShouldCorrect(3.9f, 0f, -.8f, true));
    }

    [Theory]
    [InlineData(7 * 60)]
    [InlineData(9 * 60)]
    [InlineData(13 * 60)]
    public void SignalsFireOnceEveryThirtySecondsDuringTheHunt(int huntSeconds)
    {
        var clock = new HideAndSeekClock(15, huntSeconds);
        Assert.False(clock.SignalDue(74));
        Assert.False(clock.StartHunt(74.99));
        Assert.True(clock.StartHunt(75.1));
        Assert.False(clock.StartHunt(76));
        double deadline = 75.1 + huntSeconds;
        Assert.Equal(deadline, clock.Deadline);
        for (int elapsed = 30; elapsed < huntSeconds; elapsed += 30)
        {
            double signal = 75.1 + elapsed;
            Assert.False(clock.SignalDue(signal - .01));
            Assert.True(clock.SignalDue(signal + .01));
            Assert.False(clock.SignalDue(signal + .01));
        }
        Assert.False(clock.SignalDue(deadline - .01));
        Assert.False(clock.SignalDue(deadline));
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(5, 1)]
    [InlineData(6, 2)]
    [InlineData(10, 2)]
    [InlineData(11, 3)]
    public void HunterCountRoundsUp(int players, int hunters)
    {
        Assert.Equal(hunters, HideAndSeekClock.HunterCount(players));
    }

    [Fact]
    public void VoicePitchRaisesAContinuousToneAcrossPackets()
    {
        const int frameSize = 480;
        const int sampleRate = 48000;
        const int inputFrequency = 400;
        var filter = new HiderVoicePitch();
        var frame = new float[frameSize];
        int risingCrossings = 0;
        float previous = 0;
        for (int packet = 0; packet < 110; packet++)
        {
            for (int i = 0; i < frame.Length; i++)
                frame[i] = (float)(.5 * Math.Sin(2 * Math.PI * inputFrequency * (packet * frameSize + i) / sampleRate));
            filter.Process(frame, frame.Length);
            if (packet < 10) continue;
            foreach (float sample in frame)
            {
                if (previous <= 0 && sample > 0) risingCrossings++;
                previous = sample;
            }
        }
        Assert.InRange(risingCrossings, 695, 705);
        filter.Reset();
        Array.Clear(frame);
        filter.Process(frame, frame.Length);
        Assert.All(frame, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void LosingTheSecondPlayerClearsTheSelectedMode()
    {
        var poll = new ModeVotePolicy();
        poll.Tick(2, true, 0, _ => 0);
        poll.Override(CommunityRoundMode.HideAndSeek);
        poll.Tick(1, true, 1, _ => 0);
        Assert.Null(poll.Selected);
        Assert.DoesNotContain(CommunityRoundMode.HideAndSeek, poll.Available);
    }
}
