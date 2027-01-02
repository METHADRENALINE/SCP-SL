using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Cassie;
using CommandSystem;
using CustomPlayerEffects;
using HarmonyLib;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using LabApi.Events.Arguments.PlayerEvents;
using LabApi.Events.Arguments.Scp049Events;
using LabApi.Events.Arguments.Scp939Events;
using LabApi.Events.Arguments.ServerEvents;
using LabApi.Events.Handlers;
using LabApi.Features;
using LabApi.Features.Wrappers;
using LabApi.Loader.Features.Plugins;
using Methadrenaline.Server;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.FirstPersonControl.Thirdperson;
using PlayerRoles.PlayableScps.Scp096;
using PlayerRoles.PlayableScps.Scp939;
using PlayerRoles.PlayableScps.Scp939.Mimicry;
using PlayerStatsSystem;
using Scp914;
using UnityEngine;
using VoiceChat;
using VoiceChat.Networking;
using Logger = LabApi.Features.Console.Logger;

namespace Methadrenaline.Npcs;

public sealed class NpcConfig
{
    public bool AutoSpawn { get; set; }
    public int Count { get; set; } = 20;
    public int DecisionBudget { get; set; } = 3;
}

public sealed class NpcPlugin : Plugin<NpcConfig>
{
    public override string Name => "METHADRENALINE NPCs";
    public override string Description => "Server-side agents for the Facility.";
    public override string Author => "Wechirok";
    public override Version Version => new(1, 0, 0);
    public override Version RequiredApiVersion => LabApiProperties.CurrentVersion;
    internal static NpcPlugin? Instance { get; private set; }
    internal NpcService Service { get; private set; } = null!;
    private Harmony? patches;

    public override void Enable()
    {
        Instance = this;
        patches = new Harmony("methadrenaline.npcs");
        Service = new NpcService(Config ?? new NpcConfig());
        try
        {
            patches.PatchAll(typeof(NpcPlugin).Assembly);
            Service.Enable();
        }
        catch
        {
            Disable();
            throw;
        }
    }

    public override void Disable()
    {
        Service?.Dispose();
        patches?.UnpatchAll("methadrenaline.npcs");
        Instance = null;
    }
}

[CommandHandler(typeof(GameConsoleCommandHandler))]
[CommandHandler(typeof(RemoteAdminCommandHandler))]
public sealed class NpcCommand : ICommand
{
    public string Command => "npc";
    public string[] Aliases => Array.Empty<string>();
    public string Description => $"npc start [1-{NpcService.MaximumCount}] | stop | status | auto";

    public bool Execute(ArraySegment<string> arguments, ICommandSender sender, out string response)
    {
        if (!sender.CheckPermission(PlayerPermissions.RoundEvents, out response)) return false;
        if (NpcPlugin.Instance?.Service is not { } service) { response = "NPC plugin unavailable."; return false; }
        string action = arguments.Count == 0 ? "status" : arguments.Array![arguments.Offset].ToLowerInvariant();
        switch (action)
        {
            case "status":
                response = service.Status;
                return true;
            case "auto":
                service.SetTarget(null);
                break;
            case "stop":
                service.SetTarget(0);
                break;
            case "start":
                int target = service.DefaultCount;
                if (arguments.Count > 2 || arguments.Count == 2 &&
                    (!int.TryParse(arguments.Array![arguments.Offset + 1], out target) || target < 1 || target > NpcService.MaximumCount))
                { response = Description; return false; }
                service.SetTarget(target);
                break;
            default:
                response = Description;
                return false;
        }
        response = Round.IsRoundStarted ? "NPC count queued for the next lobby." : service.Status;
        return true;
    }
}

internal sealed partial class NpcService : IDisposable, IPracticeNpcProvider
{
    internal const int MaximumCount = 128;
    private const float WorkBudgetMs = 2.5f;
    internal static readonly Dictionary<FpcMotor, Agent> Motors = new();
    private readonly Dictionary<ReferenceHub, Agent> actors = new();
    private readonly List<Agent> order = new(20);
    private readonly List<Player> scene = new(48);
    private readonly Dictionary<Player, (int Frame, HashSet<Agent> Victims)> bulletHits = new();
    private readonly Dictionary<ElevatorChamber, float> liftCalls = new();
    private readonly System.Random random = new();
    private readonly Stopwatch tickCost = new();
    private float nextScan;
    private float nextPopulation;
    private float nextTerritory;
    private float nextBake;
    private float mapReadyAt;
    private int? requested;
    private bool mapDirty = true;
    private bool stopping;
    private bool sceneReady;
    private int cursor, stepCursor;
    private bool usedRagePriority;
    private int attackSlots;
    private readonly bool auto;
    private readonly int budget;
    private float averageMs, peakMs;
    private Agent? warheadActor;
    private float warheadLease;

