using System;
using System.Collections.Generic;
using System.Linq;
using Interactables.Interobjects;
using BreakableDoor = Interactables.Interobjects.BreakableDoor;
using ElevatorDoor = Interactables.Interobjects.ElevatorDoor;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using MapGeneration;
using Methadrenaline.Server;
using PlayerRoles.FirstPersonControl;
using SwiftArcadeMode.Features.Humans.Perks;
using UnityEngine;
using UnityEngine.AI;

namespace Methadrenaline.Npcs;

internal sealed class FacilityMap : IDisposable
{
    internal sealed class Area(RoomIdentifier room, int index, Vector3 center)
    {
        internal readonly RoomIdentifier Room = room;
        internal readonly int Index = index;
        internal readonly List<Passage> Exits = new();
        internal readonly List<DoorVariant> InternalDoors = new();
        internal DoorVariant? CandyLabDoor, CheckpointArmory;
        internal BreakableWindow? CheckpointWindow;
        internal readonly List<Pickup> Loot = new();
        internal readonly List<LockerChamber> Storage = new();
        internal readonly List<Vector3> PocketExits = new();
        internal readonly List<Transform> WarheadDisplays = new();
        internal readonly List<Transform> LightDisplays = new();
        internal TeslaGate? Tesla;
        internal BreakableWindow? RecontainmentGlass;
        internal BreakableWindow? GateWindow;
        internal float WindowScanAfter;
        internal Agent? WindowShooter;
        internal float WindowClaimUntil;
        internal readonly List<Vector3> Places = new();
        internal readonly List<float> Concealment = new();
        internal bool Surveyed;
        internal readonly Vector3 Center = center;
    }

    internal sealed class Passage(Area from, Area to, DoorVariant? door, ElevatorChamber? lift = null, ElevatorDoor? destination = null)
    {
        internal readonly Area From = from, To = to;
        internal readonly DoorVariant? Door = door;
        internal readonly ElevatorChamber? Lift = lift;
        internal readonly bool OpenShaft = lift != null && lift.GetComponent<ElevatorSquish>() != null;
        internal readonly ElevatorDoor? Destination = destination;
        internal Transform? Opening, Sign;
        internal Vector3? LiftApproach;
        internal Vector3? LiftExit;
        internal Vector3? PassageNormal;
        internal Vector3 Entrance => Door != null ? Door.transform.position : Opening != null ? Opening.position : (From.Center + To.Center) * .5f;

        internal Vector3 Across(float distance)
        {
            if (Door is ElevatorDoor liftDoor) return Offset(liftDoor, From, -distance);
            if (PassageNormal is { } normal) return Entrance + normal * distance;
            Vector3 direction = Door != null ? Door.transform.forward : Opening != null ? Opening.forward : To.Center - From.Center;
            if (Vector3.Dot(direction, To.Center - From.Center) < 0f) direction = -direction;
            direction.y = 0;
            return Entrance + direction.normalized * distance;
        }

        internal Vector3 LandingExit => LiftExit ?? (Destination == null ? To.Center : Offset(Destination, To, 2f));

        internal static Vector3 Offset(ElevatorDoor door, Area outside, float distance)
        {
            Vector3 direction = door.transform.position - door.TargetPosition;
            direction.y = 0;
            if (direction.sqrMagnitude < .04f)
            {
                direction = door.transform.forward;
                if (Vector3.Dot(direction, outside.Center - door.transform.position) < 0f) direction = -direction;
                direction.y = 0;
            }
            return door.transform.position + direction.normalized * distance;
        }
    }

    private sealed class Bake(NavMeshData data, AsyncOperation work)
    {
        internal readonly NavMeshData Data = data;
        internal readonly AsyncOperation Work = work;
    }

    private readonly Dictionary<(ElevatorDoor, ElevatorDoor), Passage> liftPassages = new();
    private readonly Dictionary<RoomIdentifier, Area> rooms = new();
    private readonly Dictionary<RoomIdentifier, Area[]> floors = new();
    private readonly List<Area> areas = new();
    private readonly List<(NavMeshData Data, NavMeshDataInstance Instance)> meshes = new();
    private readonly Queue<Bounds> outstanding = new();
    private readonly HashSet<Collider> doors = new();
    private readonly List<(DoorVariant Door, NavMeshObstacle Obstacle)> rampShortcuts = new();
    private readonly Dictionary<DoorVariant, Interactables.Interobjects.CheckpointDoor> checkpointPanels = new();

