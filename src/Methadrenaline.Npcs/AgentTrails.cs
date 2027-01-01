using System.Collections.Generic;
using Interactables.Interobjects.DoorUtils;
using MapGeneration;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private readonly TrailPlan trailPlan = new();
    private readonly List<DoorVariant> deniedDoors = new();
    private RoomTrail? trail;
    private FacilityMap.Passage? trailExit;
    private int trailIndex;
    private uint checkedSpots;
    private float trailAfter, trailUntil, trailProgress, trailDistance, trailOffset, glimpseUntil, trailJump, nextScout;
    private Vector3 trailTarget, glimpse;
    private bool triedTrail;

    private RoomTrail? LocalTrail() => area?.Room.Name switch
    {
        RoomName.Hcz127 => RoomTrails.Laboratory,
        RoomName.HczServers => RoomTrails.Servers,
        RoomName.Lcz330 => RoomTrails.Candy,
        RoomName.LczGreenhouse => RoomTrails.Greenhouse,
        RoomName.LczGlassroom => RoomTrails.Glassroom,
        RoomName.Lcz173 => RoomTrails.TestChamber,
        RoomName.HczWarhead => area.Center.y < area.Room.transform.position.y - 20f
            ? RoomTrails.Silo : RoomTrails.SiloEntrance,
        RoomName.Outside => RoomTrails.Surface,
        RoomName.HczMicroHID => RoomTrails.Micro,
        RoomName.HczArmory => RoomTrails.Armory,
        _ => null
    };

    private void ResetTrail()
    {
        trail = null;
        trailExit = null;
        triedTrail = false;
        deniedDoors.Clear();
        checkedSpots = 0;
        trailAfter = glimpseUntil = trailJump = nextScout = 0;
    }

    private int JoinTrail(RoomTrail map, Vector3 position, bool visible)
    {
        var frame = area!.Room.transform;
        var local = frame.InverseTransformPoint(position);
        float nearest = visible ? 25f : 16f;
        int join = -1;
        for (int i = 0; i < map.Points.Length; i++)
        {
            var p = map.Points[i];
            var delta = new Vector3(p.X, p.Y, p.Z) - local;
            if (Mathf.Abs(delta.y) > 1.25f || delta.sqrMagnitude >= nearest) continue;
            if (visible)
            {
                var point = position + frame.TransformDirection(delta);
                if (delta.sqrMagnitude > 2.25f && !CanInspect(point, 5f) ||
                    !ClearLine(Player.Camera.position, point + Vector3.up * .15f)) continue;
            }
            nearest = delta.sqrMagnitude;
            join = i;
        }
        return join;
    }

    private bool CanTakeJump => !MoveQuietly(Time.realtimeSinceStartup) && Motor?.JumpController != null && !Player.IsDisarmed && jumpsRailings &&
        Player.StaminaRemaining > .18f;

    private bool CanPassObservedDoor(DoorVariant door)
    {
        if (door.TargetState || DoorIsBroken(door) || CanPhaseDoor(door)) return true;
        var panel = Service.Map.ReaderFor(door);
        return !HasBlockingLock(door) && !HasBlockingLock(panel) &&
            (CanBreach(door) || HasAccess(panel.PermissionsPolicy, panel));
    }

    private bool NoticePassageChange()
    {
        bool changed = false;
        for (int i = deniedDoors.Count - 1; i >= 0; i--)
        {
            var door = deniedDoors[i];
            if (door && (!SeesDoorway(door, door.transform.position) || !CanPassObservedDoor(door))) continue;
            deniedDoors.RemoveAt(i);
            changed = true;
        }
        return changed;
    }

    private void MeasureTrail(RoomTrail map, int start, bool canJump)
    {
        trailPlan.ClearBarriers();
        if (Player.IsHuman)
        {
            foreach (var door in area!.InternalDoors)
            {
                if (!door || door is Interactables.Interobjects.ElevatorDoor || deniedDoors.Contains(door) ||
                    (door.transform.position - Player.Position).sqrMagnitude > 64f ||
                    !SeesDoorway(door, door.transform.position) || CanPassObservedDoor(door)) continue;
                deniedDoors.Add(door);
            }
            var frame = area.Room.transform;
            foreach (var door in deniedDoors)
            {
                if (!door) continue;
                var p = frame.InverseTransformPoint(door.transform.position);
                var n = frame.InverseTransformDirection(door.transform.forward);
                trailPlan.AvoidDoor(map, p.x, p.y, p.z, n.x, n.z);
            }
        }
        trailPlan.Measure(map, start, canJump, random);
    }

    private bool TryScoutRoom(RoomTrail map, float now)
    {
        if (area == null || !Player.IsHuman || Player.IsDisarmed || evacuating || ridingLift || crossing ||
            approachLocked || visibleEnemy != null || now < threatenUntil || now < dodgeUntil ||
            now < alertUntil || SightRange() <= 0 || climbingUntil > 0) return false;
        bool surface = map == RoomTrails.Surface;
        bool controls = willArmWarhead && (surface ? returnToPanel && !sawPanel :
            (map == RoomTrails.Silo || map == RoomTrails.SiloEntrance) && !sawLever);
        if (surface && !controls || returnToPanel && !surface) return false;
        var intent = surface ? Intent.Objective : Intent.Search;
        if (trail == map && trailExit == null)
        {
            if (now >= trailUntil || now - trailProgress > 5f || RecentlyFailed(trailTarget, now))
                return EndTrail(now, "expired");
            Set(intent, trailTarget, run: controls);
            return true;
        }
        if (now < glimpseUntil)
        {
            Set(intent, null, aim: Player.Camera.position + glimpse);
            return true;
        }
        if (now < trailAfter || now < nextScout || trail != null) return false;
        nextScout = now + .45f;
        if (NoticePassageChange()) triedTrail = false;
        if (triedTrail) return false;
        bool landing = area == inspectLanding && now < inspectLandingUntil;
        if (lastSweep.TryGetValue(area, out float swept) && now - swept < 48f && checkedSpots == 0) return false;
        int start = JoinTrail(map, Player.Position, true);
        if (start < 0) return false;
        bool display = map == RoomTrails.Laboratory && WantsSupply(ItemType.GunSCP127) ||
            map == RoomTrails.Micro && WantsSupply(ItemType.MicroHID);
        bool gun = display || seeksWeapon && FindGun() == null;
        bool card = !Carries(area.Room.Zone == FacilityZone.LightContainment
            ? DoorPermissionFlags.Checkpoints : DoorPermissionFlags.ExitGates);
        bool hurt = Player.Health < Player.MaxHealth * .7f;
        bool familiar = card && finds.Contains((area.Room.Name, Supply.Access)) ||
            gun && finds.Contains((area.Room.Name, Supply.Weapon)) ||
            hurt && finds.Contains((area.Room.Name, Supply.Medicine));
        float chance = TrailPlan.Interest(profile.Curiosity, profile.SelfPreservation, profile.Intelligence,
            gun || card || hurt, familiar, Crowding(Player.Position) >= 2, Player.IsInventoryFull);
        if (display && !hurt) chance = Mathf.Max(chance, .62f + .22f * profile.Curiosity);
        if (controls) chance = .8f + profile.Curiosity * .18f;
        else if (landing) chance = Mathf.Max(chance, .42f + .4f * profile.Curiosity);
        triedTrail = true;
        if (checkedSpots == 0 && random.NextDouble() >= chance) return false;
        MeasureTrail(map, start, CanTakeJump);
        int end = trailPlan.Choose(map, random, gun, card || hurt, controls, profile.Curiosity, checkedSpots);
        if (!trailPlan.To(end)) return false;
        departure = travel = null;
        RefreshRoute();
        StartTrail(map, null, now);
        if (landing) trailUntil = Mathf.Min(trailUntil, inspectLandingUntil);
        leaveAfter = Mathf.Max(leaveAfter, trailUntil);
        Set(intent, trailTarget, run: controls);
        return true;
    }

    private bool GuidePassage(float now)
    {
        if (area == null || approachLocked || crossing || ridingLift || visibleEnemy != null ||
            Intent is Intent.Fight or Intent.Retreat || passage is not { } edge || edge.From != area) return false;
        if (trail != null) return trailExit == edge && FollowTrail(now);
        if (now < trailAfter || Intent == Intent.Loot || !KnowsEntrance(edge)) return false;
        var map = LocalTrail();
        if (map == null || map == RoomTrails.Surface || map == RoomTrails.Armory || map == RoomTrails.Candy) return false;
        var target = (edge.LiftApproach ?? edge.Across(-1.25f)) + Vector3.up * .95f;
        var gap = Player.Position - target;
        bool behindGlass = map == RoomTrails.Greenhouse &&
            area.Room.transform.InverseTransformPoint(Player.Position).z > 2.15f;
        if (!behindGlass && (gap.sqrMagnitude < 16f || map != RoomTrails.Servers && map != RoomTrails.Silo &&
            Mathf.Abs(gap.y) < 1.6f && CanWalkDirect(Player.Position, target, false, null))) return false;
        trailAfter = now + 1f;
        int end = behindGlass ? 0 : JoinTrail(map, target, false);
        int start = JoinTrail(map, Player.Position, true);
        if (start < 0 || end < 0 || start == end) return false;
        NoticePassageChange();
        MeasureTrail(map, start, behindGlass && Motor?.JumpController != null || CanTakeJump);
        if (!trailPlan.To(end)) return false;
        StartTrail(map, edge, now);
        return FollowTrail(now);
    }

    private void StartTrail(RoomTrail map, FacilityMap.Passage? exit, float now)
    {
        trail = map;
        trailExit = exit;
        trailIndex = 0;
        trailJump = glimpseUntil = 0;
        trailOffset = .12f * profile.Bias + profile.Range(-.15f, .15f);
        trailUntil = now + Mathf.Min(24f, 5f + trailPlan.Count * 1.1f);
        ResetPathProgress();
        NextTrailPoint(now);
        Journal?.Emit("npc.trail", new { action = "join", room = area!.Room.Name.ToString(),
            transit = exit != null, start = trailPlan[0], end = trailPlan[trailPlan.Count - 1], steps = trailPlan.Count }, Player.Position);
    }

    private void NextTrailPoint(float now)
    {
        var p = trail!.Points[trailPlan[trailIndex]];
        var frame = area!.Room.transform;
        var point = frame.TransformPoint(new Vector3(p.X, p.Y, p.Z));
        var offset = Vector3.Cross(Vector3.up, Flat(point - Player.Position).normalized) * trailOffset;
        if (Mathf.Abs(point.y - Player.Position.y) > .4f) offset *= .35f;
        trailTarget = point;
        if (FacilityMap.StandingFloor(point + offset, out var floor, 2.35f) &&
            Mathf.Abs(floor.y + .95f - point.y) < .42f && ClearLine(point, point + offset))
            trailTarget = floor + Vector3.up * .95f;
        trailDistance = float.PositiveInfinity;
        trailProgress = now;
    }

    private bool EndTrail(float now, string reason)
    {
        Journal?.Emit("npc.trail", new { action = reason, room = area?.Room.Name.ToString(),
            transit = trailExit != null, node = trailPlan[trailIndex] }, Player.Position);
        trailAfter = reason == "complete" ? (trailExit == null ? glimpseUntil : now + 3f) :
            trailExit == null ? now + .6f : now + 16f;
        trail = null;
        trailExit = null;
        trailJump = 0;
        cornerCount = corner = 0;
        footpath.Reset();
        repath = stuckSince = waypointProgressAt = 0;
        return false;
    }

    private bool FollowTrail(float now)
    {
        if (trail == null || area == null) return false;
        var position = Player.Position;
        float gap = Vector3.Distance(position, trailTarget);
        if (gap + .15f < trailDistance)
        {
            trailDistance = gap;
            trailProgress = now;
        }
        if (now >= trailUntil || now - trailProgress > 3.4f || gap > 10f || RecentlyFailed(trailTarget, now))
            return EndTrail(now, "blocked");
        if (trailJump > 0 && Player.RoleBase is IFpcRole flying)
        {
            if (now - trailJump < .16f || !flying.FpcModule.IsGrounded && now - trailJump < 1.15f)
            {
                steeringGoal = trailTarget;
                walking = sprint = true;
                return true;
            }
            trailJump = 0;
        }
        bool last = trailIndex == trailPlan.Count - 1;
        bool jump = !last && trailPlan.JumpTo(trailIndex + 1);
        if (gap < (jump ? .56f : last ? .88f : .76f))
        {
            if (last)
            {
                if (trailExit == null)
                {
                    checkedSpots |= 1u << trailPlan[trailIndex];
                    lastSweep[area] = now;
                    var p = trail.Points[trailPlan[trailIndex]];
                    var glance = new Vector3(p.FaceX, p.Kind == Landmark.Control ? -.12f : -.55f, p.FaceZ);
                    glimpse = area.Room.transform.TransformDirection(glance).normalized * .35f;
                    glimpseUntil = now + profile.Range(.55f, 1.1f);
                    nextLockerScan = nextLootScan = now;
                    if ((checkedSpots & (checkedSpots - 1)) == 0 && random.NextDouble() < profile.Curiosity * .45f)
                        triedTrail = false;
                }
                return EndTrail(now, "complete");
            }
            if (jump)
            {
                if (Motor?.JumpController == null || Player.RoleBase is not IFpcRole fpc ||
                    !fpc.FpcModule.IsGrounded || Player.StaminaRemaining < .1f) return EndTrail(now, "jump");
                if (trail == RoomTrails.Greenhouse)
                {
                    var pane = area.Room.transform.TransformPoint(new Vector3(0, 3.07f, 2.09f));
                    var eye = Player.Camera.position;
                    if (Physics.Linecast(eye, pane + (pane - eye).normalized * .25f, out var hit,
                        FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) &&
                        hit.collider.GetComponentInParent<BreakableWindow>() is { IsBroken: false } window)
                    {
                        if (Cries.Careful) return EndTrail(now, "caution");
                        if (!InView(pane - eye)) { panelLook = pane; return true; }
                        if (FindGun(ordinaryOnly: true) == null || !HandleRouteGlass(area, window, now))
                            return EndTrail(now, "glass");
                        waitingForGlass = true;
                        return true;
                    }
                }
            }
            trailIndex++;
            NextTrailPoint(now);
            if (trailExit != null)
            {
                passageProgressAt = now;
                if (travel == trailExit) travelUntil = Mathf.Min(travelLimit, Mathf.Max(travelUntil, now + 7f));
                if (departure == trailExit) departureUntil = Mathf.Max(departureUntil, now + 7f);
            }
            if (jump)
            {
                var crest = Vector3.Lerp(position, trailTarget, .45f);
                crest.y = Mathf.Max(position.y, trailTarget.y) + 1.1f;
                if (!FacilityMap.StandingFloor(trailTarget, out var floor, 2.55f) ||
                    Mathf.Abs(floor.y + .95f - trailTarget.y) > .65f ||
                    !ClearLine(position + Vector3.up * .55f, crest) ||
                    !ClearLine(crest, trailTarget + Vector3.up * .55f)) return EndTrail(now, "landing");
                Motor!.JumpController.WantsToJump = true;
                trailJump = now;
                sprint = walking = true;
                steeringGoal = trailTarget;
                return true;
            }
        }
        var to = trailTarget - position;
        if (Player.IsHuman && InView(trailTarget - Player.Camera.position) &&
            Physics.Linecast(Player.Camera.position, trailTarget, out var obstruction,
            FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) &&
            obstruction.collider.GetComponentInParent<DoorVariant>() is { TargetState: false } door &&
            !CanPassObservedDoor(door))
        {
            if (!deniedDoors.Contains(door))
            {
                deniedDoors.Add(door);
                if (trailExit == null) triedTrail = false;
            }
            return EndTrail(now, "access");
        }
        if (trailExit == null && trailIndex == trailPlan.Count - 1 && to.sqrMagnitude < 4f)
        {
            var p = trail.Points[trailPlan[trailIndex]];
            keepAim = true;
            lookGoal = trailTarget + area.Room.transform.TransformDirection(new Vector3(p.FaceX, .04f, p.FaceZ));
        }
        WalkToward(trailTarget, now);
        return true;
    }
}
