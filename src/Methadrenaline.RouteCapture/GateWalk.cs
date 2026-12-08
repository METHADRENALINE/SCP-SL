using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CommandSystem;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Handlers;
using LabApi.Features;
using LabApi.Features.Wrappers;
using LabApi.Loader.Features.Plugins;
using MapGeneration;
using PlayerRoles.FirstPersonControl;
using UnityEngine;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.RouteCapture;

public sealed class GateWalkPlugin : Plugin
{
    public override string Name => "Gate route capture";
    public override string Author => "Wechirok";
    public override string Description => "Records movement demonstrations for NPC routes.";
    public override Version Version => new(1, 1);
    public override Version RequiredApiVersion => LabApiProperties.CurrentVersion;
    internal static WalkRecorder Recorder { get; private set; }
    internal static readonly string TrainingPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scpsl-training");
    internal static string OwnerDigest { get; private set; }

    public override void Enable()
    {
        string ownerFile = Path.Combine(TrainingPath, "recorder-owner.sha256");
        OwnerDigest = File.Exists(ownerFile) ? File.ReadAllText(ownerFile).Trim() : null;
        var host = new GameObject(nameof(WalkRecorder));
        UnityEngine.Object.DontDestroyOnLoad(host);
        Recorder = host.AddComponent<WalkRecorder>();
        PlayerEvents.Jumped += Jumped;
        ServerEvents.RoundRestarted += Restarted;
    }

    private static void Jumped(PlayerJumpedEventArgs ev) => Recorder.OnJump(ev.Player);
    private static void Restarted() => Recorder.Stop();

    public override void Disable()
    {
        PlayerEvents.Jumped -= Jumped;
        ServerEvents.RoundRestarted -= Restarted;
        if (!Recorder) return;
        Recorder.Stop();
        UnityEngine.Object.Destroy(Recorder.gameObject);
        Recorder = null;
    }
}

public sealed class WalkRecorder : MonoBehaviour
{
    private Player player;
    private IFpcRole role;
    private Transform origin;
    private StreamWriter writer;
    private string file;
    private int samples, jumps;
    private double started, nextSample, nextFlush;
    private string armedFor, armedVariant;
    private RoomName armedGate;
    private double nextCheck;
    internal string Status => writer != null ? $"recording {file}, {samples} samples, {jumps} jumps"
        : armedFor != null ? $"armed for route {armedVariant}, waiting for {armedGate}" : "idle";

    internal bool Arm(string digest, string variant, RoomName gate, out string reply)
    {
        if (writer != null) { reply = Status; return false; }
        armedFor = digest;
        armedVariant = variant;
        armedGate = gate;
        nextCheck = 0;
        reply = Status;
        return true;
    }

    private void CheckArrival(double now)
    {
        if (armedFor == null || now < nextCheck) return;
        nextCheck = now + 0.25;
        foreach (var candidate in Player.List)
        {
            if (candidate.IsDestroyed || candidate.IsNpc || candidate.IsDummy || candidate.IsHost || !candidate.IsReady
                || candidate.Room?.Name != armedGate || candidate.RoleBase is not IFpcRole) continue;
            if (!MatchesAccount(candidate, armedFor)) continue;
            if (!StartWalk(candidate, armedVariant, armedGate, out string message)) Logger.Error(message);
            armedFor = null;
            return;
        }
    }

    internal bool StartWalk(Player subject, string variant, RoomName gate, out string reply)
    {
        var room = subject.Room;
        if (room?.Name != gate)
        { reply = $"Stand inside {gate} before starting."; return false; }
        string prefix = gate == RoomName.EzGateB ? "gate-b" : "gate-a";
        return Begin(subject, prefix, $"{prefix}-{variant}", out reply);
    }

