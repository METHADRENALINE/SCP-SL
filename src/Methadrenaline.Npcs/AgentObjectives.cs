using System;
using System.Linq;
using HarmonyLib;
using Interactables;
using Interactables.Interobjects.DoorUtils;
using LabApi.Features.Wrappers;
using MapGeneration;
using Methadrenaline.Server;
using PlayerRoles;
using PlayerRoles.FirstPersonControl;
using Scp914;
using UnityEngine;

namespace Methadrenaline.Npcs;

internal sealed partial class Agent
{
    private static readonly AccessTools.FieldRef<AlphaWarheadActivationPanel, byte> WarheadCardReader =
        AccessTools.FieldRefAccess<AlphaWarheadActivationPanel, byte>("_keycardColliderId");
    private static readonly AccessTools.FieldRef<AlphaWarheadActivationPanel, byte> WarheadStartButton =
        AccessTools.FieldRefAccess<AlphaWarheadActivationPanel, byte>("_activatorColliderId");
    private float nextObjectiveUse, upgradeDeadline, collectUntil;
    private float panelRetryAt, retryControlStand;
    private bool upgradeStarted, sawLever, sawPanel, returnToPanel;
    private ushort collectedSerial;
    private InteractableCollider? plannedControl;
    private Vector3? controlStand;

    private bool TryGenerator(float now)
    {
        if (area?.Room.Zone != FacilityZone.HeavyContainment || Player.IsDisarmed || visibleEnemy != null ||
            Player.IsHuman && (now < threatenUntil || now < forgetAt)) return false;
        bool defend = Player.IsSCP;
        Generator? best = null;
        float distance = float.PositiveInfinity;
        if (Generator.TryGetFromRoom(Room.Get(area.Room), out var localGenerators))
        {
            foreach (var candidate in localGenerators)
            {
                if (!candidate.Base || candidate.Engaged || candidate.Activating != defend ||
                    !InteractableCollider.TryGetCollider(candidate.Base, 0, out var cover)) continue;
                if (!defend && !seenGenerators.Contains(candidate))
                {
                    if (!CanSeeControl(cover.transform.position)) continue;
                    seenGenerators.Add(candidate);
                }
                float gap = (cover.transform.position - Player.Position).sqrMagnitude;
                if (gap < distance) (best, distance) = (candidate, gap);
            }
        }
        if (!defend && best != null) knownGenerators.Add(area);
        else knownGenerators.Remove(area);
        if (Service.Computer == null || !defend && !sawComputer) return false;
        if (!defend && TryBreakRecontainmentGlass(now)) return true;
        if (best == null || RecentlyFailed(best.Base.transform.position, now)) return false;
        byte id = defend ? (byte)2 : best.IsOpen ? (byte)1 : (byte)0;
        if (!InteractableCollider.TryGetCollider(best.Base, id, out var control)) return false;
        var permissions = new DoorPermissionsPolicy(best.RequiredPermissions, false, false);
        var card = !defend && !best.IsUnlocked ? CardFor(permissions, best.Base) : null;
        if (!defend && !best.IsUnlocked && card == null && !RoundParticipants.HasLockPicker(Player)) return false;
        if (!CanReach(control))
        {
            if (FindControlStand(control, now) is not { } stand) return false;
            Set(Intent.Objective, stand, aim: control.transform.position);
            return true;
        }
        Set(Intent.Objective, null, quiet: true, aim: control.transform.position);
        if (now >= nextObjectiveUse && (card == null || Equip(card, now)))
        {
            best.Base.ServerInteract(Player.ReferenceHub, id);
            nextObjectiveUse = now + .8f;
            Service.RecordInteraction();
        }
        return true;
    }

