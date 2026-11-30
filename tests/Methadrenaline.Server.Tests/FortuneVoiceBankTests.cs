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
