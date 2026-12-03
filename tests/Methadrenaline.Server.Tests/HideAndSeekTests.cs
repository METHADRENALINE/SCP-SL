using Methadrenaline.Server.Core;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class HideAndSeekTests
{
    [Fact]
    public void SignalsFireOnceEveryThirtySecondsDuringTheSevenMinuteHunt()
    {
        var clock = new HideAndSeekClock(15);
        Assert.False(clock.SignalDue(74));
        Assert.False(clock.StartHunt(74.99));
        Assert.True(clock.StartHunt(75.1));
        Assert.False(clock.StartHunt(76));
        Assert.Equal(495.1, clock.Deadline);
        for (int elapsed = 30; elapsed < 420; elapsed += 30)
        {
            double signal = 75.1 + elapsed;
            Assert.False(clock.SignalDue(signal - .01));
            Assert.True(clock.SignalDue(signal + .01));
            Assert.False(clock.SignalDue(signal + .01));
        }
        Assert.False(clock.SignalDue(495.09));
        Assert.False(clock.SignalDue(495.1));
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