    internal readonly FacilityMap Map = new();
    internal readonly CardRefinementGroup Refinement = new();
    internal readonly int DefaultCount;
    internal IReadOnlyList<Player> Scene => scene;
    internal bool OnlyShyAlive { get; private set; }
    internal IReadOnlyList<Agent> Actors => order;
    internal Player? Computer { get; private set; }
    internal int RoleChanges { get; private set; }
    internal int RouteMoves { get; private set; }
    internal int QuickDoorReturns { get; private set; }
    internal int RoomTransitions { get; private set; }
    internal int FightActions { get; private set; }
    internal int AbilityCommands { get; private set; }
    internal int Interactions { get; private set; }
    internal int DoorsOpened { get; private set; }
    internal int DecisionErrors { get; private set; }

    internal NpcService(NpcConfig config)
    {
        DefaultCount = Mathf.Clamp(config.Count, 1, MaximumCount);
        budget = Mathf.Clamp(config.DecisionBudget, 1, 5);
        auto = config.AutoSpawn;
    }

    internal string Status =>
        $"NPCs {order.Count}/{(VulpesPractice.HasNpc ? 1 : Target)}; alive={order.Count(a => a.Player.IsAlive)}; mode={RoundParticipants.Mode}; " +
        $"{Map.Status}; roles={RoleChanges}; moves={RouteMoves}; crossings={RoomTransitions}; quick_door_returns={QuickDoorReturns}; left_spawn={order.Count(a => a.Player.IsAlive && a.RoomsCrossed > 0)}; doors_opened={DoorsOpened}; combat={FightActions}; abilities={AbilityCommands}; interactions={Interactions}; errors={DecisionErrors}; " +
        $"AI tick mean={averageMs:0.00} ms; peak={peakMs:0.00} ms; " +
        string.Join(", ", order.Where(a => a.Player.IsAlive).GroupBy(a => a.Intent).Select(g => $"{g.Key}={g.Count()}"));

    private int Target => requested ?? (auto ? DefaultCount : 0);

    internal int LobbyCount(int native)
    {
        if (!sceneReady || stopping || order.Count != Target) return native;
        foreach (var actor in order)
        {
            var player = actor.Player;
            if (!player.IsDestroyed && player.ReferenceHub.Mode == CentralAuth.ClientInstanceMode.Unverified &&
                PlayerRoles.RoleAssign.RoleAssigner.CheckPlayer(player.ReferenceHub)) native++;
        }
        return native;
    }

    internal Agent? Find(ReferenceHub hub) => actors.TryGetValue(hub, out var agent) ? agent : null;
    internal int GetTickets(ReferenceHub hub, int fallback) => Find(hub)?.Tickets ?? fallback;
    internal void ChangeTickets(ReferenceHub hub, int delta)
    {
        if (Find(hub) is { } agent) agent.Tickets = Mathf.Clamp(agent.Tickets + delta, 1, 100);
    }

