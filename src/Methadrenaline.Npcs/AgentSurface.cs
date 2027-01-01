using System.Collections.Generic;
using LabApi.Features.Wrappers;
using MapGeneration;
using UnityEngine;
using UnityEngine.AI;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly Dictionary<Vector3Int, float> surfaceVisits = new();
    private readonly Dictionary<Vector3Int, (Vector3 Point, float Seen)> streetOptions = new();
    private readonly HashSet<FacilityMap.Passage> surfaceLandings = new();
    private readonly SurfacePatrol surfacePatrol = new();
    private Vector3 patrolPoint;
    private float patrolAfter;
    private Vector3? surfaceStep, knownEvacuation;
    private readonly NavMeshPath escapePath = new();
    private readonly Vector3[] escapeCorners = new Vector3[128];
    private readonly Vector3[] escapeRoute = new Vector3[128];
    private int escapeCorner, escapeCount;
    private float escapeProgress, escapeGap, nextEscapeScan, bypassUntil;
    private float surfaceUntil, surfaceScan, landmarkUntil;
    private float approachBest, approachDeadline;
    private readonly HashSet<Interactables.Interobjects.DoorUtils.DoorVariant> outdoorDoors = new();

    private static Vector3Int StreetCell(Vector3 p) =>
        new(Mathf.RoundToInt(p.x / 6f), Mathf.RoundToInt(p.y / 4f), Mathf.RoundToInt(p.z / 6f));

    private bool DeployAtA => (Player.Team == PlayerRoles.Team.ChaosInsurgency) != alternateGate;

    private bool IsAssignedGate(FacilityMap.Passage edge)
    {
        if (edge.Lift == null) return false;
        bool gateA = edge.Lift.AssignedGroup is Interactables.Interobjects.ElevatorGroup.GateA01 or Interactables.Interobjects.ElevatorGroup.GateA02;
        if (!gateA && edge.Lift.AssignedGroup != Interactables.Interobjects.ElevatorGroup.GateB) return false;
        return Soldier && gateA == DeployAtA;
    }

    private bool ApproachSurfaceLandmark(float now, Intent intent, bool escape)
    {
        if (area?.Room.Name != RoomName.Outside) return false;
        var frame = area.Room.transform;
        var approach = escape ? new Vector3(124f + profile.Bias, -11f, 22f) :
            DeployAtA ? new Vector3(profile.Bias * 7f, .95f, .45f) :
            new Vector3(64f + profile.Bias, -4.3f, -36f);
        var point = frame.TransformPoint(approach);
        if (RecentlyFailed(point, now)) return false;
        var delta = point - Player.Position;
        if (!escape)
        {
            float distance = SurfaceDistance(frame, Player.Position, point);
            if (approachDeadline == 0 || distance < approachBest - 2f)
            {
                approachBest = distance;
                approachDeadline = now + profile.Range(8f, 13f);
            }
            else if (now >= approachDeadline)
            {
                ForgetGoal(point, now, "gate_approach");
                approachDeadline = 0;
                landmarkUntil = 0;
                surfaceStep = null;
                travel = null;
                RefreshRoute();
                return false;
            }
        }
        if (landmarkUntil > 0 && now >= landmarkUntil)
        {
            if (now < landmarkUntil + 6f) return false;
            landmarkUntil = 0;
        }
        if (delta.sqrMagnitude < 12f)
        {
            if (landmarkUntil == 0) landmarkUntil = now + 4f;
            var forward = escape || !DeployAtA ? frame.forward : frame.right * profile.Bias;
            Set(intent, point, true, aim: point + forward * 3f + Vector3.up * .45f);
        }
        else
        {
            landmarkUntil = 0;
            Set(intent, point, true);
        }
        return true;
    }

    private Vector3 WarheadEntrance()
    {
        var entry = RoomTrails.Surface.Points[0];
        return area!.Room.transform.TransformPoint(new Vector3(entry.X + .32f * profile.Bias, entry.Y, entry.Z));
    }

    private bool ApproachWarheadPanel(float now)
    {
        var entry = WarheadEntrance();
        var frame = area!.Room.transform;
        float distance = SurfaceDistance(frame, Player.Position, entry);
        if (distance < 12f && TryScoutRoom(RoomTrails.Surface, now)) return true;
        if (triedTrail || RecentlyFailed(entry, now) || !warheadDecision.MakingProgress(distance, now))
            return PauseWarheadSearch(now);
        Set(Intent.Objective, entry, true, aim: distance < 3f ? entry + frame.forward * 4f : null);
        return true;
    }

    private bool LeaveWarheadPanel(float now)
    {
        if (now >= leavePanelUntil || Player.IsDisarmed || visibleEnemy != null || now < threatenUntil)
            return false;
        if (Player.CurrentItem is null or KeycardItem && FindGun() is { } gun) Equip(gun, now);
        var entry = WarheadEntrance();
        if ((Player.Position - entry).sqrMagnitude < 3f || RecentlyFailed(entry, now))
        {
            leavePanelUntil = 0;
            return false;
        }
        Set(Intent.Retreat, entry, true, aim: now < watchPanelExitUntil ? entry + area!.Room.transform.forward * 11f : null);
        return true;
    }

    private void ThinkSurfaceSurvivor(float now)
    {
        returnToPanel = false;
        if (TryReprisal(now) || TryCaution(now)) return;
        if (Player.IsHuman && !Player.IsDisarmed && ContinueDefense(now)) return;
        if (Player.IsSCP)
        {
            if (PlanScpAbility(now)) return;
            if (visibleEnemy != null && now >= observationStart || TrackingPrey(now))
            {
                Pursue(now, swift: true);
                return;
            }
        }
        else
        {
            if (TryCombat(now, allowFlight: true)) return;
            if (Cries.Hunting && visibleEnemy == null && !Player.IsDisarmed)
            {
                if (TryPrepareMicro(now)) return;
                if (FindGun(againstScp: true) == null && !HasSpecialWeapon() && TryLoot(now, false)) return;
            }
            if (TryHeal(now) || LeaveWarheadPanel(now)) return;
            if (!Cries.Hunting && Player.Role is PlayerRoles.RoleTypeId.ClassD or PlayerRoles.RoleTypeId.Scientist &&
                !Methadrenaline.Server.RoundParticipants.IsCouncilAgent(Player))
            {
                WalkSurface(now, Intent.Escape, true);
                return;
            }
        }
        if (stepMemory && now < forgetAt &&
            (surfaceVisits.TryGetValue(StreetCell(memory), out var visitedAt) &&
             now - visitedAt < 12f - profile.Curiosity * 7f ||
             DistractingSteps(memory - Player.Position, now) ||
             !surfacePatrol.InvestigateSteps(now, forgetAt, profile.Curiosity)))
            forgetAt = 0;
        if (now < forgetAt && !RecentlyFailed(memory, now) &&
            (Flat(memory - Player.Position).sqrMagnitude > 3f || Cries.Hunting && Mathf.Abs(memory.y - Player.Position.y) > 2f) &&
            Service.Map.At(memory) == area)
        {
            surfaceVisits[StreetCell(Player.Position)] = now;
            Set(Intent.Search, memory, true);
            return;
        }
        if (!SweepSurface(now)) WalkSurface(now, Intent.Patrol, false);
    }

    private bool SweepSurface(float now)
    {
        if (area?.Room.Name != RoomName.Outside || now < patrolAfter) return false;
        var position = Player.Position;
        surfaceVisits[StreetCell(position)] = now;
        if (surfacePatrol.Active >= 0)
        {
            if (RecentlyFailed(patrolPoint, now)) surfacePatrol.Block(now);
            else if (surfacePatrol.Continue(SurfaceDistance(area.Room.transform, position, patrolPoint), now))
            {
                Set(Intent.Patrol, patrolPoint, true);
                return true;
            }
            else
            {
                surfaceStep = null;
                patrolAfter = now + profile.Range(2f, 4f + 3f * profile.Curiosity);
                return false;
            }
        }
        var frame = area.Room.transform;
        var local = frame.InverseTransformPoint(position);
        var here = new TrailPoint(local.x, local.y, local.z);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            int index = surfacePatrol.Choose(here, now, profile.Curiosity, profile.Boldness, random);
            if (index < 0) break;
            var site = SurfacePatrol.Landmarks[index];
            var probe = frame.TransformPoint(new Vector3(site.X + profile.Range(-1.5f, 1.5f),
                site.Y - .95f, site.Z + profile.Range(-1.5f, 1.5f)));
            if (!NavMesh.SamplePosition(probe, out var hit, 3.5f, NavMesh.AllAreas) ||
                Mathf.Abs(probe.y - hit.position.y) > 1.35f || Service.Map.At(hit.position + Vector3.up) != area ||
                RecentlyFailed(hit.position + Vector3.up * .95f, now))
            {
                surfacePatrol.Block(now);
                continue;
            }
            patrolPoint = hit.position + Vector3.up * .95f;
            surfaceStep = null;
            Set(Intent.Patrol, patrolPoint, true);
            return true;
        }
        patrolAfter = now + profile.Range(2f, 4f);
        return false;
    }

    private static float SurfaceDistance(Transform frame, Vector3 position, Vector3 target)
    {
        var local = frame.InverseTransformPoint(position);
        var end = frame.InverseTransformPoint(target);
        return SurfacePatrol.Distance(new TrailPoint(local.x, local.y, local.z), new TrailPoint(end.x, end.y, end.z));
    }

    private void WalkSurface(float now, Intent intent, bool evacuating, bool enterFacility = false)
    {
        Vector3 position = Player.Position;
        var cell = StreetCell(position);
        surfaceVisits[cell] = now;
        streetOptions.Remove(cell);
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
        if (evacuating && ApproachSurfaceLandmark(now, intent, true)) return;
        if (enterFacility && !WarheadWarning && !AlphaWarheadController.Detonated)
        {
            if (travel is { Lift: not null } && travel.From == area && travelZone == FacilityZone.Entrance &&
                now < travelUntil && !float.IsPositiveInfinity(Passable(travel)) &&
                Advance(now, FacilityZone.Entrance, intent, true)) return;
            FacilityMap.Passage? assigned = null;
            bool blocked = false;
            float nearest = float.PositiveInfinity;
            foreach (var gate in surfaceLandings)
            {
                if (gate.From != area || !IsAssignedGate(gate)) continue;
                if (float.IsPositiveInfinity(Passable(gate))) { blocked = true; continue; }
                float gap = (gate.Entrance - position).sqrMagnitude;
                if (gap < nearest) { nearest = gap; assigned = gate; }
            }
            if (assigned == null && Soldier && !blocked && ApproachSurfaceLandmark(now, intent, false)) return;
            if (assigned != null) landmarkUntil = approachDeadline = 0;
            if (assigned != null && (travel == null || travel.From != area || !IsAssignedGate(travel) || float.IsPositiveInfinity(Passable(travel))))
            {
                travel = assigned;
                travelZone = FacilityZone.Entrance;
                travelClosest = float.PositiveInfinity;
                travelUntil = now + 32f;
                travelLimit = now + 85f;
            }
            if (surfaceLandings.Count > 0 && Advance(now, FacilityZone.Entrance, intent, true)) return;
        }
        if (surfaceStep is { } next && now < surfaceUntil && !RecentlyFailed(next, now) && Flat(position - next).sqrMagnitude > 2f)
        { Set(intent, next, true); return; }
        float best = float.NegativeInfinity;
        Vector3? target = null;
        bool patrol = !evacuating && !enterFacility;
        float view = patrol ? Mathf.Min(36f, SightRange()) : 18f;
        float angle = profile.Range(0, 30f);
        for (int i = 0; i < 12; i++)
        {
            Vector3 direction = Quaternion.Euler(0, angle + i * 30f, 0) * Vector3.forward;
            if (Vector3.Dot(direction, Player.Camera.forward) < .1f) continue;
            foreach (float reach in StreetSightDistances)
            {
                if (reach > view) continue;
                Vector3 probe = position + direction * reach;
                if (!NavMesh.SamplePosition(probe, out var hit, 3f, NavMesh.AllAreas) ||
                    Service.Map.At(hit.position + Vector3.up) != area || RecentlyFailed(hit.position, now) ||
                    !CanInspect(hit.position + Vector3.up, view)) continue;
                var ahead = StreetCell(hit.position + Vector3.up * .95f);
                surfaceVisits.TryGetValue(ahead, out float last);
                if (patrol && last == 0 && ahead != cell) streetOptions[ahead] = (hit.position, now);
                float score = (last > 0 ? Mathf.Min(0f, (now - last) * .12f - 12f) : 3f) +
                    Vector3.Dot(direction, Player.Camera.forward) * 2f + profile.Range(0, 2.5f) + reach * .1f;
                if (patrol) score -= Crowding(hit.position) * (1f + profile.Curiosity);
                if (score > best) (target, best) = (hit.position, score);
                break;
            }
        }
        if (patrol && best < 4f)
        {
            foreach (var option in streetOptions)
            {
                var (point, seen) = option.Value;
                if (now - seen > 75f || surfaceVisits.ContainsKey(option.Key) || RecentlyFailed(point, now)) continue;
                float distance = Flat(point - position).magnitude;
                if (distance < 4f || distance > 48f) continue;
                float score = 6f - distance * .07f + profile.Range(0f, 2f);
                if (score > best) (target, best) = (point, score);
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
                ForgetGoal(target, now, "escape_path");
                knownEvacuation = null;
                nextEscapeScan = 0;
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

    private static readonly float[] StreetSightDistances = { 33f, 23f, 14f, 8f, 4f };
}