    internal DoorVariant ReaderFor(DoorVariant door) =>
        checkpointPanels.TryGetValue(door, out var panel) ? panel : door;
    private Bake? pending;
    private float[] costs = Array.Empty<float>();
    private Passage?[] first = Array.Empty<Passage?>();
    private bool[] expanded = Array.Empty<bool>();
    private int failed;
    private int nextSurvey;
    internal int RoomCount => areas.Count;
    internal int MeshCount => meshes.Count;
    internal bool IsBaking => pending != null || outstanding.Count != 0;
    internal int PassageCount => areas.Sum(area => area.Exits.Count);
    internal int LiftPassageCount => areas.Sum(area => area.Exits.Count(edge => edge.Lift != null));

    internal void Rebuild()
    {
        Dispose();
        foreach (var room in RoomIdentifier.AllRoomIdentifiers)
        {
            if (!room) continue;
            var area = new Area(room, areas.Count, room.transform.position);
            if (room.Name == RoomName.Pocket)
                foreach (var exit in room.GetComponentsInChildren<PocketDimensionTeleport>())
                    area.PocketExits.Add(exit.transform.position);
            areas.Add(rooms[room] = area);
        }

        var lifts = ElevatorChamber.AllChambers.ToArray();
        foreach (var group in lifts.SelectMany(lift => lift.FloorDoors)
                     .SelectMany(door => door.Rooms.Where(room => room && rooms.ContainsKey(room))
                         .Select(room => (Room: room, Door: door)))
                     .GroupBy(stop => stop.Room))
        {
            var stops = group.Select(stop => stop.Door).OrderBy(door => door.transform.position.y).ToArray();
            if (group.Key.Zone == FacilityZone.Surface || !stops.GroupBy(stop => stop.Chamber).Any(bank =>
                bank.Max(stop => stop.transform.position.y) - bank.Min(stop => stop.transform.position.y) >= 3f)) continue;
            var original = rooms[group.Key];
            var positions = new List<Vector3>();
            foreach (var stop in stops)
            {
                Vector3 position = stop.transform.position;
                if (positions.Count == 0 || position.y - positions[positions.Count - 1].y >= 3f)
                    positions.Add(position);
            }
            Vector3 main = positions.OrderBy(position => Mathf.Abs(position.y - original.Center.y)).First();
            var levels = new List<Area> { original };
            foreach (Vector3 position in positions)
            {
                if (position == main) continue;
                var level = new Area(group.Key, areas.Count, position);
                levels.Add(level);
                areas.Add(level);
            }
            floors.Add(group.Key, levels.ToArray());
        }
        foreach (var locker in Locker.List)
        foreach (var chamber in locker.Chambers)
            if (chamber.Base) At(chamber.Base.transform.position)?.Storage.Add(chamber);

        foreach (var gate in TeslaGate.AllGates)
            if (gate && At(gate.transform.position + Vector3.up) is { } area) area.Tesla = gate;

        var recontainer = UnityEngine.Object.FindAnyObjectByType<PlayerRoles.PlayableScps.Scp079.Scp079Recontainer>();
        if (recontainer && HarmonyLib.AccessTools.Field(recontainer!.GetType(), "_activatorGlass")?.GetValue(recontainer) is BreakableWindow glass &&
            At(glass.CenterOfMass) is { } controlRoom) controlRoom.RecontainmentGlass = glass;

        foreach (var door in DoorVariant.AllDoors)
            if (door is Interactables.Interobjects.CheckpointDoor checkpoint && checkpoint.SubDoors != null)
                foreach (var leaf in checkpoint.SubDoors)
                    if (leaf) checkpointPanels[leaf] = checkpoint;
        foreach (var wrapper in Door.List)
        {
            var door = wrapper.Base;
            if (door == null) continue;
            foreach (var collider in door.GetComponentsInChildren<Collider>(true)) doors.Add(collider);
            if (door is ElevatorDoor || door is Interactables.Interobjects.CheckpointDoor { SubDoors.Length: > 0 }) continue;
            Vector3 position = door.transform.position;
            var adjacent = door.Rooms.Select(room => At(room, position)).Where(area => area != null).Distinct().ToList();
            if (adjacent.Count < 2)
            {
                foreach (float side in new[] { -1.35f, 1.35f })
                {
                    var area = At(position + door.transform.forward * side + Vector3.up);
                    if (area != null && !adjacent.Contains(area)) adjacent.Add(area);
                }
            }
            if (adjacent.Count == 2) Link(adjacent[0]!, adjacent[1]!, door, door);
            else if (adjacent.Count == 1)
            {
                var owner = adjacent[0]!;
                owner.InternalDoors.Add(door);
                if (owner.Room.Name == RoomName.HczCheckpointToEntranceZone && door is BreakableDoor &&
                    ReaderFor(door) == door && door.PermissionsPolicy.RequiredPermissions != 0)
                {
                    owner.CheckpointArmory = door;
                    foreach (var window in Window.List)
                        if (!window.IsDestroyed && At(window.Base.CenterOfMass) == owner)
                        {
                            owner.CheckpointWindow = window.Base;
                            break;
                        }
                }
                if (owner.Room.Name == RoomName.Lcz330 && wrapper.DoorName == LabApi.Features.Enums.DoorName.Lcz330)
                    owner.CandyLabDoor = door;
                if (owner.Room.Name == RoomName.HczRampTunnel && door is BreakableDoor shortcut)
                {
                    var barrier = new GameObject("Ramp shortcut clearance");
                    barrier.transform.SetParent(door.transform, false);
                    var obstacle = barrier.AddComponent<NavMeshObstacle>();
                    obstacle.shape = NavMeshObstacleShape.Box;
                    obstacle.center = Vector3.up * 1.1f;
                    obstacle.size = new Vector3(1.55f, 2.2f, .35f);
                    obstacle.carving = true;
                    obstacle.enabled = !door.TargetState && !shortcut.IsDestroyed;
                    rampShortcuts.Add((door, obstacle));
                }
            }
        }

        foreach (var lift in lifts)
        {
            var stops = lift.FloorDoors.Select(door => (Door: door, Area: Landing(door)))
                .Where(stop => stop.Area != null).ToArray();
            for (int i = 0; i < stops.Length; i++)
            for (int j = i + 1; j < stops.Length; j++)
                Link(stops[i].Area!, stops[j].Area!, stops[i].Door, stops[j].Door, lift);
        }
        foreach (var area in areas)
        foreach (var edge in area.Exits)
        {
            if (edge.Door is not ElevatorDoor door || edge.Destination is not { } arrival) continue;
            liftPassages[(door, arrival)] = edge;
            edge.LiftApproach = FindLandingFloor(door, area, 1.45f);
            edge.LiftExit = FindLandingFloor(arrival, edge.To, 2f);
        }

        foreach (var connector in RoomConnector.AllConnectors)
        {
            if (!connector || connector.GetComponentInParent<DoorVariant>() != null || connector.Rooms is not { Length: 2 } pair) continue;
            var a = At(pair[0], connector.transform.position);
            var b = At(pair[1], connector.transform.position);
            if (a == null || b == null || a == b || a.Exits.Any(edge => edge.To == b)) continue;
            a.Exits.Add(new Passage(a, b, null) { Opening = connector.transform });
            b.Exits.Add(new Passage(b, a, null) { Opening = connector.transform });
        }

        foreach (var area in areas)
        foreach (var neighbor in area.Room.ConnectedRooms)
        {
            if (!neighbor || !rooms.TryGetValue(neighbor, out var other) ||
                area != At(area.Room, other.Center) || area.Exits.Any(e => e.To.Room == neighbor)) continue;
            other = At(neighbor, area.Center)!;
            if (Mathf.Abs(area.Center.y - other.Center.y) < 3f)
                area.Exits.Add(new Passage(area, other, null));
        }

        foreach (var area in areas)
        foreach (var edge in area.Exits)
        {
            if (edge.Lift != null || (edge.Door == null && edge.Opening == null)) continue;
            Vector3 forward = edge.Door != null ? edge.Door.transform.forward : edge.Opening!.forward;
            forward = Vector3.ProjectOnPlane(forward, Vector3.up).normalized;
            Vector3 point = edge.Entrance + Vector3.up;
            var positive = At(point + forward * 1.4f);
            var negative = At(point - forward * 1.4f);
            if (positive == edge.To && negative != edge.To || negative == area && positive != area)
                edge.PassageNormal = forward;
            else if (negative == edge.To && positive != edge.To || positive == area && negative != area)
                edge.PassageNormal = -forward;
        }

        foreach (var label in LCZ_Label.AllLabels)
        {
            if (!label || !label.chRend || !label.numRend || !label.chRend.sharedMaterial) continue;
            var marker = label.transform;
            var destination = At(marker.position + marker.forward * 8f);
            if (destination?.Room.Zone != FacilityZone.LightContainment) continue;
            foreach (var back in destination.Exits)
            {
                if (back.Door == null || (marker.position - back.Entrance).sqrMagnitude > 23f) continue;
                foreach (var entry in back.To.Exits)
                    if (entry.To == destination && entry.Door == back.Door) entry.Sign = marker;
            }
        }
        foreach (var display in UnityEngine.Object.FindObjectsByType<AlphaWarheadScreen>(FindObjectsSortMode.None))
            At(display.transform.position)?.WarheadDisplays.Add(display.transform);
        foreach (var display in UnityEngine.Object.FindObjectsByType<LightContainmentZoneDecontamination.DecontaminationElevatorScreen>(FindObjectsSortMode.None))
            At(display.transform.position)?.LightDisplays.Add(display.transform);

        foreach (var group in areas.GroupBy(a => a.Room.Zone))
        {
            var bounds = group.First().Room.WorldspaceBounds;
            foreach (var area in group) bounds.Encapsulate(area.Room.WorldspaceBounds);
            foreach (var room in group.Select(area => area.Room).Distinct())
            {
                if (!floors.ContainsKey(room)) continue;
                foreach (var collider in room.GetComponentsInChildren<Collider>())
                    if (collider.enabled && !collider.isTrigger && !collider.attachedRigidbody &&
                        (FpcStateProcessor.Mask & (1 << collider.gameObject.layer)) != 0)
                        bounds.Encapsulate(collider.bounds);
            }
            foreach (var area in group) bounds.Encapsulate(area.Center);
            bounds.Expand(new Vector3(12, 12, 12));
            outstanding.Enqueue(bounds);
        }
        costs = new float[areas.Count];
        first = new Passage?[areas.Count];
        expanded = new bool[areas.Count];
    }