    internal void Enable()
    {
        ServerEvents.MapGenerated += MapGenerated;
        ServerEvents.WaitingForPlayers += Waiting;
        ServerEvents.RoundRestarted += Restarted;
        ServerEvents.WaveRespawned += HeardWave;
        CassieWaveAnnouncement.OnAnnouncementFinishedPlaying += HeardScpCount;
        CassieScpTerminationAnnouncement.OnAnnouncementFinishedPlaying += HeardTermination;
        PlayerEvents.ChangedRole += RoleChanged;
        PlayerEvents.ChangedItem += ItemChanged;
        PlayerEvents.Left += Left;
        PlayerStats.OnAnyPlayerDamaged += Hurt;
        PlayerStats.OnAnyPlayerDied += WitnessDeath;
        Scp049Events.Attacked += DoctorHit;
        PlayerEvents.Death += Death;
        PlayerEvents.PickedUpItem += PickedUpItem;
        PlayerEvents.DroppedItem += DroppedMedkit;
        Scp914Upgrader.OnUpgraded += Refinement.Upgraded;
        Scp096TargetsTracker.OnTargetRemoved += RageEnded;
        Scp939Events.MimickedEnvironment += Mimicked;
        PlayerEvents.ShotWeapon += WeaponHeard;
        VoiceTransceiver.OnVoiceMessageReceiving += VoiceHeard;
        RoundParticipants.HeardInHunt += HuntNoise;
        RoundParticipants.Sneezed += SneezeHeard;
        DoorEvents.OnDoorAction += DoorHeard;
        AnimatedCharacterModel.OnFootstepPlayed += FootstepHeard;
        StartHearing();
        Scp079Events.Pinged += ComputerPinged;
        StaticUnityMethods.OnFixedUpdate += Tick;
        VulpesPractice.Npcs = this;
    }

    internal void SetTarget(int? desired)
    {
        requested = desired;
        nextPopulation = 0;
    }

    private void MapGenerated(MapGeneratedEventArgs _)
    {
        mapDirty = true;
        mapReadyAt = Time.realtimeSinceStartup + .35f;
    }
    private void Waiting()
    {
        sceneReady = true;
        nextPopulation = 0;
        mapDirty = true;
        mapReadyAt = Time.realtimeSinceStartup + .35f;
        foreach (var actor in order)
            if (!actor.Player.IsDestroyed && actor.Player.Role != RoleTypeId.Spectator)
                actor.Player.SetRole(RoleTypeId.Spectator, RoleChangeReason.RemoteAdmin, RoleSpawnFlags.None);
    }

    private void Restarted()
    {
        sceneReady = false;
        OnlyShyAlive = false;
        Map.Dispose();
        liftCalls.Clear();
        bulletHits.Clear();
        warheadActor = null;
        warheadLease = 0;
        Refinement.Reset();
        mapDirty = true;
        Refresh();
        foreach (var actor in order)
        {
            actor.SoftReset();
            actor.ResetRoundKnowledge();
            actor.ClearCardTheftMemory();
            actor.Cries.ResetRound();
            actor.NextDecision = 0;
        }
    }

    private void Left(PlayerLeftEventArgs ev)
    {
        ClearFireHistory(ev.Player);
        if (Find(ev.Player.ReferenceHub) is { } agent) Remove(agent, false);
    }

    private void ItemChanged(PlayerChangedItemEventArgs ev)
    {
        if (ev.OldItem?.Serial == ev.NewItem?.Serial || Find(ev.Player.ReferenceHub) is not { } agent) return;
        agent.InterruptMapReading();
        if (ev.NewItem?.Type == ItemType.Medkit) agent.ReadMedkitHint(ev.NewItem.Serial);
    }

    private void RoleChanged(PlayerChangedRoleEventArgs ev)
    {
        ClearFireHistory(ev.Player);
        if (ev.NewRole.Team == Team.SCPs)
        {
            OnlyShyAlive = false;
            if (AlphaWarheadController.Detonated)
                foreach (var listener in order) listener.Cries.HeardCount(-1);
        }
        else if (ev.OldRole == RoleTypeId.Scp096) OnlyShyAlive = false;
        if (Find(ev.Player.ReferenceHub) is not { } agent) return;
        if (Refinement.Find(agent) is { Done: false } member) Refinement.Finish(member, Time.realtimeSinceStartup, retry: false);
        RoleChanges++;
        agent.RoleChanged();
    }

