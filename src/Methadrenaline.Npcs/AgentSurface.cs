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

    private void WalkSurface(float now, Intent intent, bool evacuating, bool lookingForPanel = false)
    {
        Vector3 position = Player.Position;
        surfaceVisits[StreetCell(position)] = now;
        if (now >= surfaceScan)
        {
            surfaceScan = now + .8f;
            foreach (var edge in area!.Exits)
            {
                if (edge.Lift == null || surfaceLandings.Contains(edge)) continue;
                bool deploymentGate = IsAssignedGate(edge);
                Vector3 point = edge.LiftApproach ?? edge.Across(-1.4f);
                float gap = (point - position).sqrMagnitude;
                if (deploymentGate || gap < 16f || gap < 34f * 34f && ClearLine(Player.Camera.position, point + Vector3.up))
                    surfaceLandings.Add(edge);
            }
            if (evacuating && !knownEvacuation.HasValue)
            {
                foreach (var zone in Escape.EscapeZones)
                {
                    Vector3 near = zone.ClosestPoint(position);
                    if ((near - position).sqrMagnitude > 34f * 34f) continue;
                    near = Vector3.MoveTowards(near, zone.center, 2f);
                    if (NavMesh.SamplePosition(near, out var sample, 5f, NavMesh.AllAreas) &&
                        zone.Contains(sample.position + Vector3.up) &&
                        ClearLine(Player.Camera.position, sample.position + Vector3.up))
                    { knownEvacuation = sample.position; break; }
                }
            }
        }
        if (evacuating && knownEvacuation is { } exit && !RecentlyFailed(exit, now))
        { Set(intent, exit, true); return; }
        if (!evacuating && !lookingForPanel && surfaceLandings.Count > 0 && Advance(now, FacilityZone.Entrance, intent, true)) return;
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
                    !ClearLine(Player.Camera.position, hit.position + Vector3.up)) continue;
                surfaceVisits.TryGetValue(StreetCell(hit.position), out float last);
                float score = (last > 0 ? Mathf.Min(0f, (now - last) * .12f - 12f) : 3f) +
                    Vector3.Dot(direction, Player.Camera.forward) * 2f + profile.Range(0, 2.5f) + reach * .1f;
                if (score > best) (target, best) = (hit.position, score);
                break;
            }
        }
        foreach (var door in area!.InternalDoors)
        {
            if (!door || door.ActiveLocks != 0 || outdoorDoors.Contains(door) || !HasAccess(door.PermissionsPolicy, door)) continue;
            Vector3 threshold = door.transform.position;
            Vector3 approach = threshold - position;
            if (approach.sqrMagnitude > 18f * 18f || Mathf.Abs(approach.y) > 2.5f) continue;
            Vector3 inward = Flat(door.transform.forward).normalized;
            if (Vector3.Dot(approach, inward) < 0) inward = -inward;
            if (!ClearLine(Player.Camera.position, threshold - inward * 1.5f + Vector3.up) ||
                !FacilityMap.StandingFloor(threshold + inward * 2.5f, out var floor)) continue;
            outdoorDoors.Add(door);
            target = floor;
            break;
        }
        surfaceStep = target ?? RandomPoint(area!, now);
        surfaceUntil = now + (target.HasValue ? 9f : 3f);
        Set(intent, surfaceStep, true);
    }

    private static readonly float[] StreetSightDistances = { 14f, 8f, 4f };
}
