using System.IO.Compression;
using Methadrenaline.Server.Core;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class FortuneVoiceBankTests
{
    [Fact]
    public void ComposesRecordedDoorCodesInOrder()
    {
        int[] clipIds = FortuneSpeech.ReadSign(FortuneSpeech.Right, "EX-A");
        Assert.Equal(new[] { 39, 45, 40, 87, 106, 83 }, clipIds);
        Assert.Equal(new[] { 39, 44, 40, 110 }, FortuneSpeech.ReadSign(FortuneSpeech.Ahead, "#914"));

        using var archive = Archive(FortuneVoiceBank.ClipCount);
        var samples = FortuneVoiceBank.Read(archive).Compose(clipIds);
        Assert.Equal(clipIds, samples.Where(s => s != 0).Select(s => (int)(s * 32768)));
        Assert.Equal(0f, samples[^1]);
    }

    [Fact]
    public void RejectsAnIncompleteRecordingInsteadOfStartingWithMissingClips()
    {
        using var archive = Archive(FortuneVoiceBank.ClipCount - 1);
        Assert.Throws<EndOfStreamException>(() => FortuneVoiceBank.Read(archive));
    }

    [Fact]
    public void CoinsRotateThroughVoicesAndKeepTheSameVoiceForTheirSerial()
    {
        using var archive = Archive(FortuneVoiceBank.ClipCount);
        var first = FortuneVoiceBank.Read(archive);
        archive.Position = 0;
        var second = FortuneVoiceBank.Read(archive);
        var roster = new FortuneVoiceRoster();
        roster.StartRound(new[] { first, second }, new Random(7));

        roster.Add(41);
        roster.Add(42);
        Assert.True(roster.TryGet(41, out var initial));
        Assert.True(roster.TryGet(42, out var other));
        Assert.NotSame(initial, other);

        roster.Add(41);
        roster.Add(43);
        Assert.True(roster.TryGet(41, out var transferred));
        Assert.True(roster.TryGet(43, out var subsequent));
        Assert.Same(initial, transferred);
        Assert.Same(initial, subsequent);
        Assert.Equal(3, roster.Count);

        roster.Clear();
        Assert.False(roster.TryGet(41, out _));
        roster.StartRound(new[] { second }, new Random(7));
        roster.Add(41);
        Assert.True(roster.TryGet(41, out var only));
        Assert.Same(second, only);
    }

    private static MemoryStream Archive(int recordedClips)
    {
        var archive = new MemoryStream();
        using (var gzip = new GZipStream(archive, CompressionMode.Compress, leaveOpen: true))
        using (var output = new BinaryWriter(gzip))
        {
            output.Write(0x31564346);
            output.Write(FortuneVoiceBank.SampleRate);
            output.Write(FortuneVoiceBank.ClipCount);
            for (int id = 1; id <= recordedClips; id++)
            {
                output.Write(1);
                output.Write((short)id);
            }
        }
        archive.Position = 0;
        return archive;
    }
}