    private void Tick()
    {
        if (stopping || !sceneReady || !NetworkServer.active || RoundRestarting.RoundRestart.IsRoundRestarting) return;
        float now = Time.realtimeSinceStartup;
        bool scanning = now >= nextScan;
        if (scanning)
        {
            nextScan = now + .25f;
            Refresh();
        }

        if (!Round.IsRoundStarted && now >= nextPopulation)
        {
            nextPopulation = now + .45f;
            UpdatePopulation();
        }

        if (order.Count == 0) return;
        tickCost.Restart();
        if (mapDirty && now >= mapReadyAt && MapGeneration.RoomIdentifier.AllRoomIdentifiers.Count > 6)
        {
            mapDirty = false;
            foreach (var actor in order) actor.ResetRoundKnowledge();
            Map.Rebuild();
        }
        if (now >= nextBake)
        {
            nextBake = now + .09f;
            Map.UpdateBake();
        }
        if (!Round.IsRoundInProgress) return;
        if (Scp914Controller.Singleton is { } refiner) Refinement.Tick(refiner, now);
        if (scanning)
        {
            foreach (var ragdoll in Ragdoll.List)
            {
                if (ragdoll.IsDestroyed || ragdoll.Role is not (RoleTypeId.Scp096 or RoleTypeId.Scp939) ||
                    !ragdoll.Base.CenterPoint) continue;
                var point = ragdoll.Base.CenterPoint.position;
                var role = ragdoll.Role;
                double createdAt = ragdoll.Base.Info.CreationTime;
                foreach (var agent in order) agent.InspectScpBody(role, point, createdAt);
            }
            foreach (var player in scene)
                if (player.RoleBase is Scp096Role shy && shy.StateController.RageState == Scp096RageState.Docile &&
                    shy.StateController.AbilityState != Scp096AbilityState.TryingNotToCry)
                    CryAt(player.Position, now);
                else if (player.Role == RoleTypeId.Scp173) HearStatue(player);
        }

        if (now >= nextTerritory)
        {
            nextTerritory = now + .5f;
            LightZoneRemaining = LightZoneSeconds();
            Map.RefreshLoot();
        }
        attackSlots = 4;
        if (stepCursor >= order.Count) stepCursor = 0;
        int moveIndex = stepCursor++;
        Agent? priority = null;
        for (int i = 0; i < order.Count; i++)
        {
            if (moveIndex >= order.Count) moveIndex = 0;
            var agent = order[moveIndex++];
            if (!agent.Player.IsAlive) continue;
            try
            {
                if (scanning) agent.RefreshScale(now);
                agent.Step(now);
                if (!usedRagePriority && priority == null && agent.NextDecision <= now &&
                    agent.Player.RoleBase is Scp096Role shy && shy.StateController.RageState == Scp096RageState.Enraged)
                    priority = agent;
            }
            catch (Exception error)
            {
                if (NpcObserver.Listening) NpcObserver.Emit(agent.Player, "npc.error", null, null, new { stage = "movement", exception = error.GetType().Name });
                if (DecisionErrors++ < 4) Logger.Warn($"NPC movement failed ({agent.Player.Role}): {error}");
                agent.SoftReset();
                agent.NextDecision = now + 2;
            }
        }
        int evaluated = 0;
        usedRagePriority = priority != null;
        int checkedAgents = 0;
        while (evaluated < budget && checkedAgents < order.Count && (evaluated == 0 || tickCost.Elapsed.TotalMilliseconds < WorkBudgetMs))
        {
            Agent agent;
            if (priority != null)
            {
                agent = priority;
                priority = null;
            }
            else
            {
                if (cursor >= order.Count) cursor = 0;
                checkedAgents++;
                agent = order[cursor++];
            }
            if (!agent.Player.IsAlive || agent.NextDecision > now) continue;
            evaluated++;
            try { agent.Think(now); agent.TraceDecision(now); }
            catch (Exception error)
            {
                if (NpcObserver.Listening) NpcObserver.Emit(agent.Player, "npc.error", null, null, new { stage = "decision", exception = error.GetType().Name });
                if (DecisionErrors++ < 4) Logger.Warn($"NPC decision failed ({agent.Player.Role}): {error}");
                agent.SoftReset();
                agent.NextDecision = now + 2;
            }
        }
        float elapsed = (float)tickCost.Elapsed.TotalMilliseconds;
        averageMs = Mathf.Lerp(averageMs, elapsed, .035f);
        peakMs = Mathf.Max(peakMs, elapsed);
    }

    private void Refresh()
    {
        scene.Clear();
        Computer = null;
        int scps = 0;
        bool shy = false;
        foreach (var player in Player.List)
            if (!player.IsDestroyed && !player.IsHost && !player.IsDummy &&
                (!player.IsNpc && player.IsReady || RoundParticipants.IsRegistered(player)))
            {
                scene.Add(player);
                if (player.Team == Team.SCPs && player.IsAlive)
                {
                    scps++;
                    shy |= player.Role == RoleTypeId.Scp096;
                }
                if (player.Role == RoleTypeId.Scp079 && player.IsAlive) Computer = player;
            }
        OnlyShyAlive = scps == 1 && shy;
        for (int i = order.Count - 1; i >= 0; i--)
            if (order[i].Player.IsDestroyed) Remove(order[i], false);
    }

