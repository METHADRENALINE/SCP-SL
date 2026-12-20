using System;
using System.Collections.Generic;
using System.Linq;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using LightContainmentZoneDecontamination;
using MapGeneration;
using Mirror;
using PlayerRoles.FirstPersonControl;
using UnityEngine;
using ElevatorChamber = Interactables.Interobjects.ElevatorChamber;
using ElevatorGroup = Interactables.Interobjects.ElevatorGroup;
using Random = UnityEngine.Random;

namespace Methadrenaline.Server;

internal sealed class HideAndSeekArena
{
    private readonly List<Vector3> floors;
    private readonly Dictionary<LightsController, bool> lights = new();
    private readonly List<(Door Door, bool Open, bool OwnedLock)> doors = new();
    private DecontaminationController? decon;
    private DecontaminationController.DecontaminationStatus oldDecon;
    private double oldStart;
    internal FacilityZone Zone { get; }
    internal int HuntSeconds => Zone switch
    {
        FacilityZone.LightContainment => 9 * 60,
        FacilityZone.HeavyContainment => 13 * 60,
        FacilityZone.Entrance => 7 * 60,
        _ => throw new InvalidOperationException("Unsupported Hide and Seek zone.")
    };

    internal HideAndSeekArena()
    {
        var zones = new[] { FacilityZone.LightContainment, FacilityZone.HeavyContainment, FacilityZone.Entrance };
        foreach (var zone in zones.OrderBy(_ => Random.value))
        {
            var points = new List<Vector3>();
            foreach (var room in Room.List.Where(r => r.Zone == zone && r.Name != RoomName.HczTesla &&
                         r.Shape is RoomShape.Curve or RoomShape.Straight or RoomShape.TShape or RoomShape.XShape))
            {
                var center = room.Position;
                foreach (var offset in new[] { Vector3.zero, Vector3.forward * 2, Vector3.right * 2, Vector3.back * 2, Vector3.left * 2 })
                {
                    if (!Physics.Raycast(center + offset + Vector3.up * 1.6f, Vector3.down, out var hit, 3,
                            FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) || hit.normal.y < .95f) continue;
                    var floor = hit.point;
                    if (Room.GetRoomAtPosition(floor + Vector3.up) != room ||
                        Physics.CheckCapsule(floor + Vector3.up * .38f, floor + Vector3.up * 1.65f, .35f,
                            FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore)) continue;
                    points.Add(floor);
                    break;
                }
            }
            if (points.Count < 2) continue;
            floors = points;
            Zone = zone;
            return;
        }
        throw new InvalidOperationException("No zone with safe hiding and hunter spawn points.");
    }

    internal Vector3 RandomFloor() => floors[Random.Range(0, floors.Count)];

    internal bool AllowsElevator(ElevatorGroup group) =>
        Zone == FacilityZone.HeavyContainment && group == ElevatorGroup.ServerRoom;

    internal bool IsInAllowedElevator(Player player)
    {
        if (player.RoleBase is not IFpcRole role) return false;
        byte waypoint = role.FpcModule.RelativePosition.WaypointId;
        return waypoint != 0 && ElevatorChamber.AllChambers.Any(lift =>
            lift.Network_waypointId == waypoint && AllowsElevator(lift.AssignedGroup));
    }

    internal void Prepare()
    {
        foreach (var light in LightsController.List)
        {
            lights.Add(light, light.LightsEnabled);
            light.LightsEnabled = true;
        }
        decon = DecontaminationController.Singleton;
        if (decon)
        {
            oldDecon = decon!.DecontaminationOverride;
            oldStart = decon.NetworkRoundStartTime;
            decon.DecontaminationOverride = DecontaminationController.DecontaminationStatus.Disabled;
            decon.NetworkRoundStartTime = 0;
        }
        foreach (var door in Door.List)
        {
            if (door is ElevatorDoor elevatorDoor && AllowsElevator(elevatorDoor.Group)) continue;
            if (!(door is ElevatorDoor or CheckpointDoor) &&
                (door.Permissions & (DoorPermissionFlags.Checkpoints | DoorPermissionFlags.ExitGates)) == 0 &&
                !door.Rooms.Any(r => r != null && r.Zone != door.Zone)) continue;
            bool owns = (door.LockReason & DoorLockReason.Isolation) == 0;
            doors.Add((door, door.IsOpened, owns));
            door.IsOpened = false;
            if (owns) door.Lock(DoorLockReason.Isolation, true);
        }
        foreach (var locker in Locker.List.ToArray())
        {
            foreach (var chamber in locker.Chambers)
                foreach (var item in chamber.Base.Content.Concat(chamber.Base.ToBeSpawned).Where(p => p).Distinct().ToArray())
                    chamber.RemoveItem(Pickup.Get(item));
            NetworkServer.Destroy(locker.Base.gameObject);
        }
        foreach (var item in Pickup.List.ToArray())
            if (!item.IsDestroyed) item.Destroy();
    }

    internal void CutPower()
    {
        foreach (var light in lights.Keys)
            if (light.Base) light.LightsEnabled = false;
        ServerPlugin.Instance!.Blackout.Audio.PlayPowerTrip();
    }

    internal void Restore()
    {
        foreach (var entry in doors)
        {
            if (entry.Door.IsDestroyed) continue;
            if (entry.OwnedLock) entry.Door.Lock(DoorLockReason.Isolation, false);
            entry.Door.IsOpened = entry.Open;
        }
        foreach (var pair in lights)
            if (pair.Key.Base) pair.Key.LightsEnabled = pair.Value;
        if (decon)
        {
            decon!.NetworkRoundStartTime = oldStart;
            decon.DecontaminationOverride = oldDecon;
        }
    }
}