    private bool TryBreakRecontainmentGlass(float now)
    {
        if (area?.RecontainmentGlass is not { IsBroken: false } glass || FindGun() == null) return false;
        var eye = Player.Camera;
        Vector3 point = glass.CenterOfMass;
        Vector3 delta = point - eye.position;
        if (delta.sqrMagnitude > 22f * 22f || !Physics.Raycast(eye.position, delta.normalized, out var hit,
            delta.magnitude + .5f, FpcStateProcessor.Mask, QueryTriggerInteraction.Ignore) ||
            hit.collider.GetComponentInParent<BreakableWindow>() != glass) return false;
        Set(Intent.Objective, null, aim: point);
        if (Vector3.Dot(eye.forward, delta.normalized) > .997f) FireGun(now, delta.magnitude, null);
        return true;
    }

    private bool TryWarhead(float now)
    {
        string mode = RoundParticipants.Mode;
        if (!willArmWarhead || area == null || mode is "paravoz" or "hideandseek" || !Player.IsHuman || Player.IsDisarmed ||
            AlphaWarheadController.InProgress || AlphaWarheadController.Detonated ||
            AlphaWarheadController.Singleton is not { IsLocked: false } ||
            AlphaWarheadNukesitePanel.Singleton is not { } lever ||
            AlphaWarheadActivationPanel.Instance is not { } panel) return false;

        bool unlocked = AlphaWarheadActivationPanel.IsUnlocked;
        var card = unlocked ? null : CardFor(panel.PermissionsPolicy, panel);
        if (InteractableCollider.TryGetCollider(lever, 2, out var switchControl) && (CanSeeControl(switchControl.transform.position) || CanReach(switchControl)))
        {
            sawLever = true;
            returnToPanel = lever.Networkenabled;
        }
        bool atSurface = area.Room.Zone == FacilityZone.Surface;
        byte panelId = unlocked ? WarheadStartButton(panel) : WarheadCardReader(panel);
        if (atSurface && InteractableCollider.TryGetCollider(panel, panelId, out var visibleControl) &&
            (CanSeeControl(visibleControl.transform.position) || CanReach(visibleControl))) sawPanel = true;
        bool surfaceControl = returnToPanel || atSurface && sawPanel && now >= panelRetryAt;
        if (surfaceControl && !unlocked && card == null) return false;
        if (surfaceControl && !atSurface && area.Exits.Count > 0 && area.Exits.TrueForAll(e => e.Lift != null))
        {
            FacilityMap.Passage? exit = null;
            float best = float.PositiveInfinity;
            foreach (var edge in area.Exits)
            {
                if (edge.Lift == null || float.IsPositiveInfinity(Passable(edge))) continue;
                float cost = (edge.Entrance - Player.Position).sqrMagnitude;
                if (edge == passage) { exit = edge; break; }
                if (cost < best) { exit = edge; best = cost; }
            }
            if (exit != null) return FollowPassage(exit, now, Intent.Objective, true);
            return false;
        }
        if (surfaceControl && !atSurface)
            return Advance(now, area.Room.Zone == FacilityZone.HeavyContainment ? FacilityZone.Entrance : FacilityZone.Surface, Intent.Objective, true);
        if (surfaceControl && !sawPanel && area.Room.Zone == FacilityZone.Surface)
        {
            WalkSurface(now, Intent.Objective, false);
            return true;
        }
        if (!surfaceControl && (!sawLever || atSurface)) return false;
        IInteractable target = surfaceControl ? panel : lever;
        byte id = surfaceControl ? unlocked ? WarheadStartButton(panel) : WarheadCardReader(panel) : (byte)2;
        if (!InteractableCollider.TryGetCollider(target, id, out var control)) return false;
        bool reachable = CanReach(control);
        var controlRoom = Service.Map.At(control.transform.position);
        if (!reachable && (controlRoom == null || controlRoom != area &&
            Service.Map.Route(area, controlRoom, RememberedCost) == null)) return false;
        Vector3? stand = reachable ? null : FindControlStand(control, now);
        if (stand is { } point && Service.Map.At(point + Vector3.up) is { } destination &&
            destination != area && Service.Map.Route(area, destination, RememberedCost) == null) return false;
        if (!stand.HasValue && !reachable || !Service.TryClaimWarhead(this, now)) return false;

        if (stand.HasValue)
        {
            Set(Intent.Objective, stand, aim: control.transform.position);
            return true;
        }
        Set(Intent.Objective, null, quiet: true, aim: control.transform.position);
        if (now >= nextObjectiveUse && (!surfaceControl || card == null || Equip(card, now)))
        {
            if (surfaceControl)
            {
                panel.ServerInteract(Player.ReferenceHub, id);
                if (unlocked && !AlphaWarheadController.InProgress)
                {
                    panelRetryAt = now + 25f;
                    returnToPanel = false;
                }
            }
            else
            {
                if (!lever.Networkenabled) lever.ServerInteract(Player.ReferenceHub, id);
                returnToPanel = lever.Networkenabled;
            }
            nextObjectiveUse = now + .95f;
            Service.RecordInteraction();
        }
        return true;
    }