    private void UpdatePopulation()
    {
        int wanted = Target;
        if (order.Count > wanted)
        {
            int remaining = Math.Max(wanted, order.Count - 4);
            while (order.Count > remaining) Remove(order[order.Count - 1]);
            return;
        }
        int newCount = Math.Min(wanted, order.Count + 4);
        while (order.Count < newCount)
        {
            try { SpawnActor(); }
            catch (Exception error)
            {
                nextPopulation += 4;
                Logger.Error($"NPC spawn failed: {error}");
                break;
            }
        }
    }

    private Player SpawnActor(Action<Player>? initialize = null)
    {
        int slot = 0;
        while (slot < order.Count && order[slot].UnitNumber == slot + 1) slot++;
        var player = ActorConnection.Create(slot + 1);
        try
        {
            initialize?.Invoke(player);
            var agent = new Agent(this, player, slot + 1, new System.Random(random.Next()));
            if (initialize != null) agent.NextDecision = 0;
            actors.Add(player.ReferenceHub, agent);
            order.Insert(slot, agent);
            return player;
        }
        catch
        {
            actors.Remove(player.ReferenceHub);
            ActorConnection.Remove(player);
            throw;
        }
    }

    Player IPracticeNpcProvider.Spawn(Action<Player> initialize)
    {
        if (stopping || !sceneReady || order.Count != 0)
            throw new InvalidOperationException("The NPC service must be ready with no other actors.");
        return SpawnActor(initialize);
    }

    void IPracticeNpcProvider.Remove(Player player)
    {
        if (Find(player.ReferenceHub) is { } actor) Remove(actor);
    }

    private void Remove(Agent agent, bool destroy = true)
    {
        if (Refinement.Find(agent) is { Done: false } member) Refinement.Finish(member, Time.realtimeSinceStartup, retry: false);
        agent.SoftReset();
        order.Remove(agent);
        actors.Remove(agent.Player.ReferenceHub);
        scene.Remove(agent.Player);
        ActorConnection.Remove(agent.Player, destroy);
    }

    internal void RecordMove() => RouteMoves++;
    internal void RecordQuickDoorReturn() => QuickDoorReturns++;
    internal void RecordCrossing() => RoomTransitions++;
    internal void RecordFight() => FightActions++;
    internal void RecordAbility() => AbilityCommands++;
    internal void RecordInteraction() => Interactions++;
    internal void RecordDoorOpened() { DoorsOpened++; RecordInteraction(); }

    internal bool CanCallLift(ElevatorChamber lift, float now) =>
        (!liftCalls.TryGetValue(lift, out float until) || now >= until) &&
        !order.Any(actor => actor.UsingLift(lift));

    internal bool OperatesPanel(Agent self, ElevatorChamber lift, Vector3 panel)
    {
        float distance = (self.Player.Position - panel).sqrMagnitude;
        foreach (var other in order)
        {
            if (other == self || !other.Player.IsAlive || !other.AboardForDeparture(lift)) continue;
            float otherDistance = (other.Player.Position - panel).sqrMagnitude;
            if (otherDistance < distance || otherDistance == distance && other.Player.PlayerId < self.Player.PlayerId) return false;
        }
        return true;
    }

    internal bool CanDepartLift(ElevatorChamber lift)
    {
        foreach (var actor in order)
            if (actor.Player.IsAlive && (actor.ExitingLift(lift) || actor.InLiftDoorway(lift))) return false;
        return true;
    }

    internal double LightZoneRemaining { get; private set; } = double.PositiveInfinity;
    internal bool LightZoneClosing => LightZoneRemaining <= 60;

