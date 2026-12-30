using System;
using System.Collections.Generic;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using LightContainmentZoneDecontamination;
using MapGeneration;
using UnityEngine;
using Checkpoint = Interactables.Interobjects.CheckpointDoor;
using Refiner = Scp914.Scp914Controller;

namespace Methadrenaline.RoundLog;

internal sealed class WorldJournal(Recorder recorder)
{
    private readonly Dictionary<uint, (bool, ushort, bool, int, (int, bool), int?, Checkpoint.SequenceState?)> doors = new();
    private readonly Dictionary<uint, (int, int, bool, Vector3)> cabins = new();
    private readonly Dictionary<uint, (byte, short)> generators = new();
    private readonly Dictionary<uint, (bool, bool, bool)> teslas = new();
    private readonly Dictionary<uint, (bool, int)> lights = new();
    private readonly Dictionary<uint, (bool, int)> windows = new();
    private readonly Dictionary<uint, byte> workstations = new();
    private readonly Dictionary<(uint, byte), (bool, int)> lockers = new();
    private readonly Dictionary<uint, (ushort Serial, ItemType Type, Vector3 Position, bool Locked, bool Busy)> pickups = new();
    private readonly HashSet<uint> present = new();
    private readonly List<uint> removed = new();
    private (bool, bool, bool, bool, bool, int, int)? warhead;
    private (int, bool, int)? decontamination;
    private (int, bool)? machine;
    private bool generated;
    private float scanAt, fixturesAt;

    internal void Reset()
    {
        generated = false;
        scanAt = fixturesAt = 0;
        warhead = null;
        decontamination = null;
        machine = null;
        doors.Clear();
        cabins.Clear();
        generators.Clear();
        teslas.Clear();
        lights.Clear();
        windows.Clear();
        workstations.Clear();
        lockers.Clear();
        pickups.Clear();
        present.Clear();
        removed.Clear();
    }

    internal void Tick(float now)
    {
        if (!SeedSynchronizer.MapGenerated || RoomIdentifier.AllRoomIdentifiers.Count == 0) return;
        if (!generated)
        {
            Layout();
            generated = true;
        }
        try { Doors(); }
        catch (Exception e) { recorder.Fault("world.doors", e); }
        try { Elevators(); }
        catch (Exception e) { recorder.Fault("world.lifts", e); }
        try { Systems(); }
        catch (Exception e) { recorder.Fault("world.systems", e); }
        if (now >= scanAt)
        {
            scanAt = now + .25f;
            try { Pickups(); }
            catch (Exception e) { recorder.Fault("world.pickups", e); }
        }
        if (now >= fixturesAt)
        {
            fixturesAt = now + .45f;
            try { Fixtures(); }
            catch (Exception e) { recorder.Fault("world.fixtures", e); }
            try { Storage(); }
            catch (Exception e) { recorder.Fault("world.storage", e); }
        }
    }

    private int[] Rooms(ICollection<RoomIdentifier> rooms)
    {
        var ids = new int[rooms.Count];
        int i = 0;
        foreach (var room in rooms) ids[i++] = recorder.RoomId(room);
        return ids;
    }

    private int At(Vector3 point) => point.TryGetRoom(out var room) ? recorder.RoomId(room) : 0;

    private void Layout()
    {
        recorder.Record("map.seed", data: new { seed = Map.Seed, count = RoomIdentifier.AllRoomIdentifiers.Count });
        foreach (var room in RoomIdentifier.AllRoomIdentifiers)
        {
            if (!room) continue;
            recorder.Record("map.room", point: room.transform.position, data: new
            {
                id = recorder.RoomId(room), name = room.Name.ToString(), zone = room.Zone.ToString(),
                shape = room.Shape.ToString(), yaw = Mathf.RoundToInt(room.transform.eulerAngles.y),
                adjacent = Rooms(room.ConnectedRooms)
            });
        }
        foreach (var link in RoomConnector.AllConnectors)
        {
            if (!link || link.Rooms == null || link.Rooms.Length < 2) continue;
            recorder.Record("map.passage", point: link.transform.position, data: new
            {
                rooms = Rooms(link.Rooms), yaw = Mathf.RoundToInt(link.transform.eulerAngles.y)
            });
        }
        foreach (var escape in Escape.EscapeZones)
            recorder.Record("map.escape", point: escape.center, data: new { size = Recorder.Vec(escape.size) });
        if (Warhead.BaseNukesitePanel is { } lever && lever)
            recorder.Record("map.warheadLever", point: lever.transform.position);
        if (Warhead.BaseOutsidePanel is { } panel && panel)
            recorder.Record("map.warheadPanel", point: panel.transform.position);
    }

