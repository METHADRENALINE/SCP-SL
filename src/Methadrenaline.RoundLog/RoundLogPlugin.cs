using System;
using System.IO;
using System.Reflection;
using CommandSystem;
using Interactables.Interobjects.DoorUtils;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Features;
using LabApi.Features.Wrappers;
using LabApi.Loader.Features.Plugins;
using LabApi.Loader.Features.Plugins.Enums;
using Methadrenaline.Server;
using PlayerRoles.FirstPersonControl.Thirdperson;
using UnityEngine;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.RoundLog;

public sealed class RoundLogConfig
{
    public int RetentionDays { get; set; } = 7;
    public int StorageLimitMiB { get; set; } = 12288;
    public int FreeSpaceReserveMiB { get; set; } = 5120;
}

public sealed class RoundLogPlugin : Plugin<RoundLogConfig>
{
    public override string Name => "METHADRENALINE RoundLog";
    public override string Description => "Private gameplay journal for each round and participant.";
    public override string Author => "Wechirok";
    public override Version RequiredApiVersion => LabApiProperties.CurrentVersion;
    public override LoadPriority Priority => LoadPriority.Lowest;
    internal static RoundLogPlugin? Instance { get; private set; }
    internal string Status => recorder?.Status ?? "Round log offline";
    private Recorder? recorder;
    private GameplayEvents? events;
    private WorldJournal? world;
    private ActorJournal? actors;
    private EventInfo? trace;
    private bool inLobby, started, ready, closing;
    private float nextSample, nextReport;
    private int lastMode;
    private double tickTotal, tickPeak;
    private int samples;

