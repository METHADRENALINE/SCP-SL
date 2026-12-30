using System.IO.Compression;
using System.Text.Json;
using Methadrenaline.RoundLog;
using Xunit;

namespace Methadrenaline.Server.Tests;

public sealed class JournalWriterTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("roundlog-test-");
    private readonly string session = JournalWriter.SessionName(DateTime.UtcNow);
    private JournalWriter Start() => new(root.FullName, 7, long.MaxValue, 0);

    private IEnumerable<string> Lines(string id, int actor = 0)
    {
        string file = actor == 0 ? "events.jsonl.gz" : $"player-{actor:D4}.jsonl.gz";
        using var gzip = new GZipStream(File.OpenRead(Path.Combine(root.FullName, id, file)), CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        while (reader.ReadLine() is { } line) yield return line;
    }

    [Fact]
    public void RotationFlushesBothSidesOnceAndKeepsWorldEventsSeparate()
    {
        string next = JournalWriter.SessionName(DateTime.UtcNow);
        using (var writer = Start())
        {
            writer.Post(new() { Session = session, seq = 1, kind = "round.open" });
            writer.Post(new() { Session = session, seq = 2, kind = "damage", actor = 1, target = 2 });
            writer.Post(new() { Session = session, seq = 3, kind = "self", actor = 2, target = 2 });
            writer.Post(new() { Session = next, seq = 1, kind = "actor.role", actor = 1 });
        }
        var all = Lines(session).ToArray();
        Assert.Equal(3, all.Length);
        Assert.Equal(all[1], Assert.Single(Lines(session, 1)));
        Assert.Equal(all.Skip(1), Lines(session, 2));
        Assert.Equal(Assert.Single(Lines(next)), Assert.Single(Lines(next, 1)));
        Assert.DoesNotContain("Session", all[1]);
    }

    [Fact]
    public void FiftyActorsStayInOrderAcrossCompressedBatches()
    {
        using var writer = Start();
        var data = new { state = new string('a', 130) };
        for (int i = 0; i < 20000; ++i)
            writer.Post(new() { Session = session, seq = i + 1, actor = i % 50 + 1, kind = "actor.move", data = data }, true);
        writer.Dispose();
        Assert.True(writer.LastError == null, writer.LastError);
        Assert.Equal(0, writer.Dropped + writer.Failed + writer.Malformed + writer.Queued);
        Assert.Equal(20000, writer.Written);
        var all = Lines(session).ToArray();
        Assert.Equal(20000, all.Length);
        for (int i = 0; i < all.Length; ++i)
        {
            using var doc = JsonDocument.Parse(all[i]);
            Assert.Equal(i + 1, doc.RootElement.GetProperty("seq").GetInt32());
        }
        for (int i = 1; i <= 50; ++i)
            Assert.Equal(all.Where((_, index) => index % 50 == i - 1), Lines(session, i));
    }

    [Fact]
    public void EncodingFailureKeepsTheEventAndDoesNotBlockLaterEntries()
    {
        using (var writer = Start())
        {
            writer.Post(new() { Session = session, seq = 1, kind = "fault", data = typeof(string) });
            writer.Post(new() { Session = session, seq = 2, kind = "next" });
        }
        Assert.Collection(Lines(session),
            s => Assert.Contains("encodingError", s), s => Assert.Contains("next", s));
    }

    [Fact]
    public void RetryAfterIoFaultPreservesOriginalBatchAndNextRound()
    {
        string next = JournalWriter.SessionName(DateTime.UtcNow);
        string block = Path.Combine(root.FullName, session);
        File.WriteAllBytes(block, []);
        using var writer = Start();
        writer.Post(new() { Session = session, seq = 1, kind = "first" });
        writer.Post(new() { Session = next, seq = 1, kind = "second" });
        Assert.True(SpinWait.SpinUntil(() => writer.Failed > 0, 5000));
        File.Delete(block);
        Assert.True(SpinWait.SpinUntil(() => writer.Written >= 1, 5000));
        writer.Dispose();
        Assert.Null(writer.LastError);
        Assert.Contains("first", Assert.Single(Lines(session)));
        Assert.Contains("second", Assert.Single(Lines(next)));
    }

    [Fact]
    public void FullDiskKeepsReservedQueueForGameplayAndReportsOverflow()
    {
        string next = JournalWriter.SessionName(DateTime.UtcNow);
        using var writer = new JournalWriter(root.FullName, 7, long.MaxValue, long.MaxValue);
        writer.Post(new() { Session = session, kind = "round.open" });
        writer.Post(new() { Session = next, kind = "round.open" });
        Assert.True(SpinWait.SpinUntil(() => writer.Failed > 0, 5000));
        Assert.Equal("IOException", writer.LastError);
        for (int i = 0; i < 35000; i++)
            writer.Post(new() { Session = next, kind = "actor.move" }, true);
        Assert.Equal(28672, writer.Queued);
        Assert.Equal(6329, writer.Dropped);
        var kill = new JournalWriter.Entry { Session = next, kind = "death" };
        writer.Post(kill);
        Assert.Equal(writer.Dropped, kill.lostBefore);
        Assert.Equal(28673, writer.Queued);
        Assert.Equal(0, writer.Bytes);
    }

    [Fact]
    public void RetentionOnlyDeletesClosedRecognizedArchives()
    {
        var now = DateTime.UtcNow;
        DirectoryInfo Folder(int age, string? name = null)
        {
            var date = now.AddDays(-age);
            var folder = root.CreateSubdirectory(name ?? JournalWriter.SessionName(date));
            foreach (var file in new[] { "events.jsonl.gz", "player-0001.jsonl.gz" })
            {
                string path = Path.Combine(folder.FullName, file);
                File.WriteAllBytes(path, new byte[10]);
                File.SetLastWriteTimeUtc(path, date);
            }
            return folder;
        }

        var expired = Folder(10);
        var old = Folder(4);
        var recent = Folder(1);
        var active = Folder(0, session);
        var unrelated = Folder(10, "other");
        var mixed = Folder(10);
        var nested = Folder(10);
        nested.CreateSubdirectory("unrelated");
        File.WriteAllBytes(Path.Combine(mixed.FullName, "private.bin"), []);
        JournalWriter.Prune(root.FullName, session, 7, long.MaxValue, now);
        Assert.False(Directory.Exists(expired.FullName));
        Assert.True(Directory.Exists(old.FullName));
        JournalWriter.Prune(root.FullName, session, 7, 60, now);
        Assert.False(Directory.Exists(old.FullName));
        foreach (var dir in new[] { recent, active, nested, mixed, unrelated })
            Assert.True(File.Exists(Path.Combine(dir.FullName, "events.jsonl.gz")));
        JournalWriter.Prune(root.FullName, session, 7, 0, now);
        Assert.True(Directory.Exists(active.FullName));
    }

    public void Dispose() => root.Delete(true);
}