    private void Doors()
    {
        foreach (var door in DoorVariant.AllDoors)
        {
            if (!door || door.netId == 0 || door.Rooms == null) continue;
            uint id = door.netId;
            var checkpoint = door as Checkpoint;
            if (checkpoint is { SubDoors: null }) continue;
            var damageable = door as IDamageableDoor;
            bool broken = damageable?.IsDestroyed == true;
            int? hp = damageable?.RemainingHealth is float value && !float.IsNaN(value) ? Mathf.RoundToInt(value) : null;
            int aperture = Mathf.RoundToInt(100f * door.GetExactState());
            int permissions = (int)door.RequiredPermissions.RequiredPermissions;
            bool all = door.RequiredPermissions.RequireAll;
            var state = (door.TargetState, door.ActiveLocks, broken, aperture, (permissions, all), hp, checkpoint?.CurSequence);
            if (doors.TryGetValue(id, out var previous))
            {
                if (previous == state) continue;
            }
            else
            {
                recorder.Record("map.door", point: door.transform.position, data: new
                {
                    id, number = door.DoorId, type = door.GetType().Name, rooms = Rooms(door.Rooms),
                    yaw = Mathf.RoundToInt(door.transform.eulerAngles.y),
                    parts = checkpoint == null ? null : Array.ConvertAll(checkpoint.SubDoors, part => part ? part.netId : 0u)
                });
            }
            doors[id] = state;
            recorder.Record("world.door", data: new
            {
                id, opening = door.TargetState, locks = door.ActiveLocks, broken, hp, aperture, permissions,
                all, sequence = checkpoint?.CurSequence.ToString()
            });
        }
    }

    private void Elevators()
    {
        foreach (var lift in ElevatorChamber.AllChambers)
        {
            if (!lift || lift.netId == 0 || lift.FloorDoors == null || lift.FloorDoors.Count == 0) continue;
            uint id = lift.netId;
            var position = lift.transform.position;
            var state = ((int)lift.CurSequence, lift.DestinationLevel, lift.IsReadyForUserInput, position);
            if (cabins.TryGetValue(id, out var previous))
            {
                if (previous == state) continue;
            }
            else
            {
                var floors = new List<uint>(lift.FloorDoors.Count);
                foreach (var door in lift.FloorDoors) floors.Add(door ? door.netId : 0);
                recorder.Record("map.lift", data: new { id, group = lift.AssignedGroup.ToString(), floors });
            }
            cabins[id] = state;
            var destination = lift.DestinationDoor;
            recorder.Record("world.lift", point: position, data: new
            {
                id, phase = lift.CurSequence.ToString(), level = lift.DestinationLevel, ready = lift.IsReadyForUserInput,
                destination = destination ? destination.netId : 0, upward = lift.GoingUp
            });
        }
    }

    private void Systems()
    {
        if (Warhead.BaseController is { } controller && controller)
        {
            bool running = Warhead.IsDetonationInProgress;
            int seconds = running ? Mathf.CeilToInt(Warhead.DetonationTime) : 0;
            var state = (Warhead.LeverStatus, Warhead.IsAuthorized, Warhead.IsLocked, running,
                controller.AlreadyDetonated, seconds, (int)Warhead.ScenarioType);
            if (warhead != state)
            {
                warhead = state;
                recorder.Record("world.warhead", data: new
                {
                    armed = state.LeverStatus, unlocked = state.IsAuthorized, locked = state.IsLocked,
                    running, detonated = state.AlreadyDetonated, seconds, scenario = Warhead.ScenarioType.ToString()
                });
            }
        }
        if (DecontaminationController.Singleton is { } decon && decon)
        {
            int elapsed = decon.IsDecontaminating || !Round.IsRoundInProgress ? 0 : (int)DecontaminationController.GetServerTime;
            var state = ((int)decon.DecontaminationOverride, decon.IsDecontaminating, elapsed);
            if (decontamination != state)
            {
                decontamination = state;
                recorder.Record("world.decontamination", data: new
                {
                    status = decon.DecontaminationOverride.ToString(), active = decon.IsDecontaminating, elapsed
                });
            }
        }
        if (Refiner.Singleton is { } refiner && refiner && refiner.IntakeChamber && refiner.OutputChamber)
        {
            var state = ((int)refiner.KnobSetting, refiner.IsUpgrading);
            if (machine != state)
            {
                machine = state;
                recorder.Record("world.scp914", point: refiner.IntakeChamber.position, data: new
                {
                    setting = refiner.KnobSetting.ToString(), running = refiner.IsUpgrading,
                    output = Recorder.Vec(refiner.OutputChamber.position)
                });
            }
        }
        foreach (var generator in Generator.List)
        {
            var unit = generator.Base;
            if (!unit || unit.netId == 0) continue;
            uint id = unit.netId;
            var state = (unit.Network_flags, unit.RemainingTime);
            if (generators.TryGetValue(id, out var old) && old == state) continue;
            generators[id] = state;
            var position = unit.transform.position;
            recorder.Record("world.generator", point: position, data: new
            {
                id, room = At(position), open = unit.IsOpen, unlocked = unit.IsUnlocked,
                activating = unit.Activating, engaged = unit.Engaged, seconds = unit.RemainingTime
            });
        }
        foreach (var gate in TeslaGate.AllGates)
        {
            if (!gate || gate.netId == 0) continue;
            uint id = gate.netId;
            var state = (gate.InProgress, gate.InactiveTime > 0, gate.isIdling);
            if (teslas.TryGetValue(id, out var old) && old == state) continue;
            teslas[id] = state;
            recorder.Record("world.tesla", point: gate.Position, data: new
            {
                id, room = recorder.RoomId(gate.Room), active = gate.InProgress, inactive = state.Item2, idle = gate.isIdling
            });
        }
    }

