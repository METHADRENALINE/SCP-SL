using System;
using HarmonyLib;
using Interactables;
using Interactables.Interobjects.DoorUtils;
using Interactables.Verification;
using MapGeneration;
using Methadrenaline.Server;
using Mirror;
using PlayerRoles;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private static readonly Action<InteractionCoordinator, NetworkIdentity, byte> Press =
        AccessTools.MethodDelegate<Action<InteractionCoordinator, NetworkIdentity, byte>>(
            AccessTools.Method(typeof(InteractionCoordinator), "UserCode_CmdServerInteract__NetworkIdentity__Byte"));

    private DoorVariant? cellExit;
    private Vector3 cellNormal;
    private DoorVariant? lastDoorAim;
    private float aimExpires;
    private bool preferButton;
    private bool aimingAtControl;
    private static readonly RaycastHit[] ControlHits = new RaycastHit[16];

    private bool PreferButton(DoorVariant door, float now)
    {
        if (lastDoorAim != door || now >= aimExpires)
        {
            lastDoorAim = door;
            preferButton = random.NextDouble() < .05f + profile.Curiosity * .18f;
        }
        aimExpires = now + 1.5f;
        return preferButton && !evacuating && Intent != Intent.Retreat;
    }

    private static InteractableCollider? HitControl(Collider hit)
    {
        if (hit.TryGetComponent<InteractableCollider>(out var control)) return control;
        var parent = hit.transform.parent;
        return parent != null && parent.TryGetComponent(out control) ? control : null;
    }

    private static Vector3 ControlCenter(InteractableCollider control) =>
        control.TryGetComponent<Collider>(out var shape) && shape.enabled
            ? shape.bounds.center : control.transform.position;

    private bool AimAtControl(InteractableCollider control, out Vector3 point)
    {
        var eye = Player.Camera.position;
        point = ControlCenter(control);
        var delta = point - eye;
        if (delta.sqrMagnitude > 9f || control.Target is not IInteractable target ||
            !ControlRay(eye, delta.normalized, control, out var hit)) return false;
        if (HitControl(hit.collider) != control) return false;
        return (target.VerificationRule ?? StandardDistanceVerification.Default).ClientCanInteract(control, hit);
    }

    private bool ControlRay(Vector3 eye, Vector3 direction, InteractableCollider expected, out RaycastHit hit)
    {
        hit = default;
        int count = Physics.RaycastNonAlloc(eye, direction, ControlHits, 3f, InteractionCoordinator.RaycastMask);
        if (count == ControlHits.Length) return false;
        float distance = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            var candidate = ControlHits[i];
            if (candidate.distance >= distance) continue;
            var collider = candidate.collider;
            if (collider.transform.IsChildOf(Player.ReferenceHub.transform) ||
                collider.TryGetComponent<HitboxIdentity>(out var body) && body.TargetHub == Player.ReferenceHub) continue;
            if (expected.ColliderId is 1 or 2 && expected.Target is MapGeneration.Distributors.Scp079Generator { IsOpen: true } generator &&
                HitControl(collider) is { ColliderId: 0 } cover && cover.Target == generator) continue;
            distance = candidate.distance;
            hit = candidate;
        }
        return hit.collider != null;
    }

    private bool PressControl(InteractableCollider control)
    {
        return AimAtControl(control, out var point) && PressControl(control, point);
    }

    private bool PressControl(InteractableCollider control, Vector3 point)
    {
        if (control.Target is not NetworkBehaviour target || target is not IServerInteractable receiver) return false;
        panelLook = point;
        aimingAtControl = true;
        if (!ControlRay(Player.Camera.position, Player.Camera.forward, control, out var hit) ||
            HitControl(hit.collider) != control ||
            !(receiver.VerificationRule ?? StandardDistanceVerification.Default).ClientCanInteract(control, hit)) return false;
        aimingAtControl = false;
        if (target is DoorVariant door && door is not Interactables.Interobjects.ElevatorDoor &&
            !door.AllowInteracting(Player.ReferenceHub, control.ColliderId)) return false;
        Press(Player.ReferenceHub.interCoordinator, target.netIdentity, control.ColliderId);
        return true;
    }

    private bool LeaveCell(float now)
    {
        if (area?.Room.Name != RoomName.LczClassDSpawn || Player.IsDisarmed || visibleEnemy != null ||
            RoundParticipants.Mode == "hideandseek" || Intent == Intent.Fight)
        {
            cellExit = null;
            return false;
        }
        var position = Player.Position;
        if (cellExit == null)
        {
            foreach (var door in area.InternalDoors)
            {
                if (!door) continue;
                var plane = door.transform;
                var normal = Flat(plane.forward).normalized;
                if (Vector3.Dot(normal, area.Center - plane.position) < 0f) normal = -normal;
                var delta = position - plane.position;
                float depth = -Vector3.Dot(delta, normal);
                if (!TransitRules.InsideCell(depth, (Flat(delta) + normal * depth).sqrMagnitude, delta.y - .93f)) continue;
                if (!ClearLine(Player.Camera.position, plane.position + Vector3.up - normal * .42f)) continue;
                cellExit = door;
                cellNormal = normal;
                travel = departure = null;
                surveyGoal = null;
                RefreshRoute();
                break;
            }
        }
        if (!cellExit) return false;
        var exit = cellExit!.transform.position;
        var offset = Flat(position - exit);
        float progress = Vector3.Dot(offset, cellNormal);
        if (progress >= .95f || offset.sqrMagnitude > 27f || HasBlockingLock(cellExit) && !CanPhaseDoor(cellExit))
        {
            cellExit = null;
            return false;
        }
        bool following = Vector3.Dot(spacing, cellNormal) < -.5f;
        spacing = Vector3.zero;
        if (position.y - exit.y > 1.45f && progress < -.4f &&
            (StepDownInCell(position, exit, Mathf.Clamp(progress + .25f, -3.2f, -1.1f)) ||
             StepDownInCell(position, exit, -1.1f))) return true;
        bool clear = cellExit.GetExactState() >= .8f && cellExit.TargetState || DoorIsBroken(cellExit) || CanPhaseDoor(cellExit);
        if (!clear && cellExit.TargetState)
        {
            stuckSince = waypointProgressAt = 0;
            Set(Intent.Explore, null, aim: exit + Vector3.up);
            return true;
        }
        bool align = clear && progress < -.55f && (offset - cellNormal * progress).sqrMagnitude > .32f;
        var target = exit + cellNormal * (clear && !align ? 1.5f : -1.1f);
        if (!clear) target += Vector3.Cross(Vector3.up, cellNormal) * (profile.Bias * .26f);
        if (!clear && !cellExit.TargetState && now >= useAfter && !TryOpen(cellExit, now) &&
            progress >= -1.5f && ReaderApproach(cellExit, now) is { } stand &&
            Vector3.Dot(stand - exit, cellNormal) < -.45f) target = stand;
        Set(Intent.Explore, target, clear && !following, aim: exit + Vector3.up + cellNormal * (clear ? 2f : 0f));
        if (clear || Flat(target - position).sqrMagnitude > .22f)
            WalkToward(target, now, ignoredDoor: clear ? cellExit : null);
        return true;
    }

    private bool StepDownInCell(Vector3 position, Vector3 exit, float along)
    {
        var aisle = exit + cellNormal * along;
        if (!FacilityMap.StandingFloor(aisle + Vector3.up, out var floor, 2.4f) ||
            Mathf.Abs(floor.y - exit.y) > .3f || Flat(floor - position).sqrMagnitude < .12f ||
            !ClearLine(position, new Vector3(floor.x, position.y, floor.z))) return false;
        steeringGoal = floor;
        walking = true;
        stuckSince = waypointProgressAt = 0;
        Set(Intent.Explore, floor, aim: exit + Vector3.up);
        return true;
    }
}