    private bool CanSeeControl(Vector3 position)
    {
        Vector3 target = position;
        Vector3 delta = target - Player.Camera.position;
        return delta.sqrMagnitude < 25f * 25f && Vector3.Dot(Player.Camera.forward, delta.normalized) > .1f &&
            ClearLine(Player.Camera.position, target - delta.normalized * .55f);
    }

    private Vector3? FindControlStand(InteractableCollider control, float now)
    {
        if (control == plannedControl)
        {
            if (controlStand is { } saved && !RecentlyFailed(saved, now)) return saved;
            if (controlStand == null && now < retryControlStand) return null;
        }
        retryControlStand = now + .7f;
        plannedControl = control;
        controlStand = null;
        Vector3 panel = control.transform.position;
        float score = float.PositiveInfinity;
        for (int i = 0; i < 16; i++)
        {
            float angle = Mathf.PI * .25f * (i % 8);
            Vector3 offset = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * (i < 8 ? 1.15f : 1.8f);
            if (!FacilityMap.StandingFloor(panel + offset, out var floor) || RecentlyFailed(floor, now)) continue;
            if (floor.y > panel.y - .28f || panel.y - floor.y > 2.65f) continue;
            var standArea = Service.Map.At(floor + Vector3.up);
            if (standArea == null || area != null && standArea != area && Service.Map.At(panel) == area) continue;
            Vector3 eye = floor + Vector3.up * 1.55f;
            Vector3 line = panel - eye;
            if (line.sqrMagnitude > 7.4f) continue;
            float candidate = Vector3.Distance(floor, Player.Position);
            if (Service.Map.MeshCount > 0 && !FloorMesh(floor + Vector3.up, out _)) candidate += 60f;
            if (candidate >= score || !ClearLine(eye, panel - line.normalized * .24f)) continue;
            (controlStand, score) = (floor, candidate);
        }
        return controlStand;
    }

    private FacilityMap.Area? observed914;
    private float refineAgainAt;
    private int refinementCycles;

