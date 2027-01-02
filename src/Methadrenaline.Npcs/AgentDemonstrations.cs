using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using MapGeneration;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;
using UnityEngine.AI;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private DemonstratedPath? learnedPath;
    private DemonstratedPath? failedPath;
    private float failedPathUntil;
    private FacilityMap.Area? learnedArea;
    private int pathNode, pathDirection;
    private float nextLearnedPath, progressTime, closestNode, laneOffset;
    private Vector3 learnedDestination;
    private bool waitingForGlass;
    private DemonstratedPath? airbornePath;
    private Vector3 takeoff;
    private float jumpStarted;

    private bool TryFindGateLift(float now, Intent intent)
    {
        if (area == null || area.Room.Name is not (RoomName.EzGateA or RoomName.EzGateB) ||
            AlphaWarheadController.Detonated) return false;
        bool needsOpenGate = !evacuating && !Carries(DoorPermissionFlags.ExitGates);
        FacilityMap.Passage? boarding = null;
        float nearest = float.PositiveInfinity;
        foreach (var edge in area.Exits)
        {
            if (edge.Lift == null || !KnowsEntrance(edge) || float.IsPositiveInfinity(Passable(edge))) continue;
            if (edge == passage) { boarding = edge; break; }
            float distance = (edge.Entrance - Player.Position).sqrMagnitude;
            if (distance < nearest) (boarding, nearest) = (edge, distance);
        }
        if (boarding != null) return FollowPassage(boarding, now, intent, true);

        var frame = area.Room.transform;
        var local = frame.InverseTransformPoint(Player.Position);
        foreach (var route in DemonstratedPath.All)
        {
            if (route.Room != area.Room.Name || route.OneWay || failedPath == route && now < failedPathUntil) continue;
            var landing = frame.TransformPoint(route.Spine[0]);
            if (RecentlyFailed(landing, now)) continue;
            if (learnedArea != area || learnedPath != route || pathDirection > 0)
            {
                var entry = route.Spine[route.Spine.Length - 1];
                bool entered = lastPassage is { Lift: null } from && from.To == area && now - lastPassageAt < 5f;
                if ((entry - local).sqrMagnitude > 25f || Mathf.Abs(local.y - entry.y) > 1.65f ||
                    (!entered || needsOpenGate) && !CanInspect(frame.TransformPoint(route.Spine[route.Spine.Length - 2]), 10f)) continue;
            }
            if (passage != null) RefreshRoute();
            travel = null;
            Set(intent, landing, true);
            return true;
        }
        return false;
    }

    private bool TryLeaveDeploymentGate(float now)
    {
        if (!Soldier || WarheadWarning || returnToPanel || Player.IsDisarmed ||
            area == null || area.Room.Name is not (RoomName.EzGateA or RoomName.EzGateB) ||
            lastPassage is not { Lift: not null } arrived || arrived.From.Room.Zone != FacilityZone.Surface ||
            arrived.To != area || now - lastPassageAt > 32f && learnedPath == null) return false;
        if (learnedPath == null && (bench != null || now - lastPassageAt < 2f) &&
            now >= threatenUntil && now >= dodgeUntil && TryTuneGun(now)) return true;
        bool blocked = false;
        foreach (var edge in area.Exits)
        {
            if (edge.Lift != null || !KnowsEntrance(edge)) continue;
            if (float.IsPositiveInfinity(Passable(edge))) { blocked = true; continue; }
            return FollowPassage(edge, now, Intent.Patrol, true);
        }
        if (blocked) return false;
        foreach (var route in DemonstratedPath.All)
        {
            if (route.Room != area.Room.Name || route.OneWay) continue;
            var frame = area.Room.transform;
            var end = frame.TransformPoint(route.Spine[route.Spine.Length - 1]);
            if (RecentlyFailed(end, now)) return false;
            Set(Intent.Patrol, end, true, aim: (end - Player.Position).sqrMagnitude < 9f ?
                end + frame.forward + Vector3.up * .4f : null);
            return true;
        }
        return false;
    }

    private bool TryDemonstratedPath(Vector3 goal, float now)
    {
        var room = area!;
        if (room.Room.Name is not (RoomName.EzGateA or RoomName.EzGateB or RoomName.Hcz049 or RoomName.Hcz106 or RoomName.Outside)
            || ridingLift || approachLocked || crossing || visibleEnemy != null && Intent == Intent.Fight)
        { learnedPath = null; return false; }

        var frame = room.Room.transform;
        Vector3 position = Player.Position;
        var exit = passage?.From == room ? passage : null;
        Vector3 destination = exit?.LiftApproach ?? exit?.Entrance ?? goal;
        if (learnedArea != room || (destination - learnedDestination).sqrMagnitude > 9f) learnedPath = null;
        if (learnedPath == null)
        {
            if (now < nextLearnedPath) return false;
            nextLearnedPath = now + .55f;
            Vector3 local = frame.InverseTransformPoint(position);
            Vector3 end = frame.InverseTransformPoint(destination);
            int candidates = 0;
            foreach (var route in DemonstratedPath.All)
            {
                if (route.Room != room.Room.Name || route == failedPath && now < failedPathUntil) continue;
                if (route == PlatformPath && local.y < 1.4f && !CanReachPlatform()) continue;
                var spine = route.Spine;
                int last = spine.Length - 1;
                int direction = (end - spine[last]).sqrMagnitude < (end - spine[0]).sqrMagnitude ? 1 : -1;
                if (route == DemonstratedPath.GateBDrop &&
                    !SurfacePatrol.GateBDrop(new TrailPoint(local.x, local.y, local.z), new TrailPoint(end.x, end.y, end.z),
                        sprint && CanTakeJump, Intent is Intent.Escort or Intent.Follow)) continue;
                bool ramp = route == DemonstratedPath.SurfaceRamp;
                if (ramp)
                {
                    if (learnedPath == DemonstratedPath.GateBDrop) break;
                    direction = SurfacePatrol.RampDirection(new TrailPoint(local.x, local.y, local.z),
                        new TrailPoint(end.x, end.y, end.z));
                    if (direction == 0) continue;
                    if (direction > 0 && local.x is > 34f and < 93f && local.z < -34f ||
                        direction < 0 && local.x < 84f)
                    {
                        nextLearnedPath = 0;
                        WalkToward(frame.TransformPoint(spine[direction > 0 ? 0 : last]), now);
                        return true;
                    }
                }
                if (direction < 0 && route.OneWay) continue;
                if (route.Room is RoomName.EzGateA or RoomName.EzGateB)
                {
                    if (direction < 0 && exit?.Lift == null && decision != nameof(TryFindGateLift)) continue;
                    if (direction > 0 && exit == null && lastPassage is { Lift: null } from && from.To == room) continue;
                }
                int start = direction > 0 ? 0 : last;
                Vector3 entry = spine[start], finish = spine[direction > 0 ? last : 0];
                if (!ramp && route.Room == RoomName.Outside && (end - finish).sqrMagnitude >= (end - local).sqrMagnitude) continue;
                if (!ramp && Vector3.Distance(end, finish) + 2f >= Vector3.Distance(end, entry) ||
                    (local - finish).sqrMagnitude < 4f) continue;
                bool atEntry = (entry - local).sqrMagnitude <= 25f && Mathf.Abs(local.y - entry.y) <= 1.65f;
                bool returningToBalcony = route.Room == RoomName.EzGateA && direction < 0;
                if (!atEntry && route.OneWay) continue;
                if (!atEntry || route.Room is RoomName.EzGateA or RoomName.EzGateB or RoomName.Outside)
                {
                    float nearest = !atEntry && returningToBalcony ? 144f : atEntry ?
                        Mathf.Min((entry - local).sqrMagnitude, 3.24f) : 3.24f;
                    int join = atEntry ? start : -1;
                    for (int j = 1; j < last; j++)
                    {
                        if (route.OneWay && j > route.JumpFrom) break;
                        if (Mathf.Abs(local.y - spine[j].y) > .85f) continue;
                        float gap = (local - spine[j]).sqrMagnitude;
                        if (gap < nearest) { join = j; nearest = gap; }
                    }
                    if (ramp && direction > 0 && local.z <= -37.7f && (local - spine[route.JumpFrom]).sqrMagnitude < 9f)
                        join = route.JumpFrom;
                    if (join < 0) continue;
                    start = join;
                }
                if ((end - finish).sqrMagnitude > 81f && route.Room != RoomName.Outside) continue;
                if (route.Room == RoomName.EzGateA && !UsesDemonstratedLift(room, direction, exit, frame.TransformPoint(spine[0]), end, spine[0])) continue;
                if (route.OneWay && (!jumpsRailings || Motor?.JumpController == null)) continue;
                if (route.Glass)
                {
                    var opening = frame.TransformPoint(new Vector3(0f, 1.43f, -2.73f));
                    if (!CanInspect(opening + (Player.Camera.position - opening).normalized * .35f, 10f)) continue;
                    if (room.GateWindow is null && now >= room.WindowScanAfter) LocateGateWindow(room, opening, now);
                    if (room.GateWindow is null || room.GateWindow && !room.GateWindow.IsBroken &&
                        (Cries.Careful || Player.IsDisarmed || FindGun() == null)) continue;
                }
                if (random.Next(++candidates) != 0) continue;
                learnedPath = route;
                pathNode = start;
                pathDirection = direction;
            }
            if (learnedPath == null) return false;
            Journal?.Emit("npc.demonstration", new
            {
                action = "join", room = room.Room.Name.ToString(), pathNode, pathDirection,
                learnedPath.Glass, learnedPath.OneWay
            }, destination);
            laneOffset = profile.Range(-.27f, .27f);
            learnedDestination = destination;
            learnedArea = room;
            progressTime = now;
            closestNode = float.PositiveInfinity;
            stuckSince = waypointProgressAt = repath = 0;
            detour = null;
            footpath.Reset();
            corner = cornerCount = 0;
        }

        var path = learnedPath;
        int next = pathNode + pathDirection;
        Vector3 point = frame.TransformPoint(path.Spine[pathNode]);
        float distance = Vector3.Distance(position, point);
        if (distance + .15f < closestNode) { closestNode = distance; progressTime = now; }
        bool jump = path.JumpAt(pathNode, pathDirection);
        if (path == PlatformPath && LeavingDeckPath())
        {
            var feet = frame.InverseTransformPoint(position - Vector3.up * FootOffset);
            if (PlatformExit.OnDeck(feet.x, feet.y, feet.z)) return ReleasePath(now);
        }
        if (jump && path == PlatformPath && frame.InverseTransformPoint(position).y < 1.4f &&
            !CanReachPlatform()) return ReleasePath(now, stalled: true);
        if (path.Glass && pathNode == path.JumpFrom && room.GateWindow && !room.GateWindow!.IsBroken)
        {
            if (Cries.Careful) return ReleasePath(now);
            if (now - progressTime > 5f || FindGun() == null || Player.IsDisarmed) return ReleasePath(now, stalled: true);
            if (HandleRouteGlass(room, room.GateWindow, now)) { waitingForGlass = true; return true; }
            if (distance < .45f) { waitingForGlass = true; return true; }
            jump = false;
        }
        bool paneClosed = path.Glass && pathNode == path.JumpFrom && room.GateWindow && !room.GateWindow!.IsBroken;
        Vector3 nodeDelta = point - position;
        bool tightTurn = path.Room == RoomName.EzGateB && !path.OneWay && pathNode > 0 &&
            pathNode + 1 < path.Spine.Length && Vector3.Dot(
                Flat(path.Spine[pathNode] - path.Spine[pathNode - 1]).normalized,
                Flat(path.Spine[pathNode + 1] - path.Spine[pathNode]).normalized) < .7f;
        float reach = tightTurn ? now - progressTime > .55f ? .64f : .32f : 1f;
        bool reached = jump ? distance < .58f :
            Mathf.Abs(nodeDelta.y) <= 1.25f && Flat(nodeDelta).sqrMagnitude <= reach;
        if (!paneClosed && reached)
        {
            if (next < 0 || next >= path.Spine.Length) return ReleasePath(now);
            if (jump && (Motor?.JumpController == null || Player.RoleBase is not IFpcRole fpc || !fpc.FpcModule.IsGrounded))
            {
                if (Motor?.JumpController == null || now - progressTime > 2f) return ReleasePath(now, stalled: true);
                steeringGoal = point;
                walking = true;
                return true;
            }
            pathNode = next;
            closestNode = float.PositiveInfinity;
            progressTime = now;
            stuckSince = waypointProgressAt = 0;
            if (travel != null) travelUntil = Mathf.Min(travelLimit, Mathf.Max(travelUntil, now + 8f));
            if (departure != null) departureUntil = Mathf.Max(departureUntil, now + 8f);
            if (jump)
            {
                vaultLanding = frame.TransformPoint(path.Spine[next]);
                float flight = .72f;
                if (path == DemonstratedPath.GateBDrop)
                {
                    if (!SafeGateBDrop(position, vaultLanding, out flight)) return ReleasePath(now, stalled: true);
                }
                else if (!FacilityMap.Floor(vaultLanding, out var floor, 2.8f) ||
                    Mathf.Abs(floor.y + .95f - vaultLanding.y) > 1.1f) return ReleasePath(now, stalled: true);
                takeoff = position;
                airbornePath = path;
                jumpStarted = now;
                Motor!.JumpController.WantsToJump = true;
                vaultUntil = now + flight;
            }
            point = frame.TransformPoint(path.Spine[pathNode]);
        }
        if (now - progressTime > 3.25f) return ReleasePath(now, stalled: true);
        if (now < vaultUntil) { steeringGoal = vaultLanding; walking = true; return true; }
        if (now >= useAfter && TryDoorInWay(position, point, now)) return true;
        Vector3 side = Vector3.Cross(Vector3.up, Flat(point - position).normalized);
        Vector3 lane = point + side * (tightTurn ? laneOffset * .3f : laneOffset);
        if (NavMesh.SamplePosition(lane - Vector3.up * .94f, out var surface, .48f, NavMesh.AllAreas))
            lane = surface.position + Vector3.up * .94f;
        Vector3 stride = Vector3.MoveTowards(position, lane, 1.4f);
        if (FacilityMap.Floor(stride, out var support, 2.5f)) stride.y = support.y + .95f;
        if (CanWalkDirect(position, stride, false, null)) { steeringGoal = lane; walking = true; }
        else if (Flat(point - position).sqrMagnitude > 1f && TryWiderLane(position, stride, side, point)) walking = true;
        else WalkToward(point, now);
        return true;
    }

    private bool SafeGateBDrop(Vector3 position, Vector3 landing, out float flight)
    {
        flight = 0;
        if (!sprint || !CanTakeJump || Intent is Intent.Escort or Intent.Follow ||
            Motor is not { } motor || !FacilityMap.StandingFloor(landing, out var floor, 2.8f) ||
            Mathf.Abs(floor.y + .95f - landing.y) > .3f) return false;
        foreach (var other in Service.Scene)
            if (other.IsAlive && other.DisarmedBy == Player) return false;
        var movement = motor.MainModule;
        if (!SurfacePatrol.LandingReachable(position.y - floor.y - .95f, Flat(landing - position).magnitude,
            movement.MaxMovementSpeed, movement.JumpSpeed * motor.JumpController.JumpMultiplier,
            -motor.GravityController.Gravity.y, out flight, out var impact)) return false;
        var fall = movement.FallDamageSettings;
        return !fall.Enabled || impact <= fall.MinVelocity ||
            fall.CalculateDamage(impact - fall.MinVelocity) < Player.Health * (.18f - .12f * profile.SelfPreservation);
    }

    private void CheckJumpLanding(IFpcRole role, float now)
    {
        if (airbornePath == null || now - jumpStarted < .16f) return;
        Vector3 position = Player.Position;
        if (now - jumpStarted > 2.2f || Flat(position - takeoff).sqrMagnitude > 64f ||
            role.FpcModule.IsGrounded && Mathf.Abs(position.y - vaultLanding.y) < 1f)
        { airbornePath = null; return; }
        if (position.y >= Mathf.Min(takeoff.y, vaultLanding.y) - 1.15f) return;
        failedPath = airbornePath;
        failedPathUntil = now + 15f;
        if (learnedPath == airbornePath) ReleasePath(now, stalled: true);
        airbornePath = null;
    }

    private bool TryWiderLane(Vector3 position, Vector3 stride, Vector3 side, Vector3 target)
    {
        float offset = laneOffset < 0 ? -.75f : .75f;
        for (int i = 0; i < 2; i++, offset = -offset)
        {
            Vector3 step = stride + side * offset;
            if (!CanWalkDirect(position, step, false, null)) continue;
            Vector3 ahead = Vector3.MoveTowards(step, target, 1.1f);
            if (!CanWalkDirect(step, ahead, false, null)) continue;
            steeringGoal = step;
            return true;
        }
        return false;
    }

    private bool ReleasePath(float now, bool stalled = false)
    {
        Journal?.Emit("npc.demonstration", new
        {
            action = stalled ? "stalled" : "complete", room = learnedArea?.Room.Name.ToString(), pathNode, pathDirection
        }, Player.Position);
        bool retryStairs = learnedPath is { OneWay: false, Room: RoomName.EzGateA or RoomName.EzGateB };
        if (stalled)
        {
            failedPath = learnedPath;
            failedPathUntil = now + (retryStairs ? 1.5f : 15f);
        }
        learnedPath = null;
        vaultUntil = 0;
        nextLearnedPath = now + (stalled && retryStairs ? 1.5f : 2.5f);
        corner = cornerCount = 0;
        footpath.Reset();
        return false;
    }

    private bool UsesDemonstratedLift(FacilityMap.Area room, int direction, FacilityMap.Passage? exit,
        Vector3 balcony, Vector3 destination, Vector3 entry)
    {
        var door = direction < 0 ? exit?.Door : lastPassage?.To == room ? lastPassage.Destination : null;
        bool lift = direction < 0 ? exit?.Lift != null : lastPassage?.To == room && lastPassage.Lift != null;
        if (!lift) return direction > 0 || (destination - entry).sqrMagnitude < 12f;
        FacilityMap.Passage? nearest = null;
        float closest = float.PositiveInfinity;
        foreach (var link in room.Exits)
        {
            if (link.Lift == null) continue;
            float distance = (link.Entrance - balcony).sqrMagnitude;
            if (distance < closest) { nearest = link; closest = distance; }
        }
        return nearest != null && nearest.Door == door;
    }

    private static void LocateGateWindow(FacilityMap.Area room, Vector3 opening, float now)
    {
        room.WindowScanAfter = now + 2f;
        foreach (var window in Window.List)
            if (!window.IsDestroyed && (window.Base.CenterOfMass - opening).sqrMagnitude < 1f)
            { room.GateWindow = window.Base; break; }
    }

    private bool HandleRouteGlass(FacilityMap.Area room, BreakableWindow window, float now)
    {
        if (room.WindowShooter != this && now < room.WindowClaimUntil) return true;
        Vector3 eye = Player.Camera.position;
        Vector3 delta = window.CenterOfMass - eye;
        float range = delta.magnitude;
        if (range > 10f || !Physics.Raycast(eye, delta.normalized, out var pane, range + .5f,
            FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) || pane.collider.GetComponentInParent<BreakableWindow>() != window) return false;
        room.WindowShooter = this;
        room.WindowClaimUntil = now + .6f;
        panelLook = pane.point;
        Vector3 forward = Player.Camera.forward;
        if (Vector3.Dot(forward, delta.normalized) < .998f || !Physics.Raycast(eye, forward, out var hit,
            range + 1f, PlayerRolesUtils.AttackMask, QueryTriggerInteraction.Ignore) || hit.collider.GetComponentInParent<BreakableWindow>() != window) return true;
        foreach (var other in Service.Scene)
        {
            if (other == Player || !other.IsAlive) continue;
            Vector3 offset = other.Position - eye;
            float depth = Vector3.Dot(offset, forward);
            if (depth > 0 && depth < range + 1f && (offset - forward * depth).sqrMagnitude < 2.25f) return true;
        }
        FireGun(now, range, null);
        return true;
    }
}