    public override void Enable()
    {
        var config = Config ?? new RoundLogConfig();
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".local", "state", "scpsl", "roundlog", LabApi.Features.Wrappers.Server.Port.ToString());
        var writer = new JournalWriter(root, Math.Max(1, config.RetentionDays), Math.Max(256, config.StorageLimitMiB) * 1048576L,
            Math.Max(256, config.FreeSpaceReserveMiB) * 1048576L);
        try
        {
            recorder = new Recorder(writer);
            Instance = this;
            world = new WorldJournal(recorder);
            actors = new ActorJournal(recorder);
            ready = Round.IsRoundInProgress;
            inLobby = started = closing = false;
            lastMode = int.MinValue;
            nextSample = nextReport = 0;
            ServerEvents.MapGenerating += Generating;
            ServerEvents.WaitingForPlayers += Waiting;
            ServerEvents.RoundStarted += Started;
            ServerEvents.RoundRestarted += Restarted;
            events = new GameplayEvents(recorder);
            recorder.Bindings = events.Count;
            ServerEvents.Shutdown += Shutdown;
            Application.quitting += Shutdown;
            RoundParticipants.Sneezed += Sneeze;
            RoundParticipants.HeardInHunt += Hunt;
            DoorEvents.OnDoorAction += DoorActionObserved;
            AnimatedCharacterModel.OnFootstepPlayed += Footstep;
            StaticUnityMethods.OnUpdate += Update;
            AttachBrains();
            recorder.Record("journal.bindings", data: new { subscriptions = events.Count, npc = recorder.Brains,
                config.RetentionDays, config.StorageLimitMiB, config.FreeSpaceReserveMiB });
            Logger.Info($"[RoundLog] {Status}");
        }
        catch
        {
            Disable();
            writer.Dispose();
            throw;
        }
    }

    private void AttachBrains()
    {
        if (trace != null || recorder == null) return;
        try
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetName().Name != "Methadrenaline.Npcs") continue;
                var source = assembly.GetType("Methadrenaline.Npcs.NpcObserver")?.GetEvent("Trace");
                if (source == null) continue;
                source.AddEventHandler(null, new Action<Player, string, Player?, Vector3?, object?>(recorder.Trace));
                trace = source;
                recorder.Brains = true;
                return;
            }
        }
        catch (Exception ex) { recorder.Fault("journal.npc", ex); }
    }

    private void Rotate()
    {
        events!.FlushDrains(true);
        recorder!.Rotate();
        world!.Reset();
        actors!.Reset();
        started = inLobby = ready = false;
        lastMode = int.MinValue;
        nextReport = 0;
        tickTotal = tickPeak = 0;
        samples = 0;
        recorder.Record("journal.bindings", data: new { subscriptions = events!.Count, npc = recorder.Brains });
    }

    private void Generating(MapGeneratingEventArgs _)
    {
        if (started || inLobby) Rotate();
        ready = false;
    }

    private void Waiting()
    {
        if (started) Rotate();
        inLobby = ready = true;
        AttachBrains();
        recorder!.Record("round.lobby");
    }

    private void Started()
    {
        if (started) Rotate();
        ready = started = true;
        AttachBrains();
        recorder!.Record("round.start", data: new { mode = RoundParticipants.Mode, perks = RoundParticipants.HasPerks });
    }

    private void Restarted()
    {
        ready = false;
        recorder!.Record("round.restart");
    }

    private void Update()
    {
        float now = Time.realtimeSinceStartup;
        if (closing || recorder == null || now < nextSample) return;
        nextSample = now - nextSample > .15f ? now + .1f : nextSample + .1f;
        long before = System.Diagnostics.Stopwatch.GetTimestamp();
        events!.FlushDrains();
        if (ready)
        {
            try { world!.Tick(now); }
            catch (Exception ex) { recorder.Fault("world.tick", ex); }
            try { actors!.Tick(now); }
            catch (Exception ex) { recorder.Fault("actors.tick", ex); }
            try
            {
                var state = (RoundParticipants.Mode, RoundParticipants.HasPerks, RoundParticipants.BlackoutActive, RoundParticipants.HuntStarted);
                if (state.GetHashCode() != lastMode)
                {
                    lastMode = state.GetHashCode();
                    recorder.Record("round.mode", data: new { state.Mode, state.HasPerks, state.BlackoutActive, state.HuntStarted });
                }
            }
            catch (Exception ex) { recorder.Fault("round.mode", ex); }
        }
        double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - before) * 1000d / System.Diagnostics.Stopwatch.Frequency;
        tickTotal += elapsed;
        tickPeak = Math.Max(tickPeak, elapsed);
        samples++;
        if (now < nextReport) return;
        nextReport = now + 60f;
        recorder.Record("journal.health", data: new { status = recorder.Status, samples, meanMs = Math.Round(tickTotal / samples, 3),
            peakMs = Math.Round(tickPeak, 3) });
        if (recorder.NeedsAttention) Logger.Warn($"[RoundLog] {recorder.Status}");
        samples = 0;
        tickTotal = tickPeak = 0;
    }

    private void DoorActionObserved(DoorVariant door, DoorAction action, ReferenceHub hub)
    {
        try
        {
            if (door) recorder?.Record("door.action", hub ? Player.Get(hub) : null, point: door.transform.position,
                data: new { id = door.netId, action = action.ToString() });
        }
        catch (Exception ex) { recorder?.Fault("door.action", ex); }
    }

    private void Footstep(AnimatedCharacterModel model, float range)
    {
        try
        {
            if (model && model.OwnerHub) recorder?.Record("actor.step", Player.Get(model.OwnerHub),
                point: model.transform.position, data: new { range });
        }
        catch (Exception ex) { recorder?.Fault("actor.step", ex); }
    }

    private void Sneeze(Player player, float radius) =>
        recorder?.Record("shelley.sneeze", player, point: player.Position, data: new { radius });

    private void Hunt(Player hunter, Vector3 position) =>
        recorder?.Record("hunt.heard", hunter, point: position);

    private void Shutdown()
    {
        if (closing) return;
        closing = true;
        events?.FlushDrains(true);
        recorder?.Dispose();
    }

    public override void Disable()
    {
        StaticUnityMethods.OnUpdate -= Update;
        Application.quitting -= Shutdown;
        DoorEvents.OnDoorAction -= DoorActionObserved;
        AnimatedCharacterModel.OnFootstepPlayed -= Footstep;
        RoundParticipants.Sneezed -= Sneeze;
        RoundParticipants.HeardInHunt -= Hunt;
        ServerEvents.MapGenerating -= Generating;
        ServerEvents.WaitingForPlayers -= Waiting;
        ServerEvents.RoundStarted -= Started;
        ServerEvents.RoundRestarted -= Restarted;
        ServerEvents.Shutdown -= Shutdown;
        events?.Dispose();
        if (trace != null && recorder != null)
            trace.RemoveEventHandler(null, new Action<Player, string, Player?, Vector3?, object?>(recorder.Trace));
        trace = null;
        Shutdown();
        if (Instance == this) Instance = null;
    }
}

[CommandHandler(typeof(GameConsoleCommandHandler))]
[CommandHandler(typeof(RemoteAdminCommandHandler))]
public sealed class RoundLogCommand : ICommand
{
    public string Command => "roundlog";
    public string[] Aliases => Array.Empty<string>();
    public string Description => "Show the private recorder status and any lost events.";
    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (!sender.CheckPermission(PlayerPermissions.RoundEvents, out response)) return false;
        response = RoundLogPlugin.Instance?.Status ?? "Round log offline";
        return RoundLogPlugin.Instance != null;
    }
}
