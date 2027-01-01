using Interactables.Interobjects.DoorUtils;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private enum ArmoryPlan { None, Approach, Shelves, Window, Return }
    private ArmoryPlan armoryPlan;
    private DoorVariant? lastArmory;
    private float revisitArmory, checkpointUntil, windowLookUntil;
    private bool checkWindow;

    private bool SightLine(Vector3 eye, Vector3 target)
    {
        if (!Physics.Linecast(eye, target, out var first, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore)) return true;
        return area?.CheckpointWindow is { IsBroken: false } window && first.collider.GetComponentInParent<BreakableWindow>() == window &&
            Physics.Linecast(target, eye, out var back, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) &&
            back.collider == first.collider;
    }

    private bool TryCheckpointRoom(float now)
    {
        var room = area!;
        var door = room.CheckpointArmory!;
        if (visibleEnemy != null || now < threatenUntil || evacuating || WarheadWarning || Player.IsDisarmed ||
            SightRange() <= 0f || grenadePrimed || Player.IsSCP) return false;
        var frame = room.Room.transform;
        var position = Player.Position;
        var entrance = door.transform.position;
        var inside = Flat(entrance - frame.position);
        inside = Vector3.Project(inside, door.transform.forward).normalized;
        float depth = Vector3.Dot(position - entrance, inside);
        var threshold = entrance + Vector3.up;
        var aisle = threshold + inside * 1.48f;
        bool open = door.TargetState || DoorIsBroken(door);
        if (armoryPlan == ArmoryPlan.None)
        {
            if (door == lastArmory && now < revisitArmory || now < alertUntil || now < forgetAt ||
                depth > .25f || Vector3.Dot(position - frame.position, frame.right) < .75f ||
                (threshold - position).sqrMagnitude > 64f ||
                !ClearLine(Player.Camera.position, threshold - inside * .35f)) return false;
            lastArmory = door;
            revisitArmory = now + profile.Range(40f, 85f);
            bool guard = Player.Role == RoleTypeId.FacilityGuard;
            float chance = AgentFacilityDecision.CheckpointInterest(guard, FindGun() == null,
                Player.IsInventoryFull, profile.Curiosity);
            if (random.NextDouble() >= chance) return false;
            checkWindow = room.CheckpointWindow != null &&
                random.NextDouble() < (guard ? .45f : .16f) + .4f * profile.Curiosity;
            armoryPlan = ArmoryPlan.Approach;
            checkpointUntil = now + 5.5f;
            RefreshRoute();
            Journal?.Emit("npc.checkpoint", new { action = "inspect", checkWindow, chance }, entrance);
        }
        if (now >= checkpointUntil && (depth <= .2f || armoryPlan is ArmoryPlan.Approach or ArmoryPlan.Return))
        {
            armoryPlan = ArmoryPlan.None;
            return false;
        }
        if (armoryPlan == ArmoryPlan.Approach)
        {
            if (depth < .82f)
            {
                if (!open && SeesDoorway(door, entrance) && !CanPassObservedDoor(door))
                {
                    armoryPlan = ArmoryPlan.None;
                    return false;
                }
                var front = threshold - inside * 1.45f;
                bool close = Flat(front - position).sqrMagnitude < .58f;
                Set(Intent.Objective, open ? aisle : close ? null : front, aim: open ? aisle : threshold);
                if (!open && now >= useAfter && (threshold - position).sqrMagnitude < 6.25f) TryOpen(door, now);
                return true;
            }
            armoryPlan = ArmoryPlan.Shelves;
            checkpointUntil = now + profile.Range(4f, 7f);
            nextLockerScan = 0;
            Journal?.Emit("npc.checkpoint", new { action = "shelves" }, position);
        }
        if (armoryPlan == ArmoryPlan.Shelves)
        {
            var rack = aisle + frame.right * 1.9f + Vector3.up * .32f;
            if (now < checkpointUntil)
            {
                if ((openedShelf.HasValue || supplies != null) && TryLoot(now, false) || storage != null && TryLocker(now)) return true;
                if (Vector3.Dot(Player.Camera.forward, (rack - Player.Camera.position).normalized) < .87f)
                {
                    Set(Intent.Objective, Flat(aisle - position).sqrMagnitude > .32f ? aisle : null, aim: rack);
                    return true;
                }
                nextLockerScan = 0;
                ObserveStorage(now);
                if (TryLocker(now)) return true;
            }
            armoryPlan = checkWindow ? ArmoryPlan.Window : ArmoryPlan.Return;
            checkpointUntil = now + (checkWindow ? 5.5f : 4f);
            windowLookUntil = 0;
        }
        if (armoryPlan == ArmoryPlan.Window && room.CheckpointWindow is { } window && now < checkpointUntil)
        {
            var pane = window.CenterOfMass;
            var lookout = pane + inside * 1.75f - Vector3.up * .55f;
            if (Flat(position - lookout).sqrMagnitude > .56f)
            {
                Set(Intent.Objective, lookout, aim: pane + inside * .2f);
                return true;
            }
            if (windowLookUntil == 0)
            {
                windowLookUntil = now + profile.Range(.55f, 1.35f);
                Journal?.Emit("npc.checkpoint", new { action = "lookout" }, pane);
            }
            if (now < windowLookUntil)
            {
                Set(Intent.Objective, null, quiet: true, aim: pane + inside * .2f);
                return true;
            }
        }
        if (armoryPlan != ArmoryPlan.Return)
        {
            armoryPlan = ArmoryPlan.Return;
            checkpointUntil = now + 5.5f;
        }
        if (depth < -.9f)
        {
            armoryPlan = ArmoryPlan.None;
            return false;
        }
        bool align = Flat(position - aisle).sqrMagnitude > .42f && depth > .85f;
        Set(Intent.Objective, align ? aisle : threshold - inside * 1.5f, aim: align ? aisle : threshold);
        if (!open && !align && now >= useAfter) TryOpen(door, now);
        return true;
    }
}