    private static double LightZoneSeconds()
    {
        var controller = LightContainmentZoneDecontamination.DecontaminationController.Singleton;
        if (!controller || controller.DecontaminationOverride ==
            LightContainmentZoneDecontamination.DecontaminationController.DecontaminationStatus.Disabled) return double.PositiveInfinity;
        if (controller.IsDecontaminating || controller.DecontaminationOverride ==
            LightContainmentZoneDecontamination.DecontaminationController.DecontaminationStatus.Forced) return 0;
        if (controller.RoundStartTime <= 0 || controller.DecontaminationPhases == null) return double.PositiveInfinity;
        foreach (var phase in controller.DecontaminationPhases)
            if (phase.Function == LightContainmentZoneDecontamination.DecontaminationController.DecontaminationPhase.PhaseFunction.Final)
                return phase.TimeTrigger - LightContainmentZoneDecontamination.DecontaminationController.GetServerTime;
        return double.PositiveInfinity;
    }

    internal void HoldLift(ElevatorChamber lift, float now) => liftCalls[lift] = now + 5f;

    internal bool TryClaimWarhead(Agent actor, float now) => Claim(ref warheadActor, ref warheadLease, actor, now);

    private static bool Claim(ref Agent? current, ref float expires, Agent actor, float now)
    {
        if (current != actor && now < expires && current?.Player.IsAlive == true) return false;
        current = actor;
        expires = now + 3f;
        return true;
    }

    internal bool TryAttackSlot()
    {
        if (attackSlots == 0 || tickCost.Elapsed.TotalMilliseconds >= WorkBudgetMs) return false;
        attackSlots--;
        return true;
    }
    private void CryAt(Vector3 position, float now)
    {
        foreach (var agent in order)
            if (agent.Player.IsHuman && agent.Player.IsAlive)
                agent.HearCry(position, now);
    }

    private void Mimicked(Scp939MimickedEnvironmentEventArgs ev)
    {
        if (order.Count == 0 || !Round.IsRoundInProgress || ev.Player.RoleBase is not Scp939Role dog ||
            !dog.SubroutineModule.TryGetSubroutine<EnvironmentalMimicry>(out var mimic) ||
            mimic.Sequences is not { Length: > 0 } sequences ||
            sequences[ev.PlayedSequence % sequences.Length] is not { } sequence) return;
        var point = dog.SubroutineModule.TryGetSubroutine<MimicPointController>(out var origin) && origin.Active
            ? origin.MimicPointTransform.position : ev.Player.Position;
        if (sequence.name == "Impersonation 096") CryAt(point, Time.realtimeSinceStartup);
        else Hear(null, point, 18f, "mimic");
    }

    private void RageEnded(ReferenceHub scp, ReferenceHub target)
    {
        if (target != null && Find(target) is { } actor && actor.Player.IsHuman && actor.Player.Health > 0)
            actor.Cries.SurvivedRage();
    }

    private void WitnessDeath(ReferenceHub hub, DamageHandlerBase handler)
    {
        if (order.Count == 0 || !Round.IsRoundInProgress || Player.Get(hub) is not { } victim) return;
        if (victim.IsHuman && handler is AttackerDamageHandler damage && damage.Attacker.Hub != hub &&
            Player.Get(damage.Attacker.Hub) is { } attacker)
            ReportAssault(attacker, victim, damage, true);
        if (victim.Role is not (RoleTypeId.Scp096 or RoleTypeId.Scp939)) return;
        foreach (var agent in order)
        {
            var witness = agent.Player;
            if (witness.IsDestroyed || !witness.IsAlive || !witness.IsHuman) continue;
            try
            {
                if (agent.CanSeeTarget(victim)) agent.SawScpDeath(victim.Role, victim.Position, false);
            }
            catch (Exception error)
            {
                if (DecisionErrors++ < 4) Logger.Warn($"NPC death observation failed: {error}");
            }
        }
    }

    private void Death(PlayerDeathEventArgs ev)
    {
        foreach (var agent in order) agent.WitnessPreyDeath(ev.Player, ev.OldPosition);
        if (ev.Attacker is not { Role: RoleTypeId.Scp096 } attacker) return;
        var team = ev.OldRole.GetTeam();
        foreach (var agent in order)
            if (agent.Player != ev.Player && agent.Player.IsHuman && agent.Player.IsAlive && agent.Player.Team == team)
                agent.WitnessKill(ev.OldPosition, attacker);
    }

    private void ComputerPinged(LabApi.Events.Arguments.Scp079Events.Scp079PingedEventArgs ev)
    {
        bool human = Find(ev.Player.ReferenceHub) == null;
        foreach (var agent in order) agent.ReceivePing(ev, human);
    }

