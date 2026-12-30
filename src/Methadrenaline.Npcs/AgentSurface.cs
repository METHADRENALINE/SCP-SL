using System.Collections.Generic;
using MapGeneration;
using UnityEngine;
using UnityEngine.AI;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly Dictionary<Vector2Int, float> surfaceVisits = new();
    private readonly HashSet<FacilityMap.Passage> surfaceLandings = new();
    private Vector3? surfaceStep, knownEvacuation;
    private readonly NavMeshPath escapePath = new();
    private readonly Vector3[] escapeCorners = new Vector3[128];
    private readonly Vector3[] escapeRoute = new Vector3[128];
    private int escapeCorner, escapeCount;
    private float escapeProgress, escapeGap, nextEscapeScan, bypassUntil;
    private float surfaceUntil, surfaceScan;
    private readonly HashSet<Interactables.Interobjects.DoorUtils.DoorVariant> outdoorDoors = new();

    private static Vector2Int StreetCell(Vector3 p) =>
        new(Mathf.RoundToInt(p.x / 6f), Mathf.RoundToInt(p.z / 6f));

    private bool IsAssignedGate(FacilityMap.Passage edge)
    {
        if (edge.Lift == null) return false;
        bool gateA = edge.Lift.AssignedGroup is Interactables.Interobjects.ElevatorGroup.GateA01 or Interactables.Interobjects.ElevatorGroup.GateA02;
        if (!gateA && edge.Lift.AssignedGroup != Interactables.Interobjects.ElevatorGroup.GateB) return false;
        return Player.Team switch
        {
            PlayerRoles.Team.ChaosInsurgency => gateA != alternateGate,
            PlayerRoles.Team.FoundationForces => gateA == alternateGate,
            _ => false
        };
    }

    private void ThinkSurfaceSurvivor(float now)
    {
        if (TryReprisal(now)) return;
        if (Player.IsSCP)
        {
            if (PlanScpAbility(now)) return;
            if (visibleEnemy != null && now >= observationStart)
            {
                Pursue(now, swift: true);
                return;
            }
        }
        else
        {
            if (TryCombat(now, allowFlight: true) || TryHeal(now)) return;
            if (Player.Role is PlayerRoles.RoleTypeId.ClassD or PlayerRoles.RoleTypeId.Scientist &&
                !Methadrenaline.Server.RoundParticipants.IsCouncilAgent(Player))
            {
                WalkSurface(now, Intent.Escape, true);
                return;
            }
        }
        if (now < forgetAt && Flat(memory - Player.Position).sqrMagnitude > 3f &&
            Service.Map.At(memory) == area)
        {
            Set(Intent.Search, memory, true);
            return;
        }
        WalkSurface(now, Intent.Patrol, false);
    }

    private void WalkSurface(float now, Intent intent, bool evacuating, bool enterFacility = false)
    {
        Vector3 position = Player.Position;
        surfaceVisits[StreetCell(position)] = now;
        if (now >= surfaceScan)
        {
            surfaceScan = now + .8f;
            foreach (var edge in area!.Exits)
            {
                if (edge.Lift == null || surfaceLandings.Contains(edge)) continue;
                Vector3 point = edge.LiftApproach ?? edge.Across(-1.4f);
                if (KnowsPassage(edge) || CanInspect(point + Vector3.up, 34f))
                {
                    noticed.Add(edge);
                    surfaceLandings.Add(edge);
                }
            }
            if (evacuating && now >= nextEscapeScan && (!knownEvacuation.HasValue || RecentlyFailed(knownEvacuation.Value, now)))
            {
                nextEscapeScan = now + 3f;
                knownEvacuation = FindEscapeDestination(position, now);
            }
        }
        if (evacuating && knownEvacuation is { } exit && !RecentlyFailed(exit, now))
        { Set(intent, exit, true); return; }
        if (enterFacility && surfaceLandings.Count > 0)
        {
            FacilityMap.Passage? assigned = null;
            float nearest = float.PositiveInfinity;
            foreach (var gate in surfaceLandings)
            {
                if (gate.From != area || !IsAssignedGate(gate) || float.IsPositiveInfinity(Passable(gate))) continue;
                float gap = (gate.Entrance - position).sqrMagnitude;
                if (gap < nearest) { nearest = gap; assigned = gate; }
            }
            if (assigned != null && (travel == null || travel.From != area || !IsAssignedGate(travel)))
            {
                travel = assigned;
                travelZone = FacilityZone.Entrance;
                travelClosest = float.PositiveInfinity;
                travelUntil = now + 32f;
                travelLimit = now + 85f;
            }
            if (Advance(now, FacilityZone.Entrance, intent, true)) return;
        }
        if (surfaceStep is { } next && now < surfaceUntil && !RecentlyFailed(next, now) && Flat(position - next).sqrMagnitude > 2f)
        { Set(intent, next, true); return; }
        float best = float.NegativeInfinity;
        Vector3? target = null;
        float angle = profile.Range(0, 30f);
        for (int i = 0; i < 12; i++)
        {
            Vector3 direction = Quaternion.Euler(0, angle + i * 30f, 0) * Vector3.forward;
            foreach (float reach in StreetSightDistances)
            {
                Vector3 probe = position + direction * reach;
                if (!NavMesh.SamplePosition(probe, out var hit, 3f, NavMesh.AllAreas) ||
                    Service.Map.At(hit.position + Vector3.up) != area || RecentlyFailed(hit.position, now) ||
                    !CanInspect(hit.position + Vector3.up, 18f)) continue;
                surfaceVisits.TryGetValue(StreetCell(hit.position), out float last);
                float score = (last > 0 ? Mathf.Min(0f, (now - last) * .12f - 12f) : 3f) +
                    Vector3.Dot(direction, Player.Camera.forward) * 2f + profile.Range(0, 2.5f) + reach * .1f;
                if (score > best) (target, best) = (hit.position, score);
                break;
            }
        }
        foreach (var door in area!.InternalDoors)
        {
            if (!door || HasBlockingLock(door) || outdoorDoors.Contains(door) || !HasAccess(door.PermissionsPolicy, door)) continue;
            Vector3 threshold = door.transform.position;
            Vector3 approach = threshold - position;
            if (approach.sqrMagnitude > 18f * 18f || Mathf.Abs(approach.y) > 2.5f) continue;
            Vector3 inward = Flat(door.transform.forward).normalized;
            if (Vector3.Dot(approach, inward) < 0) inward = -inward;
            if (!CanInspect(threshold - inward * 1.5f + Vector3.up, 18f) ||
                !FacilityMap.StandingFloor(threshold + inward * 2.5f, out var floor)) continue;
            outdoorDoors.Add(door);
            target = floor;
            break;
        }
        if (!target.HasValue) { LookAround(now); return; }
        surfaceStep = target;
        surfaceUntil = now + 9f;
        Set(intent, surfaceStep, true);
    }

    private Vector3? FindEscapeDestination(Vector3 position, float now)
    {
        escapeCount = escapeCorner = 0;
        escapeGap = float.PositiveInfinity;
        bypassUntil = 0;
        if (!FloorMesh(position, out var from)) return null;
        Vector3? best = null;
        float shortest = float.PositiveInfinity;
        foreach (var zone in Escape.EscapeZones)
        {
            var landmark = zone.ClosestPoint(Player.Camera.position);
            if (!CanInspect(landmark, 42f) && !CanInspect(zone.center, 42f)) continue;
            for (int i = 0; i < 9; i++)
            {
                Vector3 probe = zone.center;
                probe.x += ((i % 3) - 1) * zone.extents.x * .8f;
                probe.z += ((i / 3) - 1) * zone.extents.z * .8f;
                probe.y = Mathf.Clamp(position.y - .95f, zone.min.y, zone.max.y - .1f);
                if (!NavMesh.SamplePosition(probe, out var hit, Mathf.Max(3f, zone.extents.y), NavMesh.AllAreas) ||
                    !zone.Contains(hit.position + Vector3.up * .95f) || RecentlyFailed(hit.position, now)) continue;
                if (!NavMesh.CalculatePath(from.position, hit.position, NavMesh.AllAreas, escapePath) ||
                    escapePath.status == NavMeshPathStatus.PathInvalid) continue;
                int count = escapePath.GetCornersNonAlloc(escapeCorners);
                if (count == 0) continue;
                Vector3 end = escapeCorners[count - 1];
                if (!zone.Contains(end + Vector3.up * .95f) || RecentlyFailed(end, now)) continue;
                float length = 0;
                for (int j = 1; j < count; j++)
                    length += Vector3.Distance(escapeCorners[j - 1], escapeCorners[j]);
                if (length >= shortest) continue;
                shortest = length;
                best = end;
                System.Array.Copy(escapeCorners, escapeRoute, count);
                escapeCount = count;
                escapeCorner = count > 1 ? 1 : 0;
            }
        }
        return best;
    }

    private bool FollowEscapeRoute(Vector3 target, float now)
    {
        if (Intent is not (Intent.Escape or Intent.Escort) || area?.Room.Zone != FacilityZone.Surface ||
            knownEvacuation != target || escapeCorner >= escapeCount) return false;
        Vector3 position = Player.Position;
        Vector3 waypoint = escapeRoute[escapeCorner];
        float gap = Flat(waypoint - position).magnitude;
        while (gap < .7f && Mathf.Abs(position.y - .95f - waypoint.y) < 1.35f && escapeCorner + 1 < escapeCount)
        {
            waypoint = escapeRoute[++escapeCorner];
            gap = Flat(waypoint - position).magnitude;
            escapeGap = float.PositiveInfinity;
            bypassUntil = 0;
        }
        if (gap < escapeGap - .18f)
        {
            escapeGap = gap;
            escapeProgress = now;
        }
        if (now - escapeProgress > 3f && bypassUntil == 0)
            bypassUntil = now + 4f;
        if (bypassUntil > 0)
        {
            if (now >= bypassUntil)
            {
                knownEvacuation = null;
                return true;
            }
            WalkToward(waypoint, now);
            return true;
        }
        if (!TryDoorInWay(position, waypoint, now))
        {
            steeringGoal = waypoint;
            walking = true;
        }
        return true;
    }

    private static readonly float[] StreetSightDistances = { 14f, 8f, 4f };
}