    internal Passage? PassengerRoute(ElevatorChamber cabin)
    {
        var from = cabin.PreviousDoor;
        var to = cabin.DestinationDoor;
        return from != null && to != null && liftPassages.TryGetValue((from, to), out var edge) ? edge : null;
    }

    private Area? Landing(ElevatorDoor door)
    {
        var transform = door.transform;
        Vector3 position = transform.position;
        var registered = door.Rooms.Select(room => At(room, position)).Where(area => area != null)
            .OrderBy(area => (area!.Center - position).sqrMagnitude).FirstOrDefault();
        return registered ?? At(position) ?? At(position - transform.forward * 1.5f) ?? At(position + transform.forward * 1.5f);
    }

    private static void Link(Area a, Area b, DoorVariant? doorA, DoorVariant? doorB, ElevatorChamber? lift = null)
    {
        if (a == b) return;
        a.Exits.Add(new Passage(a, b, doorA, lift, doorB as ElevatorDoor));
        b.Exits.Add(new Passage(b, a, doorB, lift, doorA as ElevatorDoor));
    }

    internal void RefreshLoot()
    {
        foreach (var area in areas) area.Loot.Clear();
        bool perks = RoundParticipants.HasPerks;
        foreach (var pickup in Pickup.List)
        {
            if (pickup.IsDestroyed || !pickup.IsSpawned) continue;
            if (pickup.Type == ItemType.Coin
                ? perks && PerkSpawner.PerkPickups.ContainsKey(pickup.Serial)
                : UsefulLoot.IsUseful(pickup.Type))
                At(pickup.Position)?.Loot.Add(pickup);
        }
    }