    private void Pickups()
    {
        present.Clear();
        foreach (var pickup in Pickup.List)
        {
            if (pickup.IsDestroyed || !pickup.IsSpawned) continue;
            uint id = pickup.NetworkIdentity.netId;
            present.Add(id);
            var position = pickup.Position;
            bool exists = pickups.TryGetValue(id, out var old);
            if (exists && old.Serial == pickup.Serial && old.Type == pickup.Type && old.Locked == pickup.IsLocked &&
                old.Busy == pickup.IsInUse && (old.Position - position).sqrMagnitude < .0025f) continue;
            pickups[id] = (pickup.Serial, pickup.Type, position, pickup.IsLocked, pickup.IsInUse);
            recorder.Record(exists ? "world.pickup" : "world.spawn", point: position, data: new
            {
                id, serial = pickup.Serial, type = pickup.Type.ToString(), room = At(position),
                locked = pickup.IsLocked, busy = pickup.IsInUse
            });
        }
        removed.Clear();
        foreach (uint id in pickups.Keys)
            if (!present.Contains(id)) removed.Add(id);
        foreach (uint id in removed)
        {
            var old = pickups[id];
            recorder.Record("world.despawn", point: old.Position, data: new { id, serial = old.Serial });
            pickups.Remove(id);
        }
    }

    private void Storage()
    {
        foreach (var locker in Locker.List)
        {
            if (!locker.Base || locker.Base.netId == 0) continue;
            uint id = locker.Base.netId;
            foreach (var cell in locker.Chambers)
            {
                var chamber = cell.Base;
                if (!chamber) continue;
                var key = (id, cell.Id);
                var state = (cell.IsOpen, permissions: (int)cell.RequiredPermissions);
                if (lockers.TryGetValue(key, out var old))
                {
                    if (state == old) continue;
                }
                else
                {
                    var position = chamber.Spawnpoint ? chamber.Spawnpoint.position : chamber.transform.position;
                    var initial = new List<object>(chamber.Content.Count);
                    foreach (var item in chamber.Content)
                        if (item) initial.Add(new { serial = item.Info.Serial, type = item.Info.ItemId.ToString() });
                    recorder.Record("map.locker", point: position, data: new
                    {
                        id, slot = cell.Id, type = locker.Base.GetType().Name, room = At(position), initial
                    });
                }
                lockers[key] = state;
                recorder.Record("world.locker", data: new
                {
                    id, slot = cell.Id, open = cell.IsOpen, state.permissions
                });
            }
        }
    }

    private void Fixtures()
    {
        foreach (var light in RoomLightController.Instances)
        {
            if (!light || light.netId == 0) continue;
            uint id = light.netId;
            Color32 color = light.OverrideColor;
            var state = (light.LightsEnabled, color.r << 24 | color.g << 16 | color.b << 8 | color.a);
            if (lights.TryGetValue(id, out var old) && old == state) continue;
            lights[id] = state;
            var position = light.transform.position;
            recorder.Record("world.light", point: position, data: new
            {
                id, room = At(position), on = light.LightsEnabled, rgba = new int[] { color.r, color.g, color.b, color.a }
            });
        }
        foreach (var pane in Window.List)
        {
            if (pane.IsDestroyed || pane.Base.netId == 0) continue;
            uint id = pane.Base.netId;
            var state = (pane.IsBroken, Mathf.RoundToInt(pane.Health * 10));
            if (windows.TryGetValue(id, out var old) && old == state) continue;
            windows[id] = state;
            recorder.Record("world.window", point: pane.Position, data: new
            {
                id, room = At(pane.Position), broken = pane.IsBroken, hp = state.Item2 * .1f
            });
        }
        foreach (var bench in Workstation.List)
        {
            var unit = bench.BaseController;
            if (!unit || unit.netId == 0) continue;
            uint id = unit.netId;
            if (workstations.TryGetValue(id, out var old) && old == unit.Status) continue;
            workstations[id] = unit.Status;
            var position = unit.transform.position;
            recorder.Record("world.workstation", point: position, data: new { id, room = At(position), state = bench.Status.ToString() });
        }
    }
}
