using Interactables.Interobjects.DoorUtils;
using MapGeneration;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private FacilityMap.Area? candyRoom;
    private float candyDeadline, nextCandyVisit;
    private Vector3 candyInward;

    private bool TryInspectCandyLab(float now)
    {
        if (area?.Room.Zone != FacilityZone.LightContainment || Player.IsDisarmed || evacuating ||
            visibleEnemy != null || now < threatenUntil || triedTrail || trail != null ||
            now < nextCandyVisit || Service.Refinement.Find(this) is { Done: false }) return false;

        if (candyRoom == null)
        {
            var room = area;
            if (room.Room.Name != RoomName.Lcz330) return false;
            var door = room.CandyLabDoor;
            if (!door || room.Exits.Count == 0 || !CanSeeControl(door!.transform.position + Vector3.up)) return false;
            bool needsCard = !Carries(DoorPermissionFlags.Checkpoints);
            if ((!needsCard && (!seeksWeapon || FindGun() != null)) ||
                !CanPassObservedDoor(door!) ||
                random.NextDouble() > .45f + .33f * profile.Curiosity + .16f * profile.Intelligence)
            {
                nextCandyVisit = now + 4f;
                return false;
            }

            candyRoom = room;
            travel = departure = null;
            RefreshRoute();
            candyDeadline = now + 15f;
            Vector3 direction = Flat(door.transform.forward).normalized;
            var lobby = room.Exits[0].Entrance;
            candyInward = Vector3.Dot(lobby - door.transform.position, direction) < 0 ? direction : -direction;
        }

        var lab = candyRoom.CandyLabDoor;
        if (now >= candyDeadline || !lab || area != candyRoom) return FinishCandyVisit(now);
        leaveAfter = candyDeadline;
        if (TryLoot(now, true) || TryLocker(now)) return true;

        Vector3 threshold = lab!.transform.position;
        if (Vector3.Dot(Flat(Player.Position - threshold), candyInward) >= 1.25f)
        {
            FinishCandyVisit(now);
            return TryScoutRoom(RoomTrails.Candy, now);
        }
        if (!lab.TargetState && !DoorIsBroken(lab))
        {
            if (!CanPassObservedDoor(lab)) return FinishCandyVisit(now);
            if (now >= useAfter)
            {
                useAfter = now + .28f;
                TryOpen(lab, now);
            }
            var stand = ReaderApproach(lab, now) ?? threshold - candyInward * 1.1f;
            Set(Intent.Search, stand, aim: threshold + Vector3.up);
            return true;
        }
        if (!FacilityMap.StandingFloor(threshold + candyInward * 2.4f, out var inside))
            return FinishCandyVisit(now);
        Set(Intent.Search, inside);
        return true;
    }

    private bool FinishCandyVisit(float now)
    {
        candyRoom = null;
        nextCandyVisit = now + 60f;
        return false;
    }
}