    internal void UpdateBake()
    {
        foreach (var (door, obstacle) in rampShortcuts)
        {
            if (!obstacle) continue;
            bool closed = door && door is BreakableDoor { IsDestroyed: false } && door.GetExactState() < .8f;
            if (obstacle.enabled != closed) obstacle.enabled = closed;
        }
        if (pending != null)
        {
            if (!pending.Work.isDone) return;
            var instance = NavMesh.AddNavMeshData(pending.Data);
            if (instance.valid && pending.Data.sourceBounds.size.sqrMagnitude > .1f) meshes.Add((pending.Data, instance));
            else
            {
                if (instance.valid) instance.Remove();
                UnityEngine.Object.Destroy(pending.Data);
                failed++;
            }
            pending = null;
            foreach (var room in areas)
            {
                room.Places.Clear();
                room.Concealment.Clear();
                room.Surveyed = false;
            }
        }
        if (outstanding.Count == 0)
        {
            int end = Math.Min(nextSurvey + 4, areas.Count);
            while (nextSurvey < end) Places(areas[nextSurvey++]);
            return;
        }

        var bounds = outstanding.Dequeue();
        var sources = new List<NavMeshBuildSource>();
        NavMeshBuilder.CollectSources(bounds, FpcStateProcessor.Mask, NavMeshCollectGeometry.PhysicsColliders,
            0, new List<NavMeshBuildMarkup>(), sources);
        sources.RemoveAll(source => source.component is Behaviour behaviour && !behaviour.enabled ||
            source.component is Collider c && (doors.Contains(c) || c.isTrigger || c.attachedRigidbody != null ||
            c.GetComponentInParent<ReferenceHub>() != null));
        if (sources.Count == 0) { failed++; return; }

        var settings = NavMesh.GetSettingsByIndex(0);
        if (settings.agentTypeID == -1) { failed++; return; }
        settings.agentRadius = .27f;
        settings.agentHeight = 1.65f;
        settings.agentClimb = .36f;
        settings.agentSlope = 46f;
        settings.minRegionArea = .35f;
        settings.overrideVoxelSize = true;
        settings.voxelSize = .18f;
        settings.overrideTileSize = true;
        settings.tileSize = 96;
        var data = new NavMeshData(settings.agentTypeID);
        pending = new Bake(data, NavMeshBuilder.UpdateNavMeshDataAsync(data, settings, sources, bounds));
    }

