using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Methadrenaline.RoundLog;

internal sealed class JournalWriter : IDisposable
{
    internal sealed class Entry
    {
        [JsonIgnore] public string Session { get; set; } = "";
        public long seq { get; set; }
        public long ms { get; set; }
        public int frame { get; set; }
        public string kind { get; set; } = "";
        public int? actor { get; set; }
        public int? target { get; set; }
        public float[]? at { get; set; }
        public object? data { get; set; }
        public long? lostBefore { get; set; }
    }

    private const int Capacity = 32768;
    private const int BufferSize = 2097152;
    private readonly ConcurrentQueue<Entry> queue = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly Thread worker;
    private readonly string root;
    private readonly int days;
    private readonly long maxBytes, freeReserve;
    private readonly Dictionary<int, MemoryStream> streams = new();
    private readonly MemoryStream compressed = new();
    private static readonly JsonSerializerOptions Json = new() {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };
    private int count, stopped, pending;
    private long written, dropped, loss, failed, malformed, bytes;
    private string? current;
    private string? lastError;
    private DateTime housekeeping;
    internal int Queued => Volatile.Read(ref count);
    internal long Written => Interlocked.Read(ref written);
    internal long Dropped => Interlocked.Read(ref dropped);
    internal long Failed => Interlocked.Read(ref failed);
    internal long Malformed => Interlocked.Read(ref malformed);
    internal long Bytes => Interlocked.Read(ref bytes);
    internal string? LastError => Volatile.Read(ref lastError);

    internal JournalWriter(string root, int days, long maxBytes, long freeReserve)
    {
        this.root = root;
        this.days = days;
        this.maxBytes = maxBytes;
        this.freeReserve = freeReserve;
        worker = new Thread(Consume) { IsBackground = true, Name = "Round log writer" };
        worker.Start();
    }

    internal static string SessionName(DateTime utc) =>
        utc.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N").Substring(0, 10);

    internal void Post(Entry entry, bool sample = false)
    {
        if (Volatile.Read(ref stopped) != 0) return;
        if (Volatile.Read(ref count) >= (sample ? Capacity - 4096 : Capacity))
        {
            Interlocked.Increment(ref dropped);
            Interlocked.Increment(ref loss);
            return;
        }
        long skipped = Interlocked.Exchange(ref loss, 0);
        if (skipped > 0) entry.lostBefore = skipped;
        int size = Interlocked.Increment(ref count);
        queue.Enqueue(entry);
        if (size == 1) wake.Set();
    }

    private void Consume()
    {
        var clock = Stopwatch.StartNew();
        long nextFlush = 2000;
        int retry = 0;
        try
        {
            while (true)
            {
                try
                {
                    if (retry > 0)
                    {
                        if (Volatile.Read(ref stopped) != 0 && retry > 1) break;
                        wake.WaitOne(1000);
                        Flush();
                    }
                    int processed = 0;
                    while (processed++ < 512 && queue.TryPeek(out var entry))
                    {
                        if (current != entry.Session)
                        {
                            Flush();
                            streams.Clear();
                            current = entry.Session;
                            housekeeping = DateTime.MinValue;
                        }
                        Encode(entry);
                        queue.TryDequeue(out _);
                        Interlocked.Decrement(ref count);
                        if (pending >= BufferSize) break;
                    }
                    if (pending >= BufferSize || clock.ElapsedMilliseconds >= nextFlush || Volatile.Read(ref stopped) != 0)
                    {
                        Flush();
                        nextFlush = clock.ElapsedMilliseconds + 2000;
                    }
                    retry = 0;
                    if (Volatile.Read(ref stopped) != 0)
                    {
                        if (!queue.IsEmpty) continue;
                        Flush();
                        break;
                    }
                    if (!queue.IsEmpty) continue;
                    wake.WaitOne(200);
                }
                catch (Exception ex)
                {
                    Volatile.Write(ref lastError, ex.GetType().Name);
                    Interlocked.Increment(ref failed);
                    retry++;
                }
            }
        }
        finally
        {
            foreach (var stream in streams.Values) stream.Dispose();
            compressed.Dispose();
        }
    }

