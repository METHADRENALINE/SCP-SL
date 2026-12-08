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

    private bool TryDemonstratedPath(Vector3 goal, float now)
    {
        var room = area!;
        if (room.Room.Name is not (RoomName.EzGateA or RoomName.EzGateB or RoomName.Hcz049 or RoomName.Hcz106 or RoomName.Outside)
            || ridingLift || approachLocked || crossing || visibleEnemy != null && Intent == Intent.Fight)
        { learnedPath = null; return false; }

        var frame = room.Room.transform;
        Vector3 position = Player.Position;
        var exit = passage ?? (travel?.From == room ? travel : null);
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
                var spine = route.Spine;
                int last = spine.Length - 1;
                int direction = (end - spine[last]).sqrMagnitude < (end - spine[0]).sqrMagnitude ? 1 : -1;
                if (direction < 0 && route.OneWay) continue;
                int start = direction > 0 ? 0 : last;
                Vector3 entry = spine[start], finish = spine[direction > 0 ? last : 0];
                if (Vector3.Distance(end, finish) + 2f >= Vector3.Distance(end, entry) || (local - finish).sqrMagnitude < 4f) continue;
                if ((entry - local).sqrMagnitude > 25f || Mathf.Abs(local.y - entry.y) > 1.65f)
                {
                    // Rejoin a corridor after opening a door or passing another agent.
                    // Gate A's upper balcony belongs to one lift only.
                    bool returningToBalcony = route.Room == RoomName.EzGateA && direction < 0;
                    if (route.Room == RoomName.EzGateA && !returningToBalcony || route.OneWay) continue;
                    float nearest = returningToBalcony ? 144f : 3.24f;
                    int join = -1;
                    for (int j = 1; j < last; j++)
                    {
                        if (returningToBalcony && Mathf.Abs(local.y - spine[j].y) > .85f) continue;
                        float gap = (local - spine[j]).sqrMagnitude;
                        if (gap < nearest) { join = j; nearest = gap; }
                    }
                    if (join < 0) continue;
                    start = join;
                }
                if ((end - finish).sqrMagnitude > 81f && route.Room != RoomName.Outside) continue;
                if (route.Room == RoomName.EzGateA && !UsesDemonstratedLift(room, direction, exit, frame.TransformPoint(spine[0]), end, spine[0])) continue;
                if (route.OneWay && (!jumpsRailings || Motor?.JumpController == null)) continue;
                if (route.Glass && room.GateWindow is null && now >= room.WindowScanAfter)
                    LocateGateWindow(room, now);
                if (route.Glass && (room.GateWindow is null || room.GateWindow && !room.GateWindow.IsBroken && (Player.IsDisarmed || FindGun() == null))) continue;
                if (random.Next(++candidates) != 0) continue;
                learnedPath = route;
                pathNode = start;
                pathDirection = direction;
            }
            if (learnedPath == null) return false;
            laneOffset = profile.Range(-.27f, .27f);
            learnedDestination = destination;
            learnedArea = room;
            progressTime = now;
            closestNode = float.PositiveInfinity;
            footpath.Reset();
            corner = cornerCount = 0;
        }

        var path = learnedPath;
        int next = pathNode + pathDirection;
        Vector3 point = frame.TransformPoint(path.Spine[pathNode]);
        float distance = Vector3.Distance(position, point);
        if (distance + .15f < closestNode) { closestNode = distance; progressTime = now; }
        bool jump = path.JumpAt(pathNode, pathDirection);
        if (path.Glass && pathNode == path.JumpFrom && room.GateWindow && !room.GateWindow!.IsBroken)
        {
            if (now - progressTime > 5f || FindGun() == null || Player.IsDisarmed) return ReleasePath(now, stalled: true);
            if (HandleRouteGlass(room, room.GateWindow, now)) { waitingForGlass = true; return true; }
            // Stay on the balcony until this exact pane breaks.
            if (distance < .45f) { waitingForGlass = true; return true; }
            jump = false;
        }
        bool paneClosed = path.Glass && pathNode == path.JumpFrom && room.GateWindow && !room.GateWindow!.IsBroken;
        Vector3 nodeDelta = point - position;
        bool reached = jump ? distance < .58f :
            Mathf.Abs(nodeDelta.y) <= 1.25f && Flat(nodeDelta).sqrMagnitude <= 1f;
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
            if (travel != null) travelUntil = Mathf.Min(travelLimit, Mathf.Max(travelUntil, now + 8f));
            if (departure != null) departureUntil = Mathf.Max(departureUntil, now + 8f);
            if (jump)
            {
                vaultLanding = frame.TransformPoint(path.Spine[next]);
                if (!FacilityMap.Floor(vaultLanding, out var floor, 2.8f) ||
                    Mathf.Abs(floor.y + .95f - vaultLanding.y) > 1.1f) return ReleasePath(now, stalled: true);
                takeoff = position;
                airbornePath = path;
                jumpStarted = now;
                Motor!.JumpController.WantsToJump = true;
                vaultUntil = now + .72f;
            }
            point = frame.TransformPoint(path.Spine[pathNode]);
        }
        if (now - progressTime > 3.25f) return ReleasePath(now, stalled: true);
        if (now < vaultUntil) { steeringGoal = vaultLanding; walking = true; return true; }
        if (now >= useAfter && TryDoorInWay(position, point, now)) return true;
        Vector3 side = Vector3.Cross(Vector3.up, Flat(point - position).normalized);
        Vector3 lane = point + side * laneOffset;
        if (NavMesh.SamplePosition(lane - Vector3.up * .94f, out var surface, .48f, NavMesh.AllAreas))
            lane = surface.position + Vector3.up * .94f;
        // Check the next stride on the actual floor. A whole staircase can rise more than one step.
        Vector3 stride = Vector3.MoveTowards(position, lane, 1.4f);
        if (FacilityMap.Floor(stride, out var support, 2.5f)) stride.y = support.y + .95f;
        if (CanWalkDirect(position, stride, false, null)) { steeringGoal = lane; walking = true; }
        else if (Flat(point - position).sqrMagnitude > 1f && TryWiderLane(position, stride, side, point)) walking = true;
        else WalkToward(point, now);
        return true;
    }

    private void CheckJumpLanding(IFpcRole role, float now)
    {
        if (airbornePath == null || now - jumpStarted < .16f) return;
        Vector3 position = Player.Position;
        if (now - jumpStarted > 2.2f || Flat(position - takeoff).sqrMagnitude > 64f ||
            role.FpcModule.IsGrounded && Mathf.Abs(position.y - vaultLanding.y) < 1f)
        { airbornePath = null; return; }
        if (position.y >= Mathf.Min(takeoff.y, vaultLanding.y) - 1.15f) return;
        // The motor missed the recorded landing. Recover before dropping into the shaft.
        if (FacilityMap.StandingFloor(takeoff, out var floor, 2.6f) && Mathf.Abs(floor.y + .95f - takeoff.y) < .75f)
        {
            role.FpcModule.ServerOverridePosition(takeoff);
            failedPath = airbornePath;
            failedPathUntil = now + 15f;
            ReleasePath(now);
            walking = false;
            Input = Vector3.zero;
        }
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
        bool returnStairs = learnedPath?.Room == RoomName.EzGateA && pathDirection < 0;
        if (stalled) { failedPath = learnedPath; failedPathUntil = now + (returnStairs ? 1f : 15f); }
        learnedPath = null;
        vaultUntil = 0;
        nextLearnedPath = now + (stalled && returnStairs ? 1f : 2.5f);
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

    private static void LocateGateWindow(FacilityMap.Area room, float now)
    {
        room.WindowScanAfter = now + 2f;
        var opening = room.Room.transform.TransformPoint(new Vector3(0f, 1.43f, -2.73f));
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