    internal string Status => $"rooms={RoomCount}; passages={PassageCount}; lift_passages={LiftPassageCount}; navmeshes={MeshCount}; baking={IsBaking}; bake_failures={failed}";

    private Area? At(RoomIdentifier? room, Vector3 point)
    {
        if (!room || !rooms.TryGetValue(room!, out var area)) return null;
        if (!floors.TryGetValue(room!, out var levels)) return area;
        float distance = Mathf.Abs(point.y - area.Center.y);
        foreach (var level in levels)
        {
            float difference = Mathf.Abs(point.y - level.Center.y);
            if (difference < distance) (area, distance) = (level, difference);
        }
        return area;
    }

    internal Area? At(Player player) => At(player.Position) ?? At(player.Room?.Base, player.Position);
    internal Area? At(Vector3 point) => At(Room.GetRoomAtPosition(point)?.Base, point);

    internal static bool Floor(Vector3 near, out Vector3 floor, float depth = 4f)
    {
        if (Physics.Raycast(near + Vector3.up * .8f, Vector3.down, out var hit, depth,
                FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) && hit.normal.y > .65f)
        {
            floor = hit.point;
            return true;
        }
        floor = near;
        return false;
    }

    internal static bool StandingFloor(Vector3 near, out Vector3 floor, float depth = 3.8f) =>
        Floor(near, out floor, depth) && !Physics.CheckCapsule(floor + Vector3.up * .32f,
            floor + Vector3.up * 1.48f, .22f, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore);

    private Vector3? FindLandingFloor(ElevatorDoor door, Area area, float distance)
    {
        Vector3 outside = Passage.Offset(door, area, distance);
        Vector3 outward = (outside - door.transform.position).normalized;
        Vector3 lateral = Vector3.Cross(Vector3.up, outward);
        for (int step = 0; step <= 2; step++)
        for (int side = 0; side < 3; side++)
        {
            float offset = side == 0 ? 0f : side == 1 ? .56f : -.56f;
            Vector3 point = outside + outward * (.55f * step) + lateral * offset;
            if (StandingFloor(point, out var floor) && Mathf.Abs(floor.y - door.transform.position.y) < 1.25f &&
                At(floor + Vector3.up) == area) return floor;
        }
        return null;
    }

