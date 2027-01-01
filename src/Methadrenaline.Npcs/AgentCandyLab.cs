using Interactables;
using Interactables.Interobjects;
using Interactables.Interobjects.DoorUtils;
using InventorySystem.Items.Usables.Scp330;
using LabApi.Features.Enums;
using LabApi.Features.Wrappers;
using MapGeneration;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private FacilityMap.Area? candyRoom;
    private float candyDeadline, nextCandyVisit, searchLabUntil;
    private bool chamberOpen;
    private int candyLife = -1, candyTarget;

    private bool CanBrowseCandy(float now) =>
        area?.Room.Name == RoomName.Lcz330 && Player.IsHuman && !Player.IsDisarmed && !evacuating &&
        !WarheadWarning && !DecontaminationWarning && !grenadePrimed && visibleEnemy == null &&
        now >= threatenUntil && (now >= alertUntil || candyRoom == area) && SightRange() > 0 &&
        Player.GetEffect<CustomPlayerEffects.SeveredHands>()?.IsEnabled != true;

    private bool WantsCandy(float now)
    {
        if (candyLife != Player.LifeId)
        {
            candyLife = Player.LifeId;
            int target = CandyPolicy.Target(Scp330Interobject.MaxAmountPerLife, profile.Intelligence,
                profile.Curiosity, profile.SelfPreservation, random.NextDouble());
            candyTarget = CandyPolicy.Interested(target, profile.Intelligence, profile.Curiosity,
                Crowding(Player.Position) >= 2, random.NextDouble()) ? target : 0;
        }
        return candyTarget > 0 && (Scp330Bag.CanAddCandy(Player.ReferenceHub) ||
            !Scp330Bag.TryGetBag(Player.ReferenceHub, out _) && MakeRoomFor(ItemType.SCP330, now, false));
    }

    private bool TryInspectCandyLab(float now)
    {
        if (candyRoom != null && (candyRoom != area || now >= candyDeadline))
            return FinishCandyVisit(now);
        if (now < nextCandyVisit || !CanBrowseCandy(now) || Service.Refinement.Find(this) is { Done: false })
            return false;

        var room = area!;
        var lab = room.CandyLabDoor;
        var chamber = room.InternalDoors.Find(door => Door.Get(door)?.DoorName == DoorName.Lcz330Chamber);
        if (lab == null || chamber == null || room.Exits.Count == 0) return false;
        bool wantsCandy = WantsCandy(now);
        if (SeesDoorway(chamber, chamber.transform.position))
            chamberOpen = chamber.TargetState || DoorIsBroken(chamber);
        else if (candyRoom == null) chamberOpen = false;
        if (candyRoom == null)
        {
            if (!wantsCandy || !chamberOpen)
            {
                if (!SeesDoorway(lab, lab.transform.position) || !CanPassObservedDoor(lab)) return false;
                if (!wantsCandy && (Carries(DoorPermissionFlags.Checkpoints) && (!seeksWeapon || FindGun() != null) ||
                    random.NextDouble() > .45f + .33f * profile.Curiosity + .16f * profile.Intelligence))
                    return FinishCandyVisit(now);
            }
            if (trail == RoomTrails.Candy) EndTrail(now, "inspect");
            candyRoom = room;
            travel = departure = null;
            RefreshRoute();
            candyDeadline = now + 19f;
            searchLabUntil = 0;
            Journal?.Emit("npc.candy", new { action = "visit", target = candyTarget, chamberOpen }, Player.Position);
        }

        leaveAfter = candyDeadline;
        var position = Player.Position;
        var labInside = CandyInward(lab);
        var chamberInside = CandyInward(chamber);
        bool labSide = room.Room.transform.InverseTransformPoint(position).z > 0;
        float labDepth = Vector3.Dot(position - lab.transform.position, labInside);
        float chamberDepth = Vector3.Dot(position - chamber.transform.position, chamberInside);
        if (wantsCandy && (chamberOpen || !labSide && chamberDepth > .7f))
        {
            if (labSide && labDepth > -.8f) return CrossCandyDoor(lab, -labInside, now);
            if (labSide || chamberDepth < .7f) return CrossCandyDoor(chamber, chamberInside, now);
            if (TryCandyBowl(now)) return true;
            if (!WantsCandy(now) || !candyBowl) return FinishCandyVisit(now);
            var alcove = RoomTrails.Candy.Points[7];
            var goal = room.Room.transform.TransformPoint(new Vector3(alcove.X, alcove.Y, alcove.Z));
            Set(Intent.Objective, goal, aim: goal + room.Room.transform.forward * .7f);
            return true;
        }

        if (!labSide || labDepth < .7f) return CrossCandyDoor(lab, labInside, now);
        if (searchLabUntil == 0) searchLabUntil = now + profile.Range(2f, 4f);
        if (now < searchLabUntil && (TryLoot(now, true) || TryLocker(now, passing: true))) return true;
        if (!wantsCandy || !InteractableCollider.AllInstances.TryGetValue(chamber, out var controls))
            return FinishCandyVisit(now);
        foreach (var panel in controls.Values)
        {
            if (!panel || panel.OriginalRoom != room.Room || !CanSeeControl(ControlCenter(panel))) continue;
            if (chamber.TargetState || DoorIsBroken(chamber)) chamberOpen = true;
            else if (!CanReach(panel))
            {
                if (FindControlStand(panel, now) is not { } stand) continue;
                Set(Intent.Objective, stand, aim: ControlCenter(panel));
                return true;
            }
            else
            {
                Set(Intent.Objective, null, quiet: true, aim: ControlCenter(panel));
                if (now >= useAfter)
                {
                    TryOpen(chamber, now);
                    chamberOpen = chamber.TargetState;
                }
            }
            if (chamberOpen) return CrossCandyDoor(lab, -labInside, now);
            return true;
        }
        var shelf = RoomTrails.Candy.Points[4];
        var desk = room.Room.transform.TransformPoint(new Vector3(shelf.X, shelf.Y, shelf.Z));
        Set(Intent.Objective, desk, aim: desk + room.Room.transform.right * 2f - room.Room.transform.forward);
        return true;
    }

    private Vector3 CandyInward(DoorVariant door)
    {
        var direction = Flat(door.transform.forward).normalized;
        var lobby = area!.Exits[0].Entrance;
        return Vector3.Dot(lobby - door.transform.position, direction) < 0 ? direction : -direction;
    }

    private bool CrossCandyDoor(DoorVariant door, Vector3 direction, float now)
    {
        var threshold = door.transform.position + Vector3.up;
        var front = threshold - direction * 1.3f;
        bool open = door.TargetState || DoorIsBroken(door);
        if (!open && door == area!.CandyLabDoor)
        {
            if (!CanPassObservedDoor(door)) return FinishCandyVisit(now);
            if (now >= useAfter) TryOpen(door, now);
            Set(Intent.Objective, ReaderApproach(door, now) ?? front, aim: threshold);
            return true;
        }
        var delta = Player.Position - threshold;
        bool align = Vector3.Dot(delta, direction) < -.8f && Mathf.Abs(Vector3.Dot(delta, door.transform.right)) > .5f;
        var beyond = threshold + direction * 1.6f;
        Set(Intent.Objective, align || !open ? front : beyond, aim: open ? beyond : threshold);
        return true;
    }

    private bool TryCandyBowl(float now)
    {
        if (now < nextCandyVisit || !CanBrowseCandy(now) || !WantsCandy(now)) return false;
        if (!candyBowl)
        {
            if (now < nextBowl) return false;
            candyBowl = Object.FindAnyObjectByType<Scp330Interobject>();
            if (!candyBowl) { nextBowl = now + 5f; return false; }
        }
        if (!InteractableCollider.TryGetCollider(candyBowl!, 0, out var bowl) ||
            bowl.OriginalRoom != area!.Room || !CanSeeControl(ControlCenter(bowl))) return false;
        int taken = BowlUses();
        if (taken >= candyTarget) { candyTarget = 0; return false; }
        var point = ControlCenter(bowl);
        if (!CanReach(bowl))
        {
            if (FindControlStand(bowl, now) is not { } stand) return false;
            Set(Intent.Loot, stand, aim: point);
            return true;
        }
        Set(Intent.Loot, null, quiet: true, aim: point);
        if (now < nextBowl || now < useAfter) return true;
        if (!Scp330Bag.CanAddCandy(Player.ReferenceHub) && !MakeRoomFor(ItemType.SCP330, now, true)) return false;
        if (!PressControl(bowl, point)) return true;
        nextBowl = now + Scp330Interobject.TakeCooldown + profile.Range(.18f, .52f);
        bool punished = Player.GetEffect<CustomPlayerEffects.SeveredHands>()?.IsEnabled == true;
        int after = BowlUses();
        Journal?.Emit("npc.candy", new
        {
            action = "take", takenBefore = taken, target = candyTarget, success = after > taken || punished, punished
        }, point);
        if (after >= candyTarget || punished)
        {
            candyTarget = 0;
            triedTrail = true;
            FinishCandyVisit(now);
        }
        else if (after == taken) FinishCandyVisit(now);
        return true;
    }

    private int BowlUses()
    {
        int count = 0;
        foreach (var use in candyBowl!.PreviousUses)
            if (use.LifeIdentifier == Player.LifeId) count++;
        return count;
    }

    private bool FinishCandyVisit(float now)
    {
        if (area == candyRoom) leaveAfter = now;
        candyRoom = null;
        nextCandyVisit = now + 60f;
        return false;
    }
}
