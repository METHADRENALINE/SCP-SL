using Interactables.Interobjects.DoorUtils;
using MapGeneration;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private FacilityMap.Area? candyRoom;
    private float candyDeadline, nextCandyVisit, inspectCandyUntil;
    private Vector3 candyInward;

    private bool TryInspectCandyLab(float now)
    {
        if (area?.Room.Zone != FacilityZone.LightContainment || Player.IsDisarmed || evacuating ||
            now < nextCandyVisit || upgradeStarted || upgradeDeadline > now || collectUntil > now) return false;

        if (candyRoom == null)
        {
            var room = area;
            if (room.Room.Name != RoomName.Lcz330)
            {
                var entrance = room.Exits.Find(edge => edge.To.Room.Name == RoomName.Lcz330);
                if (entrance == null || float.IsPositiveInfinity(Passable(entrance)) ||
                    !CanSeeControl(entrance.Across(-.5f) + Vector3.up)) return false;
                room = entrance.To;
            }
            var door = room.CandyLabDoor;
            if (!door || room.Exits.Count == 0) return false;
            bool needsCard = !Carries(DoorPermissionFlags.Checkpoints);
            if ((!needsCard && (!seeksWeapon || FindGun() != null)) ||
                !(HasAccess(door!.PermissionsPolicy, door) || area == room && (door.TargetState || DoorIsBroken(door)) &&
                    CanSeeControl(door.transform.position + Vector3.up)))
            {
                nextCandyVisit = now + 4f;
                return false;
            }

            candyRoom = room;
            travel = departure = null;
            RefreshRoute();
            candyDeadline = now + 15f;
            inspectCandyUntil = 0;
            Vector3 direction = Flat(door.transform.forward).normalized;
            var lobby = room.Exits[0].Entrance;
            candyInward = Vector3.Dot(lobby - door.transform.position, direction) < 0 ? direction : -direction;
        }

        var lab = candyRoom.CandyLabDoor;
        if (now >= candyDeadline || !lab ||
            area != candyRoom && !area.Exits.Exists(edge => edge.To == candyRoom && !float.IsPositiveInfinity(Passable(edge))))
            return FinishCandyVisit(now);

        leaveAfter = candyDeadline;
        if (area != candyRoom)
        {
            var entrance = area.Exits.Find(edge => edge.To == candyRoom);
            Set(Intent.Search, entrance.Across(2.4f), true);
            return true;
        }
        if (TryLoot(now, true) || TryLocker(now)) return true;

        Vector3 threshold = lab!.transform.position;
        if (inspectCandyUntil == 0)
        {
            if (Vector3.Dot(Flat(Player.Position - threshold), candyInward) < 1.25f)
            {
                if (!lab.TargetState && !DoorIsBroken(lab))
                {
                    if (lab.ActiveLocks != 0 || !HasAccess(lab.PermissionsPolicy, lab)) return FinishCandyVisit(now);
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
            inspectCandyUntil = now + 3f;
        }
        if (now >= inspectCandyUntil) return FinishCandyVisit(now);
        float angle = Mathf.Lerp(-90f, 90f, 1f - (inspectCandyUntil - now) / 3f);
        var look = Quaternion.Euler(0f, angle, 0f) * candyInward;
        Set(Intent.Search, null, aim: Player.Camera.position + look - Vector3.up * .35f);
        return true;
    }

    private bool FinishCandyVisit(float now)
    {
        candyRoom = null;
        nextCandyVisit = now + 60f;
        return false;
    }
}
