using ElevatorDoor = Interactables.Interobjects.ElevatorDoor;
using Interactables.Interobjects.DoorUtils;
using LabApi.Events.Arguments.Scp079Events;
using LabApi.Features.Wrappers;
using Methadrenaline.Server;
using Mirror;
using PlayerRoles;
using PlayerRoles.PlayableScps.Scp079;
using PlayerRoles.PlayableScps.Scp079.Cameras;
using PlayerRoles.PlayableScps.Scp096;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private Player? watchedAlly;
    private DoorVariant? assistedDoor, requestedDoor, announcedDoor;
    private float nextComputerPing, watchAllyUntil, keepOpenUntil;
    private Vector3 pingPoint, heardBeyond, requestedPoint, entryDirection;
    private float enterUntil;
    private FacilityMap.Area? pingRoom;
    private float pingUntil, pingAfter, lastSoundAt, lastSightingAt, nextReport, requestUntil, nextRequest, noticeUntil;
    private bool humanOrder, pursuitRequest;

    private void ResetSignals()
    {
        watchedAlly = null;
        pingRoom = null;
        assistedDoor = requestedDoor = announcedDoor = null;
        nextComputerPing = watchAllyUntil = keepOpenUntil = 0;
        enterUntil = pingUntil = pingAfter = nextReport = requestUntil = nextRequest = noticeUntil = 0;
        lastSoundAt = lastSightingAt = float.NegativeInfinity;
        humanOrder = pursuitRequest = false;
    }

    internal void ReceivePing(Scp079PingedEventArgs ev, bool human)
    {
        if (Player.IsDestroyed || !Player.IsAlive || !Player.IsSCP || Player.Role == RoleTypeId.Scp079 ||
            RoundParticipants.IsCarrier(Player) || ev.Player.Role != RoleTypeId.Scp079) return;
        var marker = ev.Position + ev.Normal * .45f;
        var source = Service.Map.At(marker) ?? Service.Map.At(ev.Position);
        float now = Time.realtimeSinceStartup;
        if (source == null || !ComputerSupport.AcceptPing(source.Room.Zone == (Player.Room?.Base.Zone ?? area?.Room.Zone),
            human, humanOrder && now < pingUntil, profile.Boldness, profile.Curiosity, profile.Range(0, 1))) return;
        pingRoom = source;
        pingPoint = FacilityMap.StandingFloor(marker, out var floor, 7f) && Service.Map.At(floor + Vector3.up) == source
            ? floor + Vector3.up : marker;
        humanOrder = human;
        pingAfter = now + profile.Reaction + profile.Range(.1f, .4f);
        pingUntil = now + Mathf.Clamp(6f + (pingPoint - Player.Position).magnitude * .35f, 9f, human ? 40f : 20f);
        NextDecision = Mathf.Min(NextDecision, pingAfter);
        Journal?.Emit("npc.computer_ping", new { human, type = ev.PingType.ToString(), duration = pingUntil - now }, pingPoint);
    }

    private void HearBeyondDoor(Vector3 point, float now)
    {
        if (Service.Computer == null || Player.Role == RoleTypeId.Scp079) return;
        heardBeyond = point;
        lastSoundAt = now;
    }

    private bool RespondToComputer(float now)
    {
        if (area == null || evacuating || ridingLift || RoundParticipants.IsCarrier(Player) ||
            Service.Computer == null && now >= pingUntil || ScpActionInProgress) return false;
        if (Service.Computer is { IsDestroyed: false, IsAlive: true, Role: RoleTypeId.Scp079 } computer)
        {
            if (visibleEnemy != null && TrackingPrey(now))
            {
                lastSightingAt = now;
                enterUntil = requestUntil = 0;
                if (now >= nextReport && now >= observationStart)
                {
                    nextReport = now + profile.Range(15f, 24f);
                    if (Service.Find(computer.ReferenceHub) is { } assistant)
                    {
                        if (now >= assistant.watchAllyUntil && assistant.random.NextDouble() <
                            .25f + .44f * assistant.profile.Curiosity + .22f * assistant.profile.Intelligence)
                        {
                            assistant.watchedAlly = Player;
                            assistant.watchAllyUntil = now + assistant.profile.Range(5f, 11f);
                        }
                    }
                    else NotifyComputer(computer, now, null, true);
                }
            }
            if (visibleEnemy == null && (EnterOpenedDoor(now) || SeekDoorHelp(computer, now))) return true;
        }
        if (now >= pingUntil || now < pingAfter || visibleEnemy != null || TrackingPrey(now) && !humanOrder ||
            Player.RoleBase is Scp096Role shy && (shy.StateController.RageState != Scp096RageState.Docile ||
                RageTarget(shy) != null || beamResponse.Active)) return false;
        var destination = pingRoom;
        if (destination == null || destination.Room.Zone != area.Room.Zone)
        {
            pingUntil = 0;
            return false;
        }
        if (silentWatch.Holding) LeaveSilentWatch(now);
        var delta = Flat(pingPoint - Player.Position);
        if (destination == area)
        {
            if (delta.sqrMagnitude < 5f && Mathf.Abs(pingPoint.y - Player.Position.y) < 3f)
            {
                pingUntil = 0;
                Set(Intent.Search, null, aim: pingPoint);
            }
            else Set(Intent.Search, pingPoint, true);
            return true;
        }
        if (KnowsRoom(destination) && Service.Map.Route(area, destination, RememberedCost) is { } path)
            return FollowPassage(path, now, Intent.Search, true);
        FacilityMap.Passage? next = null;
        float best = -.35f;
        foreach (var edge in area.Exits)
        {
            if (edge.Lift != null || !KnowsEntrance(edge) || float.IsPositiveInfinity(Passable(edge))) continue;
            float alignment = Vector3.Dot(delta.normalized, Flat(edge.Entrance - Player.Position).normalized);
            float score = alignment - .04f * recentDoors.RepeatCost(edge, now) - (IsRecentReverse(edge, now) ? .65f : 0f);
            if (score > best) (best, next) = (score, edge);
        }
        return next != null && FollowPassage(next, now, Intent.Search, true);
    }

    private bool EnterOpenedDoor(float now)
    {
        if (now >= enterUntil || requestedDoor == null || area == null ||
            !requestedDoor.TargetState && !DoorIsBroken(requestedDoor)) return false;
        var center = requestedDoor.transform.position + Vector3.up;
        var offset = Flat(Player.Position - center);
        float depth = Vector3.Dot(offset, entryDirection);
        if (depth >= 1.15f || offset.sqrMagnitude > 36f)
        {
            enterUntil = 0;
            return false;
        }
        bool align = depth < -.55f && (offset - entryDirection * depth).sqrMagnitude > .32f;
        bool open = DoorIsBroken(requestedDoor) || requestedDoor.GetExactState() >= .94f;
        if (open && !align && depth < 0f && depth > -2.5f &&
            !FacilityMap.StandingFloor(center + entryDirection * 1.15f, out _, 2.2f) &&
            !FacilityMap.StandingFloor(center + entryDirection * .7f, out _, 2.2f))
        {
            enterUntil = 0;
            ForgetGoal(requestedPoint, now, "blocked doorway");
            LookAround(now);
            return true;
        }
        var step = center + entryDirection * (align || !open ? -1.35f : 1.5f);
        Set(Intent.Search, step, true, aim: center + entryDirection * 2f);
        return true;
    }

    private bool SeekDoorHelp(Player computer, float now)
    {
        if (area == null || now >= requestUntil && now - lastSightingAt > 5f && now - lastSoundAt > 2.8f ||
            SightRange() <= 0f || Submerged(Player)) return false;
        if (now < requestUntil && requestedDoor != null)
        {
            var entrance = requestedDoor.transform.position;
            if ((Player.Position - entrance).sqrMagnitude > 100f) requestUntil = 0;
            else if (requestedDoor.TargetState || DoorIsBroken(requestedDoor))
            {
                requestUntil = 0;
                var open = area.Exits.Find(e => e.Door == requestedDoor);
                if (open != null)
                {
                    avoid.Remove(open);
                    return FollowPassage(open, now, Intent.Search, true);
                }
                memory = requestedPoint;
                forgetAt = Mathf.Max(forgetAt, now + 3f);
                entryDirection = Flat(requestedDoor.transform.forward).normalized;
                if (Vector3.Dot(entryDirection, requestedPoint - entrance) < 0f) entryDirection = -entryDirection;
                enterUntil = now + 2.8f;
                RefreshRoute();
                return EnterOpenedDoor(now);
            }
            else
            {
                var offset = Flat(Player.Position - entrance);
                Set(Intent.Support, offset.sqrMagnitude > 4f ? entrance + offset.normalized * 1.65f : null,
                    true, aim: entrance + Vector3.up);
                return true;
            }
        }
        bool seen = TrackingPrey(now) && now - lastSightingAt <= 5f;
        bool heard = now - lastSoundAt <= 2.8f;
        if (!seen && !heard) return false;
        foreach (var edge in area.Exits)
            if (edge.Door != null && CheckDoor(edge.Door)) return true;
        foreach (var door in area.InternalDoors)
            if (door && CheckDoor(door)) return true;
        return false;

        bool CheckDoor(DoorVariant door)
        {
            var pivot = door.transform;
            if (door is ElevatorDoor || (pivot.position - Player.Position).sqrMagnitude > 81f ||
                door.TargetState || DoorIsBroken(door) || CanPhaseDoor(door) || CanForceDoor(door)) return false;
            var local = pivot.InverseTransformPoint(Player.Position);
            bool Across(Vector3 point, float age, bool sight)
            {
                var cue = pivot.InverseTransformPoint(point);
                return ComputerSupport.AcrossDoor(local.z, local.x, cue.z, cue.x, cue.y - local.y, age, sight);
            }
            bool pursuit = seen && (Across(lastObservation, now - lastSightingAt, true) ||
                door == area.CheckpointArmory && local.sqrMagnitude < 9f && FollowingWindowRoute(now) &&
                AcrossArmoryWall(lastObservation, now));
            if (door == requestedDoor && now < nextRequest && (!pursuit || pursuitRequest) ||
                !pursuit && (!heard || !Across(heardBeyond, now - lastSoundAt, false)) ||
                !SeesDoorway(door, pivot.position) || CanPassObservedDoor(door)) return false;
            var panel = Service.Map.ReaderFor(door);
            if (panel.TargetState || DoorLockUtils.GetMode(panel) == DoorLockMode.FullLock ||
                (panel.ActiveLocks & (ushort)(DoorLockReason.Warhead | DoorLockReason.Isolation)) != 0) return false;
            var assistant = Service.Find(computer.ReferenceHub);
            bool accepted = assistant == null || ComputerSupport.Assist(pursuit, assistant.profile.Intelligence,
                assistant.profile.Curiosity, assistant.profile.Range(0, 1));
            Journal?.Emit("npc.door_request", new { pursuit, accepted, human = assistant == null }, pivot.position);
            requestedDoor = door;
            pursuitRequest = pursuit;
            nextRequest = now + (accepted ? 9f : 5f);
            if (!accepted) return false;
            if (silentWatch.Holding) LeaveSilentWatch(now);
            requestedPoint = pursuit ? lastObservation : heardBeyond;
            requestUntil = now + (assistant == null ? 8f : 6f);
            if (assistant == null) NotifyComputer(computer, now, door, pursuit);
            else assistant.nextSupport = Mathf.Min(assistant.nextSupport, now + assistant.profile.Reaction);
            Set(Intent.Support, null, aim: pivot.position + Vector3.up);
            return true;
        }
    }

    private void NotifyComputer(Player computer, float now, DoorVariant? door, bool pursuit)
    {
        foreach (var other in Service.Actors)
            if (now < other.noticeUntil && (door == null || other.announcedDoor == door)) return;
        announcedDoor = door;
        noticeUntil = now + (door == null ? 6f : 4f);
        var room = area!.Room;
        var label = Scp079Camera.TryGetMainCamera(room, out var camera) && !string.IsNullOrWhiteSpace(camera.Label)
            ? camera.Label : room.Name.ToString();
        if (door != null && !string.IsNullOrWhiteSpace(door.DoorName)) label += " · " + door.DoorName;
        string line = RoundParticipants.LanguageCode(computer) switch
        {
            "ru" => door == null ? "Погоня" : pursuit ? "Открой дверь, цель за ней" : "Шум за дверью, откроешь?",
            "uk" => door == null ? "Погоня" : pursuit ? "Відчини двері, ціль за ними" : "Шум за дверима, відчиниш?",
            _ => door == null ? "Chasing a target" : pursuit ? "Open the door, target inside" : "Noise behind the door, open it?"
        };
        computer.SendBroadcast($"<size=65%>{Player.Role} · {room.Zone} · {label}\n{line}</size>", 3);
    }

    private void SwitchCamera(Scp079CurrentCameraSync sync, Scp079Camera destination)
    {
        Command(sync.ServerProcessCmd, w =>
        {
            w.WriteByte(0);
            w.WriteUShort(destination.SyncId);
        });
        Journal?.Emit("npc.camera", new { success = sync.CurrentCamera == destination }, destination.CameraPosition);
        if (sync.CurrentCamera == destination) Service.RecordAbility();
    }

    private bool AnswerDoorRequest(Scp079Role role, Scp079CurrentCameraSync sync, Scp079Camera eye, float now)
    {
        Agent? asking = null;
        foreach (var actor in Service.Actors)
        {
            if (actor.requestUntil <= now || actor.requestedDoor == null || actor.requestedDoor.TargetState ||
                DoorIsBroken(actor.requestedDoor) || actor.Player.IsDestroyed || !actor.Player.IsAlive ||
                !actor.Player.IsSCP || actor.evacuating) continue;
            if (asking == null || actor.pursuitRequest && !asking.pursuitRequest ||
                actor.pursuitRequest == asking.pursuitRequest && actor.requestUntil < asking.requestUntil) asking = actor;
        }
        if (asking?.requestedDoor == null || !role.SubroutineModule.TryGetSubroutine<Scp079DoorStateChanger>(out var doors))
            return false;
        var door = Service.Map.ReaderFor(asking.requestedDoor);
        if (!door || door.TargetState || DoorIsBroken(door)) return false;
        if (!Scp079DoorAbility.CheckVisibility(door, eye))
        {
            Scp079Camera? best = null;
            foreach (var room in door.Rooms)
                if (Scp079Camera.TryGetMainCamera(room, out var camera) && Scp079DoorAbility.CheckVisibility(door, camera) &&
                    (best == null || sync.GetSwitchCost(camera) < sync.GetSwitchCost(best))) best = camera;
            if (best == null)
            {
                asking.requestUntil = 0;
                return false;
            }
            SwitchCamera(sync, best);
            nextSupport = now + profile.Range(.25f, .6f);
            return true;
        }
        if (role.SubroutineModule.TryGetSubroutine<Scp079DoorLockChanger>(out var locks) && locks.LockedDoor == door)
            UseAbility(locks, writer => writer.WriteUInt(door.netId));
        if (Scp079DoorAbility.ValidateAction(DoorAction.Opened, door, eye) && !door.TargetState)
        {
            Command(doors.ServerProcessCmd, writer => writer.WriteUInt(door.netId));
            Journal?.Emit("npc.door_assist", new { success = door.TargetState, pursuit = asking.pursuitRequest },
                door.transform.position, asking.Player);
            if (door.TargetState)
            {
                Service.RecordAbility();
                assistedDoor = asking.requestedDoor;
                keepOpenUntil = now + 6f;
                asking.NextDecision = now;
                return true;
            }
        }
        nextSupport = now + .8f;
        return true;
    }
}