    private void HeardScpCount(CassieWaveAnnouncement announcement)
    {
        if (!Round.IsRoundInProgress || RoundParticipants.BlackoutActive) return;
        int count = CryMemory.AnnouncedCount(announcement.Payload.Content);
        if (count < 0) return;
        foreach (var actor in order)
            if (actor.Player.IsAlive && actor.Player.IsHuman) actor.Cries.HeardCount(count);
    }

    private void HeardTermination(CassieScpTerminationAnnouncement announcement)
    {
        if (!Round.IsRoundInProgress || RoundParticipants.BlackoutActive || RoundParticipants.Mode == "blackout") return;
        foreach (var victim in announcement.Victims)
        {
            if (victim.Role == RoleTypeId.Scp0492 || victim.Role.GetTeam() != Team.SCPs) continue;
            foreach (var actor in order)
                if (victim.Role is RoleTypeId.Scp096 or RoleTypeId.Scp939 || actor.Player.IsAlive && actor.Player.IsHuman)
                    actor.HeardTermination(victim.Role);
        }
    }

    private void HeardWave(WaveRespawnedEventArgs ev)
    {
        if (RoundParticipants.BlackoutActive || RoundParticipants.Mode != "plain" ||
            ev.Players.Count == 0 || ev.Wave.Faction != Faction.FoundationStaff) return;
        float now = Time.realtimeSinceStartup;
        foreach (var actor in order)
            if (actor.Player.IsAlive) actor.HeardReinforcements(now);
    }

    private void DroppedMedkit(PlayerDroppedItemEventArgs ev)
    {
        if (!RoundParticipants.HasPerks || ev.Pickup.Type != ItemType.Medkit) return;
        foreach (var actor in order)
            actor.SeeMedkit(ev.Player, ev.Pickup.Serial);
    }

    private void PickedUpItem(PlayerPickedUpItemEventArgs ev)
    {
        if (ev.Item.Type == ItemType.Medkit) Find(ev.Player.ReferenceHub)?.CollectMedkit(ev.Item.Serial);
        if (Refinement.HasMembers)
            Refinement.PickedUp(ev.Player, Find(ev.Player.ReferenceHub), ev.Item.Serial, Time.realtimeSinceStartup);
    }

    private void ClearFireHistory(Player player)
    {
        bulletHits.Remove(player);
        foreach (var actor in order)
        {
            actor.ForgetAttacker(player);
            actor.ForgetSubject(player);
        }
    }

    private void VoiceHeard(VoiceMessage message, ReferenceHub listener)
    {
        if (message.Channel is not (VoiceChatChannel.Proximity or VoiceChatChannel.Radio) ||
            listener == null || message.Speaker == null || !actors.TryGetValue(listener, out var agent) || !Round.IsRoundInProgress) return;
        agent.HeardVoice(message.Speaker, message.Channel, Time.realtimeSinceStartup);
    }

    private void HuntNoise(Player player, Vector3 position) => Find(player.ReferenceHub)?.HearAt(position, "hunt");
    private void SneezeHeard(Player source, float radius) => Hear(source, source.Position, radius, cue: "sneeze");

    private void DoctorHit(Scp049AttackedEventArgs ev)
    {
        if (!ev.InstantKill && ev.Target.GetEffect<CardiacArrest>()?.IsEnabled == true)
            Find(ev.Target.ReferenceHub)?.UnderFire(ev.Player, 0, direct: true);
    }

    private static bool DirectImpact(StandardDamageHandler damage, Player victim) => damage switch
    {
        Scp049DamageHandler plague => plague.DamageSubType != Scp049DamageHandler.AttackType.CardiacArrest,
        Scp096DamageHandler => true,
        ScpDamageHandler => victim.GetEffect<Corroding>()?.IsEnabled != true,
        FirearmDamageHandler or DisruptorDamageHandler or MicroHidDamageHandler or JailbirdDamageHandler or
            InventorySystem.Items.Scp1509.Scp1509DamageHandler or Scp939DamageHandler or
            PlayerRoles.PlayableScps.Scp3114.Scp3114DamageHandler or PlayerRoles.PlayableScps.Scp1507.Scp1507DamageHandler => true,
        _ => false
    };