    internal IReadOnlyList<Vector3> Places(Area area)
    {
        if (area.Surveyed) return area.Places;
        area.Surveyed = true;
        Add(area.Center);
        foreach (var exit in area.Exits) Add(exit.Across(-1.5f));
        if (area.Room.Name == RoomName.HczWarhead && area.Exits.Count > 0 && area.Exits.TrueForAll(e => e.Lift != null))
        {
            foreach (var exit in area.Exits)
            {
                Vector3 opening = exit.Entrance;
                Vector3 inward = Vector3.ProjectOnPlane(exit.Across(-1f) - opening, Vector3.up).normalized;
                Vector3 across = Vector3.Cross(Vector3.up, inward);
                for (int depth = 4; depth <= 32; depth += 4)
                for (int lane = -1; lane <= 1; lane++)
                    Add(opening + inward * depth + across * (lane * 3f));
            }
        }
        foreach (var exit in area.PocketExits) Add(exit);
        foreach (var door in area.InternalDoors)
        {
            Add(door.transform.position + door.transform.forward * 1.65f);
            Add(door.transform.position - door.transform.forward * 1.65f);
        }
        var bounds = area.Room.WorldspaceBounds;
        var extent = bounds.extents;
        for (int i = 1; i <= 22; i++)
        {
            float x = (Mathf.Repeat(i * .618034f, 1) - .5f) * Mathf.Min(22f, extent.x * 1.6f);
            float z = (Mathf.Repeat(i * .38197f + i * i * .07986f, 1) - .5f) * Mathf.Min(22f, extent.z * 1.6f);
            Add(area.Center + new Vector3(x, 0, z));
        }
        return area.Places;

        void Add(Vector3 position)
        {
            if (NavMesh.SamplePosition(position + Vector3.up * .2f, out var sample, 2.2f, NavMesh.AllAreas))
                position = sample.position;
            else if (!StandingFloor(position, out position)) return;
            if (At(position + Vector3.up) != area || area.Places.Any(p => (p - position).sqrMagnitude < 2.25f)) return;
            if (Agent.InOpenShaft(area, position)) return;
            area.Places.Add(position);
            area.Concealment.Add(ConcealmentAt(area, position));
        }
    }

    private float ConcealmentAt(Area area, Vector3 position)
    {
        float score = 2f - .35f * area.Exits.Count;
        Vector3 height = position + Vector3.up * .32f;
        foreach (var exit in area.Exits)
        {
            bool wall = Physics.Linecast(height, exit.Across(-.5f) + Vector3.up * 1.25f, out var hit,
                FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) && !doors.Contains(hit.collider);
            score += wall ? .85f : -1.1f;
        }
        return score;
    }

    internal Vector3 Anchor(Area area)
    {
        var spots = Places(area);
        return spots.Count == 0 ? area.Center : spots[0];
    }

    internal Passage? Route(Area start, Area goal, Func<Passage, float> cost)
    {
        if (start == goal) return null;

        for (var i = 0; i < costs.Length; i++) costs[i] = float.PositiveInfinity;
        Array.Clear(first, 0, first.Length);
        Array.Clear(expanded, 0, expanded.Length);
        costs[start.Index] = 0;
        for (var visit = 0; visit < areas.Count; visit++)
        {
            int best = -1;
            float bestDistance = float.PositiveInfinity;
            for (var i = 0; i < costs.Length; i++)
                if (!expanded[i] && costs[i] < bestDistance) { best = i; bestDistance = costs[i]; }
            if (best < 0) return null;
            var area = areas[best];
            if (area == goal) return first[best];
            expanded[best] = true;
            foreach (var exit in area.Exits)
            {
                int next = exit.To.Index;
                float length = bestDistance + cost(exit);
                if (expanded[next] || length >= costs[next]) continue;
                costs[next] = length;
                first[next] = first[best] ?? exit;
            }
        }
        return null;
    }

    public void Dispose()
    {
        if (pending != null)
        {
            NavMeshBuilder.Cancel(pending.Data);
            UnityEngine.Object.Destroy(pending.Data);
            pending = null;
        }
        foreach (var mesh in meshes)
        {
            mesh.Instance.Remove();
            UnityEngine.Object.Destroy(mesh.Data);
        }
        foreach (var shortcut in rampShortcuts)
            if (shortcut.Obstacle) UnityEngine.Object.Destroy(shortcut.Obstacle.gameObject);
        rampShortcuts.Clear();
        meshes.Clear();
        rooms.Clear();
        liftPassages.Clear();
        floors.Clear();
        areas.Clear();
        doors.Clear();
        checkpointPanels.Clear();
        outstanding.Clear();
        failed = nextSurvey = 0;
    }
}
