using Interactables;
using Interactables.Interobjects.DoorUtils;
using Methadrenaline.Server;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private DoorVariant? shelterDoor;
    private Vector3 pursuerPosition, shelterSide;
    private float pursuerUntil, shelterUntil, shelterAfter;
    private bool pursuerPhases, sheltered;

    private bool ConsiderShelter(FacilityMap.Passage edge, Vector3 inward, float now)
    {
        if (now >= pursuerUntil || now < shelterAfter || Intent != Intent.Retreat || evacuating ||
            Player.IsDisarmed || !Player.IsHuman || RoundParticipants.Mode is not ("plain" or "blackout") ||
            edge.Door is not { TargetState: true, ActiveLocks: 0 } door || DoorIsBroken(door) ||
            IsAirlockDoor(door) || Service.Map.ReaderFor(door) != door ||
            Vector3.Dot(pursuerPosition - edge.Entrance, inward) > -.6f) return false;
        shelterAfter = now + profile.Range(3f, 6f);
        if (random.NextDouble() >= AgentFacilityDecision.ShelterChance(profile.SelfPreservation,
            profile.Boldness, FindGun() != null, pursuerPhases)) return false;
        shelterDoor = door;
        shelterSide = inward;
        shelterUntil = now + 1.85f;
        openedBehind = null;
        sheltered = false;
        return true;
    }

    private bool TakeShelter(float now)
    {
        var door = shelterDoor!;
        if (now >= shelterUntil || Player.IsDisarmed || evacuating || DoorIsBroken(door) ||
            now < dodgeUntil || grenadePrimed || (Player.Position - door.transform.position).sqrMagnitude > 13f ||
            visibleEnemy != null && (sheltered || !LooksLikeScp(visibleEnemy) || pursuerPhases ||
                Vector3.Dot(pursuerPosition - door.transform.position, shelterSide) > -.6f))
            return LeaveShelter();
        var center = door.transform.position + Vector3.up;
        if (!sheltered)
        {
            if (door.TargetState)
            {
                if (door.ActiveLocks != 0 || !InteractableCollider.AllInstances.TryGetValue(door, out var controls))
                    return LeaveShelter();
                Set(Intent.Hide, null, quiet: true, aim: center);
                if (Vector3.Dot(Player.Camera.forward, (center - Player.Camera.position).normalized) < .75f)
                {
                    panelLook = center;
                    aimingAtControl = true;
                    return true;
                }
                foreach (var other in Service.Scene)
                    if (other != Player && other.IsHuman && (other.Position - center).sqrMagnitude < 6.25f &&
                        CanSeeTarget(other) && !Enemies(Player, other)) return LeaveShelter();
                if (door.PermissionsPolicy.RequiredPermissions != 0 && !RoundParticipants.CanPickLock(Player, door))
                {
                    var card = CardFor(door.PermissionsPolicy, door);
                    if (card == null) return LeaveShelter();
                    if (!Equip(card, now)) return true;
                }
                foreach (var button in controls.Values)
                    if (PressControl(button) || panelLook.HasValue) break;
                if (door.TargetState) return true;
            }
            sheltered = true;
            shelterUntil = now + profile.Range(1.6f, 4.5f);
            Journal?.Emit("npc.shelter", new { id = door.netId, seconds = shelterUntil - now }, center);
        }
        if (door.TargetState) return LeaveShelter();
        Set(Intent.Hide, null, quiet: true, aim: center + shelterSide * .35f);
        return true;
    }

    private bool LeaveShelter()
    {
        shelterDoor = null;
        return false;
    }
}
