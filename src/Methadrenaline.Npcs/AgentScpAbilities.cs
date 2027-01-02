using System;
using System.Linq;
using HarmonyLib;
using Interactables.Interobjects;
using BreakableDoor = Interactables.Interobjects.BreakableDoor;
using ElevatorDoor = Interactables.Interobjects.ElevatorDoor;
using Interactables.Interobjects.DoorUtils;
using InventorySystem.Items.MicroHID.Modules;
using Micro = InventorySystem.Items.MicroHID.MicroHIDItem;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using Mirror;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps;
using PlayerRoles.PlayableScps.Scp049;
using PlayerRoles.PlayableScps.Scp049.Zombies;
using PlayerRoles.PlayableScps.Scp096;
using PlayerRoles.PlayableScps.Scp106;
using PlayerRoles.PlayableScps.Scp1507;
using PlayerRoles.PlayableScps.Scp173;
using PlayerRoles.PlayableScps.Scp3114;
using PlayerRoles.PlayableScps.Scp939;
using PlayerRoles.PlayableScps.Scp939.Mimicry;
using PlayerRoles.Ragdolls;
using PlayerRoles.Subroutines;
using RelativePositioning;
using UnityEngine;
using Utils.Networking;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private float dogAmbushUntil, dogRetryAt, nextOldManGround, lostGroundAt;
    private Vector3? lastSafeGround;
    internal Vector3 LungeHeading { get; private set; }
    private static readonly Action<NetworkWriter> EmptyCommand = _ => { };
    private float nextAbility;
    private float finishCloud;
    private float finishDance;
    private float revealAt;
    private bool focusRequested;
    private Ragdoll? rejectedBody;
    private float rejectedBodyUntil;

    private void UseAbility(SubroutineBase ability, Action<NetworkWriter>? payload = null)
    {
        Command(ability.ServerProcessCmd, payload ?? EmptyCommand);
        Service.RecordAbility();
        Journal?.Emit("npc.ability", new { ability = ability.GetType().Name }, Goal, visibleEnemy);
    }

    private FacilityMap.Passage? rageExit;
    private FacilityMap.Area? rageGoal;
    private Player? rageMark;
    private float nextRageRoute;
    private BeamResponse beamResponse;
    private Player? beamUser;
    private Vector3 lastBeamOrigin;
    private Vector3? beamCover;

    private void ResetBeamResponse()
    {
        beamResponse = default;
        beamUser = null;
        beamCover = null;
    }

    private static bool ActiveBeam(Player user) => user.CurrentItem?.Base is Micro micro &&
        micro.CycleController.Phase is MicroHidPhase.WindingUp or MicroHidPhase.WoundUpSustain or MicroHidPhase.Firing;

    private bool AvoidBeam(Scp096Role shy, Player? target, float now)
    {
        var source = beamUser;
        bool seen;
        if (source == null || source.IsDestroyed || !source.IsAlive)
        {
            if (source != null) ResetBeamResponse();
            source = visibleEnemy != null && ActiveBeam(visibleEnemy) ? visibleEnemy : target;
            if (source == null || !ActiveBeam(source) || (source.Position - Player.Position).sqrMagnitude > 18f * 18f ||
                !CanSeeTarget(source))
                return false;
            seen = true;
            beamUser = source;
            beamResponse.Notice(now, profile.Reaction, profile.Range(0, 1), profile.Intelligence, profile.SelfPreservation, profile.Boldness);
        }
        else seen = CanSeeTarget(source);
        if (seen) lastBeamOrigin = source.Position;
        var position = Player.Position;
        var delta = position - lastBeamOrigin;
        bool heard = (source.Position - position).sqrMagnitude < 24f * 24f && Mathf.Abs(source.Position.y - position.y) < 5f;
        bool sensed = seen || heard;
        bool enraged = shy.StateController.RageState == Scp096RageState.Enraged;
        float? remaining = enraged && shy.SubroutineModule.TryGetSubroutine<Scp096RageManager>(out var rage)
            ? rage.EnragedTimeLeft : null;
        bool retreating = beamResponse.Withdrawing;
        if (!beamResponse.Update(now, sensed && ActiveBeam(source), sensed, delta.magnitude, remaining))
        {
            if (retreating)
            {
                beamCover = null;
                nextRageRoute = 0;
                wanderAt = 0;
                RefreshRoute();
                Journal?.Emit("npc.beam_return", new { remaining, seen }, lastBeamOrigin);
            }
            if (!beamResponse.Active) ResetBeamResponse();
            return false;
        }
        if (!retreating)
        {
            Journal?.Emit("npc.beam_evade", new { remaining, seen, phase = shy.StateController.RageState.ToString() }, lastBeamOrigin);
            wanderAt = 0;
            RefreshRoute();
            if (seen && TryCover(source, out var cover) && CanWalkDirect(position, cover, false, null))
                beamCover = cover;
        }
        if (beamCover is { } spot)
        {
            if (ClearLine(lastBeamOrigin + Vector3.up * .5f, spot + Vector3.up * .5f) || RecentlyFailed(spot, now))
                beamCover = null;
            else
            {
                Set(Intent.Retreat, (position - spot).sqrMagnitude > .45f ? spot : null, true, aim: lastBeamOrigin);
                return true;
            }
        }
        if (delta.sqrMagnitude > 16f * 16f || delta.sqrMagnitude > 5f * 5f &&
            !ClearLine(Player.Camera.position, lastBeamOrigin + Vector3.up * .5f))
        {
            Set(Intent.Ambush, null, aim: lastBeamOrigin);
            return true;
        }
        Flee(lastBeamOrigin, now);
        if (enraged && Goal is { } exit && delta.sqrMagnitude < 10f * 10f && now >= nextAbility &&
            shy.SubroutineModule.TryGetSubroutine<Scp096ChargeAbility>(out var charge) && charge.CanCharge)
        {
            var heading = Flat(Player.Camera.forward).normalized;
            if (Vector3.Dot(heading, Flat(exit - position).normalized) > .95f && Vector3.Dot(heading, Flat(delta).normalized) > .3f &&
                ClearRushLane(shy.FpcModule, position + heading * 6f, now))
            {
                UseAbility(charge);
                nextAbility = now + 1.2f;
            }
        }
        return true;
    }

    private Player? RageTarget(Scp096Role shy)
    {
        if (!shy.SubroutineModule.TryGetSubroutine<Scp096TargetsTracker>(out var tracker)) return null;
        Player? best = null;
        float distance = float.PositiveInfinity;
        foreach (var target in Service.Scene)
        {
            if (!Enemies(Player, target) || !tracker.HasTarget(target.ReferenceHub)) continue;
            float square = RagePursuit.MarkCost((target.Position - Player.Position).sqrMagnitude,
                target == visibleEnemy, target == rageMark);
            if (target == beamUser && beamResponse.Withdrawing) return target;
            if (square < distance) (best, distance) = (target, square);
        }
        return best;
    }

    private ShyAmbush silentWatch;
    private Vector3? silentSpot;
    private Vector3 silentFacing;
    private DoorVariant? silentDoor;
    private float approachSilentUntil, nextSilentProbe;

    private void LeaveSilentWatch(float now, bool contact = false, bool expired = false)
    {
        if (Player.RoleBase is Scp096Role shy && shy.StateController.AbilityState == Scp096AbilityState.TryingNotToCry &&
            shy.SubroutineModule.TryGetSubroutine<Scp096TryNotToCryAbility>(out var silence))
            UseAbility(silence);
        if (silentWatch.Holding) Journal?.Emit("npc.ambush_end", new { contact, expired }, silentSpot);
        silentWatch.Leave(now, contact, expired);
        silentSpot = null;
        silentDoor = null;
        wanderAt = 0;
        RefreshRoute();
    }

    private bool FindSilentSpot(Scp096Role shy, float now, bool heard)
    {
        if (area == null || now < nextSilentProbe || !silentWatch.Ready(now) || RoomsCrossed == 0 ||
            !shy.FpcModule.IsGrounded || SightRange() <= 0f || openThreshold != null || spacing.sqrMagnitude > .1f)
            return false;
        nextSilentProbe = now + .32f;
        var eye = Player.Camera;
        var direction = Flat(eye.forward).normalized;
        var cue = heard ? Flat(memory - eye.position).normalized : direction;
        float score = .35f;
        foreach (var edge in area.Exits)
        {
            if (edge.Lift != null || edge.Door == null) continue;
            var delta = Flat(edge.Entrance - eye.position);
            if (delta.sqrMagnitude is < .09f or > 12.96f) continue;
            var heading = delta.normalized;
            float alignment = Vector3.Dot(heading, eye.forward);
            if (alignment < .45f) continue;
            float value = alignment + Vector3.Dot(heading, cue);
            if (value <= score || !SeesDoorway(edge.Door, edge.Entrance) || edge.Door.TargetState ||
                DoorIsBroken(edge.Door)) continue;
            score = value;
            direction = heading;
        }
        bool recovering = Player.HumeShield < Player.MaxHumeShield * .72f;
        if (!Physics.Raycast(eye.position, direction, out var hit, 3.6f, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) ||
            Mathf.Abs(hit.normal.y) > .08f || Vector3.Dot(direction, hit.normal) > -.68f) return false;
        var door = hit.collider.GetComponentInParent<DoorVariant>();
        if (door != null && (door is Interactables.Interobjects.ElevatorDoor || door.TargetState ||
            DoorIsBroken(door) || IsAirlockDoor(door))) return false;
        heard &= Vector3.Dot(cue, direction) > 0;
        bool busy = now < waveUntil || visited.ContainsKey(area);
        if (door == null && !recovering && !heard && !busy) return false;
        var normal = Flat(hit.normal).normalized;
        var spot = hit.point + normal * (shy.FpcModule.CharController.radius + .05f);
        spot.y = Player.Position.y;
        if (RecentlyFailed(spot, now) || Service.Map.At(spot) != area ||
            (spot - Player.Position).sqrMagnitude > .0225f && !CanWalkDirect(Player.Position, spot, false, null) ||
            !silentWatch.Choose(now, heard, recovering, busy, profile.Intelligence,
                profile.SelfPreservation, profile.Boldness, profile.Range(0, 1))) return false;
        silentSpot = spot;
        silentFacing = -normal;
        silentDoor = door;
        approachSilentUntil = now + 3.6f;
        RefreshRoute();
        return true;
    }

    private bool TryShyAmbush(Scp096Role shy, float now, bool targeted)
    {
        bool opened = silentDoor != null && (silentDoor.TargetState || DoorIsBroken(silentDoor));
        if (targeted || opened || visibleEnemy != null || InvestigatingActivity(now) || shy.StateController.RageState != Scp096RageState.Docile ||
            evacuating || ridingLift || crossing || approachLocked || WarheadWarning || now < threatenUntil)
        {
            if (silentSpot.HasValue) LeaveSilentWatch(now, targeted || opened || visibleEnemy != null);
            return false;
        }
        bool heard = now < forgetAt && (memory - Player.Position).sqrMagnitude < 21f * 21f;
        if (!silentSpot.HasValue && !FindSilentSpot(shy, now, heard)) return false;
        heard &= Vector3.Dot(Flat(memory - Player.Position), silentFacing) > 0;
        var aim = Player.Camera.position + silentFacing * .2f;
        if (silentWatch.Holding)
        {
            bool active = shy.StateController.AbilityState == Scp096AbilityState.TryingNotToCry;
            if (!active || !silentWatch.Wait(now, heard ? forgetAt : 0f, profile.SelfPreservation))
            {
                LeaveSilentWatch(now, expired: active);
                return false;
            }
            Set(Intent.Ambush, null, quiet: true, aim: aim);
            return true;
        }
        if (now >= approachSilentUntil ||
            !shy.SubroutineModule.TryGetSubroutine<Scp096TryNotToCryAbility>(out var silence))
        {
            LeaveSilentWatch(now);
            return false;
        }
        var spot = silentSpot.GetValueOrDefault();
        if (Flat(spot - Player.Position).sqrMagnitude > .0225f)
        {
            if (!CanWalkDirect(Player.Position, spot, false, null))
            {
                LeaveSilentWatch(now);
                return false;
            }
            Set(Intent.Ambush, spot, quiet: true, aim: aim);
            return true;
        }
        Set(Intent.Ambush, null, quiet: true, aim: aim);
        if (walking || !shy.FpcModule.IsGrounded || Vector3.Dot(Player.Camera.forward, silentFacing) < .997f) return true;
        var position = new RelativePosition(shy.FpcModule.Position);
        var rotation = WaypointBase.GetRelativeRotation(position.WaypointId, Player.Camera.rotation);
        UseAbility(silence, writer =>
        {
            writer.WriteRelativePosition(position);
            writer.WriteQuaternion(rotation);
        });
        if (shy.StateController.AbilityState != Scp096AbilityState.TryingNotToCry)
        {
            LeaveSilentWatch(now);
            return false;
        }
        float patience = (profile.SelfPreservation + profile.Intelligence + 1f - profile.Boldness) / 3f;
        bool expectContact = heard || now < waveUntil;
        float duration = silentWatch.Hold(now, heard ? forgetAt : 0f, patience, profile.Range(0, 1), expectContact);
        Journal?.Emit("npc.ambush_start", new { door = silentDoor != null, heard, duration }, spot);
        return true;
    }

    private bool PlanShy(Scp096Role shy, float now)
    {
        var target = RageTarget(shy);
        if (target != rageMark)
        {
            rageMark = target;
            nextRageRoute = rescanRoute = 0;
            rageExit = null;
        }
        if (TryShyAmbush(shy, now, target != null || beamResponse.Active)) return true;
        if (shy.StateController.RageState == Scp096RageState.Docile && target != null &&
            now >= nextAbility && shy.SubroutineModule.TryGetSubroutine<Scp096RageCycleAbility>(out var cycle))
        {
            UseAbility(cycle);
            nextAbility = now + .45f;
        }
        if (AvoidBeam(shy, target, now)) return true;
        if (shy.StateController.RageState == Scp096RageState.Enraged && target != null)
        {
            memory = target.Position;
            stepMemory = false;
            forgetAt = now + 2.2f;
            if (CanSeeTarget(target))
            {
                if (rageExit != null) rescanRoute = 0;
                nextRageRoute = 0;
                rageExit = null;
                observationStart = now;
                visibleEnemy = target;
                Journal?.Contact(target, target.Position, now, "rage");
                if (BreakStalemate(target, now)) return true;
                Set(Intent.Fight, target.Position, true, aim: AimPoint(target));
                return true;
            }
            var destination = Service.Map.At(memory);
            if (destination != rageGoal || now >= nextRageRoute || rageExit != null && rageExit.From != area)
            {
                if (destination != rageGoal) rescanRoute = 0;
                nextRageRoute = now + .25f + profile.Reaction * .4f;
                rageGoal = destination;
                rageExit = null;
                if (area != null && rageGoal != null && rageGoal != area)
                {
                    if (KnowsRoom(rageGoal)) rageExit = Service.Map.Route(area, rageGoal, RoutingCost);
                    if (rageExit == null)
                    {
                        float best = float.PositiveInfinity;
                        foreach (var exit in area.Exits)
                        {
                            if (!KnowsEntrance(exit)) continue;
                            float cost = Passable(exit) + Vector3.Distance(exit.Entrance, memory);
                            if (IsRecentReverse(exit, now)) cost += 24f;
                            if (KnowsPassage(exit) && visited.TryGetValue(exit.To, out float last) && now - last < 12f) cost += 12f;
                            if (cost < best) { best = cost; rageExit = exit; }
                        }
                    }
                }
            }
            if (rageExit != null) return FollowPassage(rageExit, now, Intent.Search, true);
            Set(Intent.Search, memory, true);
            return true;
        }
        if (shy.StateController.RageState != Scp096RageState.Docile &&
            shy.StateController.RageState != Scp096RageState.Enraged)
        {
            Set(Intent.Ambush, null, quiet: true, aim: target != null && CanSeeTarget(target) ? target.Position : null);
            return true;
        }
        return false;
    }

    private void PrepareTransitAttack(float now)
    {
        if (Player.RoleBase is Scp939Role dog)
        {
            if (focusRequested && dog.SubroutineModule.TryGetSubroutine<Scp939FocusKeySync>(out var focus))
            {
                UseAbility(focus, writer => writer.WriteBool(false));
                focusRequested = false;
            }
            if (finishCloud > 0 && dog.SubroutineModule.TryGetSubroutine<Scp939AmnesticCloudAbility>(out var cloud))
            {
                UseAbility(cloud, writer => writer.WriteBool(false));
                finishCloud = 0;
            }
            return;
        }
        if (now < nextAbility || now < observationStart || visibleEnemy is not { } target ||
            (target.Position - Player.Position).sqrMagnitude > 16f) return;
        switch (Player.RoleBase)
        {
            case Scp173Role statue when statue.SubroutineModule.TryGetSubroutine<Scp173BreakneckSpeedsAbility>(out var speed) && speed.IsActive:
                UseAbility(speed);
                break;
            case Scp106Role man when man.SubroutineModule.TryGetSubroutine<Scp106StalkAbility>(out var stalk) && stalk.StalkActive:
                UseAbility(stalk);
                break;
            case Scp3114Role skeleton when skeleton.Disguised && skeleton.SubroutineModule.TryGetSubroutine<Scp3114Reveal>(out var reveal):
                UseAbility(reveal);
                break;
            default:
                return;
        }
        nextAbility = now + .45f;
    }

    private bool ScpActionInProgress => Player.RoleBase switch
    {
        Scp049Role doctor => doctor.SubroutineModule.TryGetSubroutine<Scp049ResurrectAbility>(out var revive) && revive.IsInProgress,
        ZombieRole zombie => zombie.SubroutineModule.TryGetSubroutine<ZombieConsumeAbility>(out var consume) && consume.IsInProgress,
        Scp3114Role skeleton => skeleton.SubroutineModule.TryGetSubroutine<Scp3114Disguise>(out var disguise) && disguise.IsInProgress ||
                                skeleton.SubroutineModule.TryGetSubroutine<Scp3114Strangle>(out var grip) && grip.SyncTarget.HasValue,
        _ => false
    };

    private bool PlanScpAbility(float now)
    {
        if (RoundParticipants.IsCarrier(Player)) return false;
        if (Player.RoleBase is Scp096Role shy) return PlanShy(shy, now);
        if (ScpActionInProgress)
        {
            Set(Intent.Support, null, quiet: true);
            return true;
        }
        if (now < nextAbility) return false;
        var enemy = now >= observationStart ? visibleEnemy : null;
        float range = enemy == null ? float.PositiveInfinity : Vector3.Distance(enemy.Position, Player.Position);

        switch (Player.RoleBase)
        {
            case Scp049Role doctor:
                if (enemy != null && range > 3 && range < 23)
                {
                    if (doctor.SubroutineModule.TryGetSubroutine<Scp049SenseAbility>(out var sense) && sense.Cooldown.IsReady)
                        UseAbility(sense, writer => writer.WriteReferenceHub(enemy.ReferenceHub));
                    if (doctor.SubroutineModule.TryGetSubroutine<Scp049CallAbility>(out var call) && call.Cooldown.IsReady &&
                        Service.Scene.Any(p => p.Role == RoleTypeId.Scp0492 && (p.Position - Player.Position).sqrMagnitude < 625f && CanSeeTarget(p)))
                        UseAbility(call);
                    nextAbility = now + 1.15f;
                }
                if (!TrackingPrey(now) && (enemy == null || range > 9)) return TryResurrect(now);
                break;
            case ZombieRole zombie when enemy == null && !TrackingPrey(now):
                if (Player.Health < Player.MaxHealth * .92f &&
                    zombie.SubroutineModule.TryGetSubroutine<ZombieConsumeAbility>(out var consume) &&
                    WorkOnBody(consume, now)) return true;
                foreach (var teammate in Service.Scene)
                {
                    if (teammate.RoleBase is not Scp049Role caller ||
                        !caller.SubroutineModule.TryGetSubroutine<Scp049CallAbility>(out var signal) ||
                        !signal.IsMarkerShown || (teammate.Position - Player.Position).sqrMagnitude > 1600f) continue;
                    var rally = teammate.Position;
                    if (area == null || RecentlyFailed(rally, now)) continue;
                    var destination = Service.Map.At(rally);
                    if (destination == area || CanSeeTarget(teammate))
                    {
                        Set(Intent.Support, rally, true);
                        return true;
                    }
                    if (destination != null && KnowsRoom(destination) &&
                        Service.Map.Route(area, destination, RememberedCost) is { } path)
                        return FollowPassage(path, now, Intent.Support, true);
                }
                break;
            case Scp106Role oldMan:
                return PlanOldMan(oldMan, enemy, range, now);
            case Scp173Role statue:
                if (statue.SubroutineModule.TryGetSubroutine<Scp173BreakneckSpeedsAbility>(out var speed) &&
                    (speed.IsActive ? range < 6 : range > 12 && range < 23 && speed.Cooldown.IsReady))
                {
                    UseAbility(speed);
                    nextAbility = now + .85f;
                }
                else if (range < 9 && statue.SubroutineModule.TryGetSubroutine<Scp173TantrumAbility>(out var tantrum) &&
                         tantrum.Cooldown.IsReady)
                {
                    UseAbility(tantrum);
                    nextAbility = now + .8f;
                }
                break;
            case Scp939Role dog:
                return PlanDog(dog, enemy, range, now);
            case Scp3114Role skeleton:
                if (!skeleton.Disguised || now - revealAt > 2f) revealAt = 0;
                if (skeleton.Disguised && revealAt == 0 && enemy != null &&
                    (range < 2.4f + profile.Boldness * 1.6f || now < threatenUntil) && CanSeeTarget(enemy))
                    revealAt = now + .65f;
                if (revealAt > 0 && now >= revealAt && skeleton.SubroutineModule.TryGetSubroutine<Scp3114Reveal>(out var reveal))
                {
                    UseAbility(reveal);
                    revealAt = 0;
                    nextAbility = now + .15f;
                    return false;
                }
                if (skeleton.SubroutineModule.TryGetSubroutine<Scp3114Dance>(out var dance) && dance.IsDancing)
                {
                    if (enemy != null || now >= finishDance) UseAbility(dance, writer => writer.WriteBool(false));
                    else { Set(Intent.Ambush, null); return true; }
                }
                if (enemy == null && TrackingPrey(now)) return false;
                if (enemy == null && skeleton.SkeletonIdle &&
                    skeleton.SubroutineModule.TryGetSubroutine<Scp3114Disguise>(out var disguise) &&
                    disguise.Cooldown.IsReady && WorkOnBody(disguise, now)) return true;
                if (enemy == null && skeleton.SkeletonIdle && forgetAt > now &&
                    skeleton.SubroutineModule.TryGetSubroutine<Scp3114Dance>(out dance) && random.NextDouble() < .08)
                {
                    UseAbility(dance, writer => writer.WriteBool(true));
                    finishDance = now + 1.65f;
                    Set(Intent.Ambush, null);
                    return true;
                }
                break;
            case Scp1507Role bird when range > 6f && range < 24f &&
                                      bird.SubroutineModule.TryGetSubroutine<Scp1507VocalizeAbility>(out var call):
                UseAbility(call);
                nextAbility = now + 6f;
                break;
        }
        return false;
    }

    private bool GuardOldManPosition(FacilityMap.Area? room, float now)
    {
        if (Player.RoleBase is not Scp106Role man || ridingLift || passage?.Lift != null || now < nextOldManGround) return false;
        nextOldManGround = now + .45f;
        if (man.Sinkhole.IsDuringAnimation) { lostGroundAt = 0; return false; }
        bool hasFloor = FacilityMap.Floor(Player.Position, out _, 5f);
        if (room != null && room.Room.Name != MapGeneration.RoomName.Pocket && hasFloor)
        {
            if (man.FpcModule.IsGrounded && man.Sinkhole.SubmergeProgress <= 0) lastSafeGround = Player.Position;
            lostGroundAt = 0;
            return false;
        }
        if (room != null && room.Room.Name == MapGeneration.RoomName.Pocket && hasFloor) return false;
        if (lostGroundAt == 0) { lostGroundAt = now; return false; }
        if (now - lostGroundAt < 3f) return false;
        Vector3 safe;
        if (lastSafeGround is { } ground && Service.Map.At(ground) != null && FacilityMap.Floor(ground, out _)) safe = ground;
        else if (!man.SpawnpointHandler.TryGetSpawnpoint(out safe, out _)) return false;
        man.FpcModule.ServerOverridePosition(safe);
        ResetRoute();
        travel = departure = null;
        walking = false;
        Goal = null;
        lostGroundAt = 0;
        return true;
    }

    private bool PlanOldMan(Scp106Role oldMan, Player? enemy, float range, float now)
    {
        if (oldMan.SubroutineModule.TryGetSubroutine<Scp106StalkAbility>(out var stalk) &&
            (stalk.StalkActive ? range < 5f || enemy == null : range is > 8f and < 17f && manCanTravel()))
        {
            UseAbility(stalk);
            nextAbility = now + 1.4f;
            return false;
        }
        if (enemy == null && now < forgetAt && Flat(memory - Player.Position).sqrMagnitude is > 144f and < 1225f &&
            Service.Map.At(memory) is { } known && known.Room.Zone == area?.Room.Zone && known != area &&
            visited.ContainsKey(known) && FacilityMap.StandingFloor(memory, out var floor) &&
            Service.Map.At(floor + Vector3.up) == known && manCanTravel() &&
            oldMan.SubroutineModule.TryGetSubroutine<Scp106HuntersAtlasAbility>(out var atlas))
        {
            UseAbility(atlas, writer =>
            {
                writer.WriteRelativePosition(new RelativePosition(floor + Vector3.up));
                writer.WriteShort(0);
                writer.WriteShort(0);
            });
            nextAbility = now + 5.5f;
        }
        return false;

        bool manCanTravel() => oldMan.FpcModule.IsGrounded && !oldMan.Sinkhole.IsDuringAnimation &&
            oldMan.Sinkhole.SubmergeProgress <= 0 && !ridingLift && passage?.Lift == null;
    }

    private bool ClearRushLane(FirstPersonMovementModule module, Vector3 target, float now)
    {
        if (!module.IsGrounded || PursuitJumpActive || liningUpExit || FollowingWindowRoute(now) || AcrossArmoryWall(target, now))
            return false;
        var start = Player.Position;
        var delta = Flat(target - start);
        float distance = delta.magnitude;
        if (distance < .1f) return false;
        var body = module.CharController.bounds;
        float radius = Mathf.Min(.3f, body.extents.x);
        var low = body.center;
        low.y = body.min.y + .35f + radius;
        if (radius <= 0f || Physics.SphereCast(low, radius, delta / distance, out _, distance,
            FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore)) return false;
        int parts = Mathf.CeilToInt(distance / 4f);
        for (int i = 0; i < parts; i++)
            if (!CanWalkDirect(Vector3.Lerp(start, target, (float)i / parts), target, false, null)) return false;
        return true;
    }

    private bool PlanDog(Scp939Role dog, Player? enemy, float range, float now)
    {
        if (!dog.SubroutineModule.TryGetSubroutine<Scp939FocusKeySync>(out var focus) ||
            !dog.SubroutineModule.TryGetSubroutine<Scp939LungeAbility>(out var lunge)) return false;
        if (lunge.State == Scp939LungeState.Triggered)
        {
            Set(Intent.Fight, null, aim: Player.Camera.position + Player.Camera.forward);
            return true;
        }
        bool ambush = now >= dogRetryAt && enemy != null && range is > 2.4f and < 6f &&
            lunge.State == Scp939LungeState.None && !ridingLift && ClearRushLane(dog.FpcModule, enemy.Position, now);
        if (ambush && !focusRequested) dogAmbushUntil = now + 2.4f;
        if (ambush && now > dogAmbushUntil) { ambush = false; dogRetryAt = now + 3.5f; }
        if (ambush != focusRequested)
        {
            focusRequested = ambush;
            UseAbility(focus, writer => writer.WriteBool(ambush));
        }
        if (dog.SubroutineModule.TryGetSubroutine<Scp939AmnesticCloudAbility>(out var cloud))
        {
            if (finishCloud > 0)
            {
                if (now >= finishCloud || range < 4f)
                {
                    UseAbility(cloud, writer => writer.WriteBool(false));
                    finishCloud = 0;
                }
                else
                {
                    Set(Intent.Ambush, null, quiet: true);
                    return true;
                }
            }
            else if (!ambush && range > 8f && range < 14f && now < threatenUntil && cloud.Cooldown.IsReady)
            {
                UseAbility(cloud, writer => writer.WriteBool(true));
                finishCloud = now + 2.7f;
                Set(Intent.Ambush, null, quiet: true);
                return true;
            }
        }
        if (enemy == null && forgetAt > now && (memory - Player.Position).sqrMagnitude is > 25f and < 240f &&
            dog.SubroutineModule.TryGetSubroutine<EnvironmentalMimicry>(out var mimic) && mimic.Cooldown.IsReady &&
            mimic.Sequences is { Length: > 0 } sequences)
        {
            UseAbility(mimic, writer => writer.WriteByte((byte)random.Next(Math.Min(sequences.Length, 256))));
            nextAbility = now + 1.1f;
        }
        if (!ambush) return false;
        Set(Intent.Fight, null, quiet: true, aim: AimPoint(enemy!));
        if (lunge.IsReady && Aligned(enemy!, .975f) && Motor?.JumpController is { } jump)
        {
            LungeHeading = Quaternion.Euler(0, Yaw, 0) * Vector3.forward;
            jump.WantsToJump = true;
            dogRetryAt = now + 3.5f;
        }
        return true;
    }

    internal void LungeContact(Scp939LungeAbility ability, FpcStandardRoleBase target)
    {
        if (ability.State != Scp939LungeState.Triggered || !target.TryGetOwner(out var hub)) return;
        UseAbility(ability, writer =>
        {
            writer.WriteRelativePosition(new RelativePosition(Player.Position));
            writer.WriteReferenceHub(hub);
            writer.WriteRelativePosition(new RelativePosition(target.FpcModule.Position));
        });
    }

    private bool Aligned(Player enemy, float dot) =>
        Vector3.Dot((AimPoint(enemy) - Player.Camera.position).normalized, Player.Camera.forward) >= dot;

    private bool ObservedStatue => Player.RoleBase is Scp173Role statue &&
        statue.SubroutineModule.TryGetSubroutine<Scp173ObserversTracker>(out var tracker) && tracker.IsObserved;

    private static readonly int StatueSnapMask = LayerMask.GetMask("Default", "Hitbox", "Glass", "Door");
    private float blinkContact = float.NaN, blinkOffset;

    private float StatueLapseChance(float range) =>
        StatueAim.LapseChance(profile.AimError, profile.Intelligence, profile.Reaction, range);

    private Vector3 StatueLandingAim(Player target)
    {
        var point = target.Position;
        var direction = Flat(point - Player.Position);
        if (blinkContact != observationStart)
        {
            blinkContact = observationStart;
            float range = direction.magnitude;
            blinkOffset = StatueAim.LandingOffset(profile.AimError, range, StatueLapseChance(range),
                profile.Range(0, 1), profile.Range(-1, 1));
        }
        if (target.RoleBase is IFpcRole role) point.y -= role.FpcModule.CharController.height * .5f;
        return point + Vector3.Cross(Vector3.up, direction.normalized) * blinkOffset;
    }

    private bool AimStatueSnap(Player target)
    {
        var camera = Player.Camera;
        if (!Physics.Raycast(camera.position, camera.forward, out var hit, 1.5f, StatueSnapMask) ||
            !hit.collider.TryGetComponent<HitboxIdentity>(out var box) || box.TargetHub != target.ReferenceHub) return false;
        if (random.NextDouble() >= StatueLapseChance(hit.distance)) return true;
        attackAfter = Time.realtimeSinceStartup + profile.Range(.35f, .55f);
        Journal?.Emit("npc.snap_miss", new { distance = hit.distance }, hit.point, target);
        return false;
    }

    private bool AimStatueRoute(float now, ref Vector3 look)
    {
        if (!walking || now < nextAbility || ridingLift || panelLook.HasValue || approachingCabinPanel ||
            passage?.Lift != null && approachLocked || Player.IsDisarmed || RoundParticipants.IsCarrier(Player) ||
            Player.GetEffect<CustomPlayerEffects.Flashed>()?.IsEnabled == true ||
            openThreshold is ElevatorDoor || Player.RoleBase is not Scp173Role statue ||
            !statue.SubroutineModule.TryGetSubroutine<Scp173BlinkTimer>(out var timer) || !timer.AbilityReady ||
            Flat(steeringGoal - Player.Position).sqrMagnitude < .25f ||
            !FacilityMap.Floor(steeringGoal, out var floor)) return false;
        look = floor - Player.Camera.position;
        if (Vector3.Dot(Player.Camera.forward, look.normalized) < .9998f) return true;
        var enemy = visibleEnemy is { IsAlive: true } target && now >= observationStart && MayAttack(target) &&
            CanSeeTarget(target) ? target : null;
        return BlinkStatue(statue, enemy, now, true);
    }

    private bool BlinkStatue(Scp173Role statue, Player? enemy, float now, bool onRoute)
    {
        if (ridingLift || openThreshold is ElevatorDoor || statue.FpcModule is not Scp173MovementModule movement ||
            !statue.SubroutineModule.TryGetSubroutine<Scp173TeleportAbility>(out var blink)) return false;
        bool breakneck = statue.SubroutineModule.TryGetSubroutine<Scp173BreakneckSpeedsAbility>(out var speed) && speed.IsActive;
        float limit = StatueAim.BlinkLimit(Scp173TeleportAbility.BlinkDistance, breakneck);
        nextAbility = now + .2f;
        if (!movement.TryGetTeleportPos(limit, out var landing, out var used)) return false;
        if (area != null && InOpenShaft(area, landing)) return false;
        var origin = Player.Position;
        var step = Flat(landing - origin);
        if (onRoute)
        {
            var route = Flat(steeringGoal - origin);
            float progress = Vector3.Dot(step, route.normalized);
            if (!StatueAim.AlongRoute(route.magnitude, progress, step.sqrMagnitude - progress * progress) ||
                !CanWalkDirect(origin, landing + Vector3.up * movement.CharController.height * .5f, false, null)) return false;
        }
        if (area != null)
            foreach (var edge in area.Exits)
                if (edge.Lift is { } lift && (lift.WorldspaceBounds.Contains(origin) ||
                    lift.WorldspaceBounds.Contains(landing + Vector3.up))) return false;
        var delta = enemy != null ? enemy.Position - landing : Vector3.zero;
        bool inReticle = enemy != null && StatueAim.CanSnapOnLanding(breakneck, Flat(delta).sqrMagnitude, delta.y) &&
            !Physics.Linecast(landing, enemy.Position, PlayerRolesUtils.AttackMask);
        float range = enemy != null ? Vector3.Distance(Player.Camera.position, AimPoint(enemy)) : step.magnitude;
        UseAbility(blink, writer =>
        {
            writer.WriteByte(2);
            writer.WriteQuaternion(Player.Camera.rotation);
            writer.WriteFloat(Mathf.Min(used + .1f, limit));
            writer.WriteReferenceHub(inReticle ? enemy!.ReferenceHub : null!);
        });
        Journal?.Emit("npc.blink", new { range, used, limit, breakneck, onRoute, offset = onRoute ? 0f : blinkOffset,
            inReticle, moved = Flat(Player.Position - origin).magnitude }, landing, enemy);
        blinkContact = float.NaN;
        nextAbility = now + .75f;
        return true;
    }

    private bool TryCombatAbility(Player enemy, float range, float now)
    {
        if (now < nextAbility) return false;
        switch (Player.RoleBase)
        {
            case Scp096Role shy when CanSwing096() && !beamResponse.AvoidingCharge && range is > 3.2f and < 10f &&
                shy.SubroutineModule.TryGetSubroutine<Scp096ChargeAbility>(out var charge) && charge.CanCharge &&
                ClearRushLane(shy.FpcModule, enemy.Position, now):
                UseAbility(charge);
                nextAbility = now + 1.2f;
                return true;
            case Scp173Role statue when ObservedStatue &&
                statue.SubroutineModule.TryGetSubroutine<Scp173BlinkTimer>(out var timer) && timer.AbilityReady:
                return BlinkStatue(statue, enemy, now, false);
            case Scp3114Role skeleton when range < 1.9f &&
                skeleton.SubroutineModule.TryGetSubroutine<Scp3114Strangle>(out var strangle) && strangle.Cooldown.IsReady &&
                !strangle.StrangleTimer.IsReady:
                UseAbility(strangle, writer =>
                {
                    writer.WriteReferenceHub(enemy.ReferenceHub);
                    writer.WriteRelativePosition(new RelativePosition(enemy.Position));
                    writer.WriteRelativePosition(new RelativePosition(Player.Position));
                });
                nextAbility = now + 1f;
                return strangle.SyncTarget.HasValue;
            default:
                return false;
        }
    }

    private static bool DoorIsBroken(DoorVariant door) => door is BreakableDoor { IsDestroyed: true };

    private bool CanPhaseDoor(DoorVariant door) =>
        (Player.Role == RoleTypeId.Scp106 || Player.HasEffect<CustomPlayerEffects.Ghostly>()) &&
        door is IScp106PassableDoor { IsScp106Passable: true } &&
        (door.ActiveLocks & (ushort)DoorLockReason.AdminCommand) == 0;

    private bool CanForceDoor(DoorVariant door) =>
        CanSwing096() && (door is PryableDoor || door is BreakableDoor) &&
        (door.ActiveLocks & (ushort)DoorLockReason.AdminCommand) == 0;

    private bool TryScpDoor(DoorVariant door, float now)
    {
        if (!CanForceDoor(door) || Player.RoleBase is not Scp096Role shy ||
            shy.StateController.AbilityState != Scp096AbilityState.None || now < nextAbility) return false;
        if (door is PryableDoor gate && shy.SubroutineModule.TryGetSubroutine<Scp096PrygateAbility>(out var pry))
        {
            UseAbility(pry, writer => writer.WriteNetworkBehaviour(gate));
            nextAbility = now + 1.2f;
            return true;
        }
        if (shy.SubroutineModule.TryGetSubroutine<Scp096AttackAbility>(out var attack))
        {
            UseAbility(attack, writer =>
            {
                writer.WriteRelativePosition(new RelativePosition(Player.Position));
                writer.WriteQuaternion(Player.Camera.rotation);
            });
            nextAbility = now + .65f;
            return true;
        }
        return false;
    }

    private bool WorkOnBody<T>(RagdollAbilityBase<T> ability, float now) where T : FpcStandardScp
    {
        if (ability.IsInProgress)
        {
            Set(Intent.Support, null, quiet: true);
            return true;
        }
        Ragdoll? nearest = null;
        Vector3 target = default;
        Vector3 position = Player.Position;
        float rangeSqr = 64f;
        foreach (var corpse in Ragdoll.List)
        {
            if (corpse.Base is not DynamicRagdoll { } body || corpse == rejectedBody && now < rejectedBodyUntil) continue;
            if (body.LinkedRigidbodiesTransforms is not { Length: > 0 } parts || !parts[0] ||
                (parts[0].position - position).sqrMagnitude > 100f) continue;
            float square = rangeSqr;
            Vector3 point = default;
            foreach (var part in parts)
            {
                if (!part) continue;
                var location = part.position;
                float gap = (location - position).sqrMagnitude;
                if (gap < square) (square, point) = (gap, location);
            }
            if (square >= rangeSqr || Service.Map.At(point) != area || RecentlyFailed(point, now) ||
                !CanInspect(point + Vector3.up * .18f, 15f)) continue;
            if (ability is Scp049ResurrectAbility revive)
            {
                if (!revive.CheckRagdoll(body)) continue;
            }
            else if (!body.Info.RoleType.IsHuman() ||
                ability is ZombieConsumeAbility && ZombieConsumeAbility.ConsumedRagdolls.Contains(body) ||
                ability is Scp3114Disguise && body.Info.Handler is Scp3114DamageHandler { Subtype: Scp3114DamageHandler.HandlerType.SkinSteal }) continue;
            (nearest, rangeSqr, target) = (corpse, square, point);
        }
        if (nearest == null) return false;
        var aim = target + Vector3.up * .18f;
        Set(Intent.Support, rangeSqr > 2.8f ? target : null, quiet: true, aim: aim);
        if (rangeSqr > 2.8f || now < nextAbility ||
            Vector3.Dot(Player.Camera.forward, (aim - Player.Camera.position).normalized) < .9f) return true;
        UseAbility(ability, writer => writer.WriteNetworkBehaviour(nearest.Base));
        if (ability.IsInProgress) return true;
        rejectedBody = nearest;
        rejectedBodyUntil = now + 7f;
        Journal?.Emit("npc.abandoned", new
        {
            reason = "ability_failed", intent = Intent.ToString(), area = area?.Index, ability = ability.GetType().Name, avoidSeconds = 7
        }, target);
        return false;
    }
}

[HarmonyPatch(typeof(Scp939Motor), "get_IsControllable")]
internal static class ActorDogMotor
{
    private static void Postfix(Scp939Motor __instance, ref bool __result) =>
        __result |= NpcService.Motors.ContainsKey(__instance);
}

[HarmonyPatch(typeof(Scp939Motor), "get_DesiredMove")]
internal static class ActorLungeDirection
{
    private static bool Prefix(Scp939Motor __instance, Scp939LungeAbility ____lunge, ref Vector3 __result)
    {
        if (____lunge.State != Scp939LungeState.Triggered || !NpcService.Motors.TryGetValue(__instance, out var actor)) return true;
        __result = actor.LungeHeading;
        return false;
    }
}

[HarmonyPatch(typeof(Scp939LungeAbility), "ClientSendHit")]
internal static class ActorDogContact
{
    private static bool Prefix(Scp939LungeAbility __instance, FpcStandardRoleBase __0)
    {
        if (NpcPlugin.Instance?.Service.Find(__instance.Owner) is not { } agent) return true;
        agent.LungeContact(__instance, __0);
        return false;
    }
}
