using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Interactables;
using Interactables.Interobjects;
using CheckpointDoor = Interactables.Interobjects.CheckpointDoor;
using ElevatorDoor = Interactables.Interobjects.ElevatorDoor;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using MapGeneration;
using Methadrenaline.Server;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using PlayerRoles.PlayableScps.Scp096;
using RelativePositioning;
using UnityEngine;
using UnityEngine.AI;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private static readonly AccessTools.FieldRef<ElevatorChamber, Animator> CabinDoorAnimator =
        AccessTools.FieldRefAccess<ElevatorChamber, Animator>("_doorAnimator");
    private static readonly AccessTools.FieldRef<FpcMotor, float> DefaultStepHeight =
        AccessTools.FieldRefAccess<FpcMotor, float>("_defaultStepOffset");
    private readonly Dictionary<FacilityMap.Passage, float> avoid = new();
    private readonly DoorTransitPolicy<FacilityMap.Passage> recentDoors = new();
    private AgentFacilityDecision.Attempts liftCalls;
    private readonly TeslaCrossing teslaCrossing = new();
    private TeslaGate? watchedTesla;
    private float rushTeslaUntil;
    private static readonly ConditionalWeakTable<RoomIdentifier, AirlockCycle> AirlockCycles = new();
    private readonly List<Collider> thresholdColliders = new();
    private readonly NavMeshPath floorPath = new();
    private readonly RoomFootpath footpath = new();
    private readonly RampTunnelRoute rampRoute = new();
    private FacilityMap.Area? rampSeen;
    private float shortcutOpenUntil;
    private readonly Vector3[] corners = new Vector3[64];
    private FacilityMap.Passage? passage;
    private FacilityMap.Passage? lastPassage;
    private float lastPassageAt, boardedAt, crossUntil;
    private FacilityMap.Passage? stalledPassage;
    private float passageBestGap, passageProgressAt, lastPassageCheck;
    private ThresholdApproach thresholdApproach;
    private Vector3 steeringOrigin, progressWaypoint;
    private FacilityMap.Area? inspectedSilo;
    private static readonly RaycastHit[] PhaseHits = new RaycastHit[16];
    private byte? lastWaypoint;
    private ElevatorChamber? passengerCabin;
    private Vector3? panelLook, boardingFloor;
    private bool approachingCabinPanel;
    private float bestWaypointGap, waypointProgressAt;
    private FacilityMap.Area? goalArea;
    private Vector3 routedGoal, plannedGoal, previousPosition;
    private int corner, cornerCount;
    private float rescanRoute, repath, stuckSince, useAfter, liftSince, nextJump, localRouteUntil;
    private Vector3 localRouteTarget;
    private bool walking, crossing, ridingLift, completePath, approachLocked;
    private Vector3 spacing;
    private Vector3? detour;
    private Vector3 detourGoal;
    private float detourUntil, nextDetour, doorScanAt;
    private Vector3? failedGoal;
    private float skipGoalUntil;
    private DoorVariant? openThreshold;
    private CharacterController? thresholdBody;
    private float noisePhase, nextLedge, ledgeUntil;
    private Vector3 landingPoint, vaultLanding;
    private float vaultUntil, nextFloorProbe;
    private DoorVariant? innerBarrier, obstructingDoor;
    private float obstructionSince, lastObstruction;
    private InteractableCollider? innerReader;
    private float readerUntil, nextReaderScan, readerStandUntil;
    private DoorVariant? standDoor;
    private Vector3? readerStand;

    private void ResetRoute()
    {
        ResetShaftGuard();
        leap = default;
        liningUpExit = false;
        idleOnDeck = retryExit = 0;
        alternateLane = null;
        nextJumpProbe = nextSupportCheck = avoidLandingUntil = 0;
        FootOffset = .9f;
        silentWatch = default;
        silentSpot = null;
        silentDoor = null;
        nextSilentProbe = 0;
        cellExit = null;
        approachDeadline = landmarkUntil = 0;
        learnedPath = null;
        failedPath = null;
        airbornePath = null;
        waitingForGlass = false;
        nextLearnedPath = 0;
        rampRoute.Reset();
        rampSeen = null;
        shortcutOpenUntil = 0;
        footpath.Reset();
        panelLook = boardingFloor = null;
        lastWaypoint = null;
        passengerCabin = null;
        inspectedSilo = null;
        berthCabin = null;
        waypointProgressAt = 0;
        SetThreshold(null);
        passage = stalledPassage = null;
        lastPassage = null;
        lastPassageAt = boardedAt = 0;
        goalArea = null;
        corner = cornerCount = 0;
        rescanRoute = repath = stuckSince = useAfter = liftSince = nextJump = localRouteUntil = 0;
        crossing = ridingLift = completePath = approachLocked = false;
        spacing = Vector3.zero;
        detour = null;
        detourUntil = nextDetour = doorScanAt = 0;
        failedGoal = null;
        skipGoalUntil = 0;
        avoid.Clear();
        recentDoors.Reset();
        liftCalls = default;
        teslaCrossing.Reset();
        watchedTesla = null;
        rushTeslaUntil = 0;
        ResetCabinChoices();
        routedGoal = plannedGoal = previousPosition = default;
        obstructingDoor = innerBarrier = null;
        innerReader = null;
        nextReaderScan = readerUntil = readerStandUntil = 0;
        standDoor = null;
        readerStand = null;
        walking = false;
        nextLedge = ledgeUntil = vaultUntil = 0;
        noisePhase = profile.Range(0, 100);
    }

    private void RefreshRoute()
    {
        rampRoute.Reset();
        rescanRoute = repath = 0;
        if (ridingLift || crossing || approachLocked) return;
        passage = null;
        crossing = false;
    }

    private static RoomIdentifier? AirlockRoom(DoorVariant door)
    {
        foreach (var room in door.Rooms)
            if (room && room.Name == RoomName.LczAirlock) return room;
        return null;
    }

    private static bool IsAirlockDoor(DoorVariant door) => AirlockRoom(door) != null;

    private static bool YieldAirlock(DoorVariant door, float now) =>
        AirlockRoom(door) is { } room && AirlockCycles.GetValue(room, _ => new AirlockCycle())
            .Wait(door.Rooms.Length, now, door.GetExactState());

    private static void NoteDoorUse(DoorVariant door, float now)
    {
        if (AirlockRoom(door) is { } room)
            AirlockCycles.GetValue(room, _ => new AirlockCycle()).Reserve(door.Rooms.Length, now + 2.45f);
    }

    private float DoorLoopCost(FacilityMap.Passage edge, float now, Intent intent)
    {
        if (evacuating || edge.Lift != null || intent is not (Intent.Explore or Intent.Patrol or Intent.Search or Intent.Escape) ||
            intent == Intent.Search && now < forgetAt) return 0f;
        return recentDoors.RepeatCost(edge, now) * (.75f + .5f * profile.Intelligence);
    }

    private float Passable(FacilityMap.Passage edge)
    {
        if (!evacuating && Time.realtimeSinceStartup < inspectLandingUntil && edge.From == inspectLanding &&
            !returnToPanel && edge.Lift != null && lastPassage is { Lift: not null } arrived && edge.To == arrived.From &&
            Intent is not (Intent.Fight or Intent.Escort) && !(Intent == Intent.Retreat && visibleEnemy != null))
            return float.PositiveInfinity;
        if (avoid.TryGetValue(edge, out float until) && until > Time.realtimeSinceStartup) return float.PositiveInfinity;
        string mode = RoundParticipants.Mode;
        bool known = KnowsPassage(edge);
        if (known && edge.From.Room.Zone != FacilityZone.LightContainment && edge.To.Room.Zone == FacilityZone.LightContainment &&
            DecontaminationWarning) return float.PositiveInfinity;
        if (edge.Lift != null && (edge.From.Room.Zone == FacilityZone.Surface && WarheadWarning ||
            DestroyedGateLift(edge.Lift))) return float.PositiveInfinity;
        if (edge.Lift != null)
        {
            if (edge.From == area && area.Room.Name is RoomName.HczCheckpointA or RoomName.HczCheckpointB &&
                Player.Role is RoleTypeId.ClassD or RoleTypeId.Scientist && !Player.IsDisarmed &&
                !RoundParticipants.IsCarrier(Player) && Intent != Intent.Retreat &&
                (known && edge.To.Room.Zone == FacilityZone.LightContainment ||
                 lastPassage is { Lift: not null } inbound && inbound.To == area &&
                 inbound.From.Room.Zone == FacilityZone.LightContainment)) return float.PositiveInfinity;
            if (known && edge.To.Room.Name == RoomName.HczWarhead && edge.To.Exits.TrueForAll(link => link.Lift != null) &&
                (evacuating || returnToPanel || edge.To == inspectedSilo && !(Intent == Intent.Objective && willArmWarhead &&
                    sawLever && !lastLeverArmed)))
                return float.PositiveInfinity;
            if (!evacuating && edge.From == area && (known && edge.From.Room.Zone != edge.To.Room.Zone ||
                edge.From.Room.Name is RoomName.LczCheckpointA or RoomName.LczCheckpointB or RoomName.EzGateA or RoomName.EzGateB) &&
                Player.Role is (RoleTypeId.ClassD or RoleTypeId.Scientist) && !RoundParticipants.IsCarrier(Player) &&
                (edge.From.Room.Zone == FacilityZone.LightContainment && !Carries(DoorPermissionFlags.Checkpoints) ||
                 edge.From.Room.Zone == FacilityZone.Entrance && !Carries(DoorPermissionFlags.ExitGates)))
            {
                var landing = (edge.LiftApproach ?? edge.Across(-1.35f)) + Vector3.up;
                if (!ClearLine(Player.Camera.position, landing)) return float.PositiveInfinity;
            }
            if (edge.From.Room.Name is RoomName.EzGateA or RoomName.EzGateB && edge.From.Room.Zone != FacilityZone.Surface &&
                Player.Team is Team.FoundationForces or Team.ChaosInsurgency && Intent != Intent.Escort &&
                !WarheadWarning && !returnToPanel) return float.PositiveInfinity;
            if (mode == "hideandseek" && !RoundParticipants.AllowsHuntElevator(edge.Lift.AssignedGroup) || (RoundParticipants.IsCarrier(Player) &&
                (edge.From.Room.Zone == FacilityZone.Surface || edge.From.Room.Name is RoomName.EzGateA or RoomName.EzGateB)))
                return float.PositiveInfinity;
            if (edge.From == area && (edge.Entrance - Player.Position).sqrMagnitude < 36f &&
                CanInspect(edge.Across(-.38f) + Vector3.up, 6f) && (edge.Lift.DynamicAdminLock || edge.Door?.ActiveLocks != 0))
                return float.PositiveInfinity;
            return 35f;
        }
        if (mode == "hideandseek" && edge.From.Room.Zone != edge.To.Room.Zone) return float.PositiveInfinity;
        if (edge.From == area && edge.Door is { } door && door && (edge.Entrance - Player.Position).sqrMagnitude < 64f &&
            CanInspect(edge.Across(-.38f) + Vector3.up, 8f) && !door.TargetState && !DoorIsBroken(door))
        {
            var panel = Service.Map.ReaderFor(door);
            if ((!CanForceDoor(door) || IsAirlockDoor(door)) && !CanPhaseDoor(door) && (HasBlockingLock(door) || HasBlockingLock(panel) ||
                !CanBreach(door) && !HasAccess(panel.PermissionsPolicy, panel))) return float.PositiveInfinity;
        }
        float threatCost = 0;
        if (Intent is Intent.Retreat or Intent.Escape && forgetAt > Time.realtimeSinceStartup &&
            (memory - edge.Entrance).sqrMagnitude < 49f) threatCost = 13f;
        return (known ? Mathf.Clamp(Vector3.Distance(edge.From.Center, edge.To.Center) * .35f, 4f, 20f) : 10f) + threatCost;
    }

    private bool CombatStep => decision == nameof(TryCombat) && Intent == Intent.Fight &&
        Goal is { } step && (step - Player.Position).sqrMagnitude <= 6.25f;

    private void UpdateRoute(float now)
    {
        ObserveLiftSignal(now);
        liningUpExit = false;
        walking = false;
        waitingForGlass = false;
        if (silentSpot.HasValue)
        {
            if (decision == nameof(TryShyAmbush) && !evacuating && !ridingLift && !crossing && !approachLocked)
            {
                if (trail != null) EndTrail(now, "ambush");
                steeringOrigin = Player.Position;
                steeringGoal = silentSpot.Value;
                walking = Goal.HasValue;
                stuckSince = 0;
                return;
            }
            LeaveSilentWatch(now);
        }
        if (trail != null && (trailExit == null
            ? decision != nameof(TryScoutRoom) && Intent != Intent.Loot
            : passage != trailExit || visibleEnemy != null || Intent is Intent.Fight or Intent.Retreat))
            EndTrail(now, "changed");
        if (visibleEnemy == null && !crossing && !ridingLift) CheckDoorBehind(now);
        approachingCabinPanel = false;
        steeringOrigin = Player.Position;
        if (!ridingLift && ObservedStatue)
        {
            if (crossing) crossUntil = now + 5f;
            thresholdApproach = default;
            passageProgressAt = now;
            stuckSince = waypointProgressAt = 0;
            if (Intent == Intent.Fight && !evacuating && visibleEnemy != null) return;
        }
        if (!crossing && !ridingLift && LeaveCell(now)) return;
        if (openThreshold is ElevatorDoor && !ValidLanding()) SetThreshold(null);
        if (passage?.Lift != null && (ridingLift || Intent is not (Intent.Fight or Intent.Retreat) &&
            approachLocked))
        {
            TraverseLift(passage, now);
            return;
        }
        if (crossing && passage is { } step)
        {
            if (TransitRules.LeftApproach(area == step.From || area == step.To,
                (Player.Position - step.Entrance).sqrMagnitude))
            {
                SetThreshold(null);
                ResetPathProgress();
                if (travel == step) travel = null;
                if (departure == step) departure = null;
                passage = null;
                crossing = false;
                Goal = null;
                return;
            }
            var open = step.Door;
            Vector3 far = step.Across(2.25f);
            Vector3 across = (far - step.Entrance).normalized;
            float depth = Vector3.Dot(Flat(Player.Position - step.Entrance), across);
            if (area == step.To && TransitRules.ClearedDoor(depth, crossing, crossUntil - now))
            {
                SetThreshold(null);
                if (depth >= 1.65f && !ConsiderShelter(step, across, now)) MaybeCloseBehind(step, now);
                RememberPassage(step, now);
                if (travel == step) travel = null;
                if (departure == step) departure = null;
                passage = null;
                crossing = false;
                Goal = null;
                rescanRoute = repath = stuckSince = 0;
                return;
            }
            if (now >= crossUntil) { RejectPassage(step, now, "cross_timeout"); return; }
            if (open && !TransitRules.ContinueCrossing(depth, open!.TargetState,
                open.GetExactState(), DoorIsBroken(open) || CanPhaseDoor(open)))
            {
                SetThreshold(null);
                crossing = false;
                repath = useAfter = 0;
            }
            else
            {
                if (depth < .55f && open && open!.TargetState && open.GetExactState() >= .96f)
                {
                    SteerThroughThreshold(step, open, across, 1.15f, now);
                    return;
                }
                SetThreshold(null);
                if (open && !open!.TargetState && CanPhaseDoor(open) &&
                    TransitRules.InPhaseLane(depth, Flat(Player.Position - step.Entrance - across * depth).sqrMagnitude))
                {
                    steeringGoal = step.Entrance + across * 1.6f;
                    walking = true;
                    return;
                }
                WalkToward(depth < -.55f ? step.Entrance + across * .65f : far, now,
                    ignoredDoor: depth < .55f ? open : null);
                return;
            }
        }
        if (PursuitJumpActive)
        {
            steeringGoal = leap.Landing;
            walking = true;
            return;
        }
        if (TryPlatformExit(now)) return;
        if (Goal is not { } target) { stuckSince = 0; return; }
        if (area == null) return;
        if (TryWindowPursuit(target, now) || TryPursuitJump(target, now)) return;
        if (Intent == Intent.Fight && rageMark != null && rageMark == visibleEnemy && CanSwing096() &&
            Motor != null && target == rageMark.Position && (target - Player.Position).sqrMagnitude < 100f &&
            Service.Map.At(target) == area && ClearRushLane(Motor.MainModule, target, now))
        {
            if (passage != null) RefreshRoute();
            steeringGoal = target;
            walking = true;
            stuckSince = 0;
            return;
        }
        if (decision == nameof(EnterOpenedDoor) && requestedDoor != null)
        {
            var gap = Flat(Player.Position - requestedDoor.transform.position);
            if (gap.sqrMagnitude < 6.25f && (DoorIsBroken(requestedDoor) ||
                requestedDoor.TargetState && requestedDoor.GetExactState() >= .94f) &&
                CanWalkDirect(Player.Position, target, false, requestedDoor))
            {
                if (!DoorIsBroken(requestedDoor)) SetThreshold(requestedDoor);
                steeringGoal = target;
                walking = Flat(target - Player.Position).sqrMagnitude > .12f;
            }
            else WalkToward(target, now);
            return;
        }
        if (decision == nameof(MoveDuringTreatment))
        {
            if (passage != null) RefreshRoute();
            if (area.Tesla != null && !RoundParticipants.BlackoutActive && WaitForTesla(area.Tesla, Player.Position, target, now)) return;
            steeringGoal = target;
            walking = true;
            stuckSince = 0;
            return;
        }
        if (CombatStep)
        {
            if (passage != null) RefreshRoute();
            rescanRoute = 0;
            steeringGoal = target;
            walking = (target - Player.Position).sqrMagnitude > .21f &&
                CanWalkDirect(Player.Position, target, false, null);
            stuckSince = 0;
            return;
        }

        if (decision == nameof(TryScoutRoom) && trail != null && trailExit == null)
        {
            goalArea = area;
            FollowTrail(now);
            return;
        }
        if (now >= rescanRoute || (plannedGoal - target).sqrMagnitude > 9)
        {
            plannedGoal = target;
            rescanRoute = now + profile.Range(.64f, .95f);
            var found = Service.Map.At(target + Vector3.up * .32f) ?? Service.Map.At(target);
            FacilityMap.Passage? next = null;
            if (found != null && found != area)
            {
                if (found == goalArea && passage?.From == area && !float.IsPositiveInfinity(Passable(passage)))
                    next = passage;
                else if (CanInspect(target + Vector3.up * .25f, SightRange()) ||
                    visibleEnemy != null && (visibleEnemy.Position - target).sqrMagnitude < 1f && CanSeeTarget(visibleEnemy))
                {
                    var ray = Flat(target - Player.Position);
                    float nearest = ray.magnitude;
                    var heading = ray.normalized;
                    foreach (var edge in area.Exits)
                    {
                        if (edge.Lift != null || !KnowsEntrance(edge)) continue;
                        var delta = Flat(edge.Entrance - Player.Position);
                        float ahead = Vector3.Dot(delta, heading);
                        if (!TransitRules.OnSightline(ahead, nearest, (delta - heading * ahead).sqrMagnitude,
                                edge.Entrance.y - Player.Position.y) ||
                            !SeesDoorway(edge.Door, edge.Entrance) || float.IsPositiveInfinity(Passable(edge))) continue;
                        nearest = ahead;
                        next = edge;
                    }
                }
                next ??= Service.Map.Route(area, found, RoutingCost);
            }
            if (passage != next || found != goalArea)
            {
                useAfter = stuckSince = 0;
                liftSince = now;
                crossing = false;
                approachLocked = false;
                repath = 0;
            }
            passage = next;
            goalArea = found;
        }

        if (TryDemonstratedPath(target, now) || GuidePassage(now)) return;

        if (passage is { Lift: not null } lift)
        {
            if (Flat(Player.Position - lift.Entrance).sqrMagnitude < 12f &&
                Mathf.Abs(Player.Position.y - lift.Entrance.y) < 2.4f)
                approachLocked = true;
            TraverseLift(lift, now);
            return;
        }

        if (area.Room.Name == RoomName.HczRampTunnel && (passage?.From == area || passage == null && goalArea == area) &&
            FollowRamp(area, passage, target, now)) return;

        if (area.InternalDoors.Count > 0 && (area.Room.Name == RoomName.LczAirlock && passage != null ||
            area.Room.Name == RoomName.HczCheckpointToEntranceZone &&
            (passage?.Door != null || Intent is Intent.Patrol or Intent.Explore or Intent.Escape or Intent.Search)))
        {
            var destination = passage?.Across(-1.25f) ?? target;
            var approach = destination;
            if (HandleInternalReader(destination, now, ref approach, true)) return;
            if (approach != destination)
            {
                WalkToward(approach, now);
                return;
            }
            if (ApproachInternalLane(destination, now)) return;
        }

        if (passage?.Door is { } door && door)
        {
            float gapToDoor = Vector3.Distance(Player.Position, passage.Entrance);
            if (stalledPassage != passage || TransitRules.NewApproach(now - lastPassageCheck, passageBestGap, gapToDoor))
            {
                stalledPassage = passage;
                passageBestGap = gapToDoor;
                passageProgressAt = now;
            }
            lastPassageCheck = now;
            Vector3 near = passage.Across(-1.25f);
            bool phasing = CanPhaseDoor(door);
            var reader = Service.Map.ReaderFor(door);
            bool checkpoint = reader is CheckpointDoor;
            bool breach = !door.TargetState && !DoorIsBroken(door) && CanBreach(door);
            if (!door.TargetState && !phasing && !DoorIsBroken(door) && (breach || visibleEnemy == null) &&
                gapToDoor < 3.2f)
                panelLook = passage.Entrance + Vector3.up;
            if (!breach && Player.Role != RoleTypeId.Scp106 && Flat(Player.Position - passage.Entrance).sqrMagnitude < (checkpoint ? 100f : 36f) &&
                Mathf.Abs(Player.Position.y - near.y) < 2.4f && now >= useAfter && !door.TargetState && !phasing)
            {
                if (!TryOpen(door, now) && !IsAirlockDoor(door)) TryScpDoor(door, now);
            }
            bool openEnough = door.TargetState && door.GetExactState() >= .78f || DoorIsBroken(door) || phasing;
            Vector3 normal = (passage.Entrance - near).normalized;
            Vector3 offset = Flat(Player.Position - passage.Entrance);
            float depth = Vector3.Dot(offset, normal);
            float lateralGap = (offset - normal * depth).sqrMagnitude;
            bool aligned = lateralGap < .55f || checkpoint && depth > -3.5f && depth <= .4f && lateralGap < 2.25f;
            crossing = openEnough && aligned && offset.sqrMagnitude < (checkpoint ? 13f : 8f) &&
                Mathf.Abs(Player.Position.y - near.y) < 2.4f;
            target = crossing ? passage.Across(depth < -.55f ? .65f : 2.25f) : openEnough && depth > -1.25f ? passage.Entrance : near;
            if (!openEnough && !breach && Flat(Player.Position - near).sqrMagnitude < (checkpoint ? 100f : 36f) &&
                Mathf.Abs(Player.Position.y - near.y) < 2f && ReaderApproach(door, now) is { } stand) target = stand;
            if (crossing)
            {
                CommitCrossing(now);
                if (depth < .55f && door.TargetState && door.GetExactState() >= .96f)
                    SteerThroughThreshold(passage, door, normal, 1.15f, now);
                else WalkToward(target, now, ignoredDoor: door);
                return;
            }
            if (now - passageProgressAt > (gapToDoor < 5f ? 7f : 12f))
            {
                RejectPassage(passage, now, "no_progress");
                return;
            }
            if (door.TargetState && !openEnough && gapToDoor < 2.5f)
            {
                stuckSince = waypointProgressAt = 0;
                return;
            }
            if (Mathf.Abs(Player.Position.y - near.y) < 2.4f && Flat(Player.Position - target).sqrMagnitude < .32f)
            {
                if (stuckSince == 0) stuckSince = now;
                if (now - stuckSince > (checkpoint ? 5f : 4f)) RejectPassage(passage, now, "threshold");
                return;
            }
        }
        else if (passage is { } gap)
        {
            target = gap.Opening == null ? Service.Map.Anchor(gap.To) : gap.Across(2.4f);
            if (gap.Opening != null && (Player.Position - gap.Entrance).sqrMagnitude < 8f) CommitCrossing(now);
        }

        if (passage == null && goalArea != null && goalArea != area)
        {
            ForgetGoal(target, now, "no_route");
            return;
        }
        if (passage == null && FollowEscapeRoute(target, now)) return;
        WalkToward(target, now);
    }

    private bool FollowRamp(FacilityMap.Area room, FacilityMap.Passage? edge, Vector3 target, float now)
    {
        Vector3 position = Player.Position;
        if (edge != null) target = edge.Across(-1.15f);
        else if ((target - position).sqrMagnitude < 12f && CanWalkDirect(position, target, false, null)) return false;
        int doors = RampTunnelRoute.LootDoor;
        foreach (var door in room.InternalDoors)
        {
            if (!door) continue;
            var point = door.transform.position + Vector3.up;
            if (!CanInspect(point + (Player.Camera.position - point).normalized * .35f, 14f)) continue;
            bool open = DoorIsBroken(door) || door.TargetState && door.GetExactState() > .8f;
            if (door.PermissionsPolicy.RequiredPermissions != 0)
            {
                rampSeen = room;
                shortcutOpenUntil = open ? now + 18f : 0f;
            }
            else if (!open && HasBlockingLock(door)) doors &= ~RampTunnelRoute.LootDoor;
        }
        if (rampSeen == room && now < shortcutOpenUntil) doors |= RampTunnelRoute.Shortcut;
        if (!rampRoute.Step(room.Room.transform, edge, position, target, doors, now, out var waypoint, out bool progressed)) return false;
        if (progressed && edge != null)
        {
            if (travel == edge) travelUntil = Mathf.Min(travelLimit, Mathf.Max(travelUntil, now + 8f));
            if (departure == edge) departureUntil = Mathf.Max(departureUntil, now + 8f);
            passageProgressAt = now;
        }
        if (now >= useAfter && TryDoorInWay(Player.Position, waypoint, now)) return true;
        walking = true;
        steeringGoal = waypoint;
        return true;
    }

    private void CommitCrossing(float now)
    {
        if (passage?.Door is { TargetState: true } door && AirlockRoom(door) is { } room)
            AirlockCycles.GetValue(room, _ => new AirlockCycle()).Reserve(door.Rooms.Length, now + 1.05f);
        crossing = true;
        crossUntil = now + 5f;
        thresholdApproach = default;
        detour = null;
        repath = localRouteUntil = waypointProgressAt = stuckSince = 0;
        corner = cornerCount = 0;
        footpath.Reset();
    }

    private void RememberPassage(FacilityMap.Passage edge, float now)
    {
        stalledPassage = null;
        if (lastPassage == edge) return;
        bool quickReturn = edge.Lift == null && now - lastPassageAt < 4f && IsRecentReverse(edge, now);
        Journal?.Emit("npc.crossed", new
        {
            from = edge.From.Index, to = edge.To.Index, quickReturn, lift = edge.Lift != null,
            elapsed = lastPassage == null ? (float?)null : now - lastPassageAt
        }, edge.Entrance);
        if (quickReturn) Service.RecordQuickDoorReturn();
        if (edge.Lift == null) recentDoors.Record(edge, now);
        lastPassage = edge;
        lastPassageAt = now;
    }

    private bool IsRecentReverse(FacilityMap.Passage edge, float now) =>
        lastPassage is { } last && last.To == edge.From && last.From == edge.To && now - lastPassageAt < (last.Lift == null ? 12f : 50f);

    private float RememberedCost(FacilityMap.Passage edge) => KnowsPassage(edge) ? Passable(edge) : float.PositiveInfinity;

    private float RoutingCost(FacilityMap.Passage edge)
    {
        if (!KnowsPassage(edge)) return float.PositiveInfinity;
        float now = Time.realtimeSinceStartup;
        return Passable(edge) + (IsRecentReverse(edge, now) ? 25f : 0f) + DoorLoopCost(edge, now, Intent);
    }

    private static bool DestroyedGateLift(ElevatorChamber lift) => AlphaWarheadController.Detonated &&
        lift.AssignedGroup is ElevatorGroup.GateA01 or ElevatorGroup.GateA02 or ElevatorGroup.GateB;

    private static bool CanCrossLanding(ElevatorChamber lift, ElevatorDoor door) =>
        TransitRules.CanBoard(lift.IsReadyForUserInput, lift.DestinationDoor == door, door.TargetState, door.GetExactState());

    private bool ValidLanding() => openThreshold is ElevatorDoor door && passage?.Lift is { } lift &&
        CanCrossLanding(lift, door);

    private bool WaitingAtLanding(Vector3 position, Vector3 opening) => approachLocked &&
        TransitRules.HoldAtLanding(Flat(position - opening).sqrMagnitude, position.y - opening.y);

    private void TraverseLift(FacilityMap.Passage edge, float now)
    {
        if (edge.Lift is not { } lift || edge.Door is not ElevatorDoor door || edge.Destination is not { } exit) return;
        if (DestroyedGateLift(lift))
        {
            RejectPassage(edge, now, "lift_destroyed");
            return;
        }
        if (!lift.IsReadyForUserInput || lift.DestinationDoor == door) liftCalls = default;
        Vector3 position = Player.Position;
        bool aboard = lift.WorldspaceBounds.Contains(position);
        Vector3 opening = door.transform.position;
        Vector3 center = lift.WorldspaceBounds.Bounds.center;
        Vector3 inward = Flat(center - opening).normalized;
        float depth = Vector3.Dot(Flat(position - opening), inward);
        float safeDepth = Mathf.Min(1.25f, Flat(center - opening).magnitude * .8f);
        bool safelyInside = aboard && lift.IsReadyForUserInput && lift.DestinationDoor == door && depth >= safeDepth;
        if (safelyInside && !ridingLift)
        {
            ridingLift = true;
            boardingFloor = null;
            boardedAt = now;
            liftSince = now;
            BeginBoarding(lift, now);
            stuckSince = repath = 0;
        }
        if (now - liftSince > (ridingLift ? 35f : 65f))
        {
            RejectPassage(edge, now, "lift_timeout");
            return;
        }

        if (ridingLift)
        {
            if (CanCrossLanding(lift, exit))
            {
                if (TurnBackFromThreat(edge, lift, now)) return;
                Vector3 landing = edge.LandingExit;
                Vector3 outward = Flat(exit.transform.position - center).normalized;
                if (outward == Vector3.zero) outward = Flat(landing - exit.transform.position).normalized;
                if (Vector3.Dot(Flat(position - exit.transform.position), outward) > 1.25f &&
                    Mathf.Abs(position.y - exit.transform.position.y) < 2.5f)
                {
                    SetThreshold(null);
                    EnterRoom(edge.From, edge.To, now);
                    RememberPassage(edge, now);
                    NoticeLanding(edge, lift, now);
                    if (edge.From.Room.Name == RoomName.HczWarhead && edge.From.Exits.TrueForAll(link => link.Lift != null))
                        inspectedSilo = edge.From;
                    berthCabin = null;
                    ridingLift = approachLocked = false;
                    travel = departure = null;
                    leaveAfter = now + 10f;
                    if (!evacuating && edge.To.Room.Zone != FacilityZone.Surface && (edge.From.Room.Zone == edge.To.Room.Zone ||
                        edge.To.Room.Name is RoomName.LczCheckpointA or RoomName.LczCheckpointB or RoomName.HczCheckpointA or RoomName.HczCheckpointB))
                    {
                        inspectLanding = edge.To;
                        inspectLandingUntil = now + (edge.To.Room.Name == RoomName.HczWarhead && edge.To.Exits.TrueForAll(link => link.Lift != null)
                            ? profile.Range(18f, 30f) : profile.Range(10f, 18f));
                        if (edge.To.Exits.Exists(link => link.Lift == null) && edge.From.Exits.TrueForAll(link => link.Lift != null))
                            foreach (var reverse in edge.To.Exits)
                                if (reverse.Lift != null && reverse.To == edge.From) avoid[reverse] = now + 55f;
                        lastSweep.Remove(edge.To);
                        leaveAfter = inspectLandingUntil;
                    }
                    Goal = null;
                    passage = null;
                    ResetPathProgress();
                    return;
                }
                SteerThroughThreshold(edge, exit, outward, 1.8f, now);
                return;
            }
            if ((!aboard || depth < .28f) && lift.IsReadyForUserInput && lift.DestinationDoor == door)
            {
                ridingLift = false;
                return;
            }
            var inside = LiftButton(lift, null);
            if (!aboard || inside == null || !lift.IsReadyForUserInput || lift.DestinationDoor == exit) return;
            if (!Service.OperatesPanel(this, lift, inside.transform.position))
            {
                SteerToBerth(lift, now);
                return;
            }
            if (!CanReachLiftPanel(inside))
            {
                approachingCabinPanel = true;
                Vector3 panelStand = inside.transform.position + inward * Mathf.Max(0f,
                    safeDepth + .15f - Vector3.Dot(inside.transform.position - opening, inward));
                panelStand.y = opening.y;
                WalkToward(panelStand, now, liftThreshold: true, ignoredDoor: door);
                return;
            }
            bool urgent = now < threatenUntil || visibleEnemy != null ||
                WarheadWarning && AlphaWarheadController.TimeUntilDetonation < 13f ||
                edge.From.Room.Zone == FacilityZone.LightContainment && DecontaminationWarning && Service.LightZoneRemaining < 25;
            if (now >= useAfter && now >= (urgent ? boardedAt + .16f : waitForBoarding) && CanSafelyDepart(lift))
            {
                if (FaceLiftPanel(inside) && PressControl(inside))
                {
                    useAfter = now + .85f;
                    if (watchedPanel != null && watchedPanel.AssignedChamber == lift) watchedPanel = null;
                    Journal?.Emit("npc.lift", new { action = "depart", from = edge.From.Index, to = edge.To.Index, urgent, moving = !lift.IsReadyForUserInput }, panelLook);
                    Service.RecordInteraction();
                }
            }
            return;
        }

        Vector3 outside = edge.LiftApproach ?? edge.Across(-1.35f);
        if (lift.DestinationDoor != door || !lift.IsReadyForUserInput)
        {
            if (!lift.IsReadyForUserInput && WaitingAtLanding(position, opening))
            {
                stuckSince = waypointProgressAt = 0;
                return;
            }
            if (lift.IsReadyForUserInput && !liftCalls.CanTry(edge, 0, now))
            {
                RejectPassage(edge, now, "lift_unresponsive");
                return;
            }
            var panel = LiftButton(lift, door);
            bool reachable = CanReachLiftPanel(panel);
            if (reachable && now >= useAfter && lift.IsReadyForUserInput &&
                Service.CanCallLift(lift, now) && FaceLiftPanel(panel) && PressControl(panel!))
            {
                useAfter = now + .8f;
                if (watchedPanel != null && watchedPanel.AssignedChamber == lift) watchedPanel = null;
                Journal?.Emit("npc.lift", new { action = "call", from = edge.From.Index, to = edge.To.Index, moving = !lift.IsReadyForUserInput }, panelLook);
                if (!lift.IsReadyForUserInput)
                {
                    Service.HoldLift(lift, now);
                    Service.RecordInteraction();
                }
                else liftCalls.Failed(edge, 0, now);
            }
            bool nearLanding = Flat(position - outside).sqrMagnitude < 6.25f && Mathf.Abs(position.y - outside.y) < 1.65f;
            if (nearLanding && TransitRules.WaitForArrival(lift.DestinationDoor == door, reachable,
                Flat(position - outside).sqrMagnitude))
            {
                stuckSince = waypointProgressAt = 0;
                return;
            }
            Vector3 stand = !reachable && nearLanding && panel != null ? FindControlStand(panel, now) ?? outside : outside;
            WalkToward(stand, now, requirePath: !nearLanding && Mathf.Abs(outside.y - (position.y - FootOffset)) > .7f);
            return;
        }
        if (CanCrossLanding(lift, door))
        {
            bool differentLevel = Mathf.Abs(outside.y - (position.y - FootOffset)) > .7f;
            if (!aboard && (differentLevel || Flat(position - outside).sqrMagnitude > 1.7f &&
                Flat(position - opening).sqrMagnitude > 2.8f))
            {
                WalkToward(outside, now, requirePath: differentLevel);
                return;
            }
            if (!aboard && openThreshold != door && !HasBoardingSpace(lift))
            {
                stuckSince = 0;
                if (depth > -1.5f) WalkToward(outside, now, liftThreshold: true);
                return;
            }
            if (openThreshold != door && FacilityMap.Floor(outside, out var safeFloor) &&
                Mathf.Abs(safeFloor.y - opening.y) < 1.25f) boardingFloor = safeFloor + Vector3.up * FootOffset;
            SteerThroughThreshold(edge, door, inward, safeDepth + .45f, now);
        }
        else WalkToward(outside, now);
    }

    private void SteerThroughThreshold(FacilityMap.Passage edge, DoorVariant door, Vector3 forward,
        float clear, float now)
    {
        SetThreshold(door);
        Vector3 origin = door.transform.position;
        Vector3 offset = Flat(Player.Position - origin);
        Vector3 side = Vector3.Cross(Vector3.up, forward);
        float depth = Vector3.Dot(offset, forward);
        var aim = thresholdApproach.Aim(depth, Vector3.Dot(offset, side), clear, profile.Bias, now);
        if (thresholdApproach.Blocked && door is ElevatorDoor && !ridingLift && !ObservedStatue)
        {
            RejectPassage(edge, now, "threshold_blocked");
            return;
        }
        Vector3 target = origin + forward * aim.Depth + side * aim.Lane;
        if (door is not ElevatorDoor && (area?.Tesla != null || !CanWalkDirect(Player.Position, target, false, door)))
        {
            WalkToward(target, now, ignoredDoor: door);
            return;
        }
        steeringGoal = target;
        walking = true;
    }

    private void SetThreshold(DoorVariant? door)
    {
        if (openThreshold == door) return;
        thresholdApproach = default;
        if (thresholdBody)
            foreach (var collider in thresholdColliders)
                if (collider) Physics.IgnoreCollision(thresholdBody, collider, false);
        thresholdColliders.Clear();
        openThreshold = door;
        thresholdBody = null;
        if (!door || Player.RoleBase is not IFpcRole fpc) return;
        thresholdBody = fpc.FpcModule.CharController;
        if (!thresholdBody) return;
        if (door is not ElevatorDoor)
        {
            Vector3 lane = door!.transform.position + Vector3.up;
            foreach (var blocker in door.AllColliders)
                if (blocker && blocker.enabled && !blocker.isTrigger &&
                    (blocker.ClosestPoint(lane) - lane).sqrMagnitude < .16f)
                    IgnoreThresholdCollider(blocker);
            return;
        }
        foreach (var collider in door!.AllColliders)
            if (collider && collider.bounds.size.y > 1f) IgnoreThresholdCollider(collider);
        if (passage?.Lift is not { } chamber || !CabinDoorAnimator(chamber)) return;

        Vector3 landing = door.transform.position;
        Vector3 inward = Flat(chamber.WorldspaceBounds.Bounds.center - landing).normalized;
        if (inward == Vector3.zero) return;
        Vector3 side = Vector3.Cross(Vector3.up, inward);
        foreach (var collider in CabinDoorAnimator(chamber).GetComponentsInChildren<Collider>())
        {
            var bounds = collider.bounds;
            Vector3 offset = bounds.center - landing;
            float depth = Mathf.Abs(inward.x) * bounds.size.x + Mathf.Abs(inward.z) * bounds.size.z;
            if (bounds.size.y > 1f && depth < .55f && Mathf.Abs(Vector3.Dot(offset, side)) < 1.2f &&
                Vector3.Dot(offset, inward) is > -.25f and < 1.45f)
                IgnoreThresholdCollider(collider);
        }
    }

    private void IgnoreThresholdCollider(Collider collider)
    {
        if (!collider || collider.isTrigger || Physics.GetIgnoreCollision(thresholdBody, collider)) return;
        Physics.IgnoreCollision(thresholdBody, collider, true);
        thresholdColliders.Add(collider);
    }

    private ElevatorPanel? LiftButton(ElevatorChamber lift, ElevatorDoor? landing)
    {
        ElevatorPanel? nearest = null;
        float distance = float.PositiveInfinity;
        foreach (var panel in ElevatorPanel.AllPanels)
        {
            if (panel.AssignedChamber != lift || panel.Target != (landing != null ? (Component)landing : lift)) continue;
            float square = (panel.transform.position - Player.Camera.position).sqrMagnitude;
            if (square >= distance) continue;
            distance = square;
            nearest = panel;
        }
        return nearest;
    }

    private bool CanReach(InteractableCollider? control) => control != null && AimAtControl(control, out _);

    private bool CanReachLiftPanel(ElevatorPanel? panel)
    {
        return panel != null && AimAtControl(panel, out _);
    }

    private bool FaceLiftPanel(ElevatorPanel? panel)
    {
        if (panel == null || !AimAtControl(panel, out var center)) return false;
        panelLook = center;
        aimingAtControl = true;
        return Vector3.Dot(Player.Camera.forward, (center - Player.Camera.position).normalized) >= .97f;
    }

    private void ResetPathProgress()
    {
        footpath.Reset();
        corner = cornerCount = 0;
        stalledPassage = null;
        detour = null;
        rescanRoute = repath = stuckSince = wanderAt = waypointProgressAt = localRouteUntil = 0;
    }

    private void RejectPassage(FacilityMap.Passage edge, float now, string reason)
    {
        Journal?.Emit("npc.rejected", new
        {
            from = edge.From.Index, to = edge.To.Index, reason, crossing, ridingLift, completePath, approachLocked,
            stalled = stuckSince > 0 ? now - stuckSince : 0, avoidSeconds = 14
        }, edge.Entrance);
        ResetPathProgress();
        SetThreshold(null);
        boardingFloor = null;
        avoid[edge] = now + 14f;
        Goal = null;
        if (travel == edge) travel = null;
        if (departure == edge) departure = null;
        passage = null;
        approachLocked = false;
        crossing = ridingLift = false;
        walking = false;
    }

    private void WalkToward(Vector3 target, float now, bool liftThreshold = false, DoorVariant? ignoredDoor = null,
        bool requirePath = false)
    {
        Vector3 position = Player.Position;
        if (detour is { } intermediate)
        {
            if (!liftThreshold && now < detourUntil && (target - detourGoal).sqrMagnitude < 2f &&
                Flat(position - intermediate).sqrMagnitude > .45f) target = intermediate;
            else { detour = null; repath = 0; }
        }
        Vector3 flat = Flat(target - position);
        if (!requirePath && flat.sqrMagnitude < .21f && Mathf.Abs(target.y - position.y) < 1.7f) return;
        bool direct = !requirePath && flat.sqrMagnitude < 14f && CanWalkDirect(position, target, liftThreshold, ignoredDoor);
        bool localPathReady = !liftThreshold && footpath.HasPathTo(target);
        bool localRecovery = now < localRouteUntil && (target - localRouteTarget).sqrMagnitude <= 1.7f;
        if (!direct && !localRecovery && !localPathReady && (now >= repath && corner >= cornerCount || (target - routedGoal).sqrMagnitude > 1.7f))
        {
            routedGoal = target;
            repath = now + profile.Range(.52f, .8f);
            RebuildPath(position, target, liftThreshold);
        }

        while (corner < cornerCount && Flat(corners[corner] - position).sqrMagnitude < .22f &&
            Mathf.Abs(corners[corner].y - position.y) < 1.55f) corner++;
        if (!direct && !liftThreshold && corner < cornerCount && !localRecovery)
        {
            Vector3 segment = corners[corner] - position;
            Vector3 probe = position + Flat(segment).normalized * Mathf.Min(1.25f, Flat(segment).magnitude);
            if (Flat(segment).sqrMagnitude > .65f && !CanWalkDirect(position, probe, false, ignoredDoor))
            {
                if (TryDoorInWay(position, corners[corner], now)) return;
                localRouteTarget = target;
                localRouteUntil = now + 12f;
                corner = cornerCount = 0;
                completePath = false;
            }
        }
        Vector3? floorStep = null;
        if (!direct && corner >= cornerCount && area?.Room.Name == RoomName.HczWarhead && !liftThreshold &&
            now >= nextFloorProbe && TryRejoinFloor(position, target, now)) return;
        if (!direct && (localPathReady || corner >= cornerCount) &&
            !liftThreshold && Flat(target - position).sqrMagnitude > .45f)
        {
            if (!localPathReady && corner >= cornerCount && !localRecovery && TryDoorInWay(position, target, now)) return;
            if (footpath.Next(position, target, now, out var next, out bool searching)) floorStep = next;
            else if (searching && corner >= cornerCount) { stuckSince = 0; return; }
        }
        if (!direct && !floorStep.HasValue && corner >= cornerCount && (requirePath || !CanWalkDirect(position, target, liftThreshold, ignoredDoor)))
        {
            if (!liftThreshold && !completePath && TryDescend(position, target, now)) return;
            if (TryDoorInWay(position, target, now)) return;
            if (!liftThreshold && ignoredDoor == null && (Player.IsHuman || area?.Room.Name == RoomName.HczCheckpointToEntranceZone))
            {
                Vector3 stand = target;
                if (HandleInternalReader(target, now, ref stand)) return;
                if (stand != target && CanWalkDirect(position, stand, false, null))
                { steeringGoal = stand; walking = true; return; }
            }
            if (!crossing && !liftThreshold && TryDetour(position, target, now)) return;
            if (stuckSince == 0) stuckSince = now;
            if (now - stuckSince > 2.7f)
            {
                if (passage is { } blocked) RejectPassage(blocked, now, "no_path");
                else ForgetGoal(target, now, "no_path");
            }
            return;
        }
        Vector3 waypoint = floorStep ?? (!direct && corner < cornerCount ? corners[corner] : target);
        if (!liftThreshold && now >= useAfter && TryDoorInWay(position, waypoint, now)) return;
        if (!direct && !completePath && corner < cornerCount && corner == cornerCount - 1 &&
            Flat(waypoint - position).sqrMagnitude < .42f && TryDoorInWay(position, target, now)) return;
        if (Mathf.Abs(waypoint.y - position.y) > 3.4f && !liftThreshold && corner >= cornerCount && !floorStep.HasValue &&
            RoundParticipants.Mode != "hideandseek")
        {
            if (TryDetour(position, target, now)) return;
            if (stuckSince == 0) stuckSince = now;
            if (now - stuckSince > 2.7f && passage is { } blocked) RejectPassage(blocked, now, "height");
            return;
        }
        if (!RoundParticipants.BlackoutActive && area?.Tesla is { } tesla &&
            WaitForTesla(tesla, position, waypoint, now))
        {
            stuckSince = waypointProgressAt = 0;
            spacing = Vector3.zero;
            if (passage != null) passageProgressAt = now;
            return;
        }
        steeringGoal = waypoint;
        walking = true;
        float gap = Vector3.Distance(position, waypoint);
        if (waypointProgressAt == 0 || (progressWaypoint - waypoint).sqrMagnitude > .36f || gap < bestWaypointGap - .2f)
        {
            progressWaypoint = waypoint;
            bestWaypointGap = gap;
            waypointProgressAt = now;
        }
        bool oscillating = now - waypointProgressAt > 2.25f;

        if (Mathf.Abs(now - lastProgress) > .62f)
        {
            if (Flat(position - previousPosition).sqrMagnitude > .32f)
            {
                stuckSince = 0;
                Service.RecordMove();
            }
            else if (stuckSince == 0) stuckSince = now;
            lastProgress = now;
            previousPosition = position;
        }
        if (oscillating && (stuckSince == 0 || stuckSince > waypointProgressAt)) stuckSince = waypointProgressAt;
        if (stuckSince == 0) return;
        if (now - stuckSince > 2.7f)
        {
            if (!liftThreshold && !localRecovery && corner < cornerCount)
            {
                corner = cornerCount = 0;
                completePath = false;
                localRouteTarget = target;
                localRouteUntil = now + 12f;
                waypointProgressAt = 0;
                footpath.Reset();
                stuckSince = 0;
                return;
            }
            if (!crossing && !liftThreshold && !requirePath && TryDetour(position, target, now)) return;
            if (passage is { } blocked) RejectPassage(blocked, now, "stuck");
            else ForgetGoal(target, now, "stuck");
        }
        else if (now - stuckSince > .8f && now >= nextJump && !stealth && !MoveQuietly(now) &&
            !FollowingWindowRoute(now) && !OnPlatformOrRail() && !(Intent is Intent.Fight or Intent.Search &&
                (area?.Room.Name == RoomName.Hcz106 || target.y > position.y + .32f)) &&
            Motor != null && MaySidestep(position))
        {
            nextJump = now + profile.Range(1.6f, 2.5f);
            if (Player.RoleBase is IFpcRole fpc && fpc.FpcModule.IsGrounded &&
                Motor.JumpController != null && Flat(steeringGoal - position).sqrMagnitude > 2)
                Motor.JumpController.WantsToJump = true;
        }
    }

    private bool TryRejoinFloor(Vector3 position, Vector3 target, float now)
    {
        nextFloorProbe = now + 1f;
        if (FloorMesh(position, out _) || !NavMesh.SamplePosition(position, out var mesh, 6f, NavMesh.AllAreas) ||
            Mathf.Abs(mesh.position.y - position.y + FootOffset) > 1.5f ||
            Service.Map.At(mesh.position + Vector3.up) != area ||
            !CanWalkDirect(position, mesh.position, false, null)) return false;
        detour = steeringGoal = mesh.position;
        detourGoal = target;
        detourUntil = nextDetour = now + 1.4f;
        walking = true;
        return true;
    }

    private bool MaySidestep(Vector3 position)
    {
        if (cellExit != null || ridingLift || crossing || openThreshold != null ||
            passage != null && Flat(passage.Entrance - position).sqrMagnitude <= 9f) return false;
        if (area == null) return true;
        foreach (var edge in area.Exits)
            if (edge.Door && Near(edge.Entrance)) return false;
        foreach (var door in area.InternalDoors)
            if (door && Near(door.transform.position)) return false;
        return true;

        bool Near(Vector3 point) => Mathf.Abs(position.y - point.y) < 2.2f &&
            Flat(position - point).sqrMagnitude < 2.25f;
    }

    internal bool UsingLift(ElevatorChamber lift) =>
        passage?.Lift == lift && (ridingLift || approachLocked && passage.Door == lift.DestinationDoor &&
            (Player.Position - passage.Entrance).sqrMagnitude < 7f);

    internal bool ExitingLift(ElevatorChamber lift) =>
        ridingLift && passage?.Lift == lift && passage.Destination == lift.DestinationDoor;

    internal bool InLiftDoorway(ElevatorChamber lift) =>
        !ridingLift && openThreshold != null && openThreshold == lift.DestinationDoor &&
        passage?.Lift == lift && Flat(Player.Position - openThreshold.transform.position).sqrMagnitude < 2.25f;

    private void CheckSpacing()
    {
        spacing = Vector3.zero;
        if (Player.IsDisarmed || openThreshold != null || crossing) return;
        Vector3 position = Player.Position;
        float margin = RoundParticipants.Mode == "hideandseek" && !RoundParticipants.IsHunter(Player) ? .32f : .82f;
        float nearest = margin * margin;
        foreach (var other in Service.Scene)
        {
            if (other == Player || !other.IsAlive || other.RoleBase is not IFpcRole) continue;
            Vector3 offset = position - other.Position;
            if (Mathf.Abs(offset.y) > 1.05f) continue;
            Vector3 away = Flat(offset);
            float distance = away.sqrMagnitude;
            if (distance >= nearest || Submerged(other) || distance > .012f && !ClearLine(position, other.Position)) continue;
            nearest = distance;
            if (distance < .012f)
            {
                int pair = Math.Min(Player.PlayerId, other.PlayerId);
                away = Quaternion.Euler(0, pair * 137.5f, 0) * Vector3.forward *
                    (Player.PlayerId < other.PlayerId ? -1f : 1f);
            }
            spacing = away.normalized;
        }
        if (spacing == Vector3.zero || cellExit != null) return;
        float stride = margin * .95f;
        if (CanWalkDirect(position, position + spacing * stride, false, null)) return;
        Vector3 side = Quaternion.Euler(0, 60f * profile.Bias, 0) * spacing;
        if (CanWalkDirect(position, position + side * stride, false, null)) { spacing = side; return; }
        side = Quaternion.Euler(0, -120f * profile.Bias, 0) * side;
        spacing = CanWalkDirect(position, position + side * stride, false, null) ? side : Vector3.zero;
    }

    private void ForgetGoal(Vector3 target, float now, string reason)
    {
        Journal?.Emit("npc.abandoned", new
        {
            reason, intent = Intent.ToString(), area = area?.Index, stalled = stuckSince > 0 ? now - stuckSince : 0, avoidSeconds = 7
        }, target);
        if (Intent == Intent.Loot)
        {
            if (supplies is { IsDestroyed: false }) ignoredLoot[supplies.Serial] = now + 10f;
            supplies = null;
            storage = null;
            CancelSearch();
        }
        failedGoal = target;
        skipGoalUntil = now + 7f;
        Goal = null;
        ResetPathProgress();
        walking = false;
    }

    private bool RecentlyFailed(Vector3 target, float now) =>
        now < skipGoalUntil && failedGoal is { } blocked && (blocked - target).sqrMagnitude < 2.25f;

    private bool WaitForTesla(TeslaGate gate, Vector3 position, Vector3 target, float now)
    {
        if (now < rushTeslaUntil || Player.RoleBase is not IFpcRole fpc) return false;
        Vector3 delta = Flat(target - position);
        Vector3 heading = delta.normalized;
        Vector3 offset = Flat(gate.Position - position);
        float advance = Vector3.Dot(offset, heading);
        if (advance < 1.45f || advance > Mathf.Min(6f, delta.magnitude + 1f) ||
            (offset - heading * advance).sqrMagnitude > 4f ||
            !CanInspect(position + offset, 7f)) return false;
        if (watchedTesla != gate)
        {
            watchedTesla = gate;
            teslaCrossing.Reset();
        }
        float gap = 0;
        bool crowded = false;
        if (partner != null && CanSeeTarget(partner))
        {
            var relative = Flat(partner.Position - position);
            float ahead = Vector3.Dot(relative, heading);
            if (ahead > 0 && (relative - heading * ahead).sqrMagnitude < 4f)
            {
                gap = ahead;
                crowded = Mathf.Abs(ahead - advance - 1.5f) < 1.2f;
                partnerPosition = partner.Position;
                partnerUntil = Mathf.Max(partnerUntil, now + 1.4f + 2.2f * profile.Intelligence);
            }
        }
        var movement = fpc.FpcModule;
        float speed = Mathf.Max(1f, Player.StaminaRemaining > .11f ? movement.SprintSpeed : movement.WalkSpeed);
        float clear = (advance + 1.55f) / speed;
        float margin = profile.Reaction * .45f + profile.SelfPreservation * .16f;
        if (teslaCrossing.Wait(now, gate.InProgress, gate.windupTime, gate.cooldownTime, clear, margin, gap, crowded))
            return true;
        if (gate.InProgress) rushTeslaUntil = now + Mathf.Min(1.65f, clear + .25f);
        return false;
    }

    private bool CanWalkDirect(Vector3 from, Vector3 to, bool liftThreshold, DoorVariant? ignoredDoor)
    {
        Vector3 delta = Flat(to - from);
        float distance = delta.magnitude;
        if (distance < .02f) return false;
        float rise = to.y - from.y;
        if (liftThreshold)
        {
            if (rise > 2.2f || rise < -3.35f ||
                rise < -2.2f && !FacilityMap.Floor(to, out _, 1.8f)) return false;
        }
        else if (Mathf.Abs(rise) > 1.65f) return false;
        Vector3 origin = from + Vector3.up * .28f;
        float reach = Mathf.Min(liftThreshold ? 3f : 5f, distance);
        if (Physics.SphereCast(origin, .22f, delta / distance, out var hit, reach, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore))
        {
            bool CanPass(Collider collider)
            {
                if (ignoredDoor != null && thresholdColliders.Contains(collider)) return true;
                if (ignoredDoor == null && Player.Role != RoleTypeId.Scp106) return false;
                return collider.GetComponentInParent<DoorVariant>() is { } door && (door == ignoredDoor || CanPhaseDoor(door));
            }
            if (!CanPass(hit.collider)) return false;
            int count = Physics.SphereCastNonAlloc(origin, .22f, delta / distance, PhaseHits, reach, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore);
            if (count == PhaseHits.Length) return false;
            for (int i = 0; i < count; i++)
                if (!CanPass(PhaseHits[i].collider)) return false;
        }

        float ahead = Mathf.Min(distance, 4f);
        int samples = Mathf.CeilToInt(ahead / .75f);
        float lastFloor = from.y - FootOffset;
        for (int i = 1; i <= samples; i++)
        {
            Vector3 point = from + delta * (ahead / distance * i / samples);
            if (!FacilityMap.Floor(point, out var floor, 2.65f) ||
                Mathf.Abs(floor.y - lastFloor) > (i == 1 ? .95f : .65f)) return false;
            lastFloor = floor.y;
        }
        return true;
    }

    private bool CanBreach(DoorVariant door) => door is not ElevatorDoor && RoundParticipants.IsCarrier(Player) &&
        !RoundParticipants.IsCarrierIsolated(Player) && !HasBlockingLock(door) && !IsAirlockDoor(door);

    private bool TryDoorInWay(Vector3 position, Vector3 target, float now)
    {
        if (now < doorScanAt) return false;
        doorScanAt = now + .08f;
        Vector3 offset = Flat(target - position);
        if (offset.sqrMagnitude < .05f) return false;
        Vector3 direction = offset.normalized;
        DoorVariant? door = null;
        if (Physics.SphereCast(position + Vector3.up * .28f, .20f, direction, out var hit,
            Mathf.Min(2.5f, offset.magnitude + .35f), FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore))
            door = hit.collider.GetComponentInParent<DoorVariant>();
        if (!door && area != null)
            foreach (var inner in area.InternalDoors)
            {
                if (!inner || inner.TargetState) continue;
                Vector3 delta = inner.transform.position - position;
                float ahead = Vector3.Dot(delta, direction);
                if (Mathf.Abs(delta.y) > 1.65f || ahead < 0 || ahead > Mathf.Min(1.8f, offset.magnitude + .35f) ||
                    (Flat(delta) - direction * ahead).sqrMagnitude > .5f) continue;
                door = inner;
                break;
            }
        if (!door || door is ElevatorDoor || door!.TargetState || DoorIsBroken(door) || CanPhaseDoor(door)) return false;
        if (Player.Role == RoleTypeId.Scp106) return false;
        if (now < useAfter) return true;
        var panel = Service.Map.ReaderFor(door);
        if (CanBreach(door) && !HasBlockingLock(panel))
        {
            panelLook = door.transform.position + Vector3.up;
            return true;
        }
        bool shortcut = area?.Room.Name == RoomName.HczRampTunnel && area.InternalDoors.Contains(door) &&
            door.PermissionsPolicy.RequiredPermissions != 0;
        if (shortcut) shortcutOpenUntil = 0;
        if (shortcut ||
            Player.IsHuman && (HasBlockingLock(door) || HasBlockingLock(panel) || !HasAccess(panel.PermissionsPolicy, panel)))
        {
            if (passage?.Door != door && area?.InternalDoors.Contains(door) == true)
            {
                if (now >= localRouteUntil || (routedGoal - localRouteTarget).sqrMagnitude > 1.7f)
                {
                    footpath.Reset();
                    corner = cornerCount = 0;
                    completePath = false;
                    localRouteTarget = routedGoal;
                    localRouteUntil = now + 12f;
                }
                return true;
            }
            if (passage is { } blocked)
            {
                RejectPassage(blocked, now, "access");
            }
            else
            {
                searchCorner = null;
                if (Goal is { } goal) ForgetGoal(goal, now, "access");
            }
            return true;
        }
        if (TryOpen(door, now) || !IsAirlockDoor(door) && TryScpDoor(door, now))
        {
            obstructingDoor = null;
            return true;
        }
        if (!Player.IsHuman && (panel == door || !HasAccess(panel.PermissionsPolicy, panel))) return false;
        if (obstructingDoor != door || now - lastObstruction > 1.5f) { obstructingDoor = door; obstructionSince = now; }
        lastObstruction = now;
        if (now - obstructionSince > 4f)
        {
            obstructingDoor = null;
            if (passage is { } blocked) RejectPassage(blocked, now, "obstruction");
            else if (Goal is { } goal) ForgetGoal(goal, now, "obstruction");
            return true;
        }
        if (ReaderApproach(door, now) is { } stand && CanWalkDirect(position, stand, false, null))
        {
            steeringGoal = stand;
            walking = true;
        }
        return true;
    }

    private bool TryDetour(Vector3 position, Vector3 destination, float now)
    {
        if (area == null || detour.HasValue || now < nextDetour) return false;
        nextDetour = now + 1.2f;
        float best = float.PositiveInfinity;
        foreach (var spot in Service.Map.Places(area))
        {
            float step = Flat(spot - position).sqrMagnitude;
            if (step < 1.5f || step > 22f || !CanWalkDirect(position, spot, false, null)) continue;
            float score = Flat(spot - destination).magnitude + Mathf.Sqrt(step) * .25f;
            if (score >= best) continue;
            best = score;
            detour = spot;
        }
        if (!detour.HasValue)
        {
            var forward = Flat(destination - position).normalized;
            for (int i = 0; i < 8; i++)
            {
                float angle = (i % 2 == 0 ? 1 : -1) * ((i + 1) / 2) * 45f;
                Vector3 step = Quaternion.Euler(0, angle * (profile.Bias < 0 ? -1 : 1), 0) * forward * 1.75f;
                if (!FacilityMap.StandingFloor(position + step, out var floor, 3f) ||
                    !CanWalkDirect(position, floor, false, null) || Service.Map.At(floor + Vector3.up) != area) continue;
                detour = floor;
                break;
            }
        }
        Journal?.Emit("npc.detour", new { success = detour.HasValue, area = area.Index, stalled = stuckSince > 0 ? now - stuckSince : 0 }, detour);
        if (!detour.HasValue) return false;
        detourGoal = destination;
        detourUntil = now + 2.5f;
        repath = stuckSince = 0;
        return true;
    }

    private bool HandleInternalReader(Vector3 destination, float now, ref Vector3 waypoint, bool alongPath = false)
    {
        if (Player.Role == RoleTypeId.Scp106) return false;
        alongPath |= area?.Room.Name == RoomName.LczAirlock;
        if (innerBarrier == null || innerBarrier.TargetState || innerReader == null || now >= readerUntil ||
            alongPath && !BarrierBlocksPath(innerBarrier, destination))
        {
            innerBarrier = null;
            innerReader = null;
            if (area == null || now < nextReaderScan) return false;
            nextReaderScan = now + .7f;
            float best = float.PositiveInfinity;
            foreach (var door in area.InternalDoors)
            {
                if (!door || door.TargetState || HasBlockingLock(door) || DoorIsBroken(door) || CanPhaseDoor(door) || CanBreach(door)) continue;
                if (alongPath && !BarrierBlocksPath(door, destination)) continue;
                var panel = Service.Map.ReaderFor(door);
                if (HasBlockingLock(panel) || !HasAccess(panel.PermissionsPolicy, panel) ||
                    !InteractableCollider.AllInstances.TryGetValue(panel, out var controls)) continue;
                foreach (var reader in controls.Values)
                {
                    var point = reader.transform.position;
                    var offset = point - Player.Camera.position;
                    float distance = offset.sqrMagnitude;
                    if (distance > 144f || Mathf.Abs(offset.y) > 3f ||
                        !ClearLine(Player.Camera.position, point - offset.normalized * .45f)) continue;
                    float score = Mathf.Sqrt(distance) + Flat(point - destination).magnitude * .4f;
                    if (score >= best) continue;
                    (innerBarrier, innerReader, best) = (door, reader, score);
                }
            }
            if (innerBarrier == null) return false;
            readerUntil = now + 7f;
        }
        if (innerReader != null && AimAtControl(innerReader, out _))
        {
            if (now >= useAfter)
            {
                TryOpen(innerBarrier, now);
            }
            return true;
        }
        if (FindControlStand(innerReader!, now) is { } stand) waypoint = stand;
        return false;
    }

    private bool BarrierBlocksPath(DoorVariant door, Vector3 destination)
    {
        if (!IsAirlockDoor(door) && (Service.Map.ReaderFor(door) is not CheckpointDoor panel ||
            panel.TargetState || panel.CurSequence != CheckpointDoor.SequenceState.Idle))
            return false;
        var plane = door.transform;
        float side = Vector3.Dot(Player.Position - plane.position, plane.forward);
        float targetSide = Vector3.Dot(destination - plane.position, plane.forward);
        return Mathf.Abs(side) < .35f || side * targetSide < 0f;
    }

    private bool ApproachInternalLane(Vector3 destination, float now)
    {
        Vector3 position = Player.Position;
        Vector3? waypoint = null;
        float best = float.PositiveInfinity;
        foreach (var leaf in area!.InternalDoors)
        {
            if (!leaf) continue;
            var panel = Service.Map.ReaderFor(leaf);
            if (panel is not CheckpointDoor && !IsAirlockDoor(leaf)) continue;
            Vector3 center = leaf.transform.position;
            Vector3 normal = Flat(leaf.transform.forward).normalized;
            if (Vector3.Dot(destination - center, normal) < 0f) normal = -normal;
            float depth = Vector3.Dot(position - center, normal);
            if (depth >= .9f) continue;
            bool open = leaf.GetExactState() >= .8f || DoorIsBroken(leaf) || CanPhaseDoor(leaf);
            if (!open && (HasBlockingLock(leaf) || HasBlockingLock(panel) ||
                !CanBreach(leaf) && !HasAccess(panel.PermissionsPolicy, panel))) continue;
            Vector3 before = center - normal * 1.55f;
            Vector3 after = center + normal * 1.55f;
            bool aligned = (Flat(position - center) - normal * depth).sqrMagnitude < .35f;
            Vector3 step = open && (depth > -.55f || aligned && depth > -2.2f) ? after : before;
            if (Flat(step - position).sqrMagnitude < .25f ||
                !CanWalkDirect(position, step, false, null)) continue;
            float cost = Flat(before - position).sqrMagnitude;
            if (cost < best) (waypoint, best) = (step, cost);
        }
        if (waypoint is not { } target) return false;
        WalkToward(target, now);
        return true;
    }

    private Vector3? ReaderApproach(DoorVariant door, float now)
    {
        if (Player.Role == RoleTypeId.Scp106) return null;
        door = Service.Map.ReaderFor(door);
        if (!InteractableCollider.AllInstances.TryGetValue(door, out var controls)) return null;
        foreach (var control in controls.Values)
            if (AimAtControl(control, out _)) return null;
        if (standDoor == door && now < readerStandUntil) return readerStand;
        standDoor = door;
        readerStandUntil = now + 1f;
        readerStand = null;
        float best = float.PositiveInfinity;
        foreach (var control in controls.Values)
        {
            if (FindControlStand(control, now) is not { } floor) continue;
            var side = Service.Map.At(floor + Vector3.up);
            if (side != area) continue;
            float distance = (Player.Position - floor).sqrMagnitude;
            if (distance >= best) continue;
            best = distance;
            readerStand = floor;
        }
        return readerStand;
    }

    private bool TryDescend(Vector3 position, Vector3 target, float now)
    {
        if (now < ledgeUntil && Flat(position - landingPoint).sqrMagnitude > .2f && target.y < position.y - 1.3f)
        {
            steeringGoal = landingPoint;
            walking = true;
            return true;
        }
        if (now < nextLedge || target.y > position.y - 2.2f || !FacilityMap.Floor(position, out var origin)) return false;
        nextLedge = now + 1.4f;
        float best = float.PositiveInfinity;
        for (int i = 0; i < 16; i++)
        {
            Vector3 direction = Quaternion.Euler(0, i * 22.5f, 0) * Vector3.forward;
            for (int reach = 2; reach <= 6; reach += 2)
            {
                Vector3 end = origin + direction * reach;
                if (!FacilityMap.StandingFloor(end, out var floor, 4.1f) || origin.y - floor.y is < .6f or > 3.2f ||
                    Mathf.Abs(floor.y - target.y) >= Mathf.Abs(origin.y - target.y) ||
                    !FloorMesh(floor + Vector3.up, out var mesh) || Service.Map.At(floor + Vector3.up) != area) continue;
                if (Physics.SphereCast(origin + Vector3.up * .88f, .24f, direction, out _, reach,
                    FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore)) break;
                float score = Vector3.Distance(floor, target) + reach * .25f + Mathf.Abs(mesh.position.y - target.y);
                if (score < best) (landingPoint, best) = (floor, score);
                break;
            }
        }
        if (float.IsPositiveInfinity(best)) return false;
        ledgeUntil = now + 2.3f;
        steeringGoal = landingPoint;
        walking = true;
        return true;
    }

    private static bool FloorMesh(Vector3 position, out NavMeshHit hit)
    {
        if (FacilityMap.Floor(position, out var floor, 3.3f))
            return NavMesh.SamplePosition(floor + Vector3.up * .12f, out hit, 1.65f, NavMesh.AllAreas) &&
                Mathf.Abs(hit.position.y - floor.y) < .7f;
        return NavMesh.SamplePosition(position, out hit, 1.1f, NavMesh.AllAreas);
    }

    private void RebuildPath(Vector3 position, Vector3 target, bool liftThreshold)
    {
        corner = cornerCount = 0;
        completePath = false;
        if (liftThreshold || Service.Map.MeshCount == 0 ||
            !FloorMesh(position, out var from) || !FloorMesh(target, out var to) ||
            !NavMesh.CalculatePath(from.position, to.position, NavMesh.AllAreas, floorPath) ||
            floorPath.status == NavMeshPathStatus.PathInvalid) return;
        completePath = floorPath.status == NavMeshPathStatus.PathComplete &&
            (to.position - target).sqrMagnitude < 2.56f;
        cornerCount = floorPath.GetCornersNonAlloc(corners);
        if (cornerCount < 2 || !completePath && Flat(corners[cornerCount - 1] - position).sqrMagnitude < 2f)
            cornerCount = 0;
        else corner = 1;
    }

    internal ElevatorChamber? MovingCabin(FirstPersonMovementModule module)
    {
        byte waypoint = module.RelativePosition.WaypointId;
        if (lastWaypoint != waypoint)
        {
            lastWaypoint = waypoint;
            passengerCabin = WaypointBase.TryGetWaypoint<ElevatorWaypoint>(waypoint, out var liftWaypoint)
                ? ((IMovableWaypoint)liftWaypoint).transform.GetComponent<ElevatorChamber>() : null;
        }
        return passengerCabin != null && !passengerCabin.IsReadyForUserInput &&
            passengerCabin.WorldspaceBounds.Contains(module.Position) ? passengerCabin : null;
    }

    internal bool FreezeObservedStatue(FpcMotor motor)
    {
        if (!ObservedStatue) return false;
        Input = Vector3.zero;
        if (motor.JumpController != null) motor.JumpController.WantsToJump = false;
        return true;
    }

    private bool AimInCombat(Player enemy, float now, bool transit, ref Vector3 look)
    {
        var point = transit || enemy.Role == RoleTypeId.Scp939 || Player.Role == RoleTypeId.Scp096 ? AimPoint(enemy) : lookGoal;
        if (!CanSeeTarget(enemy) || !SightLine(Player.Camera.position, point))
        {
            visibleEnemy = null;
            Journal?.Contact(null, default, now, "occluded");
            NextDecision = Mathf.Min(NextDecision, now);
            return false;
        }
        if (transit) lookGoal = point;
        if (ObservedStatue) point = StatueLandingAim(enemy);
        else if (Player.IsHuman && !RoundParticipants.IsHunter(Player))
        {
            point = AttackPoint(enemy, point);
            float deviation = profile.AimError * Vector3.Distance(point, Player.Camera.position) * Mathf.Deg2Rad;
            point += Player.Camera.right * Mathf.Sin(now * 10.1f + noisePhase) * deviation +
                Vector3.up * Mathf.Sin(now * 4.7f + noisePhase * .3f) * deviation * .45f;
        }
        look = point - Player.Camera.position;
        return true;
    }

    private static PlayerMovementState QuietState(FirstPersonMovementModule module) =>
        JumpArc.CanCrouch(module.CrouchSpeed, module.CrouchHeightRatio)
            ? PlayerMovementState.Crouching : PlayerMovementState.Sneaking;

    internal float RageApproach { get; set; } = 1f;

    internal void Step(float now)
    {
        RageApproach = 1f;
        if (Motor == null || Player.RoleBase is not IFpcRole fpc || !fpc.FpcModule.ModuleReady) return;
        UpdateEquipment(now);
        InspectApproach(now);
        CheckJumpLanding(fpc, now);
        if (MovingCabin(fpc.FpcModule) is { } cabin)
        {
            leap = default;
            SetThreshold(null);
            walking = false;
            panelLook = null;
            aimingAtControl = false;
            boardingFloor = null;
            if ((!ridingLift || passage?.Lift != cabin || passage.Destination != cabin.DestinationDoor) &&
                Service.Map.PassengerRoute(cabin) is { } ride)
            {
                alarmChecked = returningFromThreat = allyBehind = false;
                passage = ride;
                travel = departure = null;
                ridingLift = approachLocked = true;
                crossing = false;
                liftSince = now;
                repath = stuckSince = 0;
            }
            StepInCabin(cabin, fpc.FpcModule, now);
            return;
        }
        bool holdAtLift = false;
        if (passage?.Lift is { IsReadyForUserInput: false })
        {
            SetThreshold(null);
            if (!ridingLift && boardingFloor is { } fallback)
            {
                boardingFloor = null;
                if (!ObservedStatue && !passage.Lift.WorldspaceBounds.Contains(Player.Position) &&
                    Flat(Player.Position - passage.Entrance).sqrMagnitude < 6.25f &&
                    Mathf.Abs(Player.Position.y - fallback.y) < 3f && !FacilityMap.Floor(Player.Position, out _, 2.1f))
                    fpc.FpcModule.ServerOverridePosition(fallback);
            }
            if (ridingLift || WaitingAtLanding(Player.Position, passage.Entrance))
            {
                walking = false;
                holdAtLift = true;
                stuckSince = waypointProgressAt = 0;
            }
        }
        if (openThreshold != null && (openThreshold is ElevatorDoor ? !ValidLanding() :
            !openThreshold.TargetState || !(crossing && openThreshold == passage?.Door ||
                decision == nameof(EnterOpenedDoor) && openThreshold == requestedDoor && now < enterUntil &&
                openThreshold.GetExactState() >= .94f)))
            SetThreshold(null);
        var waiting = ridingLift ? passage?.Lift : null;
        bool inCabin = waiting != null && waiting.WorldspaceBounds.Contains(Player.Position);
        if (inCabin && waiting!.DestinationDoor != passage!.Destination && !approachingCabinPanel &&
            panelLook == null && visibleEnemy is { IsAlive: true })
        {
            StepInCabin(waiting!, fpc.FpcModule, now);
            return;
        }
        var module = fpc.FpcModule;
        bool chasing = Player.Role == RoleTypeId.Scp096 && CanSwing096() && Intent is Intent.Fight or Intent.Search;
        Vector3 targetDir = walking ? Flat(steeringGoal - Player.Position) : Vector3.zero;
        if (Vector3.Dot(targetDir, Flat(steeringGoal - steeringOrigin)) <= 0f)
            targetDir = Vector3.zero;
        bool charging = Player.RoleBase is Scp096Role shy && shy.StateController.AbilityState == Scp096AbilityState.Charging;
        if (chasing && !charging && Intent == Intent.Fight && passage == null && !panelLook.HasValue &&
            !PursuitJumpActive && !FollowingWindowRoute(now) && visibleEnemy is { IsAlive: true } mark &&
            mark == rageMark && Goal is { } planned && (walking ? Flat(steeringGoal - planned).sqrMagnitude < .25f :
                Flat(Player.Position - planned).sqrMagnitude < .25f) &&
            (mark.Position - Player.Position).sqrMagnitude < 16f && CanSeeTarget(mark) &&
            CanWalkDirect(Player.Position, mark.Position, false, null))
        {
            targetDir = Flat(mark.Position - Player.Position);
            if (module.IsGrounded) RageApproach = RagePursuit.Approach(targetDir.magnitude);
        }
        Vector3 forward = targetDir.sqrMagnitude > (silentSpot.HasValue ? .01f : .065f) ? targetDir.normalized : Vector3.zero;
        bool transitCombat = !panelLook.HasValue && !grenadePrimed && !waitingForGlass && EngageInTransit(now, inCabin);
        bool combat = visibleEnemy is { IsAlive: true } && (transitCombat ||
            Intent == Intent.Fight && !ridingLift && (!approachLocked && !crossing || ObservedStatue));
        bool reacting = hitReaction.Active(now) && !combat && visibleEnemy == null && !grenadePrimed &&
            !panelLook.HasValue && !waitingForGlass && !silentSpot.HasValue;
        bool rushing = sprint || chasing || now < rushTeslaUntil || reacting && hitReaction.Retreat;
        bool quiet = !combat && !PursuitJumpActive && !liningUpExit && MoveQuietly(now);
        Gait gait = profile.Sample(now, combat, rushing && !quiet, stealth || quiet);
        float dt = Mathf.Clamp(Time.fixedDeltaTime, .01f, .04f);
        Vector3 dir = forward;
        if (!chasing && walking && forward != Vector3.zero && cellExit == null && passage == null && goalArea == area &&
            !(Intent == Intent.Escape && area?.Room.Zone == FacilityZone.Surface) &&
            (steeringGoal - Player.Position).sqrMagnitude > 2.5f)
        {
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            float sway = Mathf.Sin(now * 2.3f + noisePhase) * .06f;
            dir = (forward + right * (profile.Steering + sway)).normalized;
        }

        if (passage == null && !rushing && gait == Gait.Pause && Intent is Intent.Explore or Intent.Search or Intent.Ambush) dir = Vector3.zero;
        if (dir != Vector3.zero && stuckSince > 0 && now - stuckSince > .65f && MaySidestep(Player.Position))
        {
            float side = Mathf.Sin((now - stuckSince) * 2.7f) > 0 ? profile.Bias : -profile.Bias;
            Vector3 tangent = Vector3.Cross(Vector3.up, dir) * side;
            if (ClearLine(Player.Position, Player.Position + tangent * .75f))
                dir = (dir * .65f + tangent * .85f).normalized;
        }
        if (!silentSpot.HasValue && !waitingForGlass && !chasing && spacing != Vector3.zero && openThreshold == null && !crossing && !ridingLift &&
            !panelLook.HasValue)
        {
            var away = spacing;
            if (lastPassage is { Lift: null } from && from.To == area && now - lastPassageAt < 3f &&
                Flat(Player.Position - from.Entrance).sqrMagnitude < 10f)
            {
                var inward = Flat(from.Across(1f) - from.Entrance).normalized;
                away -= inward * Mathf.Min(0, Vector3.Dot(inward, away));
            }
            dir = dir == Vector3.zero ? away * .55f : (dir + away * .75f).normalized;
        }
        if (dir != Vector3.zero && area != null && passage?.Lift == null && !ridingLift && !combat)
        {
            foreach (var edge in area.Exits)
            {
                if (edge.Lift == null || edge.Door == null || edge.Lift.DestinationDoor != edge.Door) continue;
                var gap = Player.Position - edge.Entrance;
                if (gap.sqrMagnitude > 12f || Mathf.Abs(gap.y) > 2.2f) continue;
                var inward = Flat(edge.Lift.WorldspaceBounds.Bounds.center - edge.Entrance).normalized;
                float depth = Vector3.Dot(gap, inward);
                float toward = Vector3.Dot(dir, inward);
                if (!TransitRules.DriftingIntoLift(depth, Flat(gap).sqrMagnitude - depth * depth, toward)) continue;
                dir -= inward * (toward + .25f);
                if (Flat(dir).sqrMagnitude < .16f && steeringGoal != Vector3.zero)
                {
                    Vector3 along = Vector3.Cross(Vector3.up, inward);
                    float side = Vector3.Dot(along, steeringGoal - edge.Entrance);
                    if (Mathf.Abs(side) > 1.25f)
                    {
                        Vector3 bypass = along * Mathf.Sign(side);
                        if (CanWalkDirect(Player.Position, Player.Position + bypass * .85f, false, null)) dir += bypass;
                    }
                }
                Input -= inward * Mathf.Max(0, Vector3.Dot(Input, inward));
                break;
            }
        }
        if (PursuitJumpActive && !holdAtLift) dir = SteerPursuitJump(module, now);
        else if (liningUpExit && !holdAtLift) dir = SteerPlatformExit(module, now);
        Input = holdAtLift || ObservedStatue ? Vector3.zero :
            PursuitJumpActive || liningUpExit ? dir : charging ? Flat(Player.Camera.forward).normalized :
            dir == Vector3.zero ? Vector3.zero : Vector3.Lerp(Input, dir, dt * (chasing ? 23f : 13f));
        module.CurrentMovementState = quiet ? QuietState(module) :
            PursuitJumpActive || liningUpExit || walking && (chasing || (rushing || gait == Gait.Run) && Player.StaminaRemaining > .11f)
            ? PlayerMovementState.Sprinting : stealth && gait == Gait.Crouch ? QuietState(module)
            : stealth ? PlayerMovementState.Sneaking : PlayerMovementState.Walking;
        if (RoundParticipants.IsCarrier(Player) && !RoundParticipants.IsCarrierIsolated(Player))
            module.CurrentMovementState = PlayerMovementState.Sprinting;

        if (Intent == Intent.Retreat && !ObservedStatue && !PursuitJumpActive && !liningUpExit && !OnPlatformOrRail() &&
            LooksLikeScp(visibleEnemy) && now >= nextJump && forward != Vector3.zero &&
            fpc.FpcModule.IsGrounded && Motor.JumpController != null && MaySidestep(Player.Position))
        {
            nextJump = now + profile.Range(1.6f, 3.5f);
            if (random.NextDouble() < .38f && CanWalkDirect(Player.Position, Player.Position + forward * 2.4f, false, null))
                Motor.JumpController.WantsToJump = true;
        }
        Vector3 look = keepAim && Intent != Intent.Fight && (visibleEnemy == null || CanSeeTarget(visibleEnemy)) &&
            ClearLine(Player.Camera.position, lookGoal) ? lookGoal - Player.Camera.position : forward;
        bool watchDoor = passage?.Lift != null && !approachingCabinPanel && (inCabin || !walking);
        if (silentSpot.HasValue) look = silentFacing;
        else if (panelLook.HasValue) look = panelLook.Value - Player.Camera.position;
        else if (reacting) look = hitDirection;
        else if (watchDoor) look = inCabin ? CabinDoorLook(waiting!) : Flat(passage!.Entrance - Player.Position);
        else if (decision == nameof(LookAround)) look = glanceDirection;
        else if (now < alertUntil && !combat && !ridingLift && !crossing && !approachLocked &&
            ClearLine(Player.Camera.position, shotBearing))
            look = shotBearing - Player.Camera.position;
        if (!keepAim && look.sqrMagnitude > .016f && RoundParticipants.HuntStarted && RoundParticipants.IsHunter(Player))
            look += Vector3.down * .35f;
        if (!panelLook.HasValue && grenadePrimed) look = flashTarget - Player.Camera.position;
        else if (!panelLook.HasValue && combat && visibleEnemy is { IsAlive: true } enemy)
            combat = AimInCombat(enemy, now, transitCombat, ref look);
        bool routeBlink = ObservedStatue && (!combat || transitCombat) && AimStatueRoute(now, ref look);
        GuardShaft(now, ref look, !combat && !reacting && !routeBlink && !panelLook.HasValue &&
            !grenadePrimed && !keepAim && !silentSpot.HasValue && now >= alertUntil);
        if (look.sqrMagnitude > .016f)
        {
            bool focused = routeBlink || combat || reacting || watchDoor || panelLook.HasValue || keepAim || now < alertUntil;
            float speed = chasing ? 410f + 110f * profile.Intelligence :
                reacting ? HitReaction.TurnSpeed(profile.Reaction) : panelLook.HasValue ? Mathf.Max(500f, profile.TurnSpeed) :
                Soldier && (combat || now < alertUntil) ? Mathf.Max(380f, profile.TurnSpeed) : profile.TurnSpeed;
            float goalYaw = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg + (focused || chasing ? 0f : profile.Scan * (sprint ? .34f : 1f));
            float goalPitch = Mathf.Atan2(look.y, Flat(look).magnitude) * Mathf.Rad2Deg;
            if (WindupBelowFace) goalPitch = Mathf.Min(goalPitch, -51f - 6f * profile.SelfPreservation);
            Yaw = Mathf.MoveTowardsAngle(Yaw, goalYaw, speed * dt);
            Pitch = Mathf.MoveTowards(Pitch, Mathf.Clamp(goalPitch, -75, 75), speed * dt * .64f);
        }
        else if (Cries.Hunting && Pitch < 0f)
            Pitch = Mathf.MoveTowards(Pitch, 0f, profile.TurnSpeed * dt * .64f);
        FinishFlash(now);
        if (combat && !routeBlink && !charging) Attack(now, transitCombat);
    }

    private static Vector3 Flat(Vector3 value) => new(value.x, 0, value.z);
    private static readonly int[] LaneSides = { 1, -1 };
}