    internal static bool MatchesAccount(Player subject, string digest)
    {
        if (string.IsNullOrEmpty(digest) || string.IsNullOrEmpty(subject?.UserId)) return false;
        using var hash = SHA256.Create();
        string actual = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(subject.UserId))).Replace("-", "");
        return string.Equals(actual, digest, StringComparison.OrdinalIgnoreCase);
    }

    internal bool Begin(Player subject, string folder, string title, out string reply)
    {
        if (writer != null) { reply = Status; return false; }
        var room = subject.Room;
        if (room == null || subject.RoleBase is not IFpcRole fpc)
        { reply = "Enter the starting room first."; return false; }
        try
        {
            var dir = Path.Combine(GateWalkPlugin.TrainingPath, folder);
            Directory.CreateDirectory(dir);
            file = $"{title}-{DateTime.UtcNow:yyyyMMddTHHmmssfffffffZ}.csv";
            writer = new StreamWriter(new FileStream(Path.Combine(dir, file), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            player = subject;
            role = fpc;
            origin = room.Base.transform;
            started = Time.realtimeSinceStartupAsDouble;
            jumps = samples = 0;
            writer.WriteLine("t,world_x,world_y,world_z,gate_x,gate_y,gate_z,look_x,look_y,look_z,movement,grounded,jumps,room");
            Sample(started);
            CancelArm();
            reply = Status;
            return true;
        }
        catch (Exception ex) { Stop(); reply = ex.Message; return false; }
    }

    internal void OnJump(Player subject)
    {
        if (writer != null && subject == player) jumps++;
    }

    private void LateUpdate()
    {
        if (writer == null && armedFor == null) return;
        double now = Time.realtimeSinceStartupAsDouble;
        if (writer == null) { CheckArrival(now); return; }
        if (now < nextSample) return;
        if (!origin || player.IsDestroyed || !player.IsReady || !ReferenceEquals(role, player.RoleBase) || now - started > 300)
        { Stop(); return; }
        try { Sample(now); }
        catch (Exception ex) { Logger.Error(ex.Message); Stop(); }
    }

    private void Sample(double now)
    {
        var world = player.Position;
        var local = origin.InverseTransformPoint(world);
        var look = origin.InverseTransformDirection(player.Camera.forward);
        writer.WriteLine(string.Format(CultureInfo.InvariantCulture,
            "{0:F4},{1:F3},{2:F3},{3:F3},{4:F3},{5:F3},{6:F3},{7:F4},{8:F4},{9:F4},{10},{11},{12},{13}",
            now - started, world.x, world.y, world.z, local.x, local.y, local.z,
            look.x, look.y, look.z, role.FpcModule.CurrentMovementState, role.FpcModule.IsGrounded ? 1 : 0, jumps, player.Room?.Name));
        samples++;
        nextSample = now + 1.0 / 30;
        if (samples == 1 || now >= nextFlush) { writer.Flush(); nextFlush = now + 0.5; }
    }

    internal void CancelArm() => armedFor = null;

    internal string Stop()
    {
        if (writer == null) return "idle";
        string result = $"saved {file}, {samples} samples, {jumps} jumps";
        try { writer.Dispose(); }
        finally { writer = null; player = null; role = null; origin = null; }
        return result;
    }
}

[CommandHandler(typeof(ClientCommandHandler))]
public sealed class PersonalRouteCommand : ICommand
{
    public string Command => "route";
    public string[] Aliases => Array.Empty<string>();
    public string Description => ".route start <название> | .route stop | .route status";

    public bool Execute(ArraySegment<string> args, ICommandSender sender, out string reply)
    {
        var player = Player.Get(sender);
        var recorder = GateWalkPlugin.Recorder;
        if (!recorder || !WalkRecorder.MatchesAccount(player, GateWalkPlugin.OwnerDigest))
        { reply = "Recording unavailable for this account."; return false; }
        string action = args.Count == 0 ? "status" : args.Array[args.Offset].ToLowerInvariant();
        if (action == "status") { reply = recorder.Status; return true; }
        if (action == "stop") { recorder.CancelArm(); reply = recorder.Stop(); return true; }
        if (action != "start" || args.Count < 2) { reply = Description; return false; }
        string title = string.Join(" ", args.Array, args.Offset + 1, args.Count - 1).Trim();
        if (title.Length > 72 || !Regex.IsMatch(title, @"\A[\p{L}\p{Nd}][\p{L}\p{Nd} _-]*\z"))
        { reply = "Название до 72 символов. Используй буквы, цифры, пробелы, дефис или подчёркивание."; return false; }
        return recorder.Begin(player, "named", title, out reply);
    }
}

[CommandHandler(typeof(GameConsoleCommandHandler))]
public sealed class GateWalkCommand : ICommand
{
    public string Command => "gatewalk";
    public string[] Aliases => Array.Empty<string>();
    public string Description => "gatewalk start <player-id> <1|2> [A|B] | arm <account-digest> <1|2> [A|B] | status | stop";
    public bool Execute(ArraySegment<string> args, ICommandSender sender, out string reply)
    {
        var recorder = GateWalkPlugin.Recorder;
        if (!recorder) { reply = "Recorder unavailable."; return false; }
        string action = args.Count == 0 ? "status" : args.Array[args.Offset];
        if (action == "status") { reply = recorder.Status; return true; }
        if (action == "stop") { recorder.CancelArm(); reply = recorder.Stop(); return true; }
        if (args.Count is not (3 or 4) || args.Array[args.Offset + 2] is not ("1" or "2"))
        { reply = Description; return false; }
        string letter = args.Count == 4 ? args.Array[args.Offset + 3].ToUpperInvariant() : "A";
        if (letter is not ("A" or "B")) { reply = Description; return false; }
        var gate = letter == "A" ? RoomName.EzGateA : RoomName.EzGateB;
        string variant = args.Array[args.Offset + 2];
        if (action == "arm" && args.Array[args.Offset + 1].Length == 64 && args.Array[args.Offset + 1].All(Uri.IsHexDigit)
            && string.Equals(args.Array[args.Offset + 1], GateWalkPlugin.OwnerDigest, StringComparison.OrdinalIgnoreCase))
            return recorder.Arm(args.Array[args.Offset + 1], variant, gate, out reply);
        if (action == "start" && int.TryParse(args.Array[args.Offset + 1], out int id))
        {
            var player = Player.List.FirstOrDefault(p => p.PlayerId == id && p.IsReady && !p.IsDestroyed
                && !p.IsDummy && !p.IsHost && !p.IsNpc && WalkRecorder.MatchesAccount(p, GateWalkPlugin.OwnerDigest));
            if (player != null) return recorder.StartWalk(player, variant, gate, out reply);
            reply = "Demonstrating player not found.";
            return false;
        }
        reply = Description;
        return false;
    }
}