    private void Encode(Entry entry)
    {
        byte[] line;
        try { line = JsonSerializer.SerializeToUtf8Bytes(entry, Json); }
        catch (Exception ex)
        {
            Interlocked.Increment(ref malformed);
            entry.data = new { encodingError = ex.GetType().Name };
            line = JsonSerializer.SerializeToUtf8Bytes(entry, Json);
        }
        Append(0, line);
        if (entry.actor is > 0) Append(entry.actor.Value, line);
        if (entry.target is > 0 && entry.target != entry.actor) Append(entry.target.Value, line);
        pending += line.Length + 1;
        batched++;
    }

    private void Append(int key, byte[] line)
    {
        if (!streams.TryGetValue(key, out var output)) streams[key] = output = new MemoryStream(8192);
        output.Write(line, 0, line.Length);
        output.WriteByte(10);
    }

    private int batched;
    private void Flush()
    {
        if (pending == 0 || current == null) return;
        string folder = Path.Combine(root, current);
        if (housekeeping <= DateTime.UtcNow)
        {
            Directory.CreateDirectory(folder);
            Prune(root, current, days, maxBytes, DateTime.UtcNow);
            if (freeReserve > 0 && new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace < freeReserve)
                throw new IOException("Low free space");
            housekeeping = DateTime.UtcNow.AddSeconds(60);
        }
        foreach (var pair in streams)
        {
            var raw = pair.Value;
            if (raw.Length == 0) continue;
            string file = pair.Key == 0 ? "events.jsonl.gz" : "player-" + pair.Key.ToString("D4", CultureInfo.InvariantCulture) + ".jsonl.gz";
            compressed.SetLength(0);
            using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, true))
                gzip.Write(raw.GetBuffer(), 0, (int)raw.Length);
            using (var output = new FileStream(Path.Combine(folder, file), FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read))
            {
                long start = output.Seek(0, SeekOrigin.End);
                try
                {
                    output.Write(compressed.GetBuffer(), 0, (int)compressed.Length);
                    output.Flush();
                }
                catch
                {
                    output.SetLength(start);
                    throw;
                }
            }
            Interlocked.Add(ref bytes, compressed.Length);
            raw.SetLength(0);
        }
        Interlocked.Add(ref written, batched);
        batched = pending = 0;
        Volatile.Write(ref lastError, null);
    }

    internal static void Prune(string root, string current, int days, long limit, DateTime now)
    {
        var folders = new DirectoryInfo(root).GetDirectories();
        long total = 0;
        var finished = new List<(FileInfo[] Files, DirectoryInfo Folder, long Size)>();
        foreach (var folder in folders.OrderBy(d => d.Name, StringComparer.Ordinal))
        {
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint) || folder.Name.Length != 30 ||
                folder.Name[19] != '_' || !folder.Name.Substring(20).All(Uri.IsHexDigit) ||
                !DateTime.TryParseExact(folder.Name.Substring(0, 19), "yyyyMMdd'T'HHmmssfff'Z'",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) continue;
            var files = folder.GetFiles();
            if (!files.Any(f => f.Name == "events.jsonl.gz") || files.Any(f => f.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                f.Name != "events.jsonl.gz" && !(f.Name.StartsWith("player-", StringComparison.Ordinal) &&
                f.Name.EndsWith(".jsonl.gz", StringComparison.Ordinal) && f.Name.Length >= 20 &&
                f.Name.Substring(7, f.Name.Length - 16).All(char.IsDigit)))) continue;
            long size = files.Sum(f => f.Length);
            total += size;
            if (folder.Name != current && folder.GetDirectories().Length == 0) finished.Add((files, folder, size));
        }
        foreach (var item in finished)
        {
            if (total <= limit && item.Files.Max(f => f.LastWriteTimeUtc) >= now.AddDays(-days)) continue;
            foreach (var file in item.Files) file.Delete();
            item.Folder.Delete();
            total -= item.Size;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        wake.Set();
        if (worker.Join(3500)) wake.Dispose();
    }
}