    private bool TryUpgradeCard(float now)
    {
        if (area?.Room.Zone != FacilityZone.LightContainment || Player.IsDisarmed ||
            Scp914Controller.Singleton is not { } machine) return false;
        if (upgradeStarted)
        {
            Service.TryClaim914(this, now);
            if (machine.RemainingCooldown > 0f)
            {
                Set(Intent.Objective, machine.OutputChamber.position, quiet: true);
                return true;
            }
            upgradeStarted = false;
            if (++refinementCycles >= 5)
            {
                refinementCycles = 0;
                refineAgainAt = now + 90f;
            }
            upgradeDeadline = 0;
            collectedSerial = 0;
            collectUntil = now + 12f;
        }
        if (now < collectUntil)
        {
            Service.TryClaim914(this, now);
            if (collectedSerial != 0 && cards.Exists(item => item.Serial == collectedSerial))
            {
                collectUntil = 0;
                return false;
            }
            Vector3 output = machine.OutputChamber.position;
            if (supplies == null)
            {
                foreach (var pickup in area.Loot)
                {
                    if (pickup.IsDestroyed || !pickup.Base || !pickup.IsSpawned || pickup.IsInUse || pickup.IsLocked || !UsefulLoot.IsCard(pickup.Type) ||
                        (pickup.Position - output).sqrMagnitude > 14f || !SeesPickup(pickup)) continue;
                    supplies = pickup;
                    lastSeenSupply = pickup.Position;
                    collectedSerial = pickup.Serial;
                    ignoredLoot.Remove(collectedSerial);
                    lootUntil = collectUntil;
                    break;
                }
            }
            if (supplies != null)
            {
                TryLoot(now, true);
                return true;
            }
            Set(Intent.Objective, FacilityMap.Floor(output, out var floor) ? floor : output, aim: output - Vector3.up);
            return true;
        }

        if (area.Room.Name == RoomName.Lcz914) observed914 = area;
        else if (observed914 == null)
        {
            foreach (var exit in area.Exits)
            {
                if (exit.To.Room.Name != RoomName.Lcz914 || !CanSeeControl(exit.Across(-.6f) + Vector3.up)) continue;
                observed914 = exit.To;
                break;
            }
        }
        if (observed914 == null && learnedZones.Contains(area.Room.Zone))
            observed914 = Service.Map.At(machine.IntakeChamber.position);
        var destination = observed914;
        if (destination == null) return false;
        bool satisfied = cardGoal switch
        {
            CardGoal.O5 => cards.Exists(item => item.Type == ItemType.KeycardO5),
            CardGoal.Gate => Carries(DoorPermissionFlags.ExitGates),
            _ => Carries(DoorPermissionFlags.Checkpoints)
        };
        var card = cards.FirstOrDefault(item => !item.Base.Customizable && item.Type != ItemType.SurfaceAccessPass &&
            item.Type != ItemType.KeycardO5);
        if (upgradeDeadline <= now && (card == null || satisfied || now < refineAgainAt)) return false;
        if (area != destination)
        {
            if ((!likesRefining && area.Exits.TrueForAll(e => e.To != destination)) || RecentlyFailed(machine.IntakeChamber.position, now) ||
                (area.Exits.TrueForAll(e => e.To != destination || float.IsPositiveInfinity(Passable(e))) &&
                 Service.Map.Route(area, destination, RememberedCost) == null)) return false;
            Set(Intent.Objective, machine.IntakeChamber.position);
            return true;
        }
        if (!InteractableCollider.TryGetCollider(machine, 0, out var knob) || !InteractableCollider.TryGetCollider(machine, 1, out var button) ||
            !Service.TryClaim914(this, now)) return false;

        if (upgradeDeadline <= now)
        {
            Vector3 intake = machine.IntakeChamber.position;
            if (Flat(intake - Player.Position).sqrMagnitude > .40f || Mathf.Abs(intake.y - Player.Position.y) > 1.8f)
            {
                if (RecentlyFailed(intake, now)) return false;
                Set(Intent.Objective, intake);
                return true;
            }
            if (card == null || Player.DropItem(card) is not { } dropped) return false;
            ignoredLoot[dropped.Serial] = now + 20f;
            supplies = null;
            upgradeDeadline = now + 18f;
        }

        bool fine = machine.KnobSetting == Scp914KnobSetting.Fine;
        var control = fine ? button : knob;
        if (!CanReach(control))
        {
            if (FindControlStand(control, now) is not { } stand) return false;
            Set(Intent.Objective, stand, aim: control.transform.position);
            return true;
        }
        Set(Intent.Objective, null, quiet: true, aim: control.transform.position);
        if (now >= nextObjectiveUse && machine.RemainingCooldown <= 0f)
        {
            machine.ServerInteract(Player.ReferenceHub, fine ? (byte)1 : (byte)0);
            nextObjectiveUse = now + .4f;
            upgradeStarted = fine && machine.RemainingCooldown > 0f;
            Service.RecordInteraction();
        }
        return true;
    }
}