    private void ReportAssault(Player attacker, Player victim, AttackerDamageHandler damage, bool lethal)
    {
        if (RoundParticipants.Mode is not ("plain" or "blackout") || !attacker.IsHuman || !victim.IsHuman ||
            damage.Attacker.LifeIdentifier != attacker.LifeId || !DirectImpact(damage, victim)) return;
        float now = Time.realtimeSinceStartup;
        bool ranged = damage is FirearmDamageHandler or DisruptorDamageHandler or MicroHidDamageHandler;
        bool firearm = damage is FirearmDamageHandler;
        foreach (var observer in order)
        {
            try
            {
                observer.WitnessAssault(attacker, victim, now, lethal, ranged, firearm);
            }
            catch (Exception error)
            {
                if (DecisionErrors++ < 4) Logger.Warn($"NPC assault observation failed: {error}");
            }
        }
    }

    private void Hurt(ReferenceHub hub, DamageHandlerBase handler)
    {
        if (handler is not AttackerDamageHandler damage || damage.Attacker.Hub == hub) return;
        try
        {
            if (Player.Get(damage.Attacker.Hub) is not { } shooter || Player.Get(hub) is not { } player) return;
            if (player.Health > 0 && damage.TotalDamageDealt > 0)
                ReportAssault(shooter, player, damage, false);
            var victim = Find(hub);
            victim?.UnderFire(shooter, damage.TotalDamageDealt > 0 ? damage.TotalDamageDealt : damage.Damage,
                DirectImpact(damage, player));
            if (damage is not FirearmDamageHandler) return;
            var actor = Find(shooter.ReferenceHub);
            if (actor?.ReturningFire == true) return;
            actor?.HitFriendly(player);
            if (victim == null) return;
            if (!bulletHits.TryGetValue(shooter, out var hits))
                hits.Victims = new HashSet<Agent>();
            if (hits.Frame != Time.frameCount) hits.Victims.Clear();
            if (hits.Victims.Add(victim)) victim.ShotByAlly(shooter);
            bulletHits[shooter] = (Time.frameCount, hits.Victims);
        }
        catch (Exception error)
        {
            if (DecisionErrors++ < 4) Logger.Warn($"NPC damage reaction failed: {error}");
        }
    }

    public void Dispose()
    {
        stopping = true;
        if (VulpesPractice.Npcs == this) VulpesPractice.Npcs = null;
        StaticUnityMethods.OnFixedUpdate -= Tick;
        ServerEvents.MapGenerated -= MapGenerated;
        ServerEvents.WaitingForPlayers -= Waiting;
        ServerEvents.RoundRestarted -= Restarted;
        ServerEvents.WaveRespawned -= HeardWave;
        CassieWaveAnnouncement.OnAnnouncementFinishedPlaying -= HeardScpCount;
        CassieScpTerminationAnnouncement.OnAnnouncementFinishedPlaying -= HeardTermination;
        PlayerEvents.ChangedRole -= RoleChanged;
        PlayerEvents.ChangedItem -= ItemChanged;
        PlayerEvents.Left -= Left;
        PlayerStats.OnAnyPlayerDamaged -= Hurt;
        PlayerStats.OnAnyPlayerDied -= WitnessDeath;
        Scp049Events.Attacked -= DoctorHit;
        PlayerEvents.Death -= Death;
        PlayerEvents.PickedUpItem -= PickedUpItem;
        PlayerEvents.DroppedItem -= DroppedMedkit;
        Scp914Upgrader.OnUpgraded -= Refinement.Upgraded;
        Scp096TargetsTracker.OnTargetRemoved -= RageEnded;
        Scp939Events.MimickedEnvironment -= Mimicked;
        PlayerEvents.ShotWeapon -= WeaponHeard;
        VoiceTransceiver.OnVoiceMessageReceiving -= VoiceHeard;
        RoundParticipants.HeardInHunt -= HuntNoise;
        RoundParticipants.Sneezed -= SneezeHeard;
        DoorEvents.OnDoorAction -= DoorHeard;
        AnimatedCharacterModel.OnFootstepPlayed -= FootstepHeard;
        StopHearing();
        Scp079Events.Pinged -= ComputerPinged;
        while (order.Count != 0) Remove(order[order.Count - 1]);
        Refinement.Reset();
        Map.Dispose();
        Motors.Clear();
    }
}
