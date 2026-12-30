using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using LabApi.Features.Wrappers;
using MapGeneration;
using UnityEngine;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.RoundLog;

internal sealed class Recorder : IDisposable
{
    private readonly Dictionary<Player, int> players = new();
    private readonly Dictionary<RoomIdentifier, int> rooms = new();
    private readonly int main = Thread.CurrentThread.ManagedThreadId;
    private readonly Stopwatch time = new();
    private readonly JournalWriter writer;
    private readonly HashSet<string> reported = new();
    private long sequence;
    private int faults, offThread, bindings;
    private bool closed;
    private string session = "";
    internal bool Brains { get; set; }
    internal long Milliseconds => time.ElapsedMilliseconds;
    internal bool NeedsAttention => writer.LastError != null || writer.Dropped != 0 || writer.Malformed != 0 || offThread != 0;
    internal int Bindings { set => bindings = value; }
    internal string Status => $"round={session} actors={players.Count} rooms={rooms.Count} subscriptions={bindings} npc_trace={Brains} " +
        $"sequence={sequence} written={writer.Written} queued={writer.Queued} dropped={writer.Dropped} " +
        $"faults={faults} off_thread={offThread} encoding_errors={writer.Malformed} io_errors={writer.Failed} " +
        $"last_error={writer.LastError ?? "none"} bytes={writer.Bytes}";

    internal Recorder(JournalWriter writer)
    {
        this.writer = writer;
        Rotate();
    }

    internal void Rotate()
    {
        if (sequence > 0) Record("journal.close", data: new { reason = "restart", faults, offThread });
        players.Clear();
        rooms.Clear();
        reported.Clear();
        sequence = 0;
        var utc = DateTime.UtcNow;
        session = JournalWriter.SessionName(utc);
        time.Restart();
        Record("journal.open", data: new
        {
            schema = 1, session, utc, sampleHz = 10, actorIds = "round", axes = "xyz", angles = "pitch,yaw",
            movement = new { camera = -1, crouching = 0, sneaking = 1, walking = 2, sprinting = 3 },
            source = typeof(Recorder).Assembly.GetName().Version!.ToString()
        });
    }

    internal int Id(Player? player)
    {
        if (player == null) return 0;
        if (players.TryGetValue(player, out int id)) return id;
        if (player.IsDestroyed || player.IsHost) return 0;
        var type = new { npc = player.ReferenceHub.connectionToClient != null && player.IsNpc, dummy = player.IsDummy };
        players.Add(player, id = players.Count + 1);
        Emit("actor.register", id, 0, null, type);
        return id;
    }

    internal int RoomId(RoomIdentifier? room)
    {
        if (!room) return 0;
        if (!rooms.TryGetValue(room!, out int id)) rooms.Add(room!, id = rooms.Count + 1);
        return id;
    }

    internal static float[] Vec(Vector3 v) => new[] { Round(v.x), Round(v.y), Round(v.z) };
    internal static float Round(float v) => Mathf.Round(v * 100f) / 100f;

    internal void Record(string kind, Player? actor = null, Player? target = null, Vector3? point = null, object? data = null)
    {
        if (closed) return;
        if (Thread.CurrentThread.ManagedThreadId != main) { Interlocked.Increment(ref offThread); return; }
        try { Emit(kind, Id(actor), Id(target), point, data); }
        catch (Exception ex) { Fault("record." + kind, ex); }
    }

    internal void Trace(Player actor, string kind, Player? target, Vector3? point, object? data) =>
        Record(kind, actor, target, point, data);

    private void Emit(string kind, int actor, int target, Vector3? position, object? data)
    {
        writer.Post(new JournalWriter.Entry
        {
            Session = session, seq = ++sequence, ms = time.ElapsedMilliseconds, frame = Time.frameCount,
            kind = kind, actor = actor == 0 ? null : actor, target = target == 0 ? null : target,
            at = position.HasValue ? Vec(position.Value) : null, data = data
        }, kind == "actor.move");
    }

    internal void Fault(string area, Exception error)
    {
        if (closed) return;
        if (Thread.CurrentThread.ManagedThreadId != main) { Interlocked.Increment(ref offThread); return; }
        faults++;
        if (!reported.Add(area)) return;
        string type = error.GetBaseException().GetType().Name;
        Emit("journal.fault", 0, 0, null, new { area, type });
        Logger.Warn($"[RoundLog] {area} failed ({type})");
    }

    public void Dispose()
    {
        if (closed) return;
        Record("journal.close", data: new { reason = "shutdown", faults, offThread });
        closed = true;
        writer.Dispose();
    }
}
